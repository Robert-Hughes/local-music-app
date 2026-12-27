using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace LocalMusic.Desktop;

/// <summary>Native Button input/accessibility with deterministic transport visuals.
/// The native default button state storyboards must not overwrite our selected
/// colors on pointer exit, release or focus changes.</summary>
internal sealed class TransportToggle : Button
{
    private readonly bool repeat;
    private SharedControlIcon icon;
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
        icon=new SharedControlIcon(repeat?"repeat":"shuffle",24,Theme.Ink);Content=icon;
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
        if(repeat){var iconName=mode==1?"repeat_one":"repeat";if(icon.IconName!=iconName){icon=new SharedControlIcon(iconName,24,Theme.Ink);Content=icon;}}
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
        icon.Tint((Brush)Foreground);
    }
}
