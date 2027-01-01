using Microsoft.Web.WebView2.Core;

namespace LocalMusic.Desktop;

internal static class VideoBrowser
{
    // Native SMTC owns queue navigation and playback for every source. Do not
    // let the embedded browser register a competing hardware-media-key session.
    // The app's native buttons request playback outside the browser.
    internal static CoreWebView2EnvironmentOptions Options() => new()
    {
        AdditionalBrowserArguments="--autoplay-policy=no-user-gesture-required --disable-features=HardwareMediaKeyHandling"
    };
}
