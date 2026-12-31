using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
namespace LocalMusic.Desktop;

internal sealed partial class MainWindow
{
    private sealed class VideoStub : IVideoSource
    {
        public bool Closed {get;private set;}
        public bool Playing {get;private set;}
        public string? Quality {get;set;}
        public long Position {get;private set;}
        public long Duration {get;set;}=30000;
        public int Volume {get;private set;}=100;
        public bool Muted {get;private set;}
        public void SetVolume(int level,bool muted){Volume=level;Muted=muted;}
        public event Action? Ended {add{} remove{}}
        public event Action<bool>? PlaybackChanged {add{} remove{}}
        public event Action<string>? Failed;
        public void Start(long position,bool play){Position=position;Playing=play;}
        public void Seek(long position)=>Position=position;
        public void SetPlaying(bool play)=>Playing=play;
        public void Reject(string message="embed rejected")=>Failed?.Invoke(message);
        public void Dispose()=>Closed=true;
    }
    private async Task SmokeTest(string reportPath)
    {
        var results=new List<object>();
        void Check(string label,bool passed,object? detail=null)=>results.Add(new{label,passed,detail});
        try
        {
            bool PauseIcon()=>playbackButton.Content is SharedControlIcon icon&&icon.IconName=="pause";
            Check("restored state initially shows Play",!PauseIcon()&&!player.IsPlaying);
            Check("seven shared vector icons render",new[]{"play","pause","previous","next","shuffle","repeat","repeat_one"}.All(name=>new SharedControlIcon(name,24,Theme.Ink).IconName==name));
            var source=await Windows.Storage.StorageFile.GetFileFromPathAsync(Path.Combine(libraryRoot!,"cover.png"));
            foreach(var (size,radius) in new[]{(36,5),(44,6),(64,8)})
            {
                using var stream=await source.OpenReadAsync();
                var art=await ArtCache.ReadRounded(stream,size,radius);
                byte[] pixels=new byte[size*size*4];
                using(var buffer=art.PixelBuffer.AsStream())buffer.ReadExactly(pixels);
                var center=((size/2)*size+size/2)*4;
                Check($"art {size}px high-quality filter and rounded alpha",art.PixelWidth==size&&art.PixelHeight==size&&pixels[3]==0&&pixels[center+3]==255&&pixels[center]>=95&&pixels[center]<=160&&Enumerable.Range(0,size*size).Any(i=>pixels[i*4+3]>0&&pixels[i*4+3]<255),new{size,center=pixels[center],corner=pixels[3]});
            }
            var offNormal=TransportToggle.StateBackground(false,false,false).Color;
            var offHover=TransportToggle.StateBackground(false,true,false).Color;
            var offDown=TransportToggle.StateBackground(false,true,true).Color;
            var onNormal=TransportToggle.StateBackground(true,false,false).Color;
            var onHover=TransportToggle.StateBackground(true,true,false).Color;
            var onDown=TransportToggle.StateBackground(true,true,true).Color;
            Check("toggle normal hover pressed palettes remain distinct",new[]{offNormal,offHover,offDown,onNormal,onHover,onDown}.Distinct().Count()==6&&
                offNormal==Theme.Surface.Color&&onNormal==Theme.Blue.Color&&
                TransportToggle.StateBackground(true,true,true,false).Color==Theme.Sidebar.Color);
            var seeds=new List<ulong>{0,1,(ulong)long.MaxValue,1UL<<63,10876658190481744199UL,ulong.MaxValue};
            var random=new Random(20261227);var bytes=new byte[8];
            for(int i=0;i<128;i++){random.NextBytes(bytes);seeds.Add(BitConverter.ToUInt64(bytes)|1UL<<63);}
            for(int i=0;i<128;i++){random.NextBytes(bytes);seeds.Add(BitConverter.ToUInt64(bytes));}
            bool valid=true;
            foreach(var seed in seeds)
            {
                var perm=PlaybackController.ShuffleWithSeed(97,seed,42);
                var direct=NativeCore.Call<int[]>("shuffle_order",new{count=97,seed=unchecked((long)seed),startIndex=42});
                valid&=perm.Length==97&&perm.Distinct().Count()==97&&perm[0]==42&&perm.SequenceEqual(direct)&&
                    perm.SequenceEqual(PlaybackController.ShuffleWithSeed(97,seed,42));
            }
            Check("signed i64 shuffle seed boundaries and fuzz",valid,new{count=seeds.Count,highBits=seeds.Count(x=>x>long.MaxValue)});
            var main=collections.First(c=>c.Title=="Fixture");
            var longList=collections.First(c=>c.Title=="LongList");
            if(collections.FirstOrDefault(c=>c.Title=="OpusFixture") is {} opusFixture)
            {
                var opusTrack=snapshot!.Tracks[opusFixture.Members.Single()];
                Check("native Opus library scan includes custom tags and duration",opusTrack.Title=="Synthetic Opus"&&
                    opusTrack.Tag("RATING")=="3"&&opusTrack.Tag("ADDED")=="2026-12-31T12:00:00Z"&&opusTrack.Tag("VIDEOS")=="[]"&&
                    Math.Abs(opusTrack.DurationMs-8000)<150,opusTrack);
                await player.StartCollection(opusFixture,false);
                await Task.Delay(600);
                Check("synthetic Opus plays through Windows MediaPlayer",player.IsPlaying&&player.Position>0&&player.Duration>0,
                    new{player.IsPlaying,player.Position,player.Duration,status.Text});
                await player.SetPlaying(false);
            }
            if(collections.FirstOrDefault(c=>c.Title=="Mp3Fixture") is {} mp3Fixture)
            {
                var mp3Track=snapshot!.Tracks[mp3Fixture.Members.Single()];
                Check("MP3 library scan merges platform metadata and shared TXXX tags",mp3Track.Title=="Synthetic MP3"&&
                    mp3Track.Tag("RATING")=="4"&&mp3Track.Tag("ADDED")=="2026-12-31T12:00:00Z"&&mp3Track.Tag("VIDEOS")=="[]"&&
                    Math.Abs(mp3Track.DurationMs-8000)<250,mp3Track);
            }
            Check("native scrolling placeholders disabled and viewports opaque",!trackList.ShowsScrollingPlaceholders&&!queueList.ShowsScrollingPlaceholders&&ReferenceEquals(trackList.Background,Theme.Paper)&&ReferenceEquals(queueList.Background,Theme.Surface));
            var stress=collections.First(c=>c.Title=="ArtStress");
            SelectCollection(stress);
            await player.StartCollection(stress,false,500);
            await player.SetPlaying(false);
            await Task.Delay(350);
            Check("matching fast-scroll rails for large playlist and queue",trackScroll.Available&&queueScroll.Available&&
                FastScrollHost.PositionLabel(0,981)=="1/981"&&FastScrollHost.PositionLabel(0.5,981)=="491/981"&&
                FastScrollHost.PositionLabel(1,981)=="981/981"&&FastScrollHost.PositionLabel(1,0)=="");
            var trackViewer=FindScrollViewer(trackList)!;var queueViewer=FindScrollViewer(queueList)!;
            trackViewer.ChangeView(null,trackViewer.ScrollableHeight*0.6,null,true);
            queueViewer.ChangeView(null,queueViewer.ScrollableHeight*0.3,null,true);
            await Task.Delay(300);
            Check("each rail follows its independent native scroll position",Math.Abs(trackScroll.Progress-0.6)<0.04&&
                Math.Abs(queueScroll.Progress-0.3)<0.04&&!trackScroll.PreviewVisible&&!queueScroll.PreviewVisible,
                new{trackScroll.Progress,queueProgress=queueScroll.Progress});
            foreach(var fast in new[]{trackScroll,queueScroll})
            {
                fast.BeginDrag(0);
                Check("fast-scroll preview shows first track while dragging",fast.PreviewVisible&&fast.PreviewLabel=="1/981");
                fast.Seek(fast.Root.ActualHeight);
                Check("fast-scroll preview reaches last track",fast.PreviewVisible&&fast.PreviewLabel=="981/981");
                fast.EndDrag();
                await Task.Delay(200);
                Check("fast-scroll releases preview and reaches bottom",!fast.PreviewVisible&&fast.Progress>0.98);
            }
            var trackSource=trackList.ItemsSource;
            var stressQueueSource=queueList.ItemsSource;
            var intervals=new List<double>();
            var stopwatch=System.Diagnostics.Stopwatch.StartNew();
            for(int jump=0;jump<42;jump++)
            {
                trackList.ScrollIntoView(visibleRows[(jump*137)%visibleRows.Count]);
                queueList.ScrollIntoView(queueRows[(jump*151)%queueRows.Length]);
                var started=stopwatch.Elapsed.TotalMilliseconds;
                await Task.Delay(20);
                intervals.Add(stopwatch.Elapsed.TotalMilliseconds-started);
            }
            // Settle on known rows and verify visible track artwork identity.
            trackList.ScrollIntoView(visibleRows[0]);queueList.ScrollIntoView(queueRows[0]);
            await Task.Delay(1500);
            var realized=Enumerable.Range(0,visibleRows.Count)
                .Where(i=>trackList.ContainerFromIndex(i) is not null).ToArray();
            var verified=0;var wrong=0;
            foreach(var i in realized)
            {
                if(visibleRows[i].Art is not Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap art)continue;
                var name=visibleRows[i].Track.Title;
                if(!int.TryParse(name.Split('-').Last(),out var id))continue;
                byte[] pixels=new byte[art.PixelWidth*art.PixelHeight*4];
                using(var buffer=art.PixelBuffer.AsStream())buffer.ReadExactly(pixels);
                int center=((art.PixelHeight/2)*art.PixelWidth+art.PixelWidth/2)*4;
                if(Math.Abs(pixels[center+2]-(20+id*2))<=6&&Math.Abs(pixels[center+1]-(id*5)%256)<=6&&Math.Abs(pixels[center]-(id*7)%256)<=6)verified++;
                else wrong++;
            }
            Check("981-row fast list and queue scroll keeps sources virtualized",ReferenceEquals(trackSource,trackList.ItemsSource)&&
                ReferenceEquals(stressQueueSource,queueList.ItemsSource)&&realized.Length>0&&realized.Length<180,
                new{rows=visibleRows.Count,realized=realized.Length,maxDelayMs=intervals.Max(),medianDelayMs=intervals.Order().ElementAt(intervals.Count/2)});
            Check("recycled rows keep correct unique artwork",verified>0&&wrong==0,new{verified,wrong});
            var targets=stress.Members.Take(64).Select(i=>snapshot!.Tracks[i]).ToArray();
            using(var cancel=new CancellationTokenSource())
            {
                var jobs=targets.Select(t=>artCache.TrackArt(t,50,7,cancel.Token)).ToArray();
                await Task.Delay(12);cancel.Cancel();
                try{await Task.WhenAll(jobs);}catch(OperationCanceledException){}
                Check("obsolete art work is cancelled",jobs.Any(t=>t.IsCanceled)&&artCache.Diagnostics.Cancelled>0,
                    new{cancelled=jobs.Count(t=>t.IsCanceled),stats=artCache.Diagnostics});
            }
            var fetched=await artCache.TrackArt(targets[0],51,7);
            var cachedAgain=await artCache.TrackArt(targets[0],51,7);
            Check("visible art cache reuse and bounded work",fetched is not null&&ReferenceEquals(fetched,cachedAgain)&&
                artCache.Diagnostics.MaxActive<=4&&artCache.Diagnostics.Entries<=2048&&artCache.Diagnostics.Bytes<=24*1024*1024,
                artCache.Diagnostics);
            SelectCollection(longList);
            await player.StartCollection(longList,false,803);
            var nav=navButtons[longList];
            var queueSource=queueList.ItemsSource;
            for(int i=0;i<24;i++)
            {
                SelectCollection(i%2==0?main:longList);
                await Task.Delay(40);
            }
            Check("rapid playlist switches while playing",player.Index==803&&player.IsPlaying&&ReferenceEquals(nav,navButtons[longList])&&ReferenceEquals(queueSource,queueList.ItemsSource));
            var transportOk=PauseIcon();
            for(int i=0;i<4;i++)
            {
                var next=player.Next();transportOk&=PauseIcon();
                while(!next.IsCompleted){await Task.Delay(10);transportOk&=PauseIcon();}
                await next;transportOk&=PauseIcon();
                var previous=player.Previous(true);transportOk&=PauseIcon();
                while(!previous.IsCompleted){await Task.Delay(10);transportOk&=PauseIcon();}
                await previous;transportOk&=PauseIcon();
            }
            Check("rapid playing skip and previous keep Pause icon",transportOk&&player.WantsPlayback&&player.IsPlaying);
            await player.Next();
            Check("large queue next keeps native list source",player.Index==804&&ReferenceEquals(queueSource,queueList.ItemsSource));
            await player.SetPlaying(false);
            Check("playlist order and duplicate",main.Members.Length==3 && main.Members[0]==main.Members[2],main.Members);
            Check("sidecar matched",main.Artwork is not null);
            SelectCollection(main);
            search.Text="second";RefreshTracks();
            Check("native index search preserves duplicates",visibleRows.Count==2,visibleRows.Count);
            await Task.Delay(300);Check("short filtered list hides fast-scroll rail",!trackScroll.Available);
            var filteredTracks=visibleRows.Select(r=>r.Track.Path).ToArray();
            trackList.SelectedItem=visibleRows[1];
            await PlaySelected();
            Check("search selection queues every visible occurrence at selected index",
                player.Queue.Select(t=>t.Path).SequenceEqual(filteredTracks)&&player.Index==1&&
                player.Title=="Fixture · Search: second"&&!player.Shuffled);
            Check("filtered queue marks exactly the second matching occurrence",
                visibleRows[0].ActiveMark==""&&visibleRows[1].ActiveMark=="\u25B6");
            await player.SetPlaying(false);
            var filteredSaved=state.Read<PlaybackCheckpoint>("playback.json");
            var filteredPlan=filteredSaved is null?null:NativeCore.Call<RestorePlan?>("checkpoint_resolve",
                new{saved=filteredSaved,tracks=snapshot!.Tracks,root=libraryRoot});
            Check("filtered checkpoint restores exact members and selected occurrence",
                filteredSaved?.Title=="Fixture · Search: second"&&filteredPlan is not null&&
                filteredPlan.Index==1&&filteredPlan.Members.Select(i=>snapshot!.Tracks[i].Path).SequenceEqual(filteredTracks));
            search.Text="";RefreshTracks();
            Check("clearing search leaves filtered queue and exact occurrence unchanged",
                player.Queue.Select(t=>t.Path).SequenceEqual(filteredTracks)&&player.Index==1&&
                visibleRows[0].ActiveMark==""&&visibleRows[2].ActiveMark=="\u25B6");
            await player.Previous(true);
            Check("filtered previous stays within result set",player.Index==0&&player.Queue.Length==2&&visibleRows[0].ActiveMark=="\u25B6"&&visibleRows[2].ActiveMark=="");
            search.Text="second";RefreshTracks();
            await PlayWholeCollection(false);
            Check("Play all while filtering still queues full playlist",
                player.Queue.Length==main.Members.Length&&player.Title==main.Title&&!player.Shuffled);
            await PlayWholeCollection(true);
            Check("Shuffle while filtering still queues full playlist",
                player.Queue.Length==main.Members.Length&&player.Title==main.Title&&player.Shuffled&&player.Order.Distinct().Count()==main.Members.Length);
            trackList.SelectedItem=visibleRows[1];
            await PlaySelected();
            Check("filtered selection preserves enabled shuffle and pins selected occurrence",
                player.Queue.Length==2&&player.Shuffled&&player.Index==1&&player.Order[0]==1);
            search.Text="zz-no-match";RefreshTracks();
            Check("empty results leave playlist actions available",visibleRows.Count==0&&playCollection.IsEnabled&&shuffleCollection.IsEnabled);
            var priorQueue=player.Queue;
            await PlaySelected();
            Check("empty search cannot replace existing queue",ReferenceEquals(priorQueue,player.Queue));
            search.Text="";RefreshTracks();
            await player.StartCollection(main,false);
            await Task.Delay(450);
            Check("decoder playback started",player.IsPlaying&&player.Duration>0,new{player.Position,player.Duration});
            Check("playlist marks only active occurrence, including a repeated track",visibleRows.Count(r=>r.ActiveMark=="\u25B6")==1&&visibleRows[0].ActiveMarkVisibility==Visibility.Visible&&visibleRows[0].NumberVisibility==Visibility.Collapsed&&visibleRows[2].ActiveMark=="");
            var markedSource=trackList.ItemsSource;
            await player.PlayQueueIndex(2);
            Check("playlist marker follows queue navigation without rebuilding rows",ReferenceEquals(markedSource,trackList.ItemsSource)&&visibleRows[0].ActiveMark==""&&visibleRows[2].ActiveMark=="\u25B6");
            await player.PlayQueueIndex(0);
            search.Text="second";RefreshTracks();
            Check("filtered playlist marks no other recording",visibleRows.All(r=>r.Track.Path==player.Current!.Path||r.ActiveMark==""));
            search.Text="";RefreshTracks();
            Check("playlist refresh restores current marker",visibleRows[0].ActiveMark=="\u25B6"&&visibleRows[2].ActiveMark=="");
            await player.SetPlaying(false);
            Check("pause",!player.IsPlaying&&!PauseIcon());
            await player.Seek(1700);
            await Task.Delay(350);
            // Synthetic ISO BMFF tags, no media payload. Test metadata and bad atom bounds.
            byte[] Atom(string kind,params byte[][] parts)
            {
                byte[] data=parts.SelectMany(x=>x).ToArray();
                var header=new byte[8];
                System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header,header.Length+data.Length);
                System.Text.Encoding.ASCII.GetBytes(kind).CopyTo(header,4);
                return [..header,..data];
            }
            byte[] Utf8(string text)=>System.Text.Encoding.UTF8.GetBytes(text);
            byte[] Freeform(string mean,string name,params string[] values)=>Atom("----",
                [..new[]{Atom("mean",new byte[4],Utf8(mean)),Atom("name",new byte[4],Utf8(name))},
                ..values.Select(v=>Atom("data",new byte[]{0,0,0,1,0,0,0,0},Utf8(v)))]);
            var videoJson="""[{"kind":"music","url":"https://youtu.be/AbCd_123-45"}]""";
            byte[] mock=Atom("moov",Atom("udta",Atom("meta",new byte[4],Atom("ilst",
                Freeform("com.apple.iTunes","videos",videoJson),
                Freeform("com.apple.iTunes","ADDED","2026-12-31T11:31:09Z"),
                Freeform("com.apple.iTunes","MOOD","epic","sad"),
                Freeform("other.namespace","VIDEOS","wrong")))));
            using(var mp4=new MemoryStream(mock))
            {
                var m=Mp4Metadata.ReadFreeform(mp4);
                Check("MP4 iTunes freeform tags and video badge",m["VIDEOS"].SequenceEqual(new[]{videoJson})&&
                    m["ADDED"].Single()=="2026-12-31T11:31:09Z"&&m["MOOD"].SequenceEqual(new[]{"epic","sad"})&&
                    new TrackRow(new Track("sample.m4a","",m),0,0).VideoCount==1);
            }
            using(var brokenMp4=new MemoryStream(mock[..^1]))
                Check("MP4 truncated atom rejected safely",Mp4Metadata.ReadFreeform(brokenMp4).Count==0);
            // ID3v2.3 TXXX fixture in the same UTF-16 layout as Mutagen writes.
            byte[] TextFrame(string key,string value)
            {
                var body=new byte[]{1,255,254}.Concat(System.Text.Encoding.Unicode.GetBytes(key))
                    .Concat(new byte[]{0,0,255,254}).Concat(System.Text.Encoding.Unicode.GetBytes(value)).ToArray();
                var header=new byte[10]; Utf8("TXXX").CopyTo(header,0);
                System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4),body.Length);
                return [..header,..body];
            }
            var id3Body=TextFrame("videos",videoJson).Concat(TextFrame("RATING","4")).ToArray();
            int id3Length=id3Body.Length;
            using(var id3=new MemoryStream([73,68,51,3,0,0,(byte)(id3Length>>21&127),(byte)(id3Length>>14&127),(byte)(id3Length>>7&127),(byte)(id3Length&127),..id3Body]))
            {
                var m=NativeCore.ReadId3(id3).Tags;
                Check("MP3 ID3v2.3 TXXX tags and video badge",m["VIDEOS"].Single()==videoJson&&m["RATING"].Single()=="4"&&
                    new TrackRow(new Track("sample.mp3","",m),0,0).VideoCount==1);
            }
            // Refresh after queue restoration must not retain stale custom tags.
            var originalSnapshot=snapshot!;
            var originalTrack=player.Current!;
            var originalOrder=player.Order;
            int originalIndex=player.Index, originalOpens=player.LocalOpenCount;
            long originalPosition=player.Position;
            var freshTags=originalTrack.Tags.ToDictionary(x=>x.Key,x=>x.Value);
            freshTags["VIDEOS"]=[videoJson];
            var modifiedSnapshot=originalSnapshot with {Tracks=originalSnapshot.Tracks.Select(x=>
                x.Path==originalTrack.Path?x with {Tags=freshTags}:x).ToArray()};
            await player.SetLibrary(libraryRoot!,modifiedSnapshot);
            Check("library refresh updates existing queue metadata without reopening playback",
                player.Current!.Tag("VIDEOS")==videoJson&&player.Index==originalIndex&&
                ReferenceEquals(player.Order,originalOrder)&&!player.IsPlaying&&
                Math.Abs(player.Position-originalPosition)<500&&player.LocalOpenCount==originalOpens);
            await player.SetLibrary(libraryRoot!,originalSnapshot);
            Check("YouTube URL validation",
                YouTubeSource.VideoId("https://www.youtube.com/watch?v=AbCd_123-45&list=x")=="AbCd_123-45" &&
                YouTubeSource.VideoId("https://youtu.be/AbCd_123-45?t=8")=="AbCd_123-45" &&
                YouTubeSource.VideoId("https://youtube.com.invalid/watch?v=AbCd_123-45")==null &&
                YouTubeSource.VideoId("file:///AbCd_123-45")==null);
            var sample=player.Current! with {Tags=new Dictionary<string,List<string>>{
                ["VIDEOS"]=["""[{"kind":"music","url":"https://youtu.be/AbCd_123-45"},null,{"kind":"live","url":"https://youtu.be/AbCd_123-46"},{"kind":"lyrics","url":"https://youtu.be/AbCd_123-47"}]"""]}};
            Check("X canonical URL validation",
                XVideoSource.VideoId("https://x.com/Test_Account/status/12345?s=20")=="x:test_account/12345" &&
                XVideoSource.VideoId("https://www.twitter.com/test_account/status/12345/")=="x:test_account/12345" &&
                XVideoSource.VideoId("https://x.com.invalid/test/status/12345")==null &&
                XVideoSource.VideoId("https://x.com@invalid.test/test/status/12345")==null &&
                XVideoSource.VideoId("https://x.com:123/test/status/12345")==null &&
                XVideoSource.VideoId("http://x.com/test/status/12345")==null &&
                XVideoSource.VideoId("https://x.com/test/status/12345/video/1")==null &&
                XVideoSource.VideoId("https://x.com/test/status/abc")==null);
            var mixed=sample with {Tags=new Dictionary<string,List<string>>{
                ["VIDEOS"]=["""[{"kind":"music","url":"https://x.com/Test_Account/status/12345"},{"kind":"music","url":"https://twitter.com/test_account/status/12345"},{"kind":"lyrics","url":"https://youtu.be/AbCd_123-47"}]"""]}};
            var mixedLinks=VideoLink.Read(mixed);
            Check("X and YouTube links share ordering and deduplication",
                mixedLinks.Length==2&&mixedLinks[0].IsX&&!mixedLinks[1].IsX&&
                VideoLink.Prioritise(mixedLinks,"lyrics")[0]==mixedLinks[1]);
            Check("X quality label doesn't claim YouTube quality",
                QualityTooltip("1080p",true)=="X quality: 1080p");
            var badgeRow=new TrackRow(sample,0,0);
            var emptyBadgeRow=new TrackRow(sample with {Tags=new Dictionary<string,List<string>>()},0,0);
            var invalidBadgeRow=new TrackRow(sample with {Tags=new Dictionary<string,List<string>>{
                ["VIDEOS"]=["invalid json"]}},0,0);
            Check("video badge reflects only valid links",badgeRow.VideoCount==2 &&
                badgeRow.VideoBadgeVisibility==Microsoft.UI.Xaml.Visibility.Visible &&
                emptyBadgeRow.VideoBadgeVisibility==Microsoft.UI.Xaml.Visibility.Collapsed &&
                invalidBadgeRow.VideoBadgeVisibility==Microsoft.UI.Xaml.Visibility.Collapsed);
            foreach(var template in new[]{RowTemplate,QueueTemplate})
            {
                var content=(Microsoft.UI.Xaml.FrameworkElement)((Microsoft.UI.Xaml.DataTemplate)
                    Microsoft.UI.Xaml.Markup.XamlReader.Load(template)).LoadContent();
                content.DataContext=badgeRow;
                var badge=(Microsoft.UI.Xaml.FrameworkElement)content.FindName("VideoBadge");
                Check("video badge rendered in row template",badge.Visibility==Microsoft.UI.Xaml.Visibility.Visible);
                content.DataContext=emptyBadgeRow;
                Check("recycled untagged row hides badge",badge.Visibility==Microsoft.UI.Xaml.Visibility.Collapsed);
            }
            var playlistTemplate=(FrameworkElement)((DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(RowTemplate)).LoadContent();
            playlistTemplate.DataContext=badgeRow;
            var playingMark=(TextBlock)playlistTemplate.FindName("PlaylistActiveMark");
            badgeRow.ActiveMark="\u25B6";
            Check("playlist playing triangle binds in actual row template",playingMark.Text=="\u25B6"&&playingMark.Visibility==Visibility.Visible);
            playlistTemplate.DataContext=emptyBadgeRow;
            Check("recycled non-current playlist row hides triangle",playingMark.Visibility==Visibility.Collapsed&&playingMark.Text=="");
            badgeRow.ActiveMark="";
            var links=VideoLink.Read(sample);
            Check("video order and invalid entry handling",links.Length==2&&links[0].Kind=="music");
            Check("video preference and fallback",VideoLink.Prioritise(links,"lyrics")[0].Kind=="lyrics"&&
                VideoLink.Prioritise(links,"visualiser")[0].Kind=="music"&&
                VideoLink.Prioritise(links,"lyrics",links[0].Id)[0].Kind=="music");
            Check("library view starts with video controls hidden",!nowPlaying&&videoControls.Visibility==Microsoft.UI.Xaml.Visibility.Collapsed);
            rootGrid.UpdateLayout();
            var stableControls=new Microsoft.UI.Xaml.FrameworkElement[]{nowPlayingToggle,playingArtButton,nowTitle,playbackButton,timeline,muteButton,volumeSlider,queueButton};
            (double X,double Y,double Width,double Height) Bounds(Microsoft.UI.Xaml.FrameworkElement element)
            {
                var p=element.TransformToVisual(rootGrid).TransformPoint(new Windows.Foundation.Point(0,0));
                return (p.X,p.Y,element.ActualWidth,element.ActualHeight);
            }
            var libraryBounds=stableControls.Select(Bounds).ToArray();
            bool StableBar()=>stableControls.Select(Bounds).Zip(libraryBounds).All(pair=>
                Math.Abs(pair.First.X-pair.Second.X)<1&&Math.Abs(pair.First.Y-pair.Second.Y)<1&&
                Math.Abs(pair.First.Width-pair.Second.Width)<1&&Math.Abs(pair.First.Height-pair.Second.Height)<1);
            var openingPosition=player.Position;
            await SetNowPlaying(true,false);
            Check("Now Playing opens without changing playback",nowPlaying&&
                libraryMain.Visibility==Microsoft.UI.Xaml.Visibility.Collapsed&&videoControls.Visibility==Microsoft.UI.Xaml.Visibility.Visible&&
                playingArtButton.Visibility==Microsoft.UI.Xaml.Visibility.Visible&&!player.IsPlaying&&Math.Abs(player.Position-openingPosition)<500);
            await Task.Delay(350);
            Check("Now Playing keeps artwork and transport positions fixed",StableBar());
            Check("Now Playing artwork fits the content area",largeArt.ActualWidth>=200&&
                Math.Abs(largeArt.ActualWidth-largeArt.ActualHeight)<1&&
                Math.Abs(videoPanel.Width/videoPanel.Height-16d/9)<0.01);
            // Exercise WebView2 with the same visible Now Playing layout as a real video.
            await TestXSource(Check);
            bool wasLibraryQueueVisible=queueVisible;
            ToggleQueue();Check("Now Playing can open its own queue",nowQueueVisible&&queueVisible==wasLibraryQueueVisible);
            ToggleQueue();Check("Now Playing queue closes independently",!nowQueueVisible&&queueVisible==wasLibraryQueueVisible);
            var expectedErrors=new Dictionary<int,string>{
                [2]="invalid video ID", [5]="HTML5 player", [100]="removed or is private",
                [101]="does not allow embedded playback", [150]="does not allow embedded playback",
                [153]="client identification", [999]="unexpected playback failure"
            };
            foreach(var (code,reason) in expectedErrors)
                Check($"YouTube error {code} explains failure",YouTubeSource.DescribeError(code).Contains($"error {code}:")&&
                    YouTubeSource.DescribeError(code).Contains(reason),YouTubeSource.DescribeError(code));
            Check("YouTube missing error code has connection fallback",YouTubeSource.DescribeError(null)=="Cannot reach YouTube");
            using(var probe=new YouTubeSource(new Grid(),state.DirectoryPath,"xSdHina-fTk"))
            {
                probe.Seek(5000);
                probe.ApplyTimeSample(2,0,0);
                probe.ApplyTimeSample(1,0,30000);
                Check("video ignores stale zero position during startup seek",probe.Position==5000&&probe.Duration==30000);
                probe.ApplyTimeSample(1,5200,30000);
                probe.ApplyTimeSample(1,5400,0);
                Check("video accepts confirmed seek and ignores zero-duration sample",probe.Position==5200&&probe.Duration==30000);
            }
            foreach(var half in new[]{videoButton,videoOptions})
            {
                bool ColorIs(Microsoft.UI.Xaml.Media.SolidColorBrush brush)=>
                    half.Background is Microsoft.UI.Xaml.Media.SolidColorBrush actual&&actual.Color==brush.Color;
                half.SetSelected(false);half.SetInteraction(true,false);
                bool offOver=ColorIs(StatefulTransportButton.StateBackground(false,true,false));
                half.SetInteraction(true,true);
                half.SetSelected(true);
                bool halfOnDown=ColorIs(StatefulTransportButton.StateBackground(true,true,true));
                half.SetInteraction(true,false);
                bool onOver=ColorIs(StatefulTransportButton.StateBackground(true,true,false))&&half.Foreground==Theme.White;
                half.SetInteraction(false,false);
                bool onRest=ColorIs(Theme.Blue);
                half.SetInteraction(true,true);half.SetSelected(false);half.SetInteraction(true,false);
                bool offRest=ColorIs(StatefulTransportButton.StateBackground(false,true,false))&&half.Foreground==Theme.Ink;
                half.SetInteraction(false,false);
                Check("video split half preserves palette through click and release",offOver&&halfOnDown&&onOver&&onRest&&offRest&&ColorIs(Theme.Surface));
            }
            var savedFactory=player.CreateVideo;
            var previousItem=player.Queue[player.Index];
            var alternatives=new List<VideoStub>();
            try
            {
                player.Queue[player.Index]=sample;
                player.CreateVideo=id=>{
                    var stub=new VideoStub{Duration=0};
                    alternatives.Add(stub);
                    return stub;
                };
                var localDuration=player.Duration;
                var localPosition=player.Position;
                player.SetVolume(37,true);
                await player.ChooseVideo("lyrics");
                UpdateTime();
                Check("video startup retains local timeline and slider",player.VideoDuration==0&&player.Duration==localDuration&&
                    Math.Abs(player.Position-localPosition)<500&&timeline.IsEnabled&&Math.Abs(timeline.Value-localPosition)<1000&&timeline.Maximum==localDuration);
                Check("video inherits player volume and mute",alternatives[0].Volume==37&&alternatives[0].Muted);
                alternatives[0].Quality="hd1080";
                UpdateTime();
                Check("video mode title tooltip reports actual playback quality",ToolTipService.GetToolTip(nowMediaLabel) is string tip&&tip.Contains("1080p"));
                alternatives[0].Quality="hd720";
                UpdateTime();
                Check("quality tooltip follows stream quality changes",ToolTipService.GetToolTip(nowMediaLabel) is string changedTip&&changedTip.Contains("720p"));
                player.SetVolume(61,false);
                Check("volume updates active video",alternatives[0].Volume==61&&!alternatives[0].Muted);
                alternatives[0].Duration=30000;
                UpdateTime();
                Check("video duration replaces provisional local duration",player.Duration==30000&&timeline.Maximum==30000);
                Check("lyrics selected first",player.ActiveLink==links[1]);
                var menu=(MenuFlyout)videoOptions.Flyout;
                PopulateVideoOptions(menu);
                Check("video menu contains only current track choices",menu.Items.Count==2&&
                    menu.Items[0] is ToggleMenuFlyoutItem first&&first.Text=="Music video"&&!first.IsChecked&&
                    menu.Items[1] is ToggleMenuFlyoutItem second&&second.Text=="Lyrics"&&second.IsChecked);
                alternatives[0].Seek(1950);
                alternatives[0].Reject();
                await Task.Delay(200);
                Check("failed video advances in order without changing preference",
                    player.ActiveLink==links[0]&&player.Preference=="lyrics"&&alternatives.Count==2&&
                    alternatives[0].Closed&&player.Position==1950&&!player.IsPlaying);
                await player.ChooseVideo("music",links[0].Id);
                Check("explicit video selection updates persistent kind",player.ActiveLink==links[0]&&player.Preference=="music");
                await player.SetVideoMode(false);
                await player.SetVideoMode(true);
                Check("selected kind survives switching video mode",player.ActiveLink==links[0]&&player.Preference=="music");
                alternatives[^1].Reject(YouTubeSource.DescribeError(150));
                await Task.Delay(200);
                alternatives[^1].Reject(YouTubeSource.DescribeError(150));
                await Task.Delay(350);
                Check("explained embed failure reaches visible status and returns to local audio",!player.ShowingVideo&&!player.IsPlaying&&
                    status.Text.Contains("YouTube error 150: the video owner does not allow embedded playback")&&status.Text.Contains("Using local audio."),status.Text);
                await player.SetVideoMode(false);
                await player.SetVideoMode(true);
                player.Queue[player.Index]=mixed;
                await player.ChooseVideo("music",mixedLinks[0].Id);
                Check("mixed-provider selection uses X first",player.ActiveLink==mixedLinks[0]);
                alternatives[^1].Seek(1900);
                alternatives[^1].Reject("X widget did not allow playback");
                await Task.Delay(200);
                Check("X failure falls back to YouTube at retained position",
                    player.ActiveLink==mixedLinks[1]&&player.Position==1900);
                await player.SetVideoMode(false);
                player.Queue[player.Index]=sample;
                await player.SetVideoMode(true);
                if(Environment.GetEnvironmentVariable("LOCAL_MUSIC_HANDOVER_PROBE")=="1")
                {
                    await player.SetVideoMode(false);
                    player.SetVolume(90,false);
                    await player.Seek(1500);
                    await player.SetPlaying(true);
                    await Task.Delay(400);
                    var high=await HandoverProbe.Measure(240);
                    await player.SetVideoMode(true);
                    await Task.Delay(400);
                    player.SetVolume(10,false);
                    await Task.Delay(1000);
                    var quiet=await HandoverProbe.Measure(240);
                    var started=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var captured=HandoverProbe.Measure(1200,started);
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    var sw=System.Diagnostics.Stopwatch.StartNew();
                    await player.SetVideoMode(false);
                    var called=sw.Elapsed.TotalMilliseconds;
                    var after=await captured;
                    await player.SetPlaying(false);
                    float hi=high.Max(v=>v.Peak),noise=quiet.Max(v=>v.Peak);
                    float early=after.Where(v=>v.Ms<400).Max(v=>v.Peak),tail=after.Where(v=>v.Ms>800).Max(v=>v.Peak);
                    Check("real audio peak during high-to-video-low-to-local transition",hi>0.005&&noise<hi*0.025&&tail>hi*0.08&&tail<hi*0.15&&early<hi*0.17,
                        new{hi,noise,early,tail,called,trace=after.Select(v=>new{ms=Math.Round(v.Ms,1),v.Peak})});
                    await player.SetVideoMode(true);
                }
                player.SetVolume(4,false);
                await player.SetPlaying(true);
                var beforeHandover=player.AppliedLocalVolume;
                var opensBefore=player.LocalOpenCount;
                var positionBeforeHandover=player.Position;
                await player.SetVideoMode(false);
                var immediate=player.AppliedLocalVolume;
                Check("gain-changed handover reopens native audio at matching position",player.LocalOpenCount==opensBefore+1&&Math.Abs(player.Position-positionBeforeHandover)<500,new{opensBefore,player.LocalOpenCount,positionBeforeHandover,player.Position});
                await Task.Delay(220);
                var later=player.AppliedLocalVolume;
                Check("local gain is unchanged across video handover",player.WantsPlayback&&!player.AppliedLocalMuted&&
                    Math.Abs(beforeHandover-0.04)<0.0001&&Math.Abs(immediate-beforeHandover)<0.0001&&Math.Abs(later-beforeHandover)<0.0001,
                    new{beforeHandover,immediate,later});
                await player.SetPlaying(false);
            }
            finally
            {
                await player.SetVideoMode(false);
                player.SetVolume(100,false);
                player.CreateVideo=savedFactory;
                player.Queue[player.Index]=previousItem;
                await player.Seek(1700);
                await Task.Delay(300);
            }
            await player.ChooseVideo("lyrics");
            Check("untagged tracks retain preference",player.Preference=="lyrics"&&!player.ShowingVideo);
            PopulateVideoOptions((MenuFlyout)videoOptions.Flyout);
            Check("untagged track menu offers no unavailable choices",((MenuFlyout)videoOptions.Flyout).Items is {Count:1} noChoices&&
                noChoices[0] is MenuFlyoutItem unavailable&&!unavailable.IsEnabled);
            await player.ChooseVideo("");
            await player.SetVideoMode(true);
            Check("untagged video mode stays local",player.VideoMode&&!player.ShowingVideo&&!player.IsPlaying);
            await player.SetVideoMode(false);
            if(Environment.GetEnvironmentVariable("LOCAL_MUSIC_TEST_VIDEO") is string testId)
            {
                var original=player.Queue[player.Index];
                var tags=original.Tags.ToDictionary(x=>x.Key,x=>x.Value);
                tags["MUSICVIDEO"]=["https://youtu.be/"+testId];
                player.Queue[player.Index]=original with {Tags=tags};
                await player.SetVideoMode(true);
                for(int i=0;i<220&&player.ShowingVideo&&player.VideoDuration==0;i++)await Task.Delay(100);
                Check("YouTube cue",player.ShowingVideo&&!player.IsPlaying&&player.VideoDuration>0,
                    new{player.Duration,player.Position,status.Text});
                if(player.ShowingVideo && videoPanel.Children[0] is WebView2 browser)
                {
                    browser.CoreWebView2.IsMuted=true;
                    // WebView stays muted at its device boundary; verify native
                    // volume and mute still reach the actual iframe API.
                    // Iframe API setters are asynchronous. Wait for an actual
                    // matching readback rather than comparing after a fixed delay.
                    async Task<string> AwaitVolumeState(string expected)
                    {
                        string actual="";
                        for(int i=0;i<30;i++)
                        {
                            await Task.Delay(100);
                            actual=await browser.ExecuteScriptAsync("[player.getVolume(),player.isMuted()]");
                            if(actual==expected)break;
                        }
                        return actual;
                    }
                    player.SetVolume(37,true);
                    var volumeState=await AwaitVolumeState("[37,true]");
                    Check("live video receives volume and mute",volumeState=="[37,true]",volumeState);
                    player.SetVolume(61,false);
                    volumeState=await AwaitVolumeState("[61,false]");
                    Check("live video receives unmute and volume",volumeState=="[61,false]",volumeState);
                    var lowVolumeReadback=new List<string>();
                    foreach(var level in new[]{10,5,2,1,0,1,2,5})
                    {
                        player.SetVolume(level,false);
                        lowVolumeReadback.Add(await AwaitVolumeState($"[{Math.Max(5,level)},{(level<5?"true":"false")}]"));
                    }
                    Check("video explicitly mutes below observed 5 percent floor",lowVolumeReadback.SequenceEqual(new[]{"[10,false]","[5,false]","[5,true]","[5,true]","[5,true]","[5,true]","[5,true]","[5,false]"}),lowVolumeReadback);
                    player.SetVolume(100,false);
                    await player.SetPlaying(true);
                    for(int i=0;i<120 && player.ShowingVideo && !player.IsPlaying;i++)await Task.Delay(100);
                    await Task.Delay(800);
                    var diagnostics=player.ShowingVideo?await browser.ExecuteScriptAsync(
                        "[player.getPlayerState(),player.getCurrentTime(),document.visibilityState,wanted]"):"closed";
                    Check("video plays",player.IsPlaying&&player.Position>1700,new{player.Position,player.Duration,status.Text,diagnostics});
                    await browser.ExecuteScriptAsync("send('quality',{quality:'hd1080'})");
                    await Task.Delay(150);UpdateTime();
                    Check("live quality message reaches title tooltip",player.VideoQuality=="hd1080"&&ToolTipService.GetToolTip(nowMediaLabel) is string liveTip&&liveTip.Contains("1080p"),player.VideoQuality);
                    await player.Seek(12500);
                    await Task.Delay(1800);
                    await player.SetPlaying(false);
                    await Task.Delay(500);
                    Check("video seek and pause",player.ShowingVideo&&!player.IsPlaying&&Math.Abs(player.Position-14000)<3500,
                        new{player.Position,player.Duration,status.Text});
                    await player.Seek(1700);
                    await Task.Delay(800);
                    if(Environment.GetEnvironmentVariable("LOCAL_MUSIC_HANDOVER_PROBE")=="1")
                    {
                        await player.SetVideoMode(false);
                        player.SetVolume(90,false);
                        await player.Seek(2000);
                        await player.SetPlaying(true);
                        await Task.Delay(350);
                        var high=await HandoverProbe.Measure(240);
                        await player.SetVideoMode(true);
                        for(int i=0;i<150&&player.ShowingVideo&&!player.IsPlaying;i++)await Task.Delay(100);
                        if(player.ShowingVideo&&videoPanel.Children[0] is WebView2 live)
                        {
                            live.CoreWebView2.IsMuted=true;
                            await Task.Delay(500);
                            var quiet=await HandoverProbe.Measure(200);
                            var started=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                            var capture=HandoverProbe.Measure(1200,started);
                            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
                            player.SetVolume(10,false);
                            await player.SetVideoMode(false);
                            var values=await capture;
                            await player.SetPlaying(false);
                            var hi=high.Max(x=>x.Peak);
                            var noise=quiet.Max(x=>x.Peak);
                            var early=values.Where(x=>x.Ms<400).Max(x=>x.Peak);
                            var later=values.Where(x=>x.Ms>800).Max(x=>x.Peak);
                            Check("live high-to-video-low-to-local audio peak diagnostic",hi>0.005&&noise<hi*0.025&&later>hi*0.08&&later<hi*0.15&&early<hi*0.17,
                                new{hi,noise,early,later,trace=values.Select(x=>new{ms=Math.Round(x.Ms,1),x.Peak})});
                        }
                        await player.SetPlaying(false);
                        await player.SetVideoMode(false);
                        await player.Seek(1700);
                        await Task.Delay(300);
                    }
                }
                await player.SetVideoMode(false);
                await Task.Delay(300);
                Check("video timestamp return",!player.IsPlaying&&Math.Abs(player.Position-1700)<500,player.Position);
                await player.SetVideoMode(true);
                for(int i=0;i<150&&player.ShowingVideo&&player.VideoDuration==0;i++)await Task.Delay(100);
                if(player.ShowingVideo && videoPanel.Children[0] is WebView2 retry)
                {
                    await retry.ExecuteScriptAsync("setTimeout(()=>send('error',{code:101}),100)");
                    await Task.Delay(700);
                }
                Check("video embed error returns to paused audio",player.VideoMode&&!player.ShowingVideo&&
                    !player.IsPlaying&&Math.Abs(player.Position-1700)<500&&status.Text.Contains("101")&&status.Text.Contains("does not allow embedded playback"),status.Text);
                await player.SetVideoMode(false);
                player.Queue[player.Index]=original;
            }
            await SetNowPlaying(false);
            Check("Now Playing returns to same library and local audio",!nowPlaying&&
                libraryMain.Visibility==Microsoft.UI.Xaml.Visibility.Visible&&videoControls.Visibility==Microsoft.UI.Xaml.Visibility.Collapsed&&
                playingArtButton.Visibility==Microsoft.UI.Xaml.Visibility.Visible&&!player.IsPlaying&&!player.VideoMode);
            rootGrid.UpdateLayout();
            Check("Returning to library keeps transport positions fixed",StableBar());
            var departure=player.Position;
            Check("seek",Math.Abs(departure-1700)<400,departure);
            await player.Next();
            Check("next loads second entry",player.Index==1&&!player.IsPlaying,player.Index);
            await player.Previous();
            await Task.Delay(250);
            Check("undo next restores original position",player.Index==0&&Math.Abs(player.Position-departure)<500,new{player.Index,player.Position,departure});
            // Ask the actual Windows media-session API to route commands to our
            // registered SMTC session; do not inject global hardware key events.
            if(!Environment.GetCommandLineArgs().Contains("--skip-smtc"))try
            {
                var manager=await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                var session=manager.GetSessions().FirstOrDefault(x=>x.SourceAppUserModelId.Contains("LocalMusic.Desktop",StringComparison.OrdinalIgnoreCase));
                if(session is null)Check("Windows SMTC session discoverable",false,manager.GetSessions().Count);
                else
                {
                    var sent=await session.TryPlayAsync();await Task.Delay(350);
                    Check("Windows SMTC play",sent&&player.IsPlaying&&PauseIcon());
                    sent=await session.TrySkipNextAsync();await Task.Delay(600);
                    Check("Windows SMTC next while playing preserves Pause",sent&&player.Index==1&&player.WantsPlayback&&PauseIcon());
                    sent=await session.TrySkipPreviousAsync();await Task.Delay(550);
                    Check("Windows SMTC previous while playing preserves Pause",sent&&player.Index==0&&player.WantsPlayback&&PauseIcon());
                    sent=await session.TryPauseAsync();await Task.Delay(200);
                    Check("Windows SMTC pause",sent&&!player.IsPlaying&&!PauseIcon());
                    var before=player.Position;
                    sent=await session.TrySkipNextAsync();await Task.Delay(600);
                    Check("Windows SMTC next",sent&&player.Index==1&&!PauseIcon());
                    sent=await session.TrySkipPreviousAsync();await Task.Delay(550);
                    Check("Windows SMTC prev restores skip",sent&&player.Index==0&&!PauseIcon()&&Math.Abs(player.Position-before)<500,new{before,player.Position});
                }
            }
            catch(Exception e){Check("Windows SMTC integration",false,e.Message);}
            await player.ToggleShuffle();
            Check("shared shuffle permutation",player.Shuffled&&player.Order.Length==3&&player.Order.Distinct().Count()==3,player.Order);
            Check("shuffle selected icon and accessibility",shuffleButton.Mode==1&&ReferenceEquals(shuffleButton.Foreground,Theme.White));
            await player.ToggleShuffle();
            Check("shuffle unselected icon and natural order",shuffleButton.Mode==0&&ReferenceEquals(shuffleButton.Foreground,Theme.Ink)&&player.Order.SequenceEqual(new[]{0,1,2}));
            await player.ToggleShuffle();
            await player.ChangeRepeat();
            Check("repeat one selected",player.RepeatMode==1&&repeatButton.Mode==1&&repeatButton.Content is SharedControlIcon one&&one.IconName=="repeat_one"&&ReferenceEquals(repeatButton.Foreground,Theme.White));
            await player.ChangeRepeat();
            Check("repeat all selected",player.RepeatMode==2&&repeatButton.Mode==2&&repeatButton.Content is SharedControlIcon all&&all.IconName=="repeat"&&ReferenceEquals(repeatButton.Foreground,Theme.White));
            await player.ChangeRepeat();
            Check("repeat off unselected",player.RepeatMode==0&&repeatButton.Mode==0&&repeatButton.Content is SharedControlIcon off&&off.IconName=="repeat"&&ReferenceEquals(repeatButton.Foreground,Theme.Ink));
            await player.ChangeRepeat();
            // Leave the actual state on disk for a separate process to verify.
            await player.Seek(2350);
            await Task.Delay(250);
            await player.SetPlaying(false);
            Check("checkpoint paused",!player.IsPlaying,new{player.Title,player.Index,player.Position,player.Order,player.Shuffled,player.RepeatMode});
        }
        catch(Exception e){Check("unexpected failure",false,e.ToString());}
        WriteReport(reportPath,new{results,controls=player.SystemControlsStatus});
        Close();
    }
}