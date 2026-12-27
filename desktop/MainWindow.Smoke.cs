namespace LocalMusic.Desktop;

internal sealed partial class MainWindow
{
    private async Task SmokeTest(string reportPath)
    {
        var results=new List<object>();
        void Check(string label,bool passed,object? detail=null)=>results.Add(new{label,passed,detail});
        try
        {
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
            Check("pause",!player.IsPlaying);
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
                    Check("Windows SMTC play",sent&&player.IsPlaying);
                    sent=await session.TryPauseAsync();await Task.Delay(200);
                    Check("Windows SMTC pause",sent&&!player.IsPlaying);
                    var before=player.Position;
                    sent=await session.TrySkipNextAsync();await Task.Delay(600);
                    Check("Windows SMTC next",sent&&player.Index==1);
                    sent=await session.TrySkipPreviousAsync();await Task.Delay(550);
                    Check("Windows SMTC prev restores skip",sent&&player.Index==0&&Math.Abs(player.Position-before)<500,new{before,player.Position});
                }
            }
            catch(Exception e){Check("Windows SMTC integration",false,e.Message);}
            await player.ToggleShuffle();
            Check("shared shuffle permutation",player.Shuffled&&player.Order.Length==3&&player.Order.Distinct().Count()==3,player.Order);
            await player.ChangeRepeat();
            Check("repeat mode",player.RepeatMode==1,player.RepeatMode);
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