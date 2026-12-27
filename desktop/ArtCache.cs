using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;

namespace LocalMusic.Desktop;

public sealed class TrackRow : INotifyPropertyChanged
{
    public Track Track { get; }
    public int Index { get; }
    public int MemberIndex { get; }
    public string Title => Track.Title;
    public string Subtitle => $"{Track.Artist} · {Track.Album}";
    public string Duration => Track.DisplayDuration;
    public string Number => $"{Index+1:N0}";
    private string activeMark="";
    public string ActiveMark {get=>activeMark;set{if(activeMark==value)return;activeMark=value;PropertyChanged?.Invoke(this,new(nameof(ActiveMark)));}}
    private ImageSource? art;
    public ImageSource? Art {get=>art;set{art=value;PropertyChanged?.Invoke(this,new(nameof(Art)));}}
    public bool ArtRequested {get;set;}
    public TrackRow(Track track,int index,int memberIndex){Track=track;Index=index;MemberIndex=memberIndex;}
    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed class ArtCache
{
    private readonly Dictionary<(string,int,int),ImageSource?> cache=new();
    private readonly Queue<(string,int,int)> lru=new();
    private readonly Dictionary<string,string[]> coverNames=new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim throttle=new(4,4);
    private readonly Dictionary<(string,int,int),Task<ImageSource?>> inFlight=new();
    private string? root;
    private readonly Dictionary<(string,long,long,int),ImageSource?> coverCache=new();
    private readonly Dictionary<(string,long,long,int),Task<ImageSource?>> coverPending=new();
    public void SetRoot(string? value)
    {
        if(value==root)return;
        root=value;cache.Clear();lru.Clear();coverNames.Clear();coverCache.Clear();
    }

    public async Task<ImageSource?> TrackArt(Track track,int size,int radius)
    {
        var key=(track.Uri,size,radius);
        if(cache.TryGetValue(key,out var result))return result;
        if(inFlight.TryGetValue(key,out var pending))return await pending;
        pending=ReadArt(track,root,size,radius);
        inFlight[key]=pending;
        try
        {
            var art=await pending;
            if(!cache.ContainsKey(key))
            {
                cache[key]=art;lru.Enqueue(key);
                while(lru.Count>250)cache.Remove(lru.Dequeue());
            }
            return art;
        }
        finally{inFlight.Remove(key);}
    }

    private async Task<ImageSource?> ReadArt(Track track,string? expectedRoot,int size,int radius)
    {
        await throttle.WaitAsync();
        try
        {
            if(expectedRoot is null||!LibraryStore.IsUnderRoot(expectedRoot,track.Uri))return null;
            // The Windows shell's audio-thumbnail handler returns embedded/album art.
            // Reject generic icon thumbnails; allow the matching local cover sidecar next.
            try
            {
                var file=await StorageFile.GetFileFromPathAsync(track.Uri);
                using var thumb=await file.GetThumbnailAsync(ThumbnailMode.MusicView,(uint)Math.Max(192,size*3),ThumbnailOptions.None);
                if(thumb is not null&&thumb.Type==ThumbnailType.Image)
                {
                    return await ReadRounded(thumb,size,radius);
                }
            }
            catch{}
            var directories=NativeCore.Call<string[]>("relative_artwork_directories",new{track=track.Path});
            foreach(var relative in directories)
            {
                var dir=Path.Combine(expectedRoot,relative.Replace('/',Path.DirectorySeparatorChar));
                if(!LibraryStore.IsUnderRoot(expectedRoot,dir))continue;
                if(!coverNames.TryGetValue(dir,out var covers))
                {
                    try
                    {
                        covers=Directory.EnumerateFiles(dir)
                            .Select(f=>(f,rank:NativeCore.Call<int?>("artwork_rank",new{name=Path.GetFileName(f)})))
                            .Where(pair=>pair.rank.HasValue)
                            .OrderBy(pair=>pair.rank).ThenBy(pair=>pair.f,StringComparer.Ordinal)
                            .Select(pair=>pair.f).ToArray();
                    }
                    catch{covers=[];}
                    coverNames[dir]=covers;
                }
                foreach(var cover in covers)
                {
                    try
                    {
                        if(!LibraryStore.IsUnderRoot(expectedRoot,cover)||new FileInfo(cover).LinkTarget is not null)continue;
                        var bitmap=await ReadFile(cover,size,radius);if(bitmap is not null)return bitmap;
                    }catch{}
                }
            }
        }
        finally{throttle.Release();}
        return null;
    }

    private static (string,long,long,int) Key(PlaylistArt art,int size)=>(art.Uri,art.Modified,art.Size,size);
    public bool TryCover(PlaylistArt? art,int size,out ImageSource? image)
    {
        image=null;
        return art is null||coverCache.TryGetValue(Key(art,size),out image);
    }
    public async Task<ImageSource?> Cover(PlaylistArt? art,int size)
    {
        if(art is null||root is null||!LibraryStore.IsUnderRoot(root,art.Uri))return null;
        var key=Key(art,size);
        if(coverCache.TryGetValue(key,out var cached))return cached;
        if(coverPending.TryGetValue(key,out var pending))return await pending;
        pending=ReadCover(art.Uri,size);coverPending[key]=pending;
        try
        {
            var result=await pending;coverCache[key]=result;
            if(coverCache.Count>128)coverCache.Remove(coverCache.Keys.First());
            return result;
        }
        finally{coverPending.Remove(key);}
    }
    private static Task<ImageSource?> ReadCover(string path,int size)=>
        ReadFile(path,size,(int)Math.Round(size*(size<=48?6d/35:12d/102)));

    private static async Task<ImageSource?> ReadFile(string path,int size,int radius)
    {
        try
        {
            var f=await StorageFile.GetFileFromPathAsync(path);
            using var stream=await f.OpenReadAsync();
            return await ReadRounded(stream,size,radius);
        }
        catch{return null;}
    }

    // Both embedded/sidecar album art and playlist art take this route: decode
    // once at actual target pixels with Fant filtering then antialias a rounded
    // alpha mask explicitly. This avoids another compositor downscale or hard
    // aliased clipping against a native Border.
    internal static async Task<WriteableBitmap> ReadRounded(IRandomAccessStream stream,int size,int radius)
    {
        stream.Seek(0);
        var decoder=await BitmapDecoder.CreateAsync(stream);
        var scale=(double)size/Math.Min(decoder.PixelWidth,decoder.PixelHeight);
        uint w=(uint)Math.Clamp(Math.Round(decoder.PixelWidth*scale),size,size*16);
        uint h=(uint)Math.Clamp(Math.Round(decoder.PixelHeight*scale),size,size*16);
        var transform=new BitmapTransform {ScaledWidth=w,ScaledHeight=h,InterpolationMode=BitmapInterpolationMode.Fant};
        using var bitmap=await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,
            transform,ExifOrientationMode.RespectExifOrientation,ColorManagementMode.ColorManageToSRgb);
        // EXIF rotation may swap the dimensions. Crop from the decoded center.
        w=(uint)bitmap.PixelWidth;h=(uint)bitmap.PixelHeight;
        var native=new WriteableBitmap((int)w,(int)h);
        bitmap.CopyToBuffer(native.PixelBuffer);
        byte[] src=new byte[w*h*4];
        using(var input=native.PixelBuffer.AsStream())input.ReadExactly(src);
        byte[] pixels=new byte[size*size*4];
        var dx=((int)w-size)/2;var dy=((int)h-size)/2;
        radius=Math.Clamp(radius,0,size/2);
        const int samples=8;const int total=samples*samples;
        for(var y=0;y<size;y++)for(var x=0;x<size;x++)
        {
            var i=(y*size+x)*4;
            var j=((y+dy)*(int)w+x+dx)*4;
            int covered=total;
            if(radius>0&&(x<radius||x>=size-radius)&&(y<radius||y>=size-radius))
            {
                covered=0;
                for(var v=0;v<samples;v++)for(var u=0;u<samples;u++)
                {
                    var sx=x+(u+.5)/samples;var sy=y+(v+.5)/samples;
                    double cx=sx-Math.Clamp(sx,radius,size-radius),cy=sy-Math.Clamp(sy,radius,size-radius);
                    if(cx*cx+cy*cy<=radius*radius)covered++;
                }
            }
            for(var channel=0;channel<4;channel++)
                pixels[i+channel]=(byte)((src[j+channel]*covered+total/2)/total);
        }
        var result=new WriteableBitmap(size,size);
        using(var output=result.PixelBuffer.AsStream())output.Write(pixels);
        result.Invalidate();return result;
    }
}