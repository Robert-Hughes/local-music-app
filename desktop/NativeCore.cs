using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LocalMusic.Desktop;

/// <summary>Versioned C ABI. The returned allocation always belongs to Rust.</summary>
internal static class NativeCore
{
    private const string Library = "local_music_core.dll";
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
    [StructLayout(LayoutKind.Sequential)]
    private struct Buffer { public IntPtr Data; public nuint Len; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint ReadCallback(IntPtr context, IntPtr data, nuint capacity);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern uint lm_core_abi_version();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int lm_core_call_v1(byte[] op, nuint opLen, byte[] input, nuint inputLen, out Buffer output);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int lm_core_read_flac_v1(ReadCallback read, IntPtr context, out Buffer output);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int lm_core_read_opus_v1(ReadCallback read, IntPtr context, out Buffer output);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int lm_core_read_id3_v1(ReadCallback read, IntPtr context, out Buffer output);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void lm_core_free_buffer_v1(Buffer buffer);
    private static readonly ReadCallback StreamReader = ReadStream;
    static NativeCore()
    {
        if (lm_core_abi_version() != 1) throw new InvalidOperationException("Incompatible Local Music core. Rebuild desktop with the matching core.");
    }

    internal static T Call<T>(string op, object input)
    {
        var name = Encoding.UTF8.GetBytes(op);
        var payload = JsonSerializer.SerializeToUtf8Bytes(input, Json);
        int status = lm_core_call_v1(name, (nuint)name.Length, payload, (nuint)payload.Length, out var buffer);
        return Decode<T>(status, buffer);
    }

    private static T Decode<T>(int status, Buffer buffer)
    {
        try
        {
            if (buffer.Len > (nuint)int.MaxValue) throw new InvalidDataException("Invalid native buffer size.");
            byte[] bytes = new byte[(int)buffer.Len];
            if (bytes.Length > 0) Marshal.Copy(buffer.Data, bytes, 0, bytes.Length);
            if (status != 0) throw new InvalidDataException($"Local Music core error {status}: {Encoding.UTF8.GetString(bytes)}");
            return JsonSerializer.Deserialize<T>(bytes, Json)!;
        }
        finally { lm_core_free_buffer_v1(buffer); }
    }

    internal static Metadata ReadFlac(Stream stream) => ReadMetadata(stream,false);
    internal static Metadata ReadOpus(Stream stream) => ReadMetadata(stream,true);
    internal static Metadata ReadId3(Stream stream)
    {
        var context = GCHandle.Alloc(stream);
        try { return Decode<Metadata>(lm_core_read_id3_v1(StreamReader, GCHandle.ToIntPtr(context), out var buffer), buffer); }
        finally { context.Free(); }
    }
    private static Metadata ReadMetadata(Stream stream,bool opus)
    {
        var context = GCHandle.Alloc(stream);
        try
        {
            Buffer buffer;
            int status = opus ? lm_core_read_opus_v1(StreamReader, GCHandle.ToIntPtr(context), out buffer) :
                lm_core_read_flac_v1(StreamReader, GCHandle.ToIntPtr(context), out buffer);
            return Decode<Metadata>(status, buffer);
        }
        finally { context.Free(); }
    }

    private static unsafe nint ReadStream(IntPtr context, IntPtr data, nuint capacity)
    {
        try
        {
            var stream = (Stream)GCHandle.FromIntPtr(context).Target!;
            return stream.Read(new Span<byte>(data.ToPointer(), checked((int)capacity)));
        }
        catch { return -1; }
    }
}