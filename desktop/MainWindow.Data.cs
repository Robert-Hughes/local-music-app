using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Animation;
using static LocalMusic.Desktop.Theme;

namespace LocalMusic.Desktop;

internal sealed partial class MainWindow
{
    private ulong? searchHandle;
    private string visibleQuery="";
    private bool initialized;
    private bool closed;
    private int artVersion;

    private async Task Initialize()
    {
        if(initialized)return;initialized=true;
        try
        {
            var start=launchRoot??state.Read<LocalSettings>("settings.json")?.LibraryRoot;
            if(!string.IsNullOrWhiteSpace(start))await LoadLibrary(start,true,false);
            else {SetStatus("Choose a folder to get started");SetEmpty();}
        }
        catch(Exception e){SetStatus(e.Message);}
        refreshButton.IsEnabled=libraryRoot is not null&&!scanning;
    }

    private async Task PickFolder()
    {
        try
        {
            var picker=new Windows.Storage.Pickers.FolderPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
            picker.SuggestedStartLocation=Windows.Storage.Pickers.PickerLocationId.MusicLibrary;
            picker.FileTypeFilter.Add("*");
            var folder=await picker.PickSingleFolderAsync();
            if(folder is not null)await LoadLibrary(folder.Path,true,true);
        }
        catch(Exception e){SetStatus("Could not open folder picker: "+e.Message);}
    }

    private async Task LoadLibrary(string selected,bool useCache,bool changing)
    {
        if(scanning)return;
        var root=LibraryStore.CanonicalRoot(selected);
        if(!Directory.Exists(root)){SetStatus("The selected folder is unavailable.");return;}
        bool rootChanged=libraryRoot is not null&&!root.Equals(libraryRoot,StringComparison.OrdinalIgnoreCase);
        libraryRoot=root;artCache.SetRoot(root);
        if(rootChanged){snapshot=null;current=null;initialRestoreDone=false;ReleaseSearch();}
        location.Text=Path.GetFileName(root);
        ToolTipService.SetToolTip(location,root);
        state.Write("settings.json",new LocalSettings(root));
        scanning=true;folderButton.IsEnabled=false;refreshButton.IsEnabled=false;
        cancellation?.Dispose();cancellation=new();
        var token=cancellation.Token;
        SetStatus("Checking local files…");
        try
        {
            if(useCache)
            {
                var cached=await Task.Run(()=>store.Cached(root),token);
                if(cached is not null)
                {
                    await ApplySnapshot(cached,root,rootChanged);
                    rootChanged=false;
                    SetStatus("Saved library loaded · checking for changes…");
                }
            }
            var fresh=await store.ScanAsync(root,message=>dispatch.TryEnqueue(()=>SetStatus(message)),token);
            if(closed||token.IsCancellationRequested)return;
            await ApplySnapshot(fresh,root,rootChanged);
            SetStatus($"{fresh.Tracks.Length:N0} songs · {fresh.Lists.Length:N0} playlists"+(fresh.Errors.Length>0?$" · {fresh.Errors.Length:N0} metadata warnings":""));
            if(scanReport is not null)WriteReport(scanReport,new
            {
                tracks=fresh.Tracks.Length,lists=fresh.Lists.Select(l=>new{l.Name,count=l.Members.Length,missing=l.Missing.Length,art=l.Artwork is not null}),
                errors=fresh.Errors.Length,controls=player.SystemControlsStatus,
                restored=new{title=player.Title,index=player.Index,position=player.Position,paused=!player.IsPlaying,showPlay=playbackButton.Content is SharedControlIcon icon&&icon.IconName=="play",shuffle=player.Shuffled,repeat=player.RepeatMode,order=player.Order,queueCount=player.Queue.Length}
            });
            if(smokeLog is not null&&!smokeStarted){smokeStarted=true;await SmokeTest(smokeLog);}
        }
        catch(OperationCanceledException){}
        catch(Exception e){SetStatus("Library scan failed: "+e.Message);if(scanReport is not null)WriteReport(scanReport,new{error=e.Message});}
        finally{scanning=false;folderButton.IsEnabled=true;refreshButton.IsEnabled=true;}
    }

    private async Task ApplySnapshot(Snapshot value,string root,bool rootChanged)
    {
        var selected=current?.Title;
        snapshot=value;collections=LibraryStore.Collections(value);
        ReleaseSearch(); // once per immutable snapshot, then search via compact index handle
        searchHandle=NativeCore.Call<ulong>("search_index_create",new{tracks=value.Tracks});
        await player.SetLibrary(root,value,rootChanged);
        var collection=collections.FirstOrDefault(c=>c.Title==selected)??collections.FirstOrDefault(c=>!c.IsLibrary&&c.Members.Length>0)??collections.Last();
        SelectCollection(collection);
        if(!initialRestoreDone || player.Queue.Length==0)
        {
            initialRestoreDone=true;await player.Restore();
        }
    }

    private void ReleaseSearch()
    {
        if(searchHandle is ulong handle){try{NativeCore.Call<bool>("search_index_release",new{handle});}catch{}searchHandle=null;}
    }

    private void SelectCollection(CollectionCard card)
    {
        current=card;
        headerTitle.Text=card.Title;headerDetail.Text=card.CountText+(card.IsLibrary?" · All local audio":" · Playlist");
        if(snapshot is not null)
        {
            var list=snapshot.Lists.FirstOrDefault(l=>l.Name==card.Title);
            if(list?.Missing.Length>0)headerDetail.Text+=$" · {list.Missing.Length} unavailable";
        }
        search.Text="";
        RefreshTracks();
        BuildNavigation();
        SetHeroArtwork(card);
    }

    private async void SetHeroArtwork(CollectionCard card)
    {
        int version=++artVersion;
        var pixels=AssetPixels(102);
        if(artCache.TryCover(card.Artwork,pixels,out var cached))
        {
            collectionArt.Source=cached??Asset(card.IsLibrary?"Library":"Playlist",102).Source;
            return;
        }
        // Keep the old image until the new one is ready rather than flashing a placeholder.
        var art=await artCache.Cover(card.Artwork,pixels);
        if(!closed&&version==artVersion)collectionArt.Source=art??Asset(card.IsLibrary?"Library":"Playlist",102).Source;
    }

    private CollectionCard[]? navCollections;
    private readonly Dictionary<CollectionCard,Button> navButtons=new();
    private void BuildNavigation()
    {
        if(!ReferenceEquals(navCollections,collections))
        {
            navCollections=collections;
            navItems.Children.Clear();
            navButtons.Clear();
            foreach(var item in collections)
            {
                var row=new Grid{ColumnSpacing=10};
                row.ColumnDefinitions.Add(AutoCol());row.ColumnDefinitions.Add(StarCol());
                var im=Asset(item.IsLibrary?"Library":"Playlist",35);
                if(artCache.TryCover(item.Artwork,AssetPixels(35),out var cached)&&cached is not null)im.Source=cached;
                Add(row,new Border{Child=im,CornerRadius=new CornerRadius(6),Width=35,Height=35});
                var labels=Vertical(1);
                labels.Children.Add(Text(item.Title,14,Ink,true));labels.Children.Add(Text(item.CountText,11,Muted));
                Add(row,labels,0,1);
                var nav=new Button
                {
                    Content=row,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    CornerRadius=new CornerRadius(8),Padding=new Thickness(8),BorderThickness=new Thickness(1),
                    Foreground=Ink
                };
                StyleButton(nav,false,true);
                // Never remove/replace the button while its own native Click event is being dispatched.
                nav.Click+=(_,_)=>dispatch.TryEnqueue(()=>{if(!closed&&collections.Contains(item))SelectCollection(item);});
                navItems.Children.Add(nav);navButtons[item]=nav;
                _=PopulateNavArt(item,im);
            }
        }
        foreach(var pair in navButtons)
        {
            var active=pair.Key==current;
            pair.Value.BorderBrush=active?Blue:Transparent;
            pair.Value.Background=active?Surface:Transparent;
        }
    }

    private async Task PopulateNavArt(CollectionCard card,Image image)
    {
        var art=await artCache.Cover(card.Artwork,AssetPixels(35));
        if(!closed&&art is not null)image.Source=art;
    }

    private void SetEmpty()
    {
        playCollection.IsEnabled=false;shuffleCollection.IsEnabled=false;
        emptyText.Visibility=Visibility.Visible;trackCount.Text="0 songs";
    }

    private void RefreshTracks()
    {
        if(snapshot is null||current is null){SetEmpty();return;}
        try
        {
            HashSet<int>? matches=null;
            var query=search.Text.Trim();
            if(!string.IsNullOrWhiteSpace(query)&&searchHandle is ulong handle)
                matches=NativeCore.Call<int[]>("search_index_query",new{handle,mode="phone",query,rating=false,christmas=false}).ToHashSet();
            bool filter=matches is not null;
            visibleRows=current.Members.Select((track,position)=>(track,position))
                .Where(p=>matches?.Contains(p.track)??true)
                .Select(p=>CreateRow(snapshot.Tracks[p.track],p.position,p.position,false)).ToArray();
            visibleQuery=filter?query:"";
            UpdatePlaylistActiveMarks();
            trackList.ItemsSource=visibleRows;
            emptyText.Text=filter?"No matching songs":"No songs in this collection";
            emptyText.Visibility=visibleRows.Count==0?Visibility.Visible:Visibility.Collapsed;
            trackCount.Text=filter?$"{visibleRows.Count:N0} of {current.Members.Length:N0} songs":current.CountText;
            playCollection.IsEnabled=shuffleCollection.IsEnabled=current.Members.Length>0;
        }
        catch(Exception e){SetStatus("Search failed: "+e.Message);}
    }

    private Task PlayWholeCollection(bool shuffle) => current is null
        ? Task.CompletedTask : player.StartCollection(current,shuffle,source:snapshot);

    private Task PlaySelected()
    {
        if(current is not null&&trackList.SelectedItem is TrackRow row)
        {
            // Capture the displayed results, not the full collection or a query
            // that is still being debounced. Preserve the exact selected occurrence.
            var rows=visibleRows.ToArray();
            int selected=Array.IndexOf(rows,row);
            if(selected>=0)
            {
                var title=visibleQuery.Length==0?current.Title:$"{current.Title} · Search: {visibleQuery}";
                return player.StartTracks(rows.Select(r=>r.Track).ToArray(),title,player.Shuffled,selected);
            }
        }
        return Task.CompletedTask;
    }

    private static readonly string RowTemplate="""
<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid ColumnSpacing="12" Padding="8,6" MinHeight="62">
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width="38"/>
      <ColumnDefinition Width="44"/>
      <ColumnDefinition Width="*"/>
      <ColumnDefinition Width="56"/>
    </Grid.ColumnDefinitions>
    <Grid>
      <TextBlock Text="{Binding Number}" Foreground="#706D66" FontSize="12" VerticalAlignment="Center" Visibility="{Binding NumberVisibility}"/>
      <TextBlock x:Name="PlaylistActiveMark" Text="{Binding ActiveMark}" Foreground="#123ACD" FontSize="18" VerticalAlignment="Center" Visibility="{Binding ActiveMarkVisibility}" AutomationProperties.Name="Current track"/>
    </Grid>
    <Border Grid.Column="1" Background="#E9E0D2" CornerRadius="6" Height="44" Width="44">
      <Grid><TextBlock Text="♪" Foreground="#123ACD" FontSize="23" HorizontalAlignment="Center" VerticalAlignment="Center"/>
        <Image Source="{Binding Art}" Stretch="UniformToFill"/></Grid>
    </Border>
    <StackPanel Grid.Column="2" VerticalAlignment="Center" Spacing="3">
      <Grid ColumnSpacing="7">
        <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
        <TextBlock Text="{Binding Title}" Foreground="#14151A" FontSize="15" FontWeight="SemiBold" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/>
        <Viewbox x:Name="VideoBadge" Grid.Column="1" Width="17" Height="15" VerticalAlignment="Center" Visibility="{Binding VideoBadgeVisibility}" ToolTipService.ToolTip="{Binding VideoTooltip}" AutomationProperties.Name="{Binding VideoTooltip}">
          <Canvas Width="24" Height="24">
            <Path Data="M 3,5.5 H 14 Q 16,5.5 16,7.5 V 16.5 Q 16,18.5 14,18.5 H 3 Q 1,18.5 1,16.5 V 7.5 Q 1,5.5 3,5.5 Z M 16,10 L 23,6 V 18 L 16,14" Stroke="#123ACD" StrokeThickness="1.8" StrokeLineJoin="Round" StrokeStartLineCap="Round" StrokeEndLineCap="Round"/>
          </Canvas>
        </Viewbox>
      </Grid>
      <TextBlock Text="{Binding Subtitle}" Foreground="#6D6A62" FontSize="13" TextTrimming="CharacterEllipsis"/>
    </StackPanel>
    <TextBlock Grid.Column="3" Text="{Binding Duration}" Foreground="#6D6A62" FontSize="12" VerticalAlignment="Center" HorizontalAlignment="Right"/>
  </Grid>
</DataTemplate>
""";
    private static readonly string QueueTemplate="""
<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid ColumnSpacing="8" Padding="5,5" MinHeight="56">
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width="36"/>
      <ColumnDefinition Width="*"/>
      <ColumnDefinition Width="20"/>
    </Grid.ColumnDefinitions>
    <Border Background="#E9E0D2" CornerRadius="5" Height="36" Width="36">
      <Grid><TextBlock Text="♪" Foreground="#123ACD" FontSize="16" HorizontalAlignment="Center" VerticalAlignment="Center"/>
        <Image Source="{Binding Art}" Stretch="UniformToFill"/></Grid>
    </Border>
    <StackPanel Grid.Column="1" VerticalAlignment="Center" Spacing="2">
      <Grid ColumnSpacing="7">
        <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
        <TextBlock Text="{Binding Title}" Foreground="#14151A" FontSize="15" FontWeight="SemiBold" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/>
        <Viewbox x:Name="VideoBadge" Grid.Column="1" Width="17" Height="15" VerticalAlignment="Center" Visibility="{Binding VideoBadgeVisibility}" ToolTipService.ToolTip="{Binding VideoTooltip}" AutomationProperties.Name="{Binding VideoTooltip}">
          <Canvas Width="24" Height="24">
            <Path Data="M 3,5.5 H 14 Q 16,5.5 16,7.5 V 16.5 Q 16,18.5 14,18.5 H 3 Q 1,18.5 1,16.5 V 7.5 Q 1,5.5 3,5.5 Z M 16,10 L 23,6 V 18 L 16,14" Stroke="#123ACD" StrokeThickness="1.8" StrokeLineJoin="Round" StrokeStartLineCap="Round" StrokeEndLineCap="Round"/>
          </Canvas>
        </Viewbox>
      </Grid>
      <TextBlock Text="{Binding Subtitle}" Foreground="#6D6A62" FontSize="12" TextTrimming="CharacterEllipsis"/>
    </StackPanel>
    <TextBlock Grid.Column="2" Text="{Binding ActiveMark}" Foreground="#123ACD" FontSize="18" VerticalAlignment="Center" HorizontalAlignment="Right"/>
  </Grid>
</DataTemplate>
""";
    private ListView CreateList(bool queue=false)
    {
        bool legacy=Program.Argument("--scroll-capture") is not null&&Environment.GetCommandLineArgs().Contains("--scroll-placeholder-baseline");
        var list=new ListView
        {
            SelectionMode=ListViewSelectionMode.Single,IsItemClickEnabled=false,CanDragItems=false,
            // WinUI otherwise deliberately replaces item templates with temporary grey surfaces during fast panning.
            ShowsScrollingPlaceholders=legacy,
            Background=legacy?Transparent:queue?Surface:Paper,ItemTemplate=(DataTemplate)XamlReader.Load(queue?QueueTemplate:RowTemplate)
        };
        var style=new Style(typeof(ListViewItem));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(0)));
        list.ItemContainerStyle=style;
        // No item entrance/reposition animations while the native recycler
        // reuses containers; avoid a grey transient from default hover styling.
        list.ItemContainerTransitions=new TransitionCollection();
        if(!legacy)list.Loaded+=(_,_)=>SetScrollBackground(list,queue?Surface:Paper);
        list.Resources["ListViewItemBackgroundPointerOver"]=Transparent;
        list.Resources["ListViewItemBackgroundPressed"]=Sidebar;
        list.Resources["ListViewItemBackgroundSelected"]=new SolidColorBrush(Color("E7EDFF"));
        list.Resources["ListViewItemBackgroundSelectedPointerOver"]=new SolidColorBrush(Color("D3DFFF"));
        list.Resources["ListViewItemBackgroundSelectedPressed"]=new SolidColorBrush(Color("D3DFFF"));
        var jobs=new Dictionary<SelectorItem,CancellationTokenSource>();
        list.Unloaded+=(_,_)=>{foreach(var job in jobs.Values)job.Cancel();jobs.Clear();};
        list.ContainerContentChanging+=(_,args)=>
        {
            if(args.Phase!=0&&!args.InRecycleQueue)return;
            var container=args.ItemContainer;
            if(jobs.Remove(container,out var old))old.Cancel();
            if(closed||args.InRecycleQueue||args.Item is not TrackRow row||row.ArtLoaded)return;
            var size=AssetPixels(queue?36:44);var radius=AssetPixels(queue?5:6);
            var cts=new CancellationTokenSource();jobs[container]=cts;
            bool Current()=>!closed&&!cts.IsCancellationRequested&&
                jobs.TryGetValue(container,out var job)&&ReferenceEquals(job,cts)&&
                ReferenceEquals(list.ItemFromContainer(container),row);
            if(!dispatch.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,async()=>
            {
                try
                {
                    if(!Current())return;
                    if(!artCache.TryTrackArt(row.Track,size,radius,out var art))
                    {
                        // Coalesce short-lived rows during high-speed scrolling.
                        // Recycled containers cancel before opening the file.
                        await Task.Delay(65,cts.Token);
                        if(!Current())return;
                        art=await artCache.TrackArt(row.Track,size,radius,cts.Token);
                    }
                    if(Current()){row.Art=art;row.ArtLoaded=true;}
                }
                catch(OperationCanceledException){}
                catch(Exception e){System.Diagnostics.Debug.WriteLine(e);}
                finally
                {
                    if(jobs.TryGetValue(container,out var job)&&ReferenceEquals(job,cts))jobs.Remove(container);
                    cts.Dispose();
                }
            })){jobs.Remove(container);cts.Dispose();}
        };
        return list;
    }

    private static void SetScrollBackground(DependencyObject node,Brush background)
    {
        // An opaque matching viewport and panel never expose default grey
        // between recycled containers, even if the renderer skips a frame.
        if(node is ScrollViewer viewer)viewer.Background=background;
        if(node is ItemsStackPanel panel)panel.Background=background;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            SetScrollBackground(VisualTreeHelper.GetChild(node,i),background);
    }
    private CancellationTokenSource? nowArtCancel;
    private async void PlayerChanged()
    {
        if(closed)return;
        var track=player.Current;
        nowTitle.Text=track?.Title??"Nothing playing";
        nowArtist.Text=track is null?"Select a track":$"{track.Artist} · {player.Title}";
        UpdateTransport();
        UpdateNowPlayingVisual();
        shuffleButton.SetMode(player.Shuffled?1:0);
        repeatButton.SetMode(player.RepeatMode);
        videoButton.SetSelected(player.VideoMode);
        UpdateVolume();
        videoOptions.SetSelected(player.VideoMode);
        string hint=player.VideoMode?(player.ShowingVideo?"Return to local audio":"Video mode on · using local audio")
            :"Enable music videos";
        if(player.ActiveLink is {} active)hint=VideoLink.Label(active.Kind)+" · "+hint;
        ToolTipService.SetToolTip(videoButton,hint);
        ToolTipService.SetToolTip(videoOptions,"Choose video for this track");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(videoButton,hint);
        if(player.Busy){pendingSeek=null;seekTimer.Stop();}
        UpdatePlaylistActiveMarks();
        UpdateQueue();UpdateTime();
        if(lastTrackUri!=track?.Uri)
        {
            lastTrackUri=track?.Uri;nowArtCancel?.Cancel();
            if(track is null){playingArt.Source=Asset("Playlist",64).Source;return;}
            if(artCache.TryTrackArt(track,AssetPixels(64),AssetPixels(8),out var cached))
                playingArt.Source=cached??Asset("Playlist",64).Source;
            else
            {
                playingArt.Source=Asset("Playlist",64).Source;
                var cts=new CancellationTokenSource();nowArtCancel=cts;
                try
                {
                    var art=await artCache.TrackArt(track,AssetPixels(64),AssetPixels(8),cts.Token);
                    if(!closed&&!cts.IsCancellationRequested&&lastTrackUri==track.Uri&&art is not null)playingArt.Source=art;
                }
                catch(OperationCanceledException){}
                finally{if(ReferenceEquals(nowArtCancel,cts))nowArtCancel=null;cts.Dispose();}
            }
        }
        UpdateQueue();UpdateTime();
    }

    private void UpdatePlaylistActiveMarks()
    {
        var active=player.Current;
        // Use the stable audio identity, not row/reference identity: search, refresh
        // and other playlists can recreate rows. When viewing the source collection,
        // distinguish repeated occurrences using the queue/member index.
        int? member=null;
        if(active is not null&&current is not null&&snapshot is not null&&player.Index>=0&&player.Index<player.Queue.Length)
        {
            if(current.Title==player.Title&&player.Index<current.Members.Length&&
                StringComparer.Ordinal.Equals(snapshot.Tracks[current.Members[player.Index]].Path,active.Path))
                member=player.Index;
            else if(player.Title.StartsWith(current.Title+" · Search: ",StringComparison.Ordinal))
            {
                // Filtering by track identity retains every duplicate occurrence.
                // Map the queue's occurrence ordinal back to the source collection;
                // only disambiguate if all occurrences are still present there.
                var occurrences=current.Members.Select((t,i)=>(t,i))
                    .Where(p=>StringComparer.Ordinal.Equals(snapshot.Tracks[p.t].Path,active.Path))
                    .Select(p=>p.i).ToArray();
                var queued=player.Queue.Select((t,i)=>(t,i))
                    .Where(p=>StringComparer.Ordinal.Equals(p.t.Path,active.Path))
                    .Select(p=>p.i).ToArray();
                int ordinal=Array.IndexOf(queued,player.Index);
                if(occurrences.Length==queued.Length&&ordinal>=0)member=occurrences[ordinal];
            }
        }
        foreach(var row in visibleRows)
            row.ActiveMark=active is not null&&StringComparer.Ordinal.Equals(row.Track.Path,active.Path)&&
                (member is null||row.MemberIndex==member)?"\u25B6":"";
    }

    private TrackRow CreateRow(Track track,int position,int member,bool queue)
    {
        var row=new TrackRow(track,position,member);
        if(artCache.TryTrackArt(track,AssetPixels(queue?36:44),AssetPixels(queue?5:6),out var art))
        {row.Art=art;row.ArtLoaded=true;}
        return row;
    }
    private TrackRow CreateQueueRow(int index,int pos)
    {
        var row=CreateRow(player.Queue[index],pos,index,true);
        row.ActiveMark=index==player.Index?"\u25B6":"";
        return row;
    }
    private TrackRow[] queueRows=[];
    private int queueScrollVersion;
    private void UpdateQueue()
    {
        var newQueue=!ReferenceEquals(lastQueue,player.Queue)||!ReferenceEquals(lastOrder,player.Order);
        if(!newQueue&&lastIndex==player.Index)return;
        var previousIndex=lastIndex;
        lastQueue=player.Queue;lastOrder=player.Order;lastIndex=player.Index;
        queueTitle.Text=player.Current is null?"Not playing":player.Title;
        queueCount.Text=$"{player.Queue.Length:N0} tracks";
        if(newQueue)
        {
            queueRows=player.Order.Select((index,pos)=>CreateQueueRow(index,pos)).ToArray();
            queueList.ItemsSource=queueRows;
        }
        else
        {
            var previous=queueRows.FirstOrDefault(r=>r.MemberIndex==previousIndex);
            if(previous is not null)previous.ActiveMark="";
            var currentRow=queueRows.FirstOrDefault(r=>r.MemberIndex==player.Index);
            if(currentRow is not null)currentRow.ActiveMark="\u25B6";
        }
        // Do not force selection or virtualized layout from a playback/list event.
        // Yield until the native ListView finishes its current event and layout;
        // discard stale requests from rapid skips, reshuffles and view changes.
        var active=queueRows.FirstOrDefault(r=>r.MemberIndex==player.Index);
        var version=++queueScrollVersion;
        if(active is not null)
            dispatch.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>
            {
                if(closed||version!=queueScrollVersion||!queueList.IsLoaded||queueList.ActualWidth<1)return;
                try{queueList.ScrollIntoView(active);}catch(Exception e){System.Diagnostics.Debug.WriteLine(e);}
            });
    }

    private bool? lastPlaying;
    private void UpdateTransport()
    {
        // Read the serialized intent once. MediaPlayer reports Opening/Buffering/
        // Paused briefly during Next/Previous even when playback is requested.
        // Both timer and controller events use this one path.
        var playing=player.WantsPlayback;
        if(lastPlaying==playing)return;
        lastPlaying=playing;
        playbackButton.Content=new SharedControlIcon(playing?"pause":"play",28,White);
        var label=playing?"Pause":"Play";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(playbackButton,label);
        ToolTipService.SetToolTip(playbackButton,label);
    }
    private void UpdateTime()
    {
        UpdateTransport();
        UpdateNowPlayingVisual();
        var position=pendingSeek??player.Position;
        var total=player.Duration;
        var elapsedText=TimeSpan.FromMilliseconds(Math.Max(0,position)).ToString(@"m\:ss");
        if(elapsed.Text!=elapsedText)elapsed.Text=elapsedText;
        var durationText=TimeSpan.FromMilliseconds(Math.Max(0,total)).ToString(@"m\:ss");
        if(duration.Text!=durationText)duration.Text=durationText;
        updatingSlider=true;
        var max=Math.Max(1,total);if(timeline.Maximum!=max)timeline.Maximum=max;
        var enabled=player.Current is not null&&total>0;if(timeline.IsEnabled!=enabled)timeline.IsEnabled=enabled;
        var value=Math.Clamp(position,0,timeline.Maximum);if(Math.Abs(timeline.Value-value)>.5)timeline.Value=value;
        updatingSlider=false;
    }

    private void SetStatus(string text){status.Text=text;ToolTipService.SetToolTip(status,text);if(nowPlayingStatus is not null&&text.StartsWith("Video unavailable",StringComparison.Ordinal))nowPlayingStatus.Text=text;}
    private static void WriteReport(string path,object value)
    {
        File.WriteAllText(path,JsonSerializer.Serialize(value,new JsonSerializerOptions(NativeCore.Json){WriteIndented=true}));
    }
}