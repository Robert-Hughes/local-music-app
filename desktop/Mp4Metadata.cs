using System.Buffers.Binary;
using System.Text;

namespace LocalMusic.Desktop;

/// <summary>Reads UTF-8 iTunes freeform metadata without decoding or modifying media.</summary>
internal static class Mp4Metadata
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const int MaxTextBytes = 1024 * 1024;
    private readonly record struct Atom(string Type, long Data, long End);

    private static IEnumerable<Atom> Atoms(Stream stream, long start, long end)
    {
        var header = new byte[8];
        while (start <= end - 8)
        {
            stream.Position = start;
            stream.ReadExactly(header);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            string type = Encoding.ASCII.GetString(header, 4, 4);
            long headerSize = 8;
            if (size == 1)
            {
                if (end - start < 16) yield break;
                stream.ReadExactly(header);
                ulong extended = BinaryPrimitives.ReadUInt64BigEndian(header);
                if (extended > (ulong)long.MaxValue) yield break;
                size = (long)extended;
                headerSize = 16;
            }
            else if (size == 0) size = end - start;
            if (size < headerSize || size > end - start) yield break;
            yield return new(type, start + headerSize, start + size);
            start += size;
        }
    }

    private static string? Text(Stream stream, Atom atom, int skip)
    {
        long length = atom.End - atom.Data - skip;
        if (length <= 0 || length > MaxTextBytes) return null;
        var data = new byte[(int)length];
        stream.Position = atom.Data + skip;
        stream.ReadExactly(data);
        try { return Utf8.GetString(data); }
        catch (DecoderFallbackException) { return null; }
    }

    private static void ReadList(Stream stream, Atom list, Dictionary<string, List<string>> tags)
    {
        var flags = new byte[4];
        foreach (var entry in Atoms(stream, list.Data, list.End))
        {
            if (entry.Type != "----") continue;
            string? mean = null, name = null;
            var values = new List<string>();
            foreach (var child in Atoms(stream, entry.Data, entry.End))
            {
                if (child.Type == "mean") mean = Text(stream, child, 4);
                else if (child.Type == "name") name = Text(stream, child, 4);
                else if (child.Type == "data" && child.End - child.Data >= 8)
                {
                    stream.Position = child.Data;
                    stream.ReadExactly(flags);
                    if (BinaryPrimitives.ReadUInt32BigEndian(flags) != 1) continue; // UTF-8
                    if (Text(stream, child, 8) is string value) values.Add(value);
                }
            }
            if (mean != "com.apple.iTunes" || string.IsNullOrWhiteSpace(name) ||
                name.Length > 128 || values.Count == 0) continue;
            string key = name.ToUpperInvariant();
            if (!tags.TryGetValue(key, out var current)) tags[key] = current = new();
            current.AddRange(values);
        }
    }

    public static Dictionary<string, List<string>> ReadFreeform(Stream stream)
    {
        var tags = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var moov in Atoms(stream, 0, stream.Length))
        {
            if (moov.Type != "moov") continue;
            foreach (var container in Atoms(stream, moov.Data, moov.End))
            {
                if (container.Type == "meta") ReadMeta(container);
                else if (container.Type == "udta")
                    foreach (var meta in Atoms(stream, container.Data, container.End))
                        if (meta.Type == "meta") ReadMeta(meta);
            }
        }
        return tags;

        void ReadMeta(Atom meta)
        {
            // ISO BMFF meta is a FullBox: skip the version/flags word.
            if (meta.End - meta.Data < 4) return;
            foreach (var list in Atoms(stream, meta.Data + 4, meta.End))
                if (list.Type == "ilst") ReadList(stream, list, tags);
        }
    }
}
