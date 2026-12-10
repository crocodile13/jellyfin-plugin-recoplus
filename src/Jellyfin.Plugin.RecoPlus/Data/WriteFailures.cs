using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// The plugin's files whose last write failed, in one place for every writer (fed by <see cref="JsonFile.Write(string, string)"/>):
/// a failed write warns the administrator whichever store it comes from (CLAUDE.md: a write that fails warns), and the
/// warning goes once each of them is written again.
/// </summary>
public static class WriteFailures
{
    private static readonly ConcurrentDictionary<string, string> _failing = new(StringComparer.Ordinal);

    /// <summary>Raised with the file's name when it starts or stops failing (not at each retry of a file already failing).</summary>
    public static event Action<string>? Changed;

    /// <summary>File name → error of its last write, for the files whose last write failed.</summary>
    public static IReadOnlyDictionary<string, string> Failing => new Dictionary<string, string>(_failing, StringComparer.Ordinal);

    /// <summary>A write of <paramref name="path"/> ended: successfully (<paramref name="error"/> null) or not.</summary>
    internal static void Report(string path, Exception? error)
    {
        var name = Path.GetFileName(path);
        bool changed = error is null ? _failing.TryRemove(name, out _) : _failing.TryAdd(name, error.GetType().Name + ": " + error.Message);
        if (error is not null && !changed)
        {
            _failing[name] = error.GetType().Name + ": " + error.Message;   // the latest error of a file already failing
        }

        if (changed)
        {
            Changed?.Invoke(name);
        }
    }

    /// <summary>The failing files and their errors, one line each (for the alert).</summary>
    public static string Summary() => string.Join(" ; ", Failing.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + " (" + kv.Value + ")"));
}
