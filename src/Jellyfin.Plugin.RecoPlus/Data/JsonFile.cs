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
            Clear(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var file = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using (var text = new StreamWriter(file, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true))
                {
                    text.Write(json);
                }

                file.Flush(flushToDisk: true);   // on disk before the rename: a power cut never leaves the new name on an empty file
            }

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
    /// from scratch without its next write destroying what could not be read. The same for a file the system refuses to
    /// open (rights changed by a restored backup), as long as it can be moved; otherwise <see cref="Write(string, string)"/>
    /// refuses to replace it until it can.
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

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"{Path.GetFileName(path)}: refused, {SetAside(path)}", ex);   // i18n:skip (never shown: logged by its type)
        }

        try
        {
            return JsonSerializer.Deserialize<T>(text);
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
            File.Move(path, path + Unreadable, true);
            InTheWay.TryRemove(path, out _);
            return "set aside as .unreadable";   // i18n:skip (never shown: logged)
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            InTheWay[path] = true;
            return "could not be set aside (" + ex.Message + ")";   // i18n:skip (never shown: logged)
        }
    }

    /// <summary>
    /// Before a write: a file that could be neither read nor moved is still there, and replacing it would lose what it
    /// holds. Moved now if it can be, otherwise the write is refused (reported like any failed write, tried again later).
    /// </summary>
    public static void Clear(string path)
    {
        if (InTheWay.ContainsKey(path) && File.Exists(path) && SetAside(path) is var said && InTheWay.ContainsKey(path))
        {
            throw new IOException($"{Path.GetFileName(path)}: not replaced, it {said}");   // i18n:skip (never shown: logged by its type)
        }

        InTheWay.TryRemove(path, out _);
    }

    /// <summary>
    /// Copies set aside in the plugin's folder, erased: they hold the same personal data as the files they come from, and
    /// nothing reads them. Only those older than <paramref name="days"/> days; <paramref name="except"/>: a file whose copy
    /// is left alone.
    /// </summary>
    /// <returns>Number of copies erased.</returns>
    public static int EraseSetAside(string folder, double days, string? except = null)
    {
        int n = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(folder, "*" + Unreadable).Where(f => Path.GetFileName(f) != except + Unreadable && (days <= 0 || File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-days))).ToList())
            {
                File.Delete(f);
                n++;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // refused by the system: tried again at the next full computation
        }

        return n;
    }

    private const string Unreadable = ".unreadable";

    // files that could be neither read nor moved: never replaced as they are
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> InTheWay = new(StringComparer.Ordinal);

    /// <summary>Text of a file (another plugin's: never moved), or null if it is missing, empty or over <paramref name="maxBytes"/>.</summary>
    public static string? ReadText(string path, long maxBytes)
    {
        var fi = new FileInfo(path);
        return fi.Exists && fi.Length > 0 && fi.Length < maxBytes ? File.ReadAllText(path) : null;
    }
}
