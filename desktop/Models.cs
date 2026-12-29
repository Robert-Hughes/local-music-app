using System.Text.Json;
using System.Text.Json.Serialization;

namespace LocalMusic.Desktop;

public sealed record Track(string Path, string Uri, IReadOnlyDictionary<string, List<string>> Tags, long DurationMs = 0)
{
    public string Tag(string key) => Tags.TryGetValue(key, out var values) ? values.FirstOrDefault() ?? "" : "";
    public string Title => string.IsNullOrWhiteSpace(Tag("TITLE")) ? System.IO.Path.GetFileNameWithoutExtension(Path) : Tag("TITLE");
    public string Artist => string.IsNullOrWhiteSpace(Tag("ARTIST")) ? "Unknown artist" : Tag("ARTIST");
    public string Album => string.IsNullOrWhiteSpace(Tag("ALBUM")) ? "Unknown album" : Tag("ALBUM");
    public string DisplayDuration => DurationMs <= 0 ? "—" : TimeSpan.FromMilliseconds(DurationMs).ToString(@"m\:ss");
}

public sealed record PlaylistArt(string Path, string Uri, long Modified, long Size);
public sealed record Playlist(string Name, int[] Members, string[] Missing, PlaylistArt? Artwork = null, PlaylistArt? MonoArtwork = null);
public sealed record Snapshot(Track[] Tracks, Playlist[] Lists, string[] Errors);
public sealed record Metadata(IReadOnlyDictionary<string,List<string>> Tags, long DurationMs);
public sealed record PlaybackCheckpoint(string[] Queue, int Index, long PositionMs, string? Title,
    bool Shuffled, int RepeatMode, int[]? ShuffleOrder, string[]? StableQueue, string? LibraryRoot);
public sealed record RestorePlan(int[] Members, int Index, long PositionMs, int[]? ShuffleOrder);
public sealed record SkipUndoResult(JsonElement? State, long? PositionMs);
public sealed record PreviousPlan(int Index, long PositionMs, bool Navigates);
public sealed record LocalSettings(string? LibraryRoot);
public sealed record CollectionCard(string Title, int[] Members, PlaylistArt? Artwork, bool IsLibrary = false)
{
    public string CountText => $"{Members.Length:N0} songs";
}