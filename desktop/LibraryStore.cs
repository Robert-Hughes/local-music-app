using System.Text.Json;
using Windows.Storage;

namespace LocalMusic.Desktop;

internal sealed class LibraryStore
{
    private record FileEntry(string Path, string FullPath, long Modified, long Size);
    public record MetadataCache(long Modified, long Size, Metadata Metadata, int ReaderVersion = 0);
    private const int Mp4ReaderVersion = 1;
    private const int OpusReaderVersion = 1;
    private const int Mp3ReaderVersion = 1;
    private record MetadataCacheFile(string Root, Dictionary<string, MetadataCache> Entries);
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".flac", ".mp3", ".m4a", ".aac", ".wav", ".ogg", ".opus", ".alac" };
    private readonly AppState state;
    public LibraryStore(AppState state) => this.state = state;
    public static string CanonicalRoot(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    public static bool IsUnderRoot(string root, string path)
    {
        var rel = Path.GetRelativePath(root, Path.GetFullPath(path));
        return !Path.IsPathRooted(rel) && rel != ".." && !rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public Snapshot? Cached(string root)
    {
        try
        {
            var bytes = state.ReadBytes("library-snapshot.bin");
            if (bytes is null) return null;
            return NativeCore.Call<Snapshot>("snapshot_decode", new { root, data = Convert.ToBase64String(bytes) });
        }
        catch { return null; }
    }

    public Task<Snapshot> ScanAsync(string root, Action<string> progress, CancellationToken ct) =>
        Task.Run(async () =>
        {
            root = CanonicalRoot(root);
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException("The selected music folder is unavailable.");
            var files = new List<FileEntry>();
            var errors = new List<string>();
            Enumerate(root, root, files, errors, ct);
            var old = state.Read<MetadataCacheFile>("metadata.json");
            var cache = old?.Root == root ? old.Entries : new Dictionary<string, MetadataCache>(StringComparer.Ordinal);
            var fresh = new Dictionary<string, MetadataCache>(StringComparer.Ordinal);
            var tracks = new List<Track>();
            var audio = files.Where(f => AudioExtensions.Contains(Path.GetExtension(f.Path))).ToArray();
            int n = 0;
            foreach (var f in audio)
            {
                ct.ThrowIfCancellationRequested();
                Metadata metadata;
                bool mp4 = IsMp4(f.Path);
                bool opus = f.Path.EndsWith(".opus", StringComparison.OrdinalIgnoreCase);
                int readerVersion = mp4 ? Mp4ReaderVersion : opus ? OpusReaderVersion : IsMp3(f.Path) ? Mp3ReaderVersion : 0;
                try
                {
                    if (cache.TryGetValue(f.Path, out var existing) && existing.Size == f.Size && existing.Modified == f.Modified && existing.ReaderVersion == readerVersion)
                        metadata = existing.Metadata;
                    else if (opus || f.Path.EndsWith(".flac", StringComparison.OrdinalIgnoreCase))
                    {
                        using var stream = File.OpenRead(f.FullPath);
                        metadata = opus ? NativeCore.ReadOpus(stream) : NativeCore.ReadFlac(stream);
                    }
                    else metadata = await BasicMetadata(f.FullPath);
                    fresh[f.Path] = new(f.Modified, f.Size, metadata, readerVersion);
                }
                catch
                {
                    errors.Add($"{f.Path}: metadata unavailable");
                    metadata = new(new Dictionary<string,List<string>>(),0);
                }
                tracks.Add(new(f.Path, f.FullPath, metadata.Tags, metadata.DurationMs));
                n++;
                if (n == audio.Length || n % 20 == 0) progress($"Reading music - {n:N0} / {audio.Length:N0}");
            }
            // Shared matcher stores member indexes into this array.
            var sorted = tracks.OrderBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ToArray();
            var sidecars = files.Where(f => NativeCore.Call<bool>("is_image",new { path=f.Path }))
                .Select(f => new PlaylistArt(f.Path,f.FullPath,f.Modified,f.Size)).ToArray();
            var lists = new List<Playlist>();
            foreach (var f in files.Where(f => f.Path.EndsWith(".m3u",StringComparison.OrdinalIgnoreCase) || f.Path.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase)))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var content = File.ReadAllText(f.FullPath);
                    var playlist = NativeCore.Call<Playlist>("playlist_paths",new
                    {
                        name=Path.GetFileNameWithoutExtension(f.Path), location=f.Path, content, paths=sorted.Select(t=>t.Path)
                    });
                    var i = NativeCore.Call<int?>("playlist_art",new { path=f.Path,candidates=sidecars });
                    var mono = NativeCore.Call<int?>("playlist_mono_art",new { path=f.Path,candidates=sidecars });
                    lists.Add(playlist with { Artwork = i.HasValue ? sidecars[i.Value] : null, MonoArtwork = mono.HasValue ? sidecars[mono.Value] : null });
                }
                catch { errors.Add($"{f.Path}: unreadable playlist");}
            }
            lists.Sort((a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Name,b.Name));
            foreach (var list in NativeCore.Call<Playlist[]>("generated",new { tracks=sorted }))
                if (!lists.Any(l=>l.Name.Equals(list.Name,StringComparison.OrdinalIgnoreCase))) lists.Add(list);
            int[] order=NativeCore.Call<int[]>("order_lists",new { names=lists.Select(l=>l.Name) });
            var snap = new Snapshot(sorted,order.Select(i=>lists[i]).ToArray(),errors.ToArray());
            ct.ThrowIfCancellationRequested();
            var blob=NativeCore.Call<string>("snapshot_encode",new { root,snapshot=snap });
            state.WriteBytes("library-snapshot.bin",Convert.FromBase64String(blob));
            state.Write("metadata.json",new MetadataCacheFile(root,fresh));
            return snap;
        },ct);

    private static void Enumerate(string root, string current, List<FileEntry> files, List<string> errors, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                // Avoid following links or Windows cloud reparse points outside the selected root.
                // OneDrive hydrated files may set reparse; ordinary files are still read within root.
                if (entry.Name.StartsWith(".",StringComparison.Ordinal) || !IsUnderRoot(root,entry.FullName)) continue;
                if ((entry.Attributes & System.IO.FileAttributes.Directory) != 0)
                {
                    if ((entry.Attributes & System.IO.FileAttributes.ReparsePoint) == 0) Enumerate(root,entry.FullName,files,errors,ct);
                }
                else if (entry is FileInfo f && f.LinkTarget is null)
                    files.Add(new(Path.GetRelativePath(root,f.FullName).Replace('\\','/'),f.FullName,
                        new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds(),f.Length));
            }
        }
        catch (OperationCanceledException) {throw;}
        catch { errors.Add($"{Path.GetRelativePath(root,current)}: cannot enumerate"); }
    }

    private static bool IsMp4(string path) => Path.GetExtension(path).ToLowerInvariant() is ".m4a" or ".alac";

    private static bool IsMp3(string path) => Path.GetExtension(path).Equals(".mp3", StringComparison.OrdinalIgnoreCase);

    private static async Task<Metadata> BasicMetadata(string path)
    {
        var f = await StorageFile.GetFileFromPathAsync(path);
        var p = await f.Properties.GetMusicPropertiesAsync();
        var tags = new Dictionary<string,List<string>>();
        void Set(string key,string v) { if (!string.IsNullOrWhiteSpace(v)) tags[key]=new(){v}; }
        Set("TITLE",p.Title); Set("ARTIST",p.Artist); Set("ALBUM",p.Album);
        if (p.Genre.Count>0)tags["GENRE"]=p.Genre.ToList();
        if (IsMp4(path))
        {
            using var stream = File.OpenRead(path);
            foreach (var (key, values) in Mp4Metadata.ReadFreeform(stream))
                tags.TryAdd(key, values);
        }
        if (IsMp3(path))
        {
            // Malformed optional tags must not discard valid Windows metadata.
            try
            {
                using var stream = File.OpenRead(path);
                foreach (var (key, values) in NativeCore.ReadId3(stream).Tags)
                    tags.TryAdd(key, values);
            }
            catch (Exception e) when (e is IOException or InvalidDataException) { }
        }
        return new(tags,(long)p.Duration.TotalMilliseconds);
    }

    public static CollectionCard[] Collections(Snapshot snap) =>
        snap.Lists.Select(l=>new CollectionCard(l.Name,l.Members,l.Artwork)).Append(
            new CollectionCard("Library",Enumerable.Range(0,snap.Tracks.Length).ToArray(),null,true)).ToArray();
}
