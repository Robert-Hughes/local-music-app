using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using static LocalMusic.Desktop.Theme;

namespace LocalMusic.Desktop;

// One rail implementation for every virtualized track list. Keep the native
// scrolling surface (mouse wheel, keyboard, touch and recycling) underneath.
internal sealed class FastScrollHost
{
    private const double RailWidth=22, Inset=5, MinThumb=28, PreviewHeight=34;
    private readonly ListView list;
    private readonly Canvas rail=new(){Width=RailWidth,Background=Transparent};
    private readonly Border track=new(){Width=3,Background=Divider,CornerRadius=new CornerRadius(2)};
    private readonly Border thumb=new(){Width=9,Background=Blue,CornerRadius=new CornerRadius(5)};
    private readonly TextBlock previewText=Text("",14,White,true);
    private readonly Border preview;
    private ScrollViewer? viewer;
    private long extentToken,viewportToken;
    private uint? pointerId;
    private bool dragging;
    private double grabOffset,progress,thumbHeight;
    public Grid Root {get;}=new();
    internal bool Available=>rail.Visibility==Visibility.Visible;
    internal string PreviewLabel=>previewText.Text;
    internal bool PreviewVisible=>preview.Visibility==Visibility.Visible;
    internal double Progress=>progress;

    public FastScrollHost(ListView list)
    {
        this.list=list;
        Root.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        Root.ColumnDefinitions.Add(new(){Width=new GridLength(RailWidth)});
        ScrollViewer.SetVerticalScrollBarVisibility(list,ScrollBarVisibility.Hidden);
        Root.Children.Add(list);
        rail.Children.Add(track);rail.Children.Add(thumb);
        Grid.SetColumn(rail,1);Root.Children.Add(rail);
        preview=new Border{Child=previewText,Background=Blue,CornerRadius=new CornerRadius(8),
            Padding=new Thickness(12,0,12,0),MinWidth=80,Height=PreviewHeight,
            HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,
            Visibility=Visibility.Collapsed,IsHitTestVisible=false};
        previewText.HorizontalAlignment=HorizontalAlignment.Center;
        Grid.SetColumnSpan(preview,2);Root.Children.Add(preview);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(rail,"Fast scroll");
        rail.Visibility=Visibility.Collapsed;
        rail.PointerPressed+=Pressed;rail.PointerMoved+=Moved;rail.PointerReleased+=Released;
        rail.PointerCanceled+=(_,_)=>EndDrag();rail.PointerCaptureLost+=(_,_)=>EndDrag();
        Root.SizeChanged+=(_,_)=>Update();
        list.Loaded+=(_,_)=>Attach();list.Unloaded+=(_,_)=>Detach();
    }

    private void Attach()
    {
        if(viewer is not null)return;
        viewer=FindViewer(list);
        if(viewer is null)return;
        viewer.VerticalScrollBarVisibility=ScrollBarVisibility.Hidden;
        viewer.ViewChanged+=ViewChanged;viewer.SizeChanged+=ViewerSizeChanged;
        extentToken=viewer.RegisterPropertyChangedCallback(ScrollViewer.ExtentHeightProperty,MetricsChanged);
        viewportToken=viewer.RegisterPropertyChangedCallback(ScrollViewer.ViewportHeightProperty,MetricsChanged);
        Update();
    }
    private void Detach()
    {
        if(viewer is not {} v)return;
        v.ViewChanged-=ViewChanged;v.SizeChanged-=ViewerSizeChanged;
        v.UnregisterPropertyChangedCallback(ScrollViewer.ExtentHeightProperty,extentToken);
        v.UnregisterPropertyChangedCallback(ScrollViewer.ViewportHeightProperty,viewportToken);
        viewer=null;EndDrag();
    }
    private static ScrollViewer? FindViewer(DependencyObject node)
    {
        if(node is ScrollViewer v)return v;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            if(FindViewer(VisualTreeHelper.GetChild(node,i)) is {} result)return result;
        return null;
    }
    private void ViewChanged(object? sender,ScrollViewerViewChangedEventArgs e)=>Update();
    private void ViewerSizeChanged(object sender,SizeChangedEventArgs e)=>Update();
    private void MetricsChanged(DependencyObject sender,DependencyProperty property)=>Update();
    private double RailHeight=>Math.Max(0,Root.ActualHeight-2*Inset);
    private double Travel=>Math.Max(0,RailHeight-thumbHeight);
    private double ThumbTop=>Inset+Travel*progress;

    private void Update()
    {
        if(viewer is not {} v)return;
        bool available=v.ScrollableHeight>0.5&&list.Items.Count>1&&RailHeight>MinThumb;
        rail.Visibility=available?Visibility.Visible:Visibility.Collapsed;
        if(!available){if(dragging)EndDrag();return;}
        if(!dragging)
        {
            progress=Math.Clamp(v.VerticalOffset/v.ScrollableHeight,0,1);
            thumbHeight=Math.Min(RailHeight,Math.Max(MinThumb,RailHeight*Math.Clamp(v.ViewportHeight/v.ExtentHeight,0,1)));
        }
        Render();
    }
    private void Render()
    {
        track.Height=RailHeight;Canvas.SetLeft(track,(RailWidth-track.Width)/2);Canvas.SetTop(track,Inset);
        thumb.Width=dragging?12:9;thumb.Height=thumbHeight;
        Canvas.SetLeft(thumb,(RailWidth-thumb.Width)/2);Canvas.SetTop(thumb,ThumbTop);
    }
    private void Pressed(object sender,PointerRoutedEventArgs e)
    {
        var point=e.GetCurrentPoint(rail);
        if(!Available||pointerId.HasValue||!point.Properties.IsLeftButtonPressed)return;
        if(!rail.CapturePointer(e.Pointer))return;
        pointerId=e.Pointer.PointerId;e.Handled=true;BeginDrag(point.Position.Y);
    }
    private void Moved(object sender,PointerRoutedEventArgs e)
    {
        if(pointerId!=e.Pointer.PointerId)return;
        e.Handled=true;Seek(e.GetCurrentPoint(rail).Position.Y);
    }
    private void Released(object sender,PointerRoutedEventArgs e)
    {
        if(pointerId!=e.Pointer.PointerId)return;
        e.Handled=true;Seek(e.GetCurrentPoint(rail).Position.Y);EndDrag();rail.ReleasePointerCapture(e.Pointer);
    }
    internal void BeginDrag(double y)
    {
        if(!Available)return;
        grabOffset=y>=ThumbTop&&y<=ThumbTop+thumbHeight?y-ThumbTop:thumbHeight/2;
        dragging=true;Seek(y);
    }
    internal void EndDrag()
    {
        pointerId=null;dragging=false;preview.Visibility=Visibility.Collapsed;Update();
    }
    internal void Seek(double y)
    {
        if(!dragging||viewer is not {} v||Travel<=0)return;
        progress=Math.Clamp((y-Inset-grabOffset)/Travel,0,1);
        v.ChangeView(null,progress*v.ScrollableHeight,null,true);
        previewText.Text=PositionLabel(progress,list.Items.Count);
        preview.Margin=new Thickness(0,Math.Clamp(y-PreviewHeight/2,0,Math.Max(0,Root.ActualHeight-PreviewHeight)),RailWidth+6,0);
        preview.Visibility=Visibility.Visible;Render();
    }
    internal static string PositionLabel(double fraction,int count)
    {
        if(count<=0)return "";
        int index=(int)Math.Round(Math.Clamp(fraction,0,1)*(count-1),MidpointRounding.ToEven);
        return $"{index+1}/{count}";
    }
}
