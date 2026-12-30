using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using static LocalMusic.Desktop.Theme;

namespace LocalMusic.Desktop;

internal sealed record VideoLink(string Kind,string Id)
{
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
            if(YouTubeSource.VideoId(url) is string id && !links.Any(l=>l.Id==id))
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
    private Button videoOptions=null!;
    private Button BuildVideoOptions()
    {
        videoOptions=Icon("\uE70D","Choose video or preferred kind");
        videoOptions.Width=30;
        var menu=new MenuFlyout();
        videoOptions.Flyout=menu;
        menu.Opening+=(_,_)=>{
            menu.Items.Clear();
            var links=VideoLink.Read(player.Current);
            menu.Items.Add(new MenuFlyoutItem{Text="Prefer across tracks",IsEnabled=false});
            foreach(string kind in new[]{"","music","lyrics","visualiser"})
            {
                var item=new ToggleMenuFlyoutItem{Text=VideoLink.Label(kind),IsChecked=player.Preference==kind};
                item.Click+=async(_,_)=>{nowVideoPreferred=true;await player.ChooseVideo(kind);};
                menu.Items.Add(item);
            }
            if(links.Length==0)return;
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(new MenuFlyoutItem{Text="This track only",IsEnabled=false});
            foreach(var link in links)
            {
                var label=VideoLink.Label(link.Kind);
                var versions=links.Where(x=>x.Kind==link.Kind).ToArray();
                if(versions.Length>1)label+=" "+(Array.IndexOf(versions,link)+1);
                if(link==links[0])label+=" · Default";
                var item=new ToggleMenuFlyoutItem{Text=label,IsChecked=link==player.ActiveLink};
                item.Click+=async(_,_)=>{nowVideoPreferred=true;await player.ChooseVideo(player.Preference,link.Id);};
                menu.Items.Add(item);
            }
        };
        return videoOptions;
    }
}
