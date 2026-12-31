using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalMusic.Desktop;

// A small per-profile diagnostics ring, deliberately excluding post IDs, URLs,
// credentials, media URLs, general DOM text, or free-form browser errors.
internal sealed class XFullscreenDiagnostics(string profile)
{
    internal const string Filename="x-fullscreen.log";
    internal const int MaxRecords=100,MaxBytes=64*1024;
    private static readonly object Sync=new();
    private static readonly JsonSerializerOptions Json=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase,PropertyNameCaseInsensitive=true};
    private readonly string session=Guid.NewGuid().ToString("N");

    internal sealed record Control(string? Label,bool Disabled,bool Visible,bool MatchesEntryLabel);
    internal sealed record Report(string? Result,string? Origin,bool? FullscreenEnabled,bool? UserActivation,
        bool? DomFullscreen,bool? FullscreenError,Control[]? Controls);

    internal static Report Parse(string json)
    {
        var report=JsonSerializer.Deserialize<Report>(json,Json);
        var result=report?.Result switch
        {
            "requested" or "untrusted" or "no video" or "already fullscreen" or
            "fullscreen unavailable" or "button not found" or "button hidden" or "button disabled" or
            "button hidden or disabled" or "multiple enabled fullscreen controls" or "click failed" or
            "after request"=>report.Result,
            _=>"unavailable"
        };
        var origin=report?.Origin is "https://platform.twitter.com" or "https://platform.x.com"?report.Origin:null;
        // Untrusted documents contribute no metadata, even if they fabricate a result.
        if(origin is null)return new(result,null,null,null,null,null,null);
        var controls=report?.Controls?.Where(c=>c is not null&&c.Label is string label&&
            Regex.IsMatch(label,@"\A(?:(?:enter|exit|toggle|leave|open|close) )?full ?screen(?: mode)?(?: (?:\((?:f|esc|escape)\)|\[(?:f|esc|escape)\]))?\z",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)).Take(8)
            .Select(c=>new Control(c.Label!.ToLowerInvariant(),c.Disabled,c.Visible,c.MatchesEntryLabel)).ToArray();
        return new(result,origin,report?.FullscreenEnabled,report?.UserActivation,
            report?.DomFullscreen,report?.FullscreenError,controls);
    }

    internal void Attempt(Report report,bool nativeFullscreen)=>Write("attempt",report,nativeFullscreen,
        report.Result switch
        {
            "requested"=>"Clicked the existing semantic fullscreen control; waiting for the browser outcome.",
            "button not found"=>"No recognised fullscreen button; use the widget's manual control.",
            "button hidden"=>"Fullscreen control was hidden; use the widget's manual control.",
            "button disabled"=>"Fullscreen control was disabled; use the widget's manual control.",
            "button hidden or disabled"=>"No available visible and enabled fullscreen control.",
            "multiple enabled fullscreen controls"=>"Fullscreen control was ambiguous; nothing clicked.",
            "fullscreen unavailable"=>"Fullscreen is unavailable in this frame; nothing clicked.",
            "already fullscreen"=>"The widget was already fullscreen; nothing clicked.",
            _=>"Automatic fullscreen was unavailable; playback and manual control remain unchanged."
        });

    internal void Outcome(Report report,bool nativeFullscreen)=>Write("outcome",report,nativeFullscreen,
        nativeFullscreen?"Native web fullscreen is active.":
        report.FullscreenError==true?"Browser emitted fullscreenerror; a genuine user click or frame permission may be required.":
        report.Result=="after request"?"No native fullscreen transition or fullscreenerror observed; the widget may have ignored the click or changed its own layout.":
        "Could not inspect the fullscreen outcome; playback is unchanged.");

    internal void NativeTransition(bool entered)=>Write("native transition",null,entered,
        entered?"Native fullscreen entered inside the WebView.":"Native fullscreen exited; automatic request will not repeat.");

    private void Write(string kind,Report? report,bool nativeFullscreen,string summary)
    {
        // Diagnostics must never interrupt playback, including when disk access fails.
        try
        {
            var line=JsonSerializer.Serialize(new{timestamp=DateTimeOffset.UtcNow,session,kind,nativeFullscreen,summary,report},Json);
            lock(Sync)
            {
                Directory.CreateDirectory(profile);
                string path=Path.Combine(profile,Filename);
                List<string> records=File.Exists(path)&&new FileInfo(path).Length<=MaxBytes?[..File.ReadAllLines(path)]:[];
                records.Add(line);
                if(records.Count>MaxRecords)records.RemoveRange(0,records.Count-MaxRecords);
                int bytes=records.Sum(r=>Encoding.UTF8.GetByteCount(r)+Environment.NewLine.Length);
                while(records.Count>1&&bytes>MaxBytes)
                {
                    bytes-=Encoding.UTF8.GetByteCount(records[0])+Environment.NewLine.Length;
                    records.RemoveAt(0);
                }
                File.WriteAllLines(path,records);
            }
        }
        catch(Exception){}
    }
}
