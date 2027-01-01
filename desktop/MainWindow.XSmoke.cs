using Microsoft.UI.Xaml.Controls;

namespace LocalMusic.Desktop;

internal sealed partial class MainWindow
{
    // The adapter maps the widget origin to a local test fixture; no external
    // page or media is loaded. WAV contains exactly zero PCM samples.
    async Task TestXSource(Action<string,bool,object?> check)
    {
        string dir=Path.Combine(state.DirectoryPath,"x-offline-fixture");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir,"probe.html"),
            """<!doctype html><video preload="auto" src="silent.wav"></video><script>navigator.mediaSession.metadata=new MediaMetadata({title:"Local Music offline transport fixture"});</script>""");
        File.WriteAllText(Path.Combine(dir,"x-player.html"),
            """<!doctype html><iframe src="https://platform.twitter.com/probe.html"></iframe>""");
        using(var writer=new BinaryWriter(File.Create(Path.Combine(dir,"silent.wav"))))
        {
            const int samples=8000*10;
            writer.Write("RIFF"u8);writer.Write(36+samples*2);
            writer.Write("WAVEfmt "u8);writer.Write(16);writer.Write((short)1);writer.Write((short)1);
            writer.Write(8000);writer.Write(16000);writer.Write((short)2);writer.Write((short)16);
            writer.Write("data"u8);writer.Write(samples*2);writer.Write(new byte[samples*2]);
        }

        using var source=new XVideoSource(videoPanel,Path.Combine(dir,"sourceprofile"),"x:fixture/12345",dir);
        string? failed=null;
        source.Failed+=message=>failed=message;
        source.SetVolume(27,true);
        source.Start(2100,false);
        async Task<bool> WaitFor(Func<bool> predicate,int milliseconds=10000)
        {
            for(var i=0;i<milliseconds/150;i++)
            {
                if(failed!=null)return false;
                if(predicate())return true;
                await Task.Delay(150);
            }
            return false;
        }
        bool Ready()=>videoPanel.Children.FirstOrDefault() is WebView2 b&&b.CoreWebView2 is {} c&&!c.IsMuted;
        bool opened=await WaitFor(()=>Ready()&&source.Duration==10000&&!source.Playing,22000);
        check("X adapter confirms paused startup, initial seek, volume and mute",
            opened&&Math.Abs(source.Position-2100)<100,new{source.Position,source.Duration,failed,source.StartupDiagnostics,panelWidth=videoPanel.ActualWidth,panelHeight=videoPanel.ActualHeight});
        if(!opened)return;
        var browser=(WebView2)videoPanel.Children[0];
        var guard=await browser.CoreWebView2.ExecuteScriptAsync(XVideoSource.Script(true,true,1000,50,false));
        check("X origin guard rejects non-widget top frame",guard=="null",guard);
        // The generated fixture contains zero PCM amplitude even when unmuted.
        source.SetVolume(31,false);
        source.SetPlaying(true);
        bool played=await WaitFor(()=>source.Playing&&source.Position>2400);
        check("X adapter reports advancing playback position",played,new{source.Position,failed});
        // A real WebView must not publish a second Windows media session.
        var manager=await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        var competing=false;
        foreach(var session in manager.GetSessions())
        {
            if(!session.SourceAppUserModelId.Contains("msedgewebview2",StringComparison.OrdinalIgnoreCase))continue;
            var media=await session.TryGetMediaPropertiesAsync();
            competing|=media.Title=="Local Music offline transport fixture";
        }
        check("Playing embedded media does not register its own system session",!competing,null);
        source.Seek(3300);
        source.SetVolume(40,true);
        source.Seek(4700);
        source.SetPlaying(false);
        bool paused=await WaitFor(()=>Ready()&&!source.Playing&&Math.Abs(source.Position-4700)<100);
        check("X adapter confirms latest seek/pause/gain across rapid changes",paused,new{source.Position,failed});
    }
}
