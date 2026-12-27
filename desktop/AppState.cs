using System.Text.Json;

namespace LocalMusic.Desktop;

internal sealed class AppState
{
    public string DirectoryPath { get; }
    public AppState(string? path = null)
    {
        DirectoryPath = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Local Music", "Desktop");
        Directory.CreateDirectory(DirectoryPath);
    }

    public T? Read<T>(string filename)
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllBytes(Path.Combine(DirectoryPath,filename)),NativeCore.Json); }
        catch { return default; }
    }

    public void Write<T>(string filename, T value) =>
        WriteBytes(filename, JsonSerializer.SerializeToUtf8Bytes(value, NativeCore.Json));

    public void WriteBytes(string filename, byte[] bytes)
    {
        string path = Path.Combine(DirectoryPath, filename);
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, true);
    }

    public byte[]? ReadBytes(string filename)
    {
        try { return File.ReadAllBytes(Path.Combine(DirectoryPath, filename)); }
        catch { return null; }
    }
}