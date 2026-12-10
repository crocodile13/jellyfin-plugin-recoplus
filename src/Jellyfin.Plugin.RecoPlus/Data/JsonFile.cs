using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Reading and writing of the plugin's JSON files, in the same place for all: atomic write (temporary file then rename,
/// never a half-written file) and size-bounded read (an oversized or hand-edited file does not exhaust memory). Locks
/// stay with the caller, who knows what it protects.
/// </summary>
internal static class JsonFile
{
    /// <summary>
    /// Writes <paramref name="json"/> to <paramref name="path"/> in one go (folder created if needed); the outcome is
    /// reported to <see cref="WriteFailures"/> (the administrator is warned while a file cannot be written).
    /// </summary>
    public static void Write(string path, string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", json);
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WriteFailures.Report(path, ex);
            throw;
        }

        WriteFailures.Report(path, null);
    }

    /// <summary>Serializes <paramref name="value"/> then writes it like <see cref="Write(string, string)"/>.</summary>
    public static void Write<T>(string path, T value) => Write(path, JsonSerializer.Serialize(value));

    /// <summary>
    /// The newest items whose JSON fits in <paramref name="maxBytes"/>, the oldest left out first, with that JSON: a cache
    /// stays below its budget however much it is used. Everything when it already fits.
    /// </summary>
    public static (List<T> Kept, string Json) Newest<T>(IEnumerable<T> items, Func<T, DateTime> at, long maxBytes)
    {
        var kept = items.OrderByDescending(at).ToList();
        var json = JsonSerializer.Serialize(kept);
        for (long size = Encoding.UTF8.GetByteCount(json); size > maxBytes && kept.Count > 0; size = Encoding.UTF8.GetByteCount(json))
        {
            // fewer items in proportion to the overshoot, a little more so that one or two rounds suffice
            int n = Math.Min(kept.Count - 1, (int)(kept.Count * (double)maxBytes / size * 0.9));
            kept = kept.Take(n).ToList();
            json = JsonSerializer.Serialize(kept);
        }

        return (kept, json);
    }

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
            throw new IOException($"{Path.GetFileName(path)}: over {maxBytes} bytes, {SetAside(path)}");   // i18n:skip (never shown: logged by its type)
        }

        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path));
        }
        catch (JsonException ex)
        {
            throw new JsonException($"{Path.GetFileName(path)}: unreadable, {SetAside(path)}", ex);   // i18n:skip (never shown: logged by its type)
        }
    }

    // kept next to it, out of the way of the next write; says what happened, for the error that goes up (logged)
    private static string SetAside(string path)
    {
        try
        {
            File.Move(path, path + ".unreadable", true);
            return "set aside as .unreadable";   // i18n:skip (never shown: logged)
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "could not be set aside (" + ex.Message + "): its next write replaces it";   // i18n:skip (never shown: logged)
        }
    }

    /// <summary>Text of a file (another plugin's: never moved), or null if it is missing, empty or over <paramref name="maxBytes"/>.</summary>
    public static string? ReadText(string path, long maxBytes)
    {
        var fi = new FileInfo(path);
        return fi.Exists && fi.Length > 0 && fi.Length < maxBytes ? File.ReadAllText(path) : null;
    }
}
