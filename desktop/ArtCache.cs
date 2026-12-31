using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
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
    public string ActiveMark
    {
        get=>activeMark;
        set
        {
            if(activeMark==value)return;
            activeMark=value;
            PropertyChanged?.Invoke(this,new(nameof(ActiveMark)));
            PropertyChanged?.Invoke(this,new(nameof(ActiveMarkVisibility)));
            PropertyChanged?.Invoke(this,new(nameof(NumberVisibility)));
        }
    }
    public Visibility ActiveMarkVisibility => string.IsNullOrEmpty(activeMark)?Visibility.Collapsed:Visibility.Visible;
    public Visibility NumberVisibility => string.IsNullOrEmpty(activeMark)?Visibility.Visible:Visibility.Collapsed;
    private ImageSource? art;
    public ImageSource? Art {get=>art;set{art=value;PropertyChanged?.Invoke(this,new(nameof(Art)));}}
    public bool ArtLoaded {get;set;}
    public int VideoCount { get; }
    public Visibility VideoBadgeVisibility => VideoCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string VideoTooltip => VideoCount == 1 ? "1 video available" : $"{VideoCount} videos available";
    public TrackRow(Track track,int index,int memberIndex)
    {
        Track=track;Index=index;MemberIndex=memberIndex;
        VideoCount=VideoLink.Read(track).Length;
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed class ArtCache
{
    private const int MaxTrackEntries=2048;
    private const long MaxTrackBytes=24*1024*1024;
    private readonly Dictionary<(string,int,int),Cached> cache=new();
    private readonly LinkedList<(string,int,int)> lru=new();
    private long cacheBytes;
    private sealed record Cached(ImageSource? Image,LinkedListNode<(string,int,int)> Node,long Bytes);
    private sealed class Pending
    {
        public readonly CancellationTokenSource Cancel=new();
        public Task<byte[]?> Task=null!;
        public int Waiters;
    }
    private readonly ConcurrentDictionary<string,string[]> coverNames=new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim throttle=new(4,4);
    private readonly Dictionary<(string,int,int),Pending> inFlight=new();
    private string? root;
    private readonly Dictionary<(string,long,long,int),ImageSource?> coverCache=new();
    private readonly Dictionary<(string,long,long,int),Task<ImageSource?>> coverPending=new();
    private int requests,hits,started,cancelled,completed,active,maxActive;
    public sealed record Stats(int Requests,int Hits,int Started,int Cancelled,int Completed,int Active,int MaxActive,int Pending,int Entries,long Bytes);
    public Stats Diagnostics=>new(requests,hits,started,cancelled,completed,active,maxActive,inFlight.Count,cache.Count,cacheBytes);

    public void SetRoot(string? value)
    {
        if(value==root)return;
        foreach(var pending in inFlight.Values)pending.Cancel.Cancel();
        inFlight.Clear();root=value;cache.Clear();lru.Clear();cacheBytes=0;coverNames.Clear();coverCache.Clear();
    }

    public bool TryTrackArt(Track track,int size,int radius,out ImageSource? image)
    {
        if(cache.TryGetValue((track.Uri,size,radius),out var item))
        {
            lru.Remove(item.Node);lru.AddLast(item.Node);image=item.Image;hits++;return true;
        }
        image=null;return false;
    }
    public async Task<ImageSource?> TrackArt(Track track,int size,int radius,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();requests++;
        if(TryTrackArt(track,size,radius,out var cached))return cached;
        var key=(track.Uri,size,radius);
        var expectedRoot=root;
        if(!inFlight.TryGetValue(key,out var pending))
        {
            pending=new Pending();
            var workToken=pending.Cancel.Token;
            pending.Task=Task.Run(async()=>
            {
                // WinRT thumbnail retrieval, decoding, file enumeration and the
                // CPU alpha-mask loop all run off the UI dispatcher.
                await throttle.WaitAsync(workToken).ConfigureAwait(false);
                var n=Interlocked.Increment(ref active);
                int previous;
                do{previous=maxActive;if(n<=previous)break;}while(Interlocked.CompareExchange(ref maxActive,n,previous)!=previous);
                Interlocked.Increment(ref started);
                try{return await ReadArtPixels(track,expectedRoot,size,radius,workToken).ConfigureAwait(false);}
                finally{Interlocked.Decrement(ref active);throttle.Release();}
            },workToken);
            // Observe a cancelled/faulted orphan even if all recycled rows left.
            _=pending.Task.ContinueWith(t=>{_ = t.Exception;},CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            inFlight[key]=pending;
        }
        pending.Waiters++;
        try
        {
            var pixels=await pending.Task.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if(root!=expectedRoot)return null;
            if(TryTrackArt(track,size,radius,out cached))return cached;
            // Only the final small WinUI surface is created on the UI thread.
            var image=pixels is null?null:ToBitmap(pixels,size);
            var bytes=pixels?.LongLength??0;var node=lru.AddLast(key);
            cache[key]=new Cached(image,node,bytes);cacheBytes+=bytes;completed++;
            while(cache.Count>MaxTrackEntries||cacheBytes>MaxTrackBytes)
            {
                var oldest=lru.First!;cacheBytes-=cache[oldest.Value].Bytes;cache.Remove(oldest.Value);lru.RemoveFirst();
            }
            return image;
        }
        catch(OperationCanceledException){cancelled++;throw;}
        finally
        {
            if(--pending.Waiters==0)
            {
                if(inFlight.TryGetValue(key,out var current)&&ReferenceEquals(current,pending))inFlight.Remove(key);
                if(!pending.Task.IsCompleted)pending.Cancel.Cancel();
                // CancellationSource can be disposed when the worker has finished.
                _=pending.Task.ContinueWith(_=>pending.Cancel.Dispose(),CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            }
        }
    }

    private async Task<byte[]?> ReadArtPixels(Track track,string? expectedRoot,int size,int radius,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(expectedRoot is null||!LibraryStore.IsUnderRoot(expectedRoot,track.Uri))return null;
        try
        {
            var file=await StorageFile.GetFileFromPathAsync(track.Uri).AsTask(token).ConfigureAwait(false);
            using var thumb=await file.GetThumbnailAsync(ThumbnailMode.MusicView,(uint)Math.Max(192,size*3),ThumbnailOptions.None).AsTask(token).ConfigureAwait(false);
            if(thumb is not null&&thumb.Type==ThumbnailType.Image)
                return await ReadRoundedPixels(thumb,size,radius,token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){throw;}
        catch{}
        var directories=NativeCore.Call<string[]>("relative_artwork_directories",new{track=track.Path});
        foreach(var relative in directories)
        {
            token.ThrowIfCancellationRequested();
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
                token.ThrowIfCancellationRequested();
                try
                {
                    if(!LibraryStore.IsUnderRoot(expectedRoot,cover)||new FileInfo(cover).LinkTarget is not null)continue;
                    var pixels=await ReadFilePixels(cover,size,radius,token).ConfigureAwait(false);
                    if(pixels is not null)return pixels;
                }
                catch(OperationCanceledException){throw;}
                catch{}
            }
        }
        return null;
    }

    private static (string,long,long,int) Key(PlaylistArt art,int size)=>(art.Uri,art.Modified,art.Size,size);
    public bool TryCover(PlaylistArt? art,int size,out ImageSource? image)
    {
        image=null;return art is null||coverCache.TryGetValue(Key(art,size),out image);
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
    private static async Task<ImageSource?> ReadCover(string path,int size)
    {
        var radius=(int)Math.Round(size*(size<=48?6d/35:12d/102));
        var pixels=await Task.Run(()=>ReadFilePixels(path,size,radius,CancellationToken.None));
        return pixels is null?null:ToBitmap(pixels,size);
    }
    private static async Task<byte[]?> ReadFilePixels(string path,int size,int radius,CancellationToken token)
    {
        try
        {
            var f=await StorageFile.GetFileFromPathAsync(path).AsTask(token).ConfigureAwait(false);
            using var stream=await f.OpenReadAsync().AsTask(token).ConfigureAwait(false);
            return await ReadRoundedPixels(stream,size,radius,token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){throw;}
        catch{return null;}
    }

    internal static async Task<WriteableBitmap> ReadRounded(IRandomAccessStream stream,int size,int radius)
    {
        var pixels=await Task.Run(()=>ReadRoundedPixels(stream,size,radius,CancellationToken.None));
        return ToBitmap(pixels,size);
    }
    private static WriteableBitmap ToBitmap(byte[] pixels,int size)
    {
        var result=new WriteableBitmap(size,size);
        using(var output=result.PixelBuffer.AsStream())output.Write(pixels);
        result.Invalidate();return result;
    }

    // Fant downsampling, exact physical-pixel crop and premultiplied rounded
    // alpha. No XAML object or WriteableBitmap is allocated in this worker.
    private static async Task<byte[]> ReadRoundedPixels(IRandomAccessStream stream,int size,int radius,CancellationToken token)
    {
        stream.Seek(0);
        var decoder=await BitmapDecoder.CreateAsync(stream).AsTask(token).ConfigureAwait(false);
        var scale=(double)size/Math.Min(decoder.PixelWidth,decoder.PixelHeight);
        uint w=(uint)Math.Clamp(Math.Round(decoder.PixelWidth*scale),size,size*16);
        uint h=(uint)Math.Clamp(Math.Round(decoder.PixelHeight*scale),size,size*16);
        var transform=new BitmapTransform{ScaledWidth=w,ScaledHeight=h,InterpolationMode=BitmapInterpolationMode.Fant};
        using var bitmap=await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,
            transform,ExifOrientationMode.RespectExifOrientation,ColorManagementMode.ColorManageToSRgb).AsTask(token).ConfigureAwait(false);
        w=(uint)bitmap.PixelWidth;h=(uint)bitmap.PixelHeight;
        var storage=new Windows.Storage.Streams.Buffer(w*h*4);
        bitmap.CopyToBuffer(storage);
        byte[] src=new byte[w*h*4];
        using(var input=storage.AsStream())input.ReadExactly(src);
        byte[] pixels=new byte[size*size*4];
        var dx=((int)w-size)/2;var dy=((int)h-size)/2;
        radius=Math.Clamp(radius,0,size/2);
        const int samples=8;const int total=samples*samples;
        for(var y=0;y<size;y++)
        {
            token.ThrowIfCancellationRequested();
            for(var x=0;x<size;x++)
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
        }
        return pixels;
    }
}