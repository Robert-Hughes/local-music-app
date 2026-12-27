using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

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
    public string ActiveMark { get; set; } = "";
    private ImageSource? art;
    public ImageSource? Art {get=>art;set{art=value;PropertyChanged?.Invoke(this,new(nameof(Art)));}}
    public bool ArtRequested {get;set;}
    public TrackRow(Track track,int index,int memberIndex){Track=track;Index=index;MemberIndex=memberIndex;}
    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed class ArtCache
{
    private readonly Dictionary<string,ImageSource?> cache=new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> lru=new();
    private readonly Dictionary<string,string[]> coverNames=new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim throttle=new(4,4);
    private readonly Dictionary<string,Task<ImageSource?>> inFlight=new(StringComparer.OrdinalIgnoreCase);
    private string? root;
    public void SetRoot(string? value)
    {
        if(value==root)return;
        root=value;cache.Clear();lru.Clear();coverNames.Clear();
    }

    public async Task<ImageSource?> TrackArt(Track track)
    {
        var key=track.Uri;
        if(cache.TryGetValue(key,out var result))return result;
        if(inFlight.TryGetValue(key,out var pending))return await pending;
        pending=ReadArt(track,root);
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

    private async Task<ImageSource?> ReadArt(Track track,string? expectedRoot)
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
                using var thumb=await file.GetThumbnailAsync(ThumbnailMode.MusicView,192,ThumbnailOptions.UseCurrentScale);
                if(thumb is not null&&thumb.Type==ThumbnailType.Image)
                {
                    var bmp=new BitmapImage{DecodePixelWidth=160};
                    await bmp.SetSourceAsync(thumb);
                    return bmp;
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
                        var bitmap=await ReadFile(cover,160);if(bitmap is not null)return bitmap;
                    }catch{}
                }
            }
        }
        finally{throttle.Release();}
        return null;
    }

    public async Task<ImageSource?> Cover(PlaylistArt? art)
    {
        if(art is null||root is null||!LibraryStore.IsUnderRoot(root,art.Uri))return null;
        try{return await ReadFile(art.Uri,320);}catch{return null;}
    }

    private static async Task<BitmapImage?> ReadFile(string path,int pixels)
    {
        var f=await StorageFile.GetFileFromPathAsync(path);
        using var s=await f.OpenReadAsync();
        var bmp=new BitmapImage{DecodePixelWidth=pixels};
        await bmp.SetSourceAsync(s);
        return bmp;
    }
}