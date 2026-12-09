using System.IO;
using System.Text.Json;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Reading and writing of the plugin's JSON files, in the same place for all: atomic write (temporary file then rename,
/// never a half-written file) and size-bounded read (an oversized or hand-edited file does not exhaust memory). Locks
/// stay with the caller, who knows what it protects.
/// </summary>
internal static class JsonFile
{
    /// <summary>Writes <paramref name="json"/> to <paramref name="path"/> in one go (folder created if needed).</summary>
    public static void Write(string path, string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", json);
        File.Move(path + ".tmp", path, true);
    }

    /// <summary>Serializes <paramref name="value"/> then writes it like <see cref="Write(string, string)"/>.</summary>
    public static void Write<T>(string path, T value) => Write(path, JsonSerializer.Serialize(value));

    /// <summary>
    /// Content of a JSON file, or the default if it is missing, empty or over <paramref name="maxBytes"/>. Read and format
    /// errors go up to the caller, which says in its log what was unreadable.
    /// </summary>
    public static T? Read<T>(string path, long maxBytes) => ReadText(path, maxBytes) is { } text ? JsonSerializer.Deserialize<T>(text) : default;

    /// <summary>Text of a file, or null if it is missing, empty or over <paramref name="maxBytes"/>.</summary>
    public static string? ReadText(string path, long maxBytes)
    {
        var fi = new FileInfo(path);
        return fi.Exists && fi.Length > 0 && fi.Length < maxBytes ? File.ReadAllText(path) : null;
    }
}
