using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Storage.Pickers;
using VirtualKey = Windows.System.VirtualKey;
using Windows.Graphics;
using static LocalMusic.Desktop.Theme;

namespace LocalMusic.Desktop;

internal sealed partial class MainWindow : Window
{
    private readonly AppState state;
    private readonly LibraryStore store;
    private readonly PlaybackController player;
    private readonly ArtCache artCache=new();
    private readonly DispatcherQueue dispatch;
    private readonly DispatcherQueueTimer ticker;
    private readonly DispatcherQueueTimer searchTimer;
    private readonly DispatcherQueueTimer seekTimer;
    private Snapshot? snapshot;
    private string? libraryRoot;
    private CollectionCard[] collections=[];
    private CollectionCard? current;
    private bool scanning;
    private bool updatingSlider;
    private bool queueVisible=true;
    private CancellationTokenSource? cancellation;
    private long? pendingSeek;
    private string? lastTrackUri;
    private Track[]? lastQueue;
    private int[]? lastOrder;
    private int lastIndex=-2;
    private readonly string? launchRoot;
    private readonly string? smokeLog;
    private readonly string? scanReport;
    private bool initialRestoreDone;
    private bool smokeStarted;

    private Grid rootGrid=null!,body=null!,queuePanel=null!;
    private ColumnDefinition queueColumn=null!;
    private StackPanel navItems=null!;
    private TextBlock status=null!,location=null!,headerTitle=null!,headerDetail=null!,trackCount=null!;
    private TextBlock nowTitle=null!,nowArtist=null!,elapsed=null!,duration=null!,queueTitle=null!,queueCount=null!;
    private TextBox search=null!;
    private ListView trackList=null!,queueList=null!;
    private FastScrollHost trackScroll=null!,queueScroll=null!;
    private Image collectionArt=null!,playingArt=null!;
    private Button folderButton=null!,refreshButton=null!,playCollection=null!,shuffleCollection=null!;
    private Button playbackButton=null!,queueButton=null!;
    private TransportToggle shuffleButton=null!,repeatButton=null!;
    private Slider timeline=null!,volumeSlider=null!;
    private Button muteButton=null!;
    private TextBlock emptyText=null!;
    private IReadOnlyList<TrackRow> visibleRows=Array.Empty<TrackRow>();

    public MainWindow(AppState state,string? launchRoot,string? smokeLog,string? scanReport)
    {
        this.state=state;this.launchRoot=launchRoot;this.smokeLog=smokeLog;this.scanReport=scanReport;
        store=new(state);dispatch=DispatcherQueue;
        player=new(state,dispatch);player.Changed+=PlayerChanged;player.Error+=SetStatus;
        Title="Local Music";
        Content=Build();
        player.CreateVideo=id=>CanShowVideo()
            ? XVideoSource.IsId(id) ? new XVideoSource(videoPanel,state.DirectoryPath,id) : new YouTubeSource(videoPanel,state.DirectoryPath,id) : null;
        AppWindow.Changed+=(_,args)=>{if(!closed && (args.DidPresenterChange||args.DidSizeChange||args.DidVisibilityChange))LayoutVideo();};
        try
        {
            AppWindow.Resize(new SizeInt32(1280,860));
            if(File.Exists(Path.Combine(AppContext.BaseDirectory,"Assets","LocalMusic.ico")))
                AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory,"Assets","LocalMusic.ico"));
        }
        catch {}
        ticker=dispatch.CreateTimer();ticker.Interval=TimeSpan.FromMilliseconds(250);
        ticker.Tick+=(_,_)=>{if(player.VideoMode&&!CanShowVideo())LayoutVideo();player.Tick();UpdateTime();};ticker.Start();
        searchTimer=dispatch.CreateTimer();searchTimer.Interval=TimeSpan.FromMilliseconds(180);searchTimer.IsRepeating=false;
        searchTimer.Tick+=(_,_)=>RefreshTracks();
        seekTimer=dispatch.CreateTimer();seekTimer.Interval=TimeSpan.FromMilliseconds(180);seekTimer.IsRepeating=false;
        seekTimer.Tick+=async(_,_)=>{if(pendingSeek is long p){pendingSeek=null;await player.Seek(p);}};
        Closed+=(_,_)=>{closed=true;nowArtCancel?.Cancel();largeArtCancel?.Cancel();artCache.SetRoot(null);ReleaseSearch();cancellation?.Cancel();ticker.Stop();searchTimer.Stop();seekTimer.Stop();player.Dispose();};
        rootGrid.Loaded+=async(_,_)=>{await Initialize();};
    }

    private UIElement Build()
    {
        rootGrid=new Grid{Background=Paper,RequestedTheme=ElementTheme.Light,UseLayoutRounding=true};
        rootGrid.RowDefinitions.Add(StarRow());rootGrid.RowDefinitions.Add(AutoRow());
        body=new Grid();
        body.ColumnDefinitions.Add(new(){Width=new GridLength(222)});body.ColumnDefinitions.Add(StarCol());
        queueColumn=new(){Width=new GridLength(300)};body.ColumnDefinitions.Add(queueColumn);
        librarySidebar=BuildSidebar();libraryMain=BuildMain();Add(body,librarySidebar);Add(body,libraryMain,0,1);Add(body,BuildQueue(),0,2);Add(body,BuildNowPlaying(),0,0,1,2);
        Add(rootGrid,body);Add(rootGrid,BuildPlayer(),1);
        rootGrid.KeyDown+=RootKeyDown;
        rootGrid.SizeChanged+=(_,e)=>
        {
            LayoutVideo();
            LayoutBody();
        };
        return rootGrid;
    }

    private UIElement BuildSidebar()
    {
        var grid=new Grid{Background=Sidebar,Padding=new Thickness(20,24,20,16)};
        grid.RowDefinitions.Add(AutoRow());grid.RowDefinitions.Add(StarRow());grid.RowDefinitions.Add(AutoRow());
        var brand=Horizontal(11);brand.Children.Add(Asset("LocalMusic",46));
        var brandText=Vertical(1);brandText.Children.Add(Text("LOCAL MUSIC",19,Ink,true));
        brandText.Children.Add(Text("YOUR COLLECTION",10,Muted,true));brand.Children.Add(brandText);
        Add(grid,brand);
        var navContent=Vertical(7);navContent.Margin=new Thickness(0,32,0,0);
        navContent.Children.Add(Text("COLLECTIONS",11,Muted,true));
        navItems=Vertical(6);navContent.Children.Add(navItems);
        var scroll=new ScrollViewer{Content=navContent,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        Add(grid,scroll,1);
        var settings=Vertical(12);
        var line=new Border{Height=1,Background=Divider};settings.Children.Add(line);
        location=Text("Choose your Music folder",12,Muted);location.TextWrapping=TextWrapping.Wrap;
        settings.Children.Add(location);
        folderButton=Button("Choose folder","\uE8B7");folderButton.HorizontalAlignment=HorizontalAlignment.Stretch;
        folderButton.Click+=async(_,_)=>await PickFolder();settings.Children.Add(folderButton);
        refreshButton=Button("Refresh library","\uE72C");refreshButton.HorizontalAlignment=HorizontalAlignment.Stretch;
        refreshButton.Click+=async(_,_)=>{if(libraryRoot is not null)await LoadLibrary(libraryRoot,false,false);};
        settings.Children.Add(refreshButton);
        settings.Children.Add(Text("OFFLINE - READ ONLY",11,Muted,true));
        Add(grid,settings,2);return grid;
    }

    private UIElement BuildMain()
    {
        var grid=new Grid{Padding=new Thickness(24,22,24,10),RowSpacing=13};
        grid.RowDefinitions.Add(AutoRow());grid.RowDefinitions.Add(AutoRow());grid.RowDefinitions.Add(AutoRow());
        grid.RowDefinitions.Add(AutoRow());grid.RowDefinitions.Add(StarRow());grid.RowDefinitions.Add(AutoRow());
        var top=new Grid{ColumnSpacing=16};top.ColumnDefinitions.Add(StarCol());top.ColumnDefinitions.Add(AutoCol());
        Add(top,Text("Your music",27,Ink,true));
        search=new TextBox{PlaceholderText="Search this collection",Width=240,MinWidth=120,
            Background=Surface,Foreground=Ink,BorderBrush=Divider,CornerRadius=new CornerRadius(8)};
        search.TextChanged+=(_,_)=>{searchTimer.Stop();searchTimer.Start();};
        Add(top,search,0,1);Add(grid,top);
        var heroGrid=new Grid{Padding=new Thickness(18),ColumnSpacing=18};
        heroGrid.ColumnDefinitions.Add(AutoCol());heroGrid.ColumnDefinitions.Add(StarCol());
        collectionArt=Asset("Playlist",102);collectionArt.Stretch=Stretch.UniformToFill;
        var cover=new Border{CornerRadius=new CornerRadius(12),Width=102,Height=102,Child=collectionArt};
        Add(heroGrid,cover);
        var info=Vertical(7);info.VerticalAlignment=VerticalAlignment.Center;
        headerTitle=Text("Music library",27,Ink,true);headerDetail=Text("Choose a folder to begin",13,Muted);
        info.Children.Add(headerTitle);info.Children.Add(headerDetail);
        var actions=Horizontal(8);
        playCollection=Button("Play all","play",true);playCollection.Click+=async(_,_)=>await PlayWholeCollection(false);
        shuffleCollection=Button("Shuffle","shuffle");shuffleCollection.Click+=async(_,_)=>await PlayWholeCollection(true);
        actions.Children.Add(playCollection);actions.Children.Add(shuffleCollection);info.Children.Add(actions);
        Add(heroGrid,info,0,1);Add(grid,Card(heroGrid),1);
        var tracksTop=new Grid();tracksTop.ColumnDefinitions.Add(StarCol());tracksTop.ColumnDefinitions.Add(AutoCol());
        Add(tracksTop,Text("TRACKS",11,Muted,true));trackCount=Text("0 songs",12,Muted);Add(tracksTop,trackCount,0,1);Add(grid,tracksTop,2);
        var rowHeader=new Grid{ColumnSpacing=12,Margin=new Thickness(9,0,30,0)};
        rowHeader.ColumnDefinitions.Add(new(){Width=new GridLength(38)});
        rowHeader.ColumnDefinitions.Add(new(){Width=new GridLength(44)});
        rowHeader.ColumnDefinitions.Add(StarCol());rowHeader.ColumnDefinitions.Add(new(){Width=new GridLength(56)});
        Add(rowHeader,Text("#",11,Muted,true));Add(rowHeader,Text("TITLE / ARTIST",11,Muted,true),0,2);
        var t=Text("TIME",11,Muted,true);t.HorizontalAlignment=HorizontalAlignment.Right;Add(rowHeader,t,0,3);
        Add(grid,rowHeader,3);
        var listHost=new Grid();
        trackList=CreateList();trackList.DoubleTapped+=async(_,_)=>await PlaySelected();trackList.KeyDown+=async(_,e)=>{if(e.Key==VirtualKey.Enter){e.Handled=true;await PlaySelected();}};
        trackScroll=new FastScrollHost(trackList);listHost.Children.Add(trackScroll.Root);
        emptyText=Text("Select a music folder to browse your collection.",15,Muted);
        emptyText.HorizontalAlignment=HorizontalAlignment.Center;emptyText.TextWrapping=TextWrapping.Wrap;
        emptyText.IsHitTestVisible=false;listHost.Children.Add(emptyText);Add(grid,listHost,4);
        var foot=new Grid();foot.ColumnDefinitions.Add(StarCol());foot.ColumnDefinitions.Add(AutoCol());
        status=Text("Ready",11,Muted);Add(foot,status);Add(foot,Text("Double-click a track to play",11,Muted),0,1);Add(grid,foot,5);
        return grid;
    }

    private UIElement BuildQueue()
    {
        queuePanel=new Grid{Background=Surface,Padding=new Thickness(18,22,18,10),RowSpacing=12};
        queuePanel.RowDefinitions.Add(AutoRow());queuePanel.RowDefinitions.Add(AutoRow());queuePanel.RowDefinitions.Add(StarRow());
        var h=new Grid();h.ColumnDefinitions.Add(StarCol());h.ColumnDefinitions.Add(AutoCol());
        Add(h,Text("Queue",22,Ink,true));var close=Icon("\uE711","Hide queue");close.Click+=(_,_)=>ToggleQueue();Add(h,close,0,1);
        Add(queuePanel,h);var summary=Vertical(2);queueTitle=Text("Not playing",16,Ink,true);queueCount=Text("0 tracks",12,Muted);
        summary.Children.Add(queueTitle);summary.Children.Add(queueCount);Add(queuePanel,summary,1);
        queueList=CreateList(true);queueList.DoubleTapped+=async(_,_)=>{if(queueList.SelectedItem is TrackRow row)await player.PlayQueueIndex(row.MemberIndex);};
        queueList.KeyDown+=async(_,e)=>{if(e.Key==VirtualKey.Enter&&queueList.SelectedItem is TrackRow row){e.Handled=true;await player.PlayQueueIndex(row.MemberIndex);}};
        queueScroll=new FastScrollHost(queueList);Add(queuePanel,queueScroll.Root,2);return queuePanel;
    }

    private UIElement BuildPlayer()
    {
        var grid=new Grid{Background=Surface,Padding=new Thickness(20,10,20,12),ColumnSpacing=20};
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(305)});grid.ColumnDefinitions.Add(StarCol());grid.ColumnDefinitions.Add(AutoCol());
        var playing=Horizontal(12);
        playingArt=Asset("Playlist",64);
        nowPlayingToggle=Icon("\uE70E","Open Now Playing");
        nowPlayingToggle.Width=30;nowPlayingToggle.Height=64;
        nowPlayingToggle.Click+=async(_,_)=>await SetNowPlaying(!nowPlaying);
        playing.Children.Add(nowPlayingToggle);
        playingArtButton=new Button{Content=playingArt,Width=64,Height=64,Padding=new Thickness(0),
            CornerRadius=new CornerRadius(8),Background=Transparent,BorderThickness=new Thickness(0)};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(playingArtButton,"Open Now Playing");
        ToolTipService.SetToolTip(playingArtButton,"Open Now Playing");
        playingArtButton.Click+=async(_,_)=>await SetNowPlaying(!nowPlaying);
        playing.Children.Add(playingArtButton);
        var labels=Vertical(3);labels.MaxWidth=194;
        nowTitle=Text("Nothing playing",15,Ink,true);nowArtist=Text("Select a track",12,Muted);
        labels.Children.Add(nowTitle);labels.Children.Add(nowArtist);playing.Children.Add(labels);Add(grid,playing);
        var center=Vertical(4);center.HorizontalAlignment=HorizontalAlignment.Stretch;
        var controls=Horizontal(12);controls.HorizontalAlignment=HorizontalAlignment.Center;
        shuffleButton=new TransportToggle(false);shuffleButton.Click+=async(_,_)=>await player.ToggleShuffle();
        var previous=Icon("previous","Previous track / rewind");previous.Click+=async(_,_)=>await player.Previous();
        playbackButton=Icon("play","Play or pause",true);playbackButton.Width=50;playbackButton.Click+=async(_,_)=>await player.Toggle();
        var next=Icon("next","Next track");next.Click+=async(_,_)=>await player.Next();
        repeatButton=new TransportToggle(true);repeatButton.Click+=async(_,_)=>await player.ChangeRepeat();
        foreach(var b in new[]{shuffleButton,previous,playbackButton,next,repeatButton})controls.Children.Add(b);
        center.Children.Add(controls);
        var seekGrid=new Grid{ColumnSpacing=10};
        seekGrid.ColumnDefinitions.Add(AutoCol());seekGrid.ColumnDefinitions.Add(StarCol());seekGrid.ColumnDefinitions.Add(AutoCol());
        elapsed=Text("0:00",11,Muted);duration=Text("0:00",11,Muted);Add(seekGrid,elapsed);
        timeline=new Slider{Minimum=0,Maximum=1,Value=0,StepFrequency=1000,SmallChange=1000,LargeChange=10000,MinWidth=100,Height=26,
            Foreground=Blue,IsThumbToolTipEnabled=false};
        timeline.ValueChanged+=(_,args)=>{if(!updatingSlider&&player.Current is not null){pendingSeek=(long)args.NewValue;seekTimer.Stop();seekTimer.Start();}};
        Add(seekGrid,timeline,0,1);Add(seekGrid,duration,0,2);center.Children.Add(seekGrid);Add(grid,center,0,1);
        queueButton=Button("Queue","\uE8FD");queueButton.Click+=(_,_)=>ToggleQueue();
        videoButton=new StatefulTransportButton("\uE714","Enable music videos");
        videoButton.Click+=async(_,_)=>{nowVideoPreferred=!player.VideoMode;await player.SetVideoMode(nowVideoPreferred);};
        // Reserve the video controls' footprint even when hidden, so opening
        // Now Playing does not move the transport, seek bar, or queue button.
        var options=new Grid{ColumnSpacing=8,VerticalAlignment=VerticalAlignment.Center};
        options.ColumnDefinitions.Add(new(){Width=new GridLength(72)});options.ColumnDefinitions.Add(AutoCol());options.ColumnDefinitions.Add(AutoCol());
        videoControls=Horizontal(0);videoControls.Visibility=Visibility.Collapsed;
        videoButton.CornerRadius=new CornerRadius(9,0,0,9);
        videoButton.BorderThickness=new Thickness(1,1,0,1);
        var dropdown=BuildVideoOptions();
        dropdown.CornerRadius=new CornerRadius(0,9,9,0);
        videoControls.Children.Add(videoButton);videoControls.Children.Add(dropdown);
        muteButton=Icon("\uE767","Mute");muteButton.Width=34;
        volumeSlider=new Slider{Minimum=0,Maximum=100,Value=player.Volume,StepFrequency=1,SmallChange=5,LargeChange=10,
            Width=85,Height=26,Foreground=Blue,VerticalAlignment=VerticalAlignment.Center,IsThumbToolTipEnabled=true};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(volumeSlider,"Player volume");
        muteButton.Click+=(_,_)=>{player.SetVolume(player.Volume,!player.Muted);UpdateVolume();};
        volumeSlider.ValueChanged+=(_,e)=>{player.SetVolume((int)e.NewValue,false);UpdateVolume();};
        var volumeControls=Horizontal(5);volumeControls.Children.Add(muteButton);volumeControls.Children.Add(volumeSlider);
        UpdateVolume();
        Add(options,videoControls);Add(options,volumeControls,0,1);Add(options,queueButton,0,2);Add(grid,options,0,2);
        return grid;
    }

    private void UpdateVolume()
    {
        var floor=player.ShowingVideo&&player.Volume<5;
        var quiet=player.Muted||player.Volume==0||floor;
        if(muteButton.Content is StackPanel stack&&stack.Children[0] is FontIcon glyph)glyph.Glyph=quiet?"\uE74F":"\uE767";
        var hint=player.Muted?"Unmute":floor?"Video muted below 5%":$"Mute ({player.Volume}%)";
        ToolTipService.SetToolTip(muteButton,hint);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(muteButton,hint);
        ToolTipService.SetToolTip(volumeSlider,floor?$"Volume: {player.Volume}% (video muted below 5%)":$"Volume: {player.Volume}%");
    }
    private void ToggleQueue(){if(nowPlaying)nowQueueVisible=!nowQueueVisible;else queueVisible=!queueVisible;LayoutBody();}
    private async void RootKeyDown(object sender,KeyRoutedEventArgs e)
    {
        if(e.Key==VirtualKey.F8&&Program.Argument("--scroll-capture") is string path){e.Handled=true;await CaptureScrollVideo(path);return;}
        if(e.OriginalSource is TextBox || e.OriginalSource is ButtonBase || e.OriginalSource is Slider)return;
        if(e.Key==VirtualKey.Space){e.Handled=true;await player.Toggle();}
    }
}