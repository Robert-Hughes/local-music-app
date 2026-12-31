using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;
using static LocalMusic.Desktop.Theme;

namespace LocalMusic.Desktop;

internal sealed partial class MainWindow
{
    private bool nowPlaying,nowTransition,nowQueueVisible,nowVideoPreferred=true;
    private UIElement librarySidebar=null!,libraryMain=null!;
    private Grid nowPlayingView=null!,nowMediaHost=null!;
    private Image largeArt=null!;
    private TextBlock nowPlayingStatus=null!,nowMediaLabel=null!;
    private Button nowPlayingToggle=null!,playingArtButton=null!;
    private string? lastQualityTip;
    private StatefulTransportButton videoButton=null!;
    private StackPanel videoControls=null!;
    private CancellationTokenSource? largeArtCancel;
    private string? largeArtUri;
    private readonly Grid videoPanel=new(){Visibility=Visibility.Collapsed,
        HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
        Background=new SolidColorBrush(Microsoft.UI.Colors.Black)};

    private bool CanShowVideo()=>nowPlaying&&rootGrid.ActualWidth>=360&&rootGrid.ActualHeight>=510&&
        (AppWindow.Presenter as OverlappedPresenter)?.State!=OverlappedPresenterState.Minimized;

    private UIElement BuildNowPlaying()
    {
        nowPlayingView=new Grid{Background=Paper,Padding=new Thickness(28,20,28,16),RowSpacing=16,Visibility=Visibility.Collapsed};
        nowPlayingView.RowDefinitions.Add(AutoRow());nowPlayingView.RowDefinitions.Add(StarRow());nowPlayingView.RowDefinitions.Add(AutoRow());
        var heading=new Grid();heading.ColumnDefinitions.Add(StarCol());heading.ColumnDefinitions.Add(AutoCol());
        Add(heading,Text("NOW PLAYING",12,Muted,true));nowMediaLabel=Text("ALBUM ART",11,Muted,true);Add(heading,nowMediaLabel,0,1);
        Add(nowPlayingView,heading);
        nowMediaHost=new Grid{HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch};
        largeArt=Asset("Playlist",256);largeArt.Stretch=Stretch.Uniform;largeArt.HorizontalAlignment=HorizontalAlignment.Center;largeArt.VerticalAlignment=VerticalAlignment.Center;
        nowMediaHost.Children.Add(largeArt);nowMediaHost.Children.Add(videoPanel);Add(nowPlayingView,nowMediaHost,1);
        nowPlayingStatus=Text("",12,Muted);nowPlayingStatus.HorizontalAlignment=HorizontalAlignment.Center;Add(nowPlayingView,nowPlayingStatus,2);
        nowMediaHost.SizeChanged+=(_,_)=>LayoutVideo();
        return nowPlayingView;
    }

    private void LayoutBody()
    {
        if(body is null||rootGrid is null)return;
        body.ColumnDefinitions[0].Width=new GridLength(nowPlaying?0:rootGrid.ActualWidth<950?184:222);
        queueColumn.Width=(nowPlaying?nowQueueVisible:queueVisible)&&rootGrid.ActualWidth>=1040?new GridLength(300):new GridLength(0);
    }

    private void LayoutVideo()
    {
        if(nowMediaHost is null||videoButton is null||videoOptions is null)return;
        var w=Math.Max(1,nowMediaHost.ActualWidth);
        var h=Math.Max(1,nowMediaHost.ActualHeight);
        var size=Math.Min(w,h);
        largeArt.Width=largeArt.Height=size;
        var width=Math.Min(w,h*16/9);
        videoPanel.Width=width;videoPanel.Height=width*9/16;
        videoOptions.IsEnabled=videoButton.IsEnabled=CanShowVideo();
        if(!CanShowVideo()&&player.VideoMode)_=player.SetVideoMode(false);
    }

    private async Task SetNowPlaying(bool open,bool automaticVideo=true)
    {
        if(nowTransition||nowPlaying==open)return;
        nowTransition=true;
        try
        {
            if(!open)await player.SetVideoMode(false);
            nowPlaying=open;
            librarySidebar.Visibility=libraryMain.Visibility=open?Visibility.Collapsed:Visibility.Visible;
            nowPlayingView.Visibility=open?Visibility.Visible:Visibility.Collapsed;
            if(nowPlayingToggle.Content is StackPanel p&&p.Children[0] is FontIcon chevron)chevron.Glyph=open?"\uE70D":"\uE70E";
            var hint=open?"Return to library":"Open Now Playing";
            ToolTipService.SetToolTip(nowPlayingToggle,hint);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(nowPlayingToggle,hint);
            ToolTipService.SetToolTip(playingArtButton,hint);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(playingArtButton,hint);
            videoControls.Visibility=open?Visibility.Visible:Visibility.Collapsed;
            LayoutBody();LayoutVideo();
            if(open)
            {
                RefreshLargeArtwork();
                if(automaticVideo&&nowVideoPreferred&&CanShowVideo())await player.SetVideoMode(true);
            }
            else {largeArtCancel?.Cancel();largeArtUri=null;largeArt.Source=Asset("Playlist",256).Source;}
            UpdateNowPlayingVisual();
        }
        finally{nowTransition=false;}
    }

    private void UpdateNowPlayingVisual()
    {
        if(nowPlayingView is null)return;
        largeArt.Visibility=player.ShowingVideo?Visibility.Collapsed:Visibility.Visible;
        nowMediaLabel.Text=player.ShowingVideo?(player.ActiveLink?.IsX==true?"VIDEO MODE · X":"VIDEO MODE"):"ALBUM ART";
        var qualityTip=player.ShowingVideo?QualityTooltip(player.VideoQuality,player.ActiveLink?.IsX==true):null;
        if(qualityTip!=lastQualityTip)
        {
            lastQualityTip=qualityTip;
            ToolTipService.SetToolTip(nowMediaLabel,qualityTip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(nowMediaLabel,qualityTip??"");
        }
        if(nowPlaying&&largeArtUri!=player.Current?.Uri)RefreshLargeArtwork();
        if(player.ShowingVideo)nowPlayingStatus.Text="";
    }

    internal static string QualityTooltip(string? quality,bool isX=false)=>isX
        ? "X quality: "+(quality??"Auto (resolution not yet reported)")
        :quality is null or "" or "auto" or "default"
        ?"YouTube quality: Auto (resolution not yet reported)"
        :"YouTube quality: "+(quality switch
    {
        "tiny"=>"144p",
        "small"=>"240p",
        "medium"=>"360p",
        "large"=>"480p",
        "hd720"=>"720p HD",
        "hd1080"=>"1080p Full HD",
        "hd1440"=>"1440p",
        "hd2160"=>"2160p (4K)",
        "hd2880"=>"2880p",
        "hd4320"=>"4320p (8K)",
        "highres"=>"High resolution (exact size not reported)",
        _=>$"{quality} (reported by YouTube)"
    })+" (Auto)";
    private async void RefreshLargeArtwork()
    {
        if(!nowPlaying)return;
        var track=player.Current;
        largeArtCancel?.Cancel();largeArtUri=track?.Uri;
        nowPlayingStatus.Text="";
        largeArt.Source=track is not null&&lastTrackUri==track.Uri?playingArt.Source??Asset("Playlist",256).Source:Asset("Playlist",256).Source;
        if(track is null)return;
        var cts=new CancellationTokenSource();largeArtCancel=cts;
        try
        {
            int size=Math.Clamp(AssetPixels(768),512,1024);
            var art=await artCache.TrackArt(track,size,0,cts.Token);
            if(!closed&&!cts.IsCancellationRequested&&nowPlaying&&player.Current?.Uri==track.Uri&&art is not null)largeArt.Source=art;
        }
        catch(OperationCanceledException){}
        catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex);}
        finally{if(ReferenceEquals(largeArtCancel,cts))largeArtCancel=null;cts.Dispose();}
    }
}
