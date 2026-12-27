using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace LocalMusic.Desktop;

internal static class Theme
{
    public static Color Color(string hex)=>Windows.UI.Color.FromArgb(255,Convert.ToByte(hex.Substring(0,2),16),Convert.ToByte(hex.Substring(2,2),16),Convert.ToByte(hex.Substring(4,2),16));
    public static readonly SolidColorBrush Paper=new(Color("FAF2E6"));
    public static readonly SolidColorBrush Sidebar=new(Color("F0E8DA"));
    public static readonly SolidColorBrush Surface=new(Color("FFFCF7"));
    public static readonly SolidColorBrush Ink=new(Color("14151A"));
    public static readonly SolidColorBrush Muted=new(Color("6D6A62"));
    public static readonly SolidColorBrush Blue=new(Color("123ACD"));
    public static readonly SolidColorBrush Divider=new(Color("E5DCCE"));
    public static readonly SolidColorBrush White=new(Colors.White);
    public static readonly SolidColorBrush Transparent=new(Colors.Transparent);

    public static TextBlock Text(string text="",double size=14,Brush? brush=null,bool bold=false)=>new()
    {
        Text=text,FontSize=size,Foreground=brush??Ink,FontWeight=bold?Microsoft.UI.Text.FontWeights.SemiBold:Microsoft.UI.Text.FontWeights.Normal,
        TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center
    };
    public static Button Button(string label, string? glyph=null,bool primary=false)
    {
        object content=label;
        if(glyph is not null)
        {
            var p=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
            p.Children.Add(SharedControlIcon.IsShared(glyph)?new SharedControlIcon(glyph,24,primary?White:Ink):new FontIcon{Glyph=glyph,FontFamily=new FontFamily("Segoe Fluent Icons"),FontSize=15,Foreground=primary?White:Ink});
            if(label.Length>0)p.Children.Add(Text(label,14,primary?White:Ink,true));
            content=p;
        }
        var button=new Button{Content=content,Background=primary?Blue:Surface,Foreground=primary?White:Ink,
            BorderBrush=primary?Transparent:Divider,BorderThickness=new Thickness(primary?0:1),CornerRadius=new CornerRadius(9),
            Padding=new Thickness(14,9,14,9),VerticalAlignment=VerticalAlignment.Center};
        StyleButton(button,primary);return button;
    }
    // Native WinUI Button states should use our palette, not the system
    // defaults (which can wash out a cobalt primary action on hover).
    public static void StyleButton(Button button,bool primary,bool navigation=false)
    {
        var over=new SolidColorBrush(Color(primary?"214DDB":"E7EDFF"));
        var down=new SolidColorBrush(Color(primary?"0D29A7":"D3DFFF"));
        button.Resources["ButtonBackgroundPointerOver"]=over;
        button.Resources["ButtonBackgroundPressed"]=down;
        button.Resources["ButtonBorderBrushPointerOver"]=primary?Blue:Divider;
        button.Resources["ButtonBorderBrushPressed"]=Blue;
        button.Resources["ButtonForegroundPointerOver"]=primary?White:Ink;
        button.Resources["ButtonForegroundPressed"]=primary?White:Ink;
        button.Resources["ButtonBackgroundDisabled"]=Sidebar;
        button.Resources["ButtonForegroundDisabled"]=Muted;
    }
    public static Button Icon(string glyph,string tooltip,bool primary=false)
    {
        var b=Button("",glyph,primary);
        b.Width=42;b.Height=38;b.Padding=new Thickness(0);
        b.HorizontalContentAlignment=HorizontalAlignment.Center;
        ToolTipService.SetToolTip(b,tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b,tooltip);
        return b;
    }
    private static double rasterScale=1;
    public static int AssetPixels(double size)=>(int)Math.Ceiling(size*rasterScale);
    public static Image Asset(string name,double size)
    {
        var first=VectorAssets.Create(name,(int)Math.Ceiling(size*rasterScale));
        var image=new Image{Source=first,Width=size,Height=size,Stretch=Stretch.Uniform};
        image.Loaded+=(sender,args)=>
        {
            if(image.XamlRoot is null)return;
            rasterScale=image.XamlRoot.RasterizationScale;
            if(ReferenceEquals(image.Source,first))image.Source=VectorAssets.Create(name,(int)Math.Ceiling(size*rasterScale));
        };
        return image;
    }
    public static Border Card(UIElement child,double radius=12)=>new()
    {
        Background=Surface,BorderBrush=Divider,BorderThickness=new Thickness(1),
        CornerRadius=new CornerRadius(radius),Child=child
    };
    public static StackPanel Vertical(double spacing=0)=>new(){Spacing=spacing};
    public static StackPanel Horizontal(double spacing=0)=>new(){Orientation=Orientation.Horizontal,Spacing=spacing,VerticalAlignment=VerticalAlignment.Center};
    public static void Add(Grid grid,UIElement item,int row=0,int col=0,int rowSpan=1,int colSpan=1)
    {
        var element=(FrameworkElement)item;Grid.SetRow(element,row);Grid.SetColumn(element,col);Grid.SetRowSpan(element,rowSpan);Grid.SetColumnSpan(element,colSpan);grid.Children.Add(item);
    }
    public static RowDefinition AutoRow()=>new(){Height=GridLength.Auto};
    public static RowDefinition StarRow()=>new(){Height=new GridLength(1,GridUnitType.Star)};
    public static ColumnDefinition AutoCol()=>new(){Width=GridLength.Auto};
    public static ColumnDefinition StarCol()=>new(){Width=new GridLength(1,GridUnitType.Star)};
}
