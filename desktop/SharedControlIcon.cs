using System.Globalization;
using System.Reflection;
using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace LocalMusic.Desktop;

// Both clients consume the exact same Android VectorDrawable source. These
// monochrome path assets use a deliberately small common vector dialect:
// 24-unit viewport, filled and/or stroked paths, round caps and joins.
// Windows renders them with native WinUI geometry at the actual DPI.
internal sealed class SharedControlIcon : Grid
{
    private static readonly XNamespace Android="http://schemas.android.com/apk/res/android";
    private static readonly Dictionary<string,XElement> cache=new();
    private readonly List<(Path Path,bool Fill,bool Stroke)> paths=new();
    public string IconName { get; }
    public static bool IsShared(string name)=>name is "play" or "pause" or "previous" or "next" or "shuffle" or "repeat" or "repeat_one";

    public SharedControlIcon(string name,double size,Brush foreground)
    {
        if(!IsShared(name))throw new ArgumentException("Unknown control icon",nameof(name));
        IconName=name;
        Width=size;Height=size;
        if(!cache.TryGetValue(name,out var root))
        {
            using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream($"ControlIcons.ic_{name}.xml")
                ??throw new InvalidOperationException($"Missing shared control icon: {name}");
            root=XDocument.Load(stream).Root??throw new InvalidOperationException("Empty icon");
            cache[name]=root;
        }
        double Number(XElement e,string key)=>double.Parse((string?)e.Attribute(Android+key)??"0",CultureInfo.InvariantCulture);
        var canvas=new Canvas{Width=Number(root,"viewportWidth"),Height=Number(root,"viewportHeight")};
        if(canvas.Width!=24||canvas.Height!=24)throw new InvalidOperationException("Unexpected shared icon viewport");
        foreach(var element in root.Elements())
        {
            if(element.Name.LocalName!="path")throw new InvalidOperationException("Unsupported shared icon element");
            var pathData=(string?)element.Attribute(Android+"pathData")??throw new InvalidOperationException("Missing icon path");
            var path=(Path)XamlReader.Load($"<Path xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Data=\"{System.Security.SecurityElement.Escape(pathData)}\" />");
            var fill=(string?)element.Attribute(Android+"fillColor");
            var stroke=(string?)element.Attribute(Android+"strokeColor");
            if(fill is not null and not "#FFFFFFFF" and not "#00000000"||stroke is not null and not "#FFFFFFFF")
                throw new InvalidOperationException("Shared control icons must use monochrome white or transparent");
            if(stroke is not null)
            {
                path.StrokeThickness=Number(element,"strokeWidth");
                path.StrokeLineJoin=(string?)element.Attribute(Android+"strokeLineJoin")=="round"?PenLineJoin.Round:PenLineJoin.Miter;
                var cap=(string?)element.Attribute(Android+"strokeLineCap")=="round"?PenLineCap.Round:PenLineCap.Flat;
                path.StrokeStartLineCap=cap;path.StrokeEndLineCap=cap;
            }
            paths.Add((path,fill=="#FFFFFFFF",stroke=="#FFFFFFFF"));
            canvas.Children.Add(path);
        }
        Children.Add(new Viewbox{Child=canvas,Stretch=Stretch.Uniform});
        Tint(foreground);
        IsHitTestVisible=false;
    }
    public void Tint(Brush brush)
    {
        foreach(var p in paths){if(p.Fill)p.Path.Fill=brush;if(p.Stroke)p.Path.Stroke=brush;}
    }
}
