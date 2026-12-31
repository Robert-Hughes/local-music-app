using Microsoft.UI.Xaml.Controls;
using System.Text.Json;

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
            """
            <!doctype html>
            <style>body[data-mode="expanded"] video {width:100%;height:100%}</style>
            <body data-clicks="0" data-native="pending" data-mode="normal">
            <video preload="auto" src="silent.wav"></video>
            <button aria-label="Full screen">Full screen</button>
            <script>
            document.querySelector('button').addEventListener('click',async () => {
                document.body.dataset.clicks = Number(document.body.dataset.clicks)+1;
                // Synthetic click has no genuine activation. The mock widget
                // can still expand its own CSS layout without browser fullscreen.
                document.body.dataset.mode = 'expanded';
                try { await document.querySelector('video').requestFullscreen();
                      document.body.dataset.native = 'entered'; }
                catch { document.body.dataset.native = 'rejected'; }
            });
            </script>
            """);
        File.WriteAllText(Path.Combine(dir,"x-player.html"),
            """<!doctype html><iframe allowfullscreen allow="fullscreen" src="https://platform.twitter.com/probe.html"></iframe>""");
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
        var fullscreenGuard=await browser.CoreWebView2.ExecuteScriptAsync(XVideoSource.FullscreenScript);
        check("X fullscreen origin guard rejects non-widget top frame",XFullscreenDiagnostics.Parse(fullscreenGuard).Result=="untrusted",fullscreenGuard);
        var attempted=await WaitFor(()=>source.FullscreenAttemptResult!="not attempted");
        var frame=source.OfflineWidgetFrame;
        check("X fullscreen made a single semantic-control attempt",
            attempted&&source.FullscreenAttemptResult=="requested"&&frame!=null,source.FullscreenAttemptResult);
        string? fixtureResult=null;
        if(frame!=null)
        {
            for(int i=0;i<20;i++)
            {
                fixtureResult=await frame.ExecuteScriptAsync("({clicks:Number(document.body.dataset.clicks),native:document.body.dataset.native,mode:document.body.dataset.mode})");
                if(!fixtureResult.Contains("pending"))break;
                await Task.Delay(100);
            }
            using(var doc=JsonDocument.Parse(fixtureResult??"null"))
            {
                var value=doc.RootElement;
                check("Synthetic fullscreen click cannot manufacture user activation",
                    value.GetProperty("native").GetString()=="rejected"&&!browser.CoreWebView2.ContainsFullScreenElement,fixtureResult);
                check("Widget's mock CSS fullscreen path still works",
                    value.GetProperty("clicks").GetInt32()==1&&value.GetProperty("mode").GetString()=="expanded",fixtureResult);
            }
            // Simulate the mock widget returning from fullscreen; the provider
            // may do this internally or when the user presses Escape.
            await frame.ExecuteScriptAsync("document.body.dataset.mode='normal'; document.querySelector('button').setAttribute('aria-label','Exit full screen');");
            var noControl=await frame.ExecuteScriptAsync(XVideoSource.FullscreenScript);
            check("X fullscreen refuses exit or missing controls",XFullscreenDiagnostics.Parse(noControl).Result=="button not found",noControl);
            await frame.ExecuteScriptAsync("document.querySelector('button').setAttribute('aria-label','Full screen (f)');");
            var shortcut=XFullscreenDiagnostics.Parse(await frame.ExecuteScriptAsync(XVideoSource.FullscreenScript));
            check("Fullscreen diagnostics record shortcut labels without broadening click eligibility",
                shortcut.Result=="button not found"&&shortcut.Controls is [{Label:"full screen (f)",MatchesEntryLabel:false}],shortcut);
            await frame.ExecuteScriptAsync("document.querySelector('button').setAttribute('aria-label','Full screen');");
            await frame.ExecuteScriptAsync("document.querySelector('button').disabled=true;");
            var disabled=XFullscreenDiagnostics.Parse(await frame.ExecuteScriptAsync(XVideoSource.FullscreenScript));
            check("Fullscreen diagnostic distinguishes disabled button",
                disabled.Result=="button disabled"&&disabled.Controls is [{Disabled:true,Visible:true}],disabled);
            await frame.ExecuteScriptAsync("document.querySelector('button').disabled=false; document.querySelector('button').style.display='none';");
            var hidden=XFullscreenDiagnostics.Parse(await frame.ExecuteScriptAsync(XVideoSource.FullscreenScript));
            check("Fullscreen diagnostic distinguishes hidden button",
                hidden.Result=="button hidden"&&hidden.Controls is [{Disabled:false,Visible:false}],hidden);
            await frame.ExecuteScriptAsync("document.querySelector('button').style.display='';");
        }
        var fullscreenGate=new XVideoSource.FullscreenGate();
        fullscreenGate.Observe(true);fullscreenGate.Observe(false);
        check("Manual fullscreen entry and exit consume automatic attempt",
            !fullscreenGate.TryBegin(false),null);
        source.SetPlaying(true);
        bool played=await WaitFor(()=>source.Playing&&source.Position>2400);
        check("X adapter reports advancing playback position",played,new{source.Position,failed});
        source.SetVolume(31,false);
        source.Seek(3300);
        source.SetVolume(40,true);
        source.Seek(4700);
        source.SetPlaying(false);
        bool paused=await WaitFor(()=>Ready()&&!source.Playing&&Math.Abs(source.Position-4700)<100);
        check("X adapter confirms latest seek/pause/gain across rapid changes",paused,new{source.Position,failed});
        if(frame!=null)
        {
            var after=await frame.ExecuteScriptAsync("({clicks:Number(document.body.dataset.clicks),mode:document.body.dataset.mode})");
            using var doc=JsonDocument.Parse(after);
            check("X fullscreen never retries after exiting or changing transport",
                doc.RootElement.GetProperty("clicks").GetInt32()==1&&
                doc.RootElement.GetProperty("mode").GetString()=="normal",after);
        }
        // The outcome is asynchronous so logging does not delay the controls.
        string logPath=Path.Combine(dir,"sourceprofile",XFullscreenDiagnostics.Filename);
        string[] records=[];
        var logged=await WaitFor(()=>
        {
            if(File.Exists(logPath))records=File.ReadAllLines(logPath);
            return records.Length>=2;
        });
        var logRows=records.Select(line=>JsonDocument.Parse(line)).ToArray();
        try
        {
            var attemptRows=logRows.Where(row=>row.RootElement.GetProperty("kind").GetString()=="attempt").ToArray();
            var outcomeRows=logRows.Where(row=>row.RootElement.GetProperty("kind").GetString()=="outcome").ToArray();
            var attempt=attemptRows.Length==1?attemptRows[0].RootElement.GetProperty("report"):default;
            var outcome=outcomeRows.Length==1?outcomeRows[0].RootElement.GetProperty("report"):default;
            check("Scoped fullscreen log records exact request, origin, activation and candidate",
                logged&&attemptRows.Length==1&&attempt.GetProperty("result").GetString()=="requested"&&
                attempt.GetProperty("origin").GetString()=="https://platform.twitter.com"&&
                attempt.GetProperty("fullscreenEnabled").GetBoolean()&&!attempt.GetProperty("userActivation").GetBoolean()&&
                attempt.GetProperty("controls").GetArrayLength()==1&&
                attempt.GetProperty("controls")[0].GetProperty("label").GetString()=="full screen",records);
            check("Fullscreen log captures browser rejection and unchanged native state",
                logged&&outcomeRows.Length==1&&outcome.GetProperty("fullscreenError").GetBoolean()&&
                !outcomeRows[0].RootElement.GetProperty("nativeFullscreen").GetBoolean(),records);
        }
        finally {foreach(var row in logRows)row.Dispose();}
        var bounded=new XFullscreenDiagnostics(Path.Combine(dir,"bounded-log"));
        for(int i=0;i<110;i++)bounded.NativeTransition(i%2==0);
        var boundedPath=Path.Combine(dir,"bounded-log",XFullscreenDiagnostics.Filename);
        check("Fullscreen diagnostics cap history and capture native entry/exit",
            File.ReadAllLines(boundedPath).Length==XFullscreenDiagnostics.MaxRecords&&
            new FileInfo(boundedPath).Length<=XFullscreenDiagnostics.MaxBytes&&
            File.ReadAllText(boundedPath).Contains("Native fullscreen entered")&&
            File.ReadAllText(boundedPath).Contains("Native fullscreen exited"),null);
    }
}
