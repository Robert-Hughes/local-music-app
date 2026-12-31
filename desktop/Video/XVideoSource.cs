using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalMusic.Desktop;

// X has no documented transport bridge. Control only the standard HTML video
// element in the official widget frame, and fail back to local audio if the
// widget changes, denies playback, or does not expose usable transport.
internal sealed class XVideoSource(Grid panel, string profile, string id, string? offlineFixture=null) : IVideoSource
{
    const string Host = "localmusic.desktop";
    const string Prefix = "x:";
    readonly CancellationTokenSource lifetime = new();
    readonly List<CoreWebView2Frame> frames = [];
    WebView2? view;
    bool finished, disposed, wanted, muted, ended;
    int volume=100, revision;
    long? requestedPosition;
    public long Position { get; private set; }
    public long Duration { get; private set; }
    public bool Playing { get; private set; }
    public string? Quality { get; private set; }
    private string startupStage="not started",lastProbe="not yet attempted";
    private int probeAttempts;
    private readonly FullscreenGate fullscreen=new();
    private readonly XFullscreenDiagnostics fullscreenLog=new(profile);
    internal string FullscreenAttemptResult {get;private set;}="not attempted";
    internal CoreWebView2Frame? OfflineWidgetFrame=>offlineFixture!=null&&frames.Count==1?frames[0]:null;
    internal string StartupDiagnostics=>$"{startupStage}; frames={frames.Count}; probes={probeAttempts}; last={lastProbe}";
    public event Action? Ended;
    public event Action<string>? Failed;
    public event Action<bool>? PlaybackChanged;

    internal static bool IsId(string id)=>Regex.IsMatch(id,@"\Ax:[a-z0-9_]{1,15}/[1-9][0-9]{0,19}\z");

    internal static string? VideoId(string tag)
    {
        if(!Uri.TryCreate(tag,UriKind.Absolute,out var url)||url.Scheme!="https"||
           !url.IsDefaultPort||url.UserInfo.Length!=0||
           url.Host is not ("x.com" or "www.x.com" or "twitter.com" or "www.twitter.com"))return null;
        var match=Regex.Match(url.AbsolutePath,@"\A/([A-Za-z0-9_]{1,15})/status/([1-9][0-9]{0,19})/?\z");
        return match.Success ? Prefix+match.Groups[1].Value.ToLowerInvariant()+"/"+match.Groups[2].Value : null;
    }

    string Page=>$"https://{Host}/x-player.html#{id[Prefix.Length..]}";

    public async void Start(long position,bool play)
    {
        Position=Math.Max(0,position);requestedPosition=Position;wanted=play;
        try
        {
            if(!IsId(id)){Fail("Invalid X post URL");return;}
            panel.Visibility=Visibility.Visible;
            var web=view=new WebView2();
            panel.Children.Add(web);
            WatchStartup();
            // Use the existing shared browser environment/profile. No extra
            // flags, authentication, media-request interception or URL extraction.
            startupStage="creating environment";
            var environment=await CoreWebView2Environment.CreateWithOptionsAsync(
                null,Path.Combine(profile,"WebView2"),new CoreWebView2EnvironmentOptions
                {AdditionalBrowserArguments="--autoplay-policy=no-user-gesture-required"});
            if(finished)return;
            startupStage="initialising WebView2";
            await web.EnsureCoreWebView2Async(environment);
            if(finished)return;
            var core=web.CoreWebView2;
            // Native web fullscreen is limited to the WebView bounds; do not resize
            // or change the desktop window. A manual entry also consumes the gate.
            core.ContainsFullScreenElementChanged+=(_,_)=>
            {
                fullscreen.Observe(core.ContainsFullScreenElement);
                fullscreenLog.NativeTransition(core.ContainsFullScreenElement);
            };
            core.IsMuted=true; // don't allow widget defaults to leak audio before synchronisation
            core.SetVirtualHostNameToFolderMapping(Host,offlineFixture??Path.Combine(AppContext.BaseDirectory,"Video"),
                CoreWebView2HostResourceAccessKind.Deny);
            if(offlineFixture!=null)
            {
                // Smoke runner only: replace the official widget with local
                // generated media and deny every non-fixture resource.
                core.SetVirtualHostNameToFolderMapping("platform.twitter.com",offlineFixture,
                    CoreWebView2HostResourceAccessKind.Allow);
                core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
                core.WebResourceRequested+=(_,e)=>
                {
                    if(e.Request.Uri.Split('#')[0] is not ("https://localmusic.desktop/x-player.html" or
                       "https://platform.twitter.com/probe.html" or "https://platform.twitter.com/silent.wav"))
                        e.Response=environment.CreateWebResourceResponse(
                            new Windows.Storage.Streams.InMemoryRandomAccessStream(),403,"Offline test","");
                };
            }
            core.NavigationStarting+=(_,e)=>e.Cancel=e.Uri!=Page;
            core.NavigationCompleted+=(_,e)=>{startupStage=e.IsSuccess?"page navigated":"page navigation failed";if(!e.IsSuccess)Fail("X widget page unavailable");};
            core.ProcessFailed+=(_,_)=>Fail("X widget browser unavailable");
            core.NewWindowRequested+=(_,e)=>e.Handled=true;
            core.FrameCreated+=(_,e)=>AddFrame(e.Frame);
            startupStage="navigating offline/widget page";
            core.Navigate(Page);
            await Poll(lifetime.Token);
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Fail("X widget: "+ex.Message);}
    }

    async void WatchStartup()
    {
        try{await Task.Delay(20000,lifetime.Token);}
        catch(OperationCanceledException){return;}
        if(Duration<=0)Fail("Timed out waiting for X video");
    }

    void AddFrame(CoreWebView2Frame frame)
    {
        if(finished||frames.Contains(frame))return;
        frames.Add(frame);
        frame.Destroyed+=(_,_)=>frames.Remove(frame);
        frame.FrameCreated+=(_,e)=>AddFrame(e.Frame);
    }

    // No URL, media source, cookies or page content is read. Guard inside the
    // frame on *every* call, including after navigation, before any DOM access.
    internal static string Script(bool apply,bool play,long? position,int volume,bool muted)
    {
        var command=JsonSerializer.Serialize(new {apply,play,position,volume,muted});
        return $$"""
            (() => {
              if (location.origin !== 'https://platform.twitter.com' &&
                  location.origin !== 'https://platform.x.com') return null;
              const videos = document.querySelectorAll('video');
              if (videos.length !== 1) return null;
              const v = videos[0], c = {{command}};
              if (v.error) return {position:0,duration:0,paused:true,ended:false,seeking:false,
                                   ready:0,volume:0,muted:true,height:0,error:v.error.code};
              if (!Number.isFinite(v.duration) || v.duration <= 0 || v.readyState < 1) return null;
              if (c.apply) {
                v.volume = c.volume / 100;
                v.muted = c.muted;
                if (c.position !== null) v.currentTime = Math.min(v.duration, Math.max(0, c.position / 1000));
                if (c.play && v.paused) v.play().catch(() => {});
                else if (!c.play && !v.paused) v.pause();
              }
              return {position: v.currentTime, duration: v.duration, paused: v.paused,
                      ended: v.ended, seeking: v.seeking, ready: v.readyState,
                      volume: v.volume, muted: v.muted, height: v.videoHeight,
                      error: v.error?.code ?? 0};
            })()
            """;
    }

    // One opportunity per source, regardless of whether the control was
    // accepted, blocked, manually entered, or later exited.
    internal sealed class FullscreenGate
    {
        bool attempted;
        internal void Observe(bool entered){if(entered)attempted=true;}
        internal bool TryBegin(bool alreadyFullscreen)
        {
            Observe(alreadyFullscreen);
            if(attempted)return false;
            attempted=true;return true;
        }
    }

    // Only the existing semantic widget button; no native/DevTools click,
    // synthetic user activation, fullscreen API bypass, or DOM restyling.
    internal const string FullscreenScript="""
        (() => {
            const origin = location.origin;
            if (origin !== 'https://platform.twitter.com' &&
                origin !== 'https://platform.x.com') return {result:'untrusted'};
            const report = {
                origin, fullscreenEnabled: document.fullscreenEnabled,
                userActivation: navigator.userActivation?.isActive ?? null,
                domFullscreen: !!document.fullscreenElement, fullscreenError: null,
                controls: []
            };
            const result = value => ({...report,result:value});
            if (document.querySelectorAll('video').length !== 1) return result('no video');
            const labels = new Set(['fullscreen','full screen','enter fullscreen','enter full screen']);
            const like = /^(?:(?:enter|exit|toggle|leave|open|close) )?full ?screen(?: mode)?(?: (?:\((?:f|esc|escape)\)|\[(?:f|esc|escape)\]))?$/i;
            const controls = [...document.querySelectorAll('button,[role="button"]')].map(e => {
                const primary=(e.getAttribute('aria-label') || e.getAttribute('title') || '').trim().toLowerCase();
                const title=(e.getAttribute('title') || '').trim().toLowerCase();
                const label=like.test(primary)?primary:like.test(title)?title:null;
                if (!label) return null;
                const matchesEntryLabel=labels.has(primary);
                const style=getComputedStyle(e), rect=e.getBoundingClientRect();
                const disabled=!!e.disabled || e.getAttribute('aria-disabled') === 'true';
                const visible=!e.closest('[aria-hidden="true"]') && style.display !== 'none' &&
                    style.visibility === 'visible' && style.opacity !== '0' && rect.width>0 && rect.height>0;
                return {e,label,disabled,visible,matchesEntryLabel};
            }).filter(Boolean);
            report.controls=controls.slice(0,8).map(({label,disabled,visible,matchesEntryLabel})=>({label,disabled,visible,matchesEntryLabel}));
            if (document.fullscreenElement) return result('already fullscreen');
            if (!document.fullscreenEnabled) return result('fullscreen unavailable');
            const enter=controls.filter(c=>c.matchesEntryLabel);
            const available=enter.filter(c=>!c.disabled&&c.visible);
            if (enter.length===0) return result('button not found');
            if (available.length===0) {
                if (enter.every(c=>c.disabled)) return result('button disabled');
                if (enter.every(c=>!c.visible)) return result('button hidden');
                return result('button hidden or disabled');
            }
            if (available.length!==1) return result('multiple enabled fullscreen controls');
            // Keep only a short-lived boolean from the native event. Do not
            // fetch the event target, message, URL or any other page content.
            const key=Symbol.for('LocalMusic.X.FullscreenDiagnostic');
            const state={error:false};
            window[key]=state;
            const onError=()=>state.error=true;
            document.addEventListener('fullscreenerror',onError,true);
            setTimeout(()=>document.removeEventListener('fullscreenerror',onError,true),2500);
            setTimeout(()=>{if(window[key]===state)delete window[key];},5000);
            try { available[0].e.click(); return result('requested'); }
            catch { return result('click failed'); }
        })()
        """;

    internal const string FullscreenOutcomeScript="""
        (() => {
            const origin=location.origin;
            if (origin !== 'https://platform.twitter.com' &&
                origin !== 'https://platform.x.com') return {result:'untrusted'};
            const state=window[Symbol.for('LocalMusic.X.FullscreenDiagnostic')];
            return {result:'after request',origin,fullscreenEnabled:document.fullscreenEnabled,
                    userActivation:navigator.userActivation?.isActive??null,
                    domFullscreen:!!document.fullscreenElement,fullscreenError:state?.error??null};
        })()
        """;

    async Task TryFullscreen(CoreWebView2Frame frame,CancellationToken token)
    {
        if(finished||view?.CoreWebView2 is not {} core||!fullscreen.TryBegin(core.ContainsFullScreenElement))return;
        XFullscreenDiagnostics.Report report;
        try
        {
            var json=await frame.ExecuteScriptAsync(FullscreenScript).AsTask(token).WaitAsync(TimeSpan.FromSeconds(1),token);
            report=XFullscreenDiagnostics.Parse(json);
        }
        // Browser fullscreen may require a real click, or the provider may
        // change the control. This optional attempt must never fail playback.
        catch(Exception){report=new("unavailable",null,null,null,null,null,null);}
        FullscreenAttemptResult=report.Result??"unavailable";
        if(finished)return;
        fullscreenLog.Attempt(report,core.ContainsFullScreenElement);
        if(report.Result=="requested")_=ObserveFullscreenOutcome(frame,token);
    }

    async Task ObserveFullscreenOutcome(CoreWebView2Frame frame,CancellationToken token)
    {
        try
        {
            // Observe asynchronously, without delaying transport or attempting
            // another click. A replaced frame is never inspected by this task.
            await Task.Delay(1800,token);
            if(finished||view?.CoreWebView2 is not {} core)return;
            var report=frame.IsDestroyed()!=0?new XFullscreenDiagnostics.Report("unavailable",null,null,null,null,null,null):
                XFullscreenDiagnostics.Parse(await frame.ExecuteScriptAsync(FullscreenOutcomeScript).AsTask(token)
                    .WaitAsync(TimeSpan.FromSeconds(1),token));
            if(!finished)fullscreenLog.Outcome(report,core.ContainsFullScreenElement);
        }
        catch(OperationCanceledException){}
        catch(Exception)
        {
            if(!finished&&view?.CoreWebView2 is {} core)
                fullscreenLog.Outcome(new("unavailable",null,null,null,null,null,null),core.ContainsFullScreenElement);
        }
    }
    internal sealed record Sample(double Position,double Duration,bool Paused,bool Ended,bool Seeking,
        int Ready,double Volume,bool Muted,int Height,int Error);
    static readonly JsonSerializerOptions SampleJson=new(){PropertyNameCaseInsensitive=true};

    async Task Poll(CancellationToken token)
    {
        CoreWebView2Frame? selected=null;
        int sent=-1,deadlineRevision=revision;
        long deadline=Environment.TickCount64+20000;
        bool synchronised=false;
        while(!finished)
        {
            token.ThrowIfCancellationRequested();
            if(revision!=deadlineRevision)
            {
                deadlineRevision=revision;
                deadline=Environment.TickCount64+(Duration>0?8000:20000);
                synchronised=false;
            }
            if(selected!=null&&!frames.Contains(selected))selected=null;
            // Replaced frame means a new element; restore the last known position.
            if(selected is null)
            {
                if(synchronised||sent>=0)
                {
                    if(synchronised)deadline=Environment.TickCount64+8000;
                    synchronised=false;sent=-1;requestedPosition??=Position;
                    Silence();
                }
                foreach(var frame in frames.ToArray())
                {
                    if(Environment.TickCount64>=deadline)break;
                    var probe=await ReadFrame(frame,Script(false,false,null,volume,muted),token);
                    if(finished)return;
                    if(probe!=null){selected=frame;break;}
                }
            }
            if(selected!=null)
            {
                int current=revision;
                bool apply=sent!=current;
                var target=requestedPosition;
                var sample=await ReadFrame(selected,Script(apply,wanted,target,volume,muted),token);
                if(finished)return;
                if(sample is null)
                {
                    selected=null;
                }
                else if(current==revision)
                {
                    if(sample.Error!=0){Fail(DescribeError(sample.Error));return;}
                    if(apply){sent=current;synchronised=false;}
                    if(double.IsFinite(sample.Duration)&&sample.Duration>0)
                    {
                        Duration=(long)(sample.Duration*1000);
                        Quality=sample.Height>0?$"{sample.Height}p":null;
                        var actual=(long)(sample.Position*1000);
                        bool gainMatches=Math.Abs(sample.Volume-volume/100d)<0.001&&sample.Muted==muted;
                        bool seekMatches=target is null||Math.Abs(actual-Math.Clamp(target.Value,0,Duration))<=1000;
                        if(!synchronised&&gainMatches&&seekMatches&&!sample.Seeking&&
                           (sample.Paused!=wanted||sample.Ended&&wanted)&&sample.Ready>=(wanted?2:1))
                        {
                            synchronised=true;requestedPosition=null;
                            view!.CoreWebView2.IsMuted=false;
                        }
                        if(synchronised&&!gainMatches)
                        {
                            Fail("X widget did not preserve requested volume or mute");return;
                        }
                        if(synchronised)
                        {
                            Position=Math.Clamp(actual,0,Duration);
                            bool playing=!sample.Paused&&!sample.Ended;
                            Playing=playing;
                            if(sample.Ended&&wanted&&!ended){ended=true;Ended?.Invoke();}
                            else if(!sample.Ended&&wanted!=playing)
                            {
                                wanted=playing;PlaybackChanged?.Invoke(playing);
                            }
                            await TryFullscreen(selected,token);
                        }
                    }
                }
            }
            if(!synchronised&&Environment.TickCount64>=deadline)
            {Fail("X widget did not allow or confirm video playback/control");return;}
            await Task.Delay(200,token);
        }
    }

    async Task<Sample?> ReadFrame(CoreWebView2Frame frame,string script,CancellationToken token)
    {
        try
        {
            probeAttempts++;
            if(frame.IsDestroyed()!=0){lastProbe="frame destroyed";return null;}
            var json=await frame.ExecuteScriptAsync(script).AsTask(token).WaitAsync(TimeSpan.FromSeconds(2),token);
            var sample=JsonSerializer.Deserialize<Sample>(json,SampleJson);
            lastProbe=sample is null?"frame not usable or origin mismatch":"media state returned";
            return sample;
        }
        catch(OperationCanceledException){throw;}
        catch(Exception ex){lastProbe=ex.GetType().Name;return null;}
    }

    internal static string DescribeError(int code)=>code switch
    {
        1=>"X media playback was aborted",
        2=>"X media network error",
        3=>"X media could not be decoded",
        4=>"X media source is unavailable or unsupported",
        _=>$"X HTML5 media error {code}"
    };
    void Silence()
    {
        try{if(view?.CoreWebView2 is {} core)core.IsMuted=true;}
        catch(Exception){} // a failed/closed browser cannot emit audio
    }
    void Fail(string message)
    {
        if(finished)return;
        finished=true;Silence();lifetime.Cancel();
        Failed?.Invoke(message);
    }
    public void SetPlaying(bool play){wanted=play;revision++;ended=false;if(!play)Silence();}
    public void Seek(long position)
    {
        Position=Math.Clamp(position,0,Duration>0?Duration:long.MaxValue);
        requestedPosition=Position;revision++;ended=false;
    }
    public void SetVolume(int level,bool isMuted)
    {
        volume=Math.Clamp(level,0,100);muted=isMuted;revision++;Silence();
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        finished=true;lifetime.Cancel();
        if(view is {} web){panel.Children.Remove(web);web.Close();view=null;}
        frames.Clear();lifetime.Dispose();panel.Visibility=Visibility.Collapsed;
    }
}
