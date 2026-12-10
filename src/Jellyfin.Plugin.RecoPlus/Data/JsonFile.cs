using System;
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
    /// Content of one of the plugin's own JSON files, or the default if it is missing or empty. A file over
    /// <paramref name="maxBytes"/> or unreadable is set aside (renamed <c>.unreadable</c>, the previous one replaced) before
    /// the error goes up (an <see cref="IOException"/> or a <see cref="JsonException"/>, which the caller logs): it starts
    /// from scratch without its next write destroying what could not be read.
    /// </summary>
    public static T? Read<T>(string path, long maxBytes)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists || fi.Length == 0)
        {
            return default;
        }

        if (fi.Length >= maxBytes)
        {
            SetAside(path);
            throw new IOException($"{Path.GetFileName(path)}: over {maxBytes} bytes, set aside as .unreadable");   // i18n:skip (never shown: logged by its type)
        }

        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path));
        }
        catch (JsonException)
        {
            SetAside(path);
            throw;
        }
    }

    // kept next to it, out of the way of the next write; nothing more to do if even that fails (the error still goes up)
    private static void SetAside(string path)
    {
        try
        {
            File.Move(path, path + ".unreadable", true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Text of a file (another plugin's: never moved), or null if it is missing, empty or over <paramref name="maxBytes"/>.</summary>
    public static string? ReadText(string path, long maxBytes)
    {
        var fi = new FileInfo(path);
        return fi.Exists && fi.Length > 0 && fi.Length < maxBytes ? File.ReadAllText(path) : null;
    }
}
