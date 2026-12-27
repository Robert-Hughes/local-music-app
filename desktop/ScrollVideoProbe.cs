using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using WinRT;

namespace LocalMusic.Desktop;

// Opt-in, local diagnostic only. Captures this process's own window, never the
// monitor or other apps, with no audio. No capture runs during normal use.
internal sealed partial class MainWindow
{
    private bool capturingScroll;
    private async Task CaptureScrollVideo(string path)
    {
        if(capturingScroll)return;
        capturingScroll=true;
        var folder=Path.GetDirectoryName(path)!;Directory.CreateDirectory(folder);
        try
        {
            SetStatus("Recording own window for scroll test");
            var main=trackList.TransformToVisual(rootGrid).TransformPoint(new Point(0,0));
            var q=queueList.TransformToVisual(rootGrid).TransformPoint(new Point(0,0));
            var scale=rootGrid.XamlRoot.RasterizationScale;
            var rootW=rootGrid.ActualWidth;var rootH=rootGrid.ActualHeight;
            var probe=new ScrollVideoProbe(WinRT.Interop.WindowNative.GetWindowHandle(this),
                new Rect(main.X,main.Y,trackList.ActualWidth,trackList.ActualHeight),
                new Rect(q.X,q.Y,queueList.ActualWidth,queueList.ActualHeight),scale,rootW,rootH);
            var recording=probe.Record(path,TimeSpan.FromSeconds(14));
            if(Environment.GetCommandLineArgs().Contains("--scroll-capture-auto"))await ExerciseScrollCapture();
            var report=await recording;
            WriteReport(path+".json",new{placeholders=trackList.ShowsScrollingPlaceholders,report});
            SetStatus("Scroll recording complete");
        }
        catch(Exception e){WriteReport(path+".json",new{error=e.ToString()});SetStatus("Capture failed: "+e.Message);}
        finally{capturingScroll=false;}
    }
}

internal sealed partial class MainWindow
{
    private static ScrollViewer? FindScrollViewer(DependencyObject node)
    {
        if(node is ScrollViewer viewer)return viewer;
        for(int i=0;i<Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);i++)
        {
            var nested=FindScrollViewer(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node,i));
            if(nested is not null)return nested;
        }
        return null;
    }
    private async Task ExerciseScrollCapture()
    {
        // Native scrolling API against the actual controls, not simulated desktop
        // mouse input. Repeatable sustained motion alongside the real CUA wheel.
        var t=FindScrollViewer(trackList);var q=FindScrollViewer(queueList);
        if(t is null||q is null)return;
        await Task.Delay(500);
        var clock=Stopwatch.StartNew();
        while(clock.Elapsed.TotalSeconds<11)
        {
            double time=clock.Elapsed.TotalSeconds;
            double fraction=(1-Math.Cos(time*Math.PI/2.4))/2;
            t.ChangeView(null,fraction*t.ScrollableHeight,null,true);
            q.ChangeView(null,(1-fraction)*q.ScrollableHeight,null,true);
            await Task.Delay(16);
        }
    }
}

internal sealed class ScrollVideoProbe(nint hwnd,Rect main,Rect queue,double scale,double rootWidth,double rootHeight)
{
    private sealed record Frame(byte[] Pixels,double Ms,double MainGrey,double QueueGrey,ulong MainHash,ulong QueueHash);
    private readonly List<Frame> frames=[];
    private readonly Stopwatch clock=new();
    private int busy;
    private int dropped;
    private int width,height;
    private string? error;
    private double lastMs=-1000;

    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(nint adapter,int kind,nint software,uint flags,nint levels,uint count,uint sdk,out nint device,out uint level,out nint context);
    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint device,out nint result);
    [DllImport("combase.dll")] private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string source,uint length,out nint value);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(nint value);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(nint cls,ref Guid iid,out nint result);
    private static IDirect3DDevice CreateDevice()
    {
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(0,1,0,0x20,0,0,7,out var native,out _,out var context));
        nint dxgi=0,inspect=0;
        try
        {
            var iid=new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(native,in iid,out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi,out inspect));
            return MarshalInterface<IDirect3DDevice>.FromAbi(inspect)!;
        }
        finally{if(inspect!=0)Marshal.Release(inspect);if(dxgi!=0)Marshal.Release(dxgi);if(context!=0)Marshal.Release(context);Marshal.Release(native);}
    }
    private static unsafe GraphicsCaptureItem CaptureOwnWindow(nint window)
    {
        const string cls="Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(cls,(uint)cls.Length,out var name));
        nint factory=0,item=0;
        try
        {
            var interop=new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name,ref interop,out factory));
            var iid=new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            var vtable=*(nint**)factory;
            var create=(delegate* unmanaged[Stdcall]<nint,nint,Guid*,nint*,int>)vtable[3];
            Marshal.ThrowExceptionForHR(create(factory,window,&iid,&item));
            return MarshalInterface<GraphicsCaptureItem>.FromAbi(item)!;
        }
        finally{if(item!=0)Marshal.Release(item);if(factory!=0)Marshal.Release(factory);WindowsDeleteString(name);}
    }

    public async Task<object> Record(string path,TimeSpan duration)
    {
        if(!GraphicsCaptureSession.IsSupported())throw new NotSupportedException("Windows Graphics Capture not supported.");
        var item=CaptureOwnWindow(hwnd);
        using var device=CreateDevice();
        using var pool=Direct3D11CaptureFramePool.CreateFreeThreaded(device,DirectXPixelFormat.B8G8R8A8UIntNormalized,2,item.Size);
        using var session=pool.CreateCaptureSession(item);session.IsCursorCaptureEnabled=false;
        pool.FrameArrived+=OnFrame;
        clock.Start();session.StartCapture();
        await Task.Delay(duration);
        pool.FrameArrived-=OnFrame;
        session.Dispose();
        // Let an active copy finish before handing the owned byte arrays to the encoder.
        for(int i=0;i<100&&Volatile.Read(ref busy)!=0;i++)await Task.Delay(20);
        Frame[] captured;lock(frames)captured=frames.ToArray();
        if(captured.Length==0)throw new InvalidOperationException("No window frames captured: "+error);
        string? videoError=null;
        try{await EncodeAvi(path,captured);}catch(Exception e){videoError=e.ToString();}
        var diffs=captured.Zip(captured.Skip(1),(a,b)=>new{dt=b.Ms-a.Ms,main=a.MainHash!=b.MainHash,queue=a.QueueHash!=b.QueueHash}).ToArray();
        return new{frameCount=captured.Length,dropped,width,height,seconds=(captured[^1].Ms-captured[0].Ms)/1000,
            changingMain=diffs.Count(x=>x.main),changingQueue=diffs.Count(x=>x.queue),
            mainGreyMax=captured.Max(x=>x.MainGrey),queueGreyMax=captured.Max(x=>x.QueueGrey),
            mainGreyFrames=captured.Count(x=>x.MainGrey>.16),queueGreyFrames=captured.Count(x=>x.QueueGrey>.16),
            mainGreyChangingFrames=captured.Skip(1).Zip(diffs,(f,d)=>f.MainGrey>.16&&d.main).Count(x=>x),
            queueGreyChangingFrames=captured.Skip(1).Zip(diffs,(f,d)=>f.QueueGrey>.16&&d.queue).Count(x=>x),
            maxGapMs=diffs.Length>0?diffs.Max(x=>x.dt):0,
            error,videoError,videoProduced=videoError is null,frames=captured.Select(x=>new{x.Ms,x.MainGrey,x.QueueGrey,x.MainHash,x.QueueHash})};
    }
    private async void OnFrame(Direct3D11CaptureFramePool sender,object args)
    {
        if(Interlocked.Exchange(ref busy,1)!=0){Interlocked.Increment(ref dropped);return;}
        try
        {
            using var frame=sender.TryGetNextFrame();if(frame is null)return;
            double ms=clock.Elapsed.TotalMilliseconds;
            if(ms-lastMs<27)return; // ~30 fps maximum, still retain actual captured temporal samples.
            using var bitmap=await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface,BitmapAlphaMode.Premultiplied);
            int w=bitmap.PixelWidth,h=bitmap.PixelHeight;
            var storage=new Windows.Storage.Streams.Buffer((uint)(w*h*4));bitmap.CopyToBuffer(storage);
            byte[] source=new byte[w*h*4];
            using(var stream=storage.AsStream())stream.ReadExactly(source);
            var a=Measure(source,w,h,main);var b=Measure(source,w,h,queue);
            // Video downsample keeps temporal evidence and readable colors while
            // limiting the diagnostic to ~200 MiB; metrics use native pixels.
            int dw=(w/2)&~1,dh=(h/2)&~1;
            if(width==0){width=dw;height=dh;}if(dw!=width||dh!=height)return;
            var pixels=new byte[dw*dh*4];
            for(int y=0;y<dh;y++)for(int x=0;x<dw;x++)
                Buffer.BlockCopy(source,((y*2)*w+x*2)*4,pixels,(y*dw+x)*4,4);
            lock(frames){if(frames.Count>=320)return;frames.Add(new Frame(pixels,ms,a.grey,b.grey,a.hash,b.hash));lastMs=ms;}
        }
        catch(Exception e){error=e.Message;}
        finally{Volatile.Write(ref busy,0);}
    }
    private (double grey,ulong hash) Measure(byte[] src,int w,int h,Rect region)
    {
        // Titles/art occupy the left half. Use a central/right band of the
        // viewport and exclude scrollbar, edges and the pictured album covers.
        double ox=Math.Max(0,(w-rootWidth*scale)/2),oy=Math.Max(0,h-rootHeight*scale);
        int x0=Math.Clamp((int)(ox+(region.X+region.Width*.42)*scale),0,w-1);
        int x1=Math.Clamp((int)(ox+(region.X+region.Width*.90)*scale),x0+1,w);
        int y0=Math.Clamp((int)(oy+(region.Y+8)*scale),0,h-1);
        int y1=Math.Clamp((int)(oy+(region.Y+region.Height-8)*scale),y0+1,h);
        int neutral=0,total=0;ulong hash=1469598103934665603UL;
        for(int y=y0;y<y1;y+=3)for(int x=x0;x<x1;x+=3)
        {
            int i=(y*w+x)*4;int blue=src[i],green=src[i+1],red=src[i+2];
            if(Math.Max(red,Math.Max(green,blue))-Math.Min(red,Math.Min(green,blue))<=5&&red>=70&&red<=245)neutral++;
            total++;hash=(hash^(uint)(red<<16|green<<8|blue))*1099511628211UL;
        }
        return (total>0?(double)neutral/total:0,hash);
    }
    private async Task EncodeAvi(string path,Frame[] taken)
    {
        // Motion-JPEG AVI, no external codec/installer. Every measured window
        // frame is encoded and repeated to preserve elapsed time at 30fps.
        // Use a .avi path; this is a genuine video, rather than a screenshot montage.
        var images=new List<byte[]>();
        foreach(var frame in taken)
        {
            using var memory=new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId,memory);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore,(uint)width,(uint)height,96,96,frame.Pixels);
            await encoder.FlushAsync();
            byte[] compressed=new byte[memory.Size];memory.Seek(0);
            using(var input=memory.AsStream())input.ReadExactly(compressed);
            images.Add(compressed);
        }
        const int fps=30;
        int count=Math.Max(1,(int)Math.Ceiling((taken[^1].Ms-taken[0].Ms)*fps/1000)+1);
        var map=new int[count];int current=0;
        for(int i=0;i<count;i++)
        {
            while(current+1<taken.Length&&taken[current+1].Ms<=taken[0].Ms+i*1000d/fps)current++;
            map[i]=current;
        }
        using var stream=new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.Read);
        using var w=new BinaryWriter(stream);
        void C(string four)=>w.Write(System.Text.Encoding.ASCII.GetBytes(four));
        void U(int n)=>w.Write((uint)n);
        long Start(string four){C(four);long p=stream.Position;U(0);return p;}
        void End(long size){long end=stream.Position;stream.Position=size;U((int)(end-size-4));stream.Position=end;if((end-size-4)%2!=0)w.Write((byte)0);}
        var riff=Start("RIFF");C("AVI ");
        var hdrl=Start("LIST");C("hdrl");
        var avih=Start("avih");
        U(1000000/fps);U(images.Max(x=>x.Length)*fps);U(0);U(0x10);U(count);U(0);U(1);
        U(images.Max(x=>x.Length));U(width);U(height);for(int j=0;j<4;j++)U(0);End(avih);
        var strl=Start("LIST");C("strl");
        var strh=Start("strh");C("vids");C("MJPG");U(0);w.Write((ushort)0);w.Write((ushort)0);
        U(0);U(1);U(fps);U(0);U(count);U(images.Max(x=>x.Length));U(-1);U(0);
        w.Write((short)0);w.Write((short)0);w.Write((short)width);w.Write((short)height);End(strh);
        var strf=Start("strf");U(40);U(width);U(height);w.Write((ushort)1);w.Write((ushort)24);C("MJPG");
        U(width*height*3);U(0);U(0);U(0);U(0);End(strf);End(strl);End(hdrl);
        var movi=Start("LIST");long origin=stream.Position;C("movi");
        var offsets=new List<(int Offset,int Length)>();
        foreach(int index in map)
        {
            int offset=(int)(stream.Position-origin);var frame=images[index];var chunk=Start("00dc");w.Write(frame);End(chunk);
            offsets.Add((offset,frame.Length));
        }
        End(movi);var idx=Start("idx1");
        foreach(var x in offsets){C("00dc");U(0x10);U(x.Offset);U(x.Length);}
        End(idx);End(riff);
    }
}
