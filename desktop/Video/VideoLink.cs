using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using static LocalMusic.Desktop.Theme;

namespace LocalMusic.Desktop;

internal sealed record VideoLink(string Kind,string Id)
{
    public bool IsX=>XVideoSource.IsId(Id);
    public static string Label(string kind)=>kind switch
    {
        "music"=>"Music video","lyrics"=>"Lyrics","visualiser"=>"Visualiser",_=>"Track order"
    };

    public static VideoLink[] Read(Track? track)
    {
        if(track is null)return [];
        var links=new List<VideoLink>();
        void Add(string? kind,string? url)
        {
            if(kind is not ("music" or "lyrics" or "visualiser") || url is null)return;
            if((YouTubeSource.VideoId(url)??XVideoSource.VideoId(url)) is string id && !links.Any(l=>l.Id==id))
                links.Add(new(kind,id));
        }
        var data=track.Tag("VIDEOS");
        if(data.Length>0)try
        {
            using var doc=JsonDocument.Parse(data);
            if(doc.RootElement.ValueKind==JsonValueKind.Array)
                foreach(var item in doc.RootElement.EnumerateArray())
                    if(item.ValueKind==JsonValueKind.Object &&
                       item.TryGetProperty("kind",out var kind) && kind.ValueKind==JsonValueKind.String &&
                       item.TryGetProperty("url",out var url) && url.ValueKind==JsonValueKind.String)
                        Add(kind.GetString(),url.GetString());
        }
        catch(JsonException) {}
        if(links.Count==0)Add("music",track.Tag("MUSICVIDEO"));
        return links.ToArray();
    }

    public static VideoLink[] Prioritise(VideoLink[] links,string preference,string? chosen=null)
    {
        var first=links.FirstOrDefault(l=>l.Id==chosen)??links.FirstOrDefault(l=>l.Kind==preference);
        return first is null?links:[first,..links.Where(l=>l!=first)];
    }
}

internal sealed partial class MainWindow
{
    private StatefulTransportButton videoOptions=null!;
    private Button BuildVideoOptions()
    {
        videoOptions=new StatefulTransportButton("\uE70D","Choose video for this track");
        videoOptions.Width=30;
        var menu=new MenuFlyout();
        videoOptions.Flyout=menu;
        menu.Opening+=(_,_)=>PopulateVideoOptions(menu);
        return videoOptions;
    }

    private void PopulateVideoOptions(MenuFlyout menu)
    {
        menu.Items.Clear();
        var links=VideoLink.Read(player.Current);
        if(links.Length==0)
        {
            menu.Items.Add(new MenuFlyoutItem{Text="No videos available",IsEnabled=false});
            return;
        }
        foreach(var link in links)
        {
            var label=VideoLink.Label(link.Kind);
            var versions=links.Where(x=>x.Kind==link.Kind).ToArray();
            if(versions.Length>1)label+=" "+(Array.IndexOf(versions,link)+1);
            if(link.IsX)label+=" (X)";
            var item=new ToggleMenuFlyoutItem{Text=label,IsChecked=link==player.ActiveLink};
            item.Click+=async(_,_)=>{nowVideoPreferred=true;await player.ChooseVideo(link.Kind,link.Id);};
            menu.Items.Add(item);
        }
    }
}
