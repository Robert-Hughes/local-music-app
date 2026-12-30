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
    event Action? Ended;
    event Action<string>? Failed;
    event Action<bool>? PlaybackChanged;
    void Start(long position, bool play);
    void SetPlaying(bool play);
    void Seek(long position);
}

// Each view owns one track. Closing it invalidates pending navigation and callbacks.
internal sealed class YouTubeSource(Grid panel, string profile, string id) : IVideoSource
{
    const string Host = "localmusic.desktop"; // Windows manifest identity
    string Page => $"https://{Host}/player.html#{id}";
    WebView2? view;
    bool ready, wanted, finished;
    int revision;
    readonly CancellationTokenSource lifetime = new();
    public long Position { get; private set; }
    public long Duration { get; private set; }
    public bool Playing { get; private set; }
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

    void Receive(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var msg = doc.RootElement;
        if (!msg.TryGetProperty("event", out var evt)) return;
        if (msg.TryGetProperty("revision",out var rev) && rev.GetInt32() != revision) return;
        switch (evt.GetString())
        {
            case "ready": ready = true; Send(Position); break;
            case "error": Fail(msg.TryGetProperty("code", out var code) ? $"YouTube error {code}" : "Cannot reach YouTube"); break;
            case "ended":
                Playing = wanted = false;
                Ended?.Invoke();
                break;
            case "blocked": SetState(false); break;
            case "time":
                var state = msg.GetProperty("state").GetInt32();
                Duration = (long)(msg.GetProperty("duration").GetDouble()*1000);
                if (state is 1 or 2)
                {
                    Position = (long)(msg.GetProperty("time").GetDouble()*1000);
                    SetState(state == 1);
                }
                break;
        }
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
        try { view!.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { revision=++revision, play=wanted, ms })); }
        catch (Exception ex) { Fail(ex.Message); }
    }
    public void SetPlaying(bool play) { wanted = play; Send(null); }
    public void Seek(long position)
    {
        Position = Math.Clamp(position,0,Duration > 0 ? Duration : long.MaxValue);
        Send(Position);
    }
    public void Dispose()
    {
        finished = true;
        lifetime.Cancel();
        lifetime.Dispose();
        if (view != null) { panel.Children.Remove(view); view.Close(); }
        panel.Visibility = Visibility.Collapsed;
    }
}
