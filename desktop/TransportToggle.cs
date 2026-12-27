using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using Windows.Foundation;
using Windows.System;

namespace LocalMusic.Desktop;

/// <summary>Native Button input/accessibility with deterministic transport visuals.
/// The native default button state storyboards must not overwrite our selected
/// colors on pointer exit, release or focus changes.</summary>
internal sealed class TransportToggle : Button
{
    private readonly bool repeat;
    private readonly FontIcon? shuffleIcon;
    private readonly Path? repeatIcon;
    private readonly TextBlock? one;
    private bool hovered,pressed;
    private int mode=-1;
    private readonly ToolTip modeTip=new();
    public int Mode=>mode;
    public bool PointerOver=>hovered;
    public bool Pressed=>pressed;
    private static readonly ControlTemplate TemplateValue=(ControlTemplate)XamlReader.Load("""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button">
  <Border Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
          BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="{TemplateBinding CornerRadius}">
    <ContentPresenter Content="{TemplateBinding Content}" HorizontalAlignment="Center"
                      VerticalAlignment="Center" Foreground="{TemplateBinding Foreground}"/>
  </Border>
</ControlTemplate>
""");
    public TransportToggle(bool repeat)
    {
        this.repeat=repeat;
        Width=42;Height=38;Padding=new Thickness(0);CornerRadius=new CornerRadius(9);BorderThickness=new Thickness(1);
        HorizontalContentAlignment=HorizontalAlignment.Center;VerticalContentAlignment=VerticalAlignment.Center;
        Template=TemplateValue;
        UseSystemFocusVisuals=true;FocusVisualPrimaryBrush=Theme.Blue;FocusVisualSecondaryBrush=Theme.Surface;
        FocusVisualPrimaryThickness=new Thickness(2);FocusVisualSecondaryThickness=new Thickness(1);
        FocusVisualMargin=new Thickness(2);
        if(repeat)
        {
            var canvas=new Canvas{Width=24,Height=24};
            var geometry=new PathGeometry();
            var top=new PathFigure{StartPoint=new Point(4,11)};
            top.Segments.Add(new LineSegment{Point=new Point(4,8)});
            top.Segments.Add(new QuadraticBezierSegment{Point1=new Point(4,5),Point2=new Point(7,5)});
            top.Segments.Add(new LineSegment{Point=new Point(20,5)});
            geometry.Figures.Add(top);
            var arrow1=new PathFigure{StartPoint=new Point(17,2)};
            arrow1.Segments.Add(new LineSegment{Point=new Point(20,5)});
            arrow1.Segments.Add(new LineSegment{Point=new Point(17,8)});
            geometry.Figures.Add(arrow1);
            var bottom=new PathFigure{StartPoint=new Point(20,13)};
            bottom.Segments.Add(new LineSegment{Point=new Point(20,16)});
            bottom.Segments.Add(new QuadraticBezierSegment{Point1=new Point(20,19),Point2=new Point(17,19)});
            bottom.Segments.Add(new LineSegment{Point=new Point(4,19)});
            geometry.Figures.Add(bottom);
            var arrow2=new PathFigure{StartPoint=new Point(7,16)};
            arrow2.Segments.Add(new LineSegment{Point=new Point(4,19)});
            arrow2.Segments.Add(new LineSegment{Point=new Point(7,22)});
            geometry.Figures.Add(arrow2);
            repeatIcon=new Path{Data=geometry,StrokeThickness=1.65,StrokeLineJoin=PenLineJoin.Round,
                StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round};
            canvas.Children.Add(repeatIcon);
            one=Theme.Text("1",10,Theme.Ink,true);one.TextAlignment=TextAlignment.Center;
            one.Width=10;one.Height=14;Canvas.SetLeft(one,7);Canvas.SetTop(one,5.5);
            canvas.Children.Add(one);Content=canvas;
        }
        else
        {
            shuffleIcon=new FontIcon{Glyph="\uE8B1",FontFamily=new FontFamily("Segoe Fluent Icons"),FontSize=17};
            Content=shuffleIcon;
        }
        PointerEntered+=(_,_)=>{hovered=true;Render();};
        PointerExited+=(_,_)=>{hovered=false;pressed=false;Render();};
        AddHandler(PointerPressedEvent,new PointerEventHandler((_,_)=>{pressed=true;Render();}),true);
        AddHandler(PointerReleasedEvent,new PointerEventHandler((_,_)=>{pressed=false;Render();}),true);
        PointerCaptureLost+=(_,_)=>{pressed=false;Render();};
        PointerCanceled+=(_,_)=>{pressed=false;Render();};
        AddHandler(KeyDownEvent,new KeyEventHandler((_,e)=>{if(e.Key is VirtualKey.Space or VirtualKey.Enter){pressed=true;Render();}}),true);
        AddHandler(KeyUpEvent,new KeyEventHandler((_,e)=>{if(e.Key is VirtualKey.Space or VirtualKey.Enter){pressed=false;Render();}}),true);
        LostFocus+=(_,_)=>{pressed=false;Render();};
        IsEnabledChanged+=(_,_)=>Render();
        ToolTipService.SetToolTip(this,modeTip);
        SetMode(0);
    }
    public void SetMode(int value)
    {
        if(mode==value)return;
        mode=value;
        string name=repeat?mode switch{1=>"Repeat one",2=>"Repeat all",_=>"Repeat off"}:
            mode==0?"Shuffle off":"Shuffle on";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this,name);
        modeTip.Content=name;
        if(one is not null)one.Visibility=mode==1?Visibility.Visible:Visibility.Collapsed;
        Render();
    }
    private static readonly SolidColorBrush OnHover=new(Theme.Color("214DDB"));
    private static readonly SolidColorBrush OnPressed=new(Theme.Color("0D29A7"));
    private static readonly SolidColorBrush OffHover=new(Theme.Color("E7EDFF"));
    private static readonly SolidColorBrush OffPressed=new(Theme.Color("D3DFFF"));
    internal static SolidColorBrush StateBackground(bool selected,bool hover,bool down,bool enabled=true)=>
        !enabled?Theme.Sidebar:selected?(down?OnPressed:hover?OnHover:Theme.Blue):down?OffPressed:hover?OffHover:Theme.Surface;
    private void Render()
    {
        var selected=mode!=0;
        Background=StateBackground(selected,hovered,pressed,IsEnabled);
        BorderBrush=selected?Theme.Transparent:pressed?Theme.Blue:Theme.Divider;
        Foreground=!IsEnabled?Theme.Muted:selected?Theme.White:Theme.Ink;
        if(shuffleIcon is not null)shuffleIcon.Foreground=(Brush)Foreground;
        if(repeatIcon is not null)repeatIcon.Stroke=(Brush)Foreground;
        if(one is not null)one.Foreground=(Brush)Foreground;
    }
}
