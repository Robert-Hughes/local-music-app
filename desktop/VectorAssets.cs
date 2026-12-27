using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

namespace LocalMusic.Desktop;

// Rasterise the canonical SVG geometry with explicit subpixel coverage. The
// bitmap is generated at the actual monitor scale, not rescaled from a tiny icon.
internal static class VectorAssets
{
    private const int Samples=6;
    private static readonly Dictionary<(string,int),WriteableBitmap> cache=new();
    private static readonly (double x,double y)[] logo=
        [(15,49),(33,49),(45,22),(58,57),(69,35),(80,49),(93,49),(93,60),(74,60),(70,53),(56,85),(43,49),(39,60),(15,60)];
    private static readonly (double x,double y)[] wave=
        [(63,340),(194,340),(220,294),(242,376),(263,330),(276,340),(380,340)];
    private static bool InRound(double x,double y,double left,double top,double w,double h,double r)
    {
        if(x<left||x>left+w||y<top||y>top+h)return false;
        var dx=x-Math.Clamp(x,left+r,left+w-r);
        var dy=y-Math.Clamp(y,top+r,top+h-r);
        return dx*dx+dy*dy<=r*r;
    }
    private static bool InPolygon(double x,double y,(double x,double y)[] vertices)
    {
        bool inside=false;
        for(int i=0,j=vertices.Length-1;i<vertices.Length;j=i++)
        {
            var a=vertices[i];var b=vertices[j];
            if((a.y>y)!=(b.y>y)&&x<(b.x-a.x)*(y-a.y)/(b.y-a.y)+a.x)inside=!inside;
        }
        return inside;
    }
    private static double WaveDistanceSquared(double x,double y)
    {
        double result=double.PositiveInfinity;
        for(int i=1;i<wave.Length;i++)
        {
            var a=wave[i-1];var b=wave[i];
            var dx=b.x-a.x;var dy=b.y-a.y;
            var t=Math.Clamp(((x-a.x)*dx+(y-a.y)*dy)/(dx*dx+dy*dy),0,1);
            var ex=x-a.x-dx*t;var ey=y-a.y-dy*t;
            result=Math.Min(result,ex*ex+ey*ey);
        }
        return result;
    }
    private static uint Colour(string name,double x,double y)
    {
        if(name=="Library")
        {
            if(!InRound(x,y,0,0,440,440,82))return 0;
            var a=x-252.167;var b=y-85.2;
            bool white=InRound(x,y,83.5,82,70.333,232,18)||InRound(x,y,169.833,82,70.333,232,18)||
                InRound(a*.965925826-b*.258819045,a*.258819045+b*.965925826,0,0,70.333,232,18);
            var d=WaveDistanceSquared(x,y);
            if(d<=110.25)white=true;else if(d<=289)white=false;
            return white?0xFFFFFFFF:0xFF0D29BE;
        }
        if(!InRound(x,y,0,0,108,108,22))return 0;
        if(name=="LocalMusic")return InPolygon((x-9.72)/.82,(y-9.72)/.82,logo)?0xFFFAF2E6:0xFF123ACD;
        var radius=Math.Sqrt((x-54)*(x-54)+(y-54)*(y-54));
        if(radius>40)return 0xFFE9E0D2;
        bool cream=(radius<=11&&radius>3)||Math.Abs(radius-29)<=.75||Math.Abs(radius-19)<=.7;
        return cream?0xFFFAF2E6:0xFF123ACD;
    }
    public static WriteableBitmap Create(string name,int size)
    {
        size=Math.Clamp(size,1,512);
        if(cache.TryGetValue((name,size),out var existing))return existing;
        var sourceSize=name=="Library"?440d:108d;
        var scale=sourceSize/size;
        byte[] pixels=new byte[size*size*4];
        int n=Samples*Samples;
        for(int y=0;y<size;y++)for(int x=0;x<size;x++)
        {
            int b=0,g=0,r=0,a=0;
            for(int v=0;v<Samples;v++)for(int u=0;u<Samples;u++)
            {
                var colour=Colour(name,(x+(u+.5)/Samples)*scale,(y+(v+.5)/Samples)*scale);
                b+=(int)(colour&255);g+=(int)((colour>>8)&255);r+=(int)((colour>>16)&255);a+=(int)(colour>>24);
            }
            var i=(y*size+x)*4;
            pixels[i]=(byte)((b+n/2)/n);pixels[i+1]=(byte)((g+n/2)/n);pixels[i+2]=(byte)((r+n/2)/n);pixels[i+3]=(byte)((a+n/2)/n);
        }
        var bitmap=new WriteableBitmap(size,size);
        using(var stream=bitmap.PixelBuffer.AsStream())stream.Write(pixels);
        bitmap.Invalidate();
        cache[(name,size)]=bitmap;
        return bitmap;
    }
}