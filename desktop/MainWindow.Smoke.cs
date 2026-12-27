using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Controls;
namespace LocalMusic.Desktop;

internal sealed partial class MainWindow
{
    private async Task SmokeTest(string reportPath)
    {
        var results=new List<object>();
        void Check(string label,bool passed,object? detail=null)=>results.Add(new{label,passed,detail});
        try
        {
            bool PauseIcon()=>playbackButton.Content is FontIcon icon&&icon.Glyph=="\uE769";
            Check("restored state initially shows Play",!PauseIcon()&&!player.IsPlaying);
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
            search.Text="";RefreshTracks();
            await player.StartCollection(main,false);
            await Task.Delay(450);
            Check("decoder playback started",player.IsPlaying&&player.Duration>0,new{player.Position,player.Duration});
            await player.SetPlaying(false);
            Check("pause",!player.IsPlaying&&!PauseIcon());
            await player.Seek(1700);
            await Task.Delay(350);
            var departure=player.Position;
            Check("seek",Math.Abs(departure-1700)<400,departure);
            await player.Next();
            Check("next loads second entry",player.Index==1&&!player.IsPlaying,player.Index);
            await player.Previous();
            await Task.Delay(250);
            Check("undo next restores original position",player.Index==0&&Math.Abs(player.Position-departure)<500,new{player.Index,player.Position,departure});
            // Ask the actual Windows media-session API to route commands to our
            // registered SMTC session; do not inject global hardware key events.
            try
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
            Check("repeat one selected",player.RepeatMode==1&&repeatButton.Mode==1&&ReferenceEquals(repeatButton.Foreground,Theme.White));
            await player.ChangeRepeat();
            Check("repeat all selected",player.RepeatMode==2&&repeatButton.Mode==2&&ReferenceEquals(repeatButton.Foreground,Theme.White));
            await player.ChangeRepeat();
            Check("repeat off unselected",player.RepeatMode==0&&repeatButton.Mode==0&&ReferenceEquals(repeatButton.Foreground,Theme.Ink));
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