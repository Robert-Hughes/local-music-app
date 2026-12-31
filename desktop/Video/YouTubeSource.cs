using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalMusic.Desktop;

internal interface IVideoSource : IDisposable
{
    long Position { get; }
    long Duration { get; }
    bool Playing { get; }
    string? Quality=>null;
    event Action? Ended;
    event Action<string>? Failed;
    event Action<bool>? PlaybackChanged;
    void Start(long position, bool play);
    void SetPlaying(bool play);
    void Seek(long position);
    void SetVolume(int level,bool muted);
}

// Each view owns one track. Closing it invalidates pending navigation and callbacks.
internal sealed class YouTubeSource(Grid panel, string profile, string id) : IVideoSource
{
    const string Host = "localmusic.desktop"; // Windows manifest identity
    string Page => $"https://{Host}/player.html#{id}";
    WebView2? view;
    bool ready, wanted, finished;
    int revision;
    int volume=100;
    bool muted;
    long? pendingPosition;
    long seekDeadline=long.MaxValue;
    readonly CancellationTokenSource lifetime = new();
    public long Position { get; private set; }
    public long Duration { get; private set; }
    public bool Playing { get; private set; }
    public string? Quality { get; private set; }
    public event Action? Ended;
    public event Action<string>? Failed;
    public event Action<bool>? PlaybackChanged;

    public static string? VideoId(string tag)
    {
        if (!Uri.TryCreate(tag, UriKind.Absolute, out var url) ||
            url.Scheme is not ("https" or "http") || !url.IsDefaultPort || url.UserInfo.Length != 0) return null;
        string path = url.AbsolutePath.Trim('/');
        string? value = url.Host switch
        {
            "youtu.be" => path,
            "youtube.com" or "www.youtube.com" or "music.youtube.com" or "m.youtube.com"
                when path == "watch" => System.Web.HttpUtility.ParseQueryString(url.Query)["v"],
            "youtube.com" or "www.youtube.com" or "m.youtube.com" or "www.youtube-nocookie.com"
                when path.Split('/') is ["shorts" or "embed" or "live", var key] => key,
            _ => null
        };
        return value != null && Regex.IsMatch(value, @"\A[A-Za-z0-9_-]{11}\z") ? value : null;
    }

    public async void Start(long position, bool play)
    {
        Position = position;
        pendingPosition=position;
        wanted = play;
        try
        {
            panel.Visibility = Visibility.Visible;
            var web = view = new WebView2();
            panel.Children.Add(web);
            WatchStartup();
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(
                null, Path.Combine(profile,"WebView2"), new CoreWebView2EnvironmentOptions
                {
                    // Playback is requested through native buttons outside the browser.
                    AdditionalBrowserArguments="--autoplay-policy=no-user-gesture-required"
                });
            if (finished) return;
            await web.EnsureCoreWebView2Async(environment);
            if (finished) return;
            var core = web.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory,"Video"),
                CoreWebView2HostResourceAccessKind.Deny);
            core.NavigationStarting += (_,e) => e.Cancel = e.Uri != Page;
            core.NavigationCompleted += (_,e) => { if (!e.IsSuccess) Fail("Page unavailable"); };
            core.ProcessFailed += (_,_) => Fail("Browser unavailable");
            core.WebMessageReceived += (_,e) => { if (!finished && e.Source == Page) Receive(e.WebMessageAsJson); };
            core.Navigate(Page);
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    async void WatchStartup()
    {
        try { await Task.Delay(20000, lifetime.Token); }
        catch (OperationCanceledException) { return; }
        if (!ready || Duration <= 0) Fail("Timed out waiting for the video");
    }

    void Fail(string message)
    {
        if (finished) return;
        finished = true;
        Failed?.Invoke(message);
    }

    internal static string DescribeError(int? code) => code switch
    {
        2 => "YouTube error 2: invalid video ID or request parameter",
        5 => "YouTube error 5: the HTML5 player could not play this video",
        100 => "YouTube error 100: the video was removed or is private",
        101 or 150 => $"YouTube error {code}: the video owner does not allow embedded playback",
        153 => "YouTube error 153: the player request lacks client identification (HTTP Referer)",
        int number => $"YouTube error {number}: unexpected playback failure",
        null => "Cannot reach YouTube"
    };

    void Receive(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var msg = doc.RootElement;
        if (!msg.TryGetProperty("event", out var evt)) return;
        if (msg.TryGetProperty("revision",out var rev) && rev.GetInt32() != revision) return;
        switch (evt.GetString())
        {
            case "ready": ready = true; TrackProcessIds(); SendVolume(); Send(Position); break;
            case "quality": Quality=msg.TryGetProperty("quality",out var q)&&q.ValueKind==JsonValueKind.String?q.GetString():null; break;
            case "error": Fail(DescribeError(msg.TryGetProperty("code", out var code) && code.ValueKind==JsonValueKind.Number && code.TryGetInt32(out var number) ? number : null)); break;
            case "ended":
                Playing = wanted = false;
                Ended?.Invoke();
                break;
            case "blocked": SetState(false); break;
            case "time":
                var state = msg.GetProperty("state").GetInt32();
                ApplyTimeSample(state,(long)(msg.GetProperty("time").GetDouble()*1000),
                    (long)(msg.GetProperty("duration").GetDouble()*1000));
                break;
        }
    }

    internal void ApplyTimeSample(int state,long position,long duration)
    {
        // Opening and buffering can briefly report zero duration or a stale
        // pre-seek position even with the current command revision.
        if(duration>0)Duration=duration;
        if(duration<=0||state is not (1 or 2))return;
        if(pendingPosition is long target)
        {
            target=Math.Clamp(target,0,Duration);
            if(Math.Abs(position-target)>1000 && Environment.TickCount64<seekDeadline)return;
            pendingPosition=null;
        }
        Position=Math.Clamp(position,0,Duration);
        SetState(state==1);
    }

    void SetState(bool playing)
    {
        Playing = playing;
        if (wanted == playing) return;
        wanted = playing;
        PlaybackChanged?.Invoke(playing);
    }

    void Send(long? ms)
    {
        if (!ready || finished) return;
        if(ms is long position){pendingPosition=position;seekDeadline=Environment.TickCount64+5000;}
        try { view!.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { revision=++revision, play=wanted, ms })); }
        catch (Exception ex) { Fail(ex.Message); }
    }
    public void SetPlaying(bool play) { wanted = play; Send(null); }
    public void Seek(long position)
    {
        Position = Math.Clamp(position,0,Duration > 0 ? Duration : long.MaxValue);
        pendingPosition=Position;seekDeadline=long.MaxValue;
        Send(Position);
    }
    public void SetVolume(int level,bool isMuted){volume=Math.Clamp(level,0,100);muted=isMuted;SendVolume();}
    void TrackProcessIds()
    {
        if(!HandoverProbe.TraceEnabled)return;
        try{foreach(var info in view!.CoreWebView2.Environment.GetProcessInfos())HandoverProbe.TrackWebView((uint)info.ProcessId);}catch{}
    }
    void SendVolume()
    {
        if(!ready||finished)return;
        try{view!.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { volume, muted }));}
        catch(Exception ex){Fail(ex.Message);}
    }
    public void Dispose()
    {
        TrackProcessIds();
        finished = true;
        lifetime.Cancel();
        lifetime.Dispose();
        if (view != null) { panel.Children.Remove(view); view.Close(); }
        panel.Visibility = Visibility.Collapsed;
    }
}
