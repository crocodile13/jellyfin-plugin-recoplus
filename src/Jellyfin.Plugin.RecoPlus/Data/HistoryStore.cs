using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Date of the first start of each title by each account (film, or series for an episode), recorded by the plugin at
/// each playback start. Jellyfin keeps only the last play date; this one serves calibration.
/// </summary>
public sealed class HistoryStore : IDisposable
{
    /// <summary>Most entries kept (bounded memory): beyond, the oldest first starts are forgotten.</summary>
    public const int MaxEntries = 200_000;

    private readonly ILogger<HistoryStore> _log;
    private readonly ConcurrentDictionary<string, double> _first = new(StringComparer.Ordinal);

    // one write at a time (timer, shutdown, direct call): the same temporary file for all
    private readonly object _writeLock = new();
    private readonly Timer _flush;
    private int _dirty;
    private bool _loaded;

    public HistoryStore(ILogger<HistoryStore> log)
    {
        _log = log;
        _flush = Faults.Repeat(() => Flush(), log, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    private static string PathOnDisk => System.IO.Path.Join(Plugin.Instance!.DataFolderPath, "premiers-lancements.json");

    private static string Key(Guid user, Guid title) => user.ToString("N") + "|" + title.ToString("N");

    /// <summary>Records a start (keeps the oldest date).</summary>
    public void Record(Guid user, Guid title, DateTime whenUtc)
    {
        EnsureLoaded();
        double t = new DateTimeOffset(DateTime.SpecifyKind(whenUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds() / 1000.0;
        _first.AddOrUpdate(Key(user, title), t, (_, old) => Math.Min(old, t));
        Interlocked.Exchange(ref _dirty, 1);
    }

    /// <summary>First known start (Unix seconds), or 0.</summary>
    public double First(Guid user, Guid title)
    {
        EnsureLoaded();
        return _first.TryGetValue(Key(user, title), out var v) ? v : 0;
    }

    /// <summary>Forgets the accounts not in <paramref name="users"/> (deleted accounts), on disk right away. Returns the entries removed.</summary>
    public int Retain(IReadOnlySet<string> users) => Remove(key => !users.Contains(UserOf(key)));

    /// <summary>Forgets these accounts (erasure asked by the administrator), on disk right away. Returns the entries removed.</summary>
    public int ForgetUsers(IEnumerable<string> userKeys)
    {
        var set = userKeys.ToHashSet(StringComparer.Ordinal);
        return Remove(key => set.Contains(UserOf(key)));
    }

    /// <summary>Forgets every account, on disk right away. Returns the entries removed.</summary>
    public int ForgetAll() => Remove(_ => true);

    // the account of a key « user|title »
    private static string UserOf(string key) => key.IndexOf('|', StringComparison.Ordinal) is var i and > 0 ? key[..i] : key;

    // forgetting a personal datum is written right away, not at the next timer
    private int Remove(Func<string, bool> drop)
    {
        EnsureLoaded();
        int n = _first.Keys.Where(drop).ToList().Count(k => _first.TryRemove(k, out _));
        if (n > 0)
        {
            Interlocked.Exchange(ref _dirty, 1);
            Flush();
        }

        return n;
    }

    /// <summary>Writes to disk if needed (atomic). Returns whether the content is on disk (false: the write failed, tried again later).</summary>
    public bool Flush()
    {
        lock (_writeLock)
        {
            return FlushLocked();
        }
    }

    private bool FlushLocked()
    {
        if (Interlocked.Exchange(ref _dirty, 0) == 0 || Plugin.Instance is null)
        {
            return true;
        }

        Prune(_first, MaxEntries);
        try
        {
            JsonFile.Write(PathOnDisk, new Dictionary<string, double>(_first));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Interlocked.Exchange(ref _dirty, 1);
            _log.LogWarning(ex, "Reco+: could not write the first-play history");
            return false;
        }
    }

    /// <summary>Brings the ledger down to <paramref name="max"/> entries, forgetting the oldest. Returns the number removed.</summary>
    public static int Prune(ConcurrentDictionary<string, double> first, int max)
    {
        int extra = first.Count - Math.Max(0, max);
        if (extra <= 0)
        {
            return 0;
        }

        int n = 0;
        foreach (var k in first.OrderBy(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(extra).Select(kv => kv.Key).ToList())
        {
            n += first.TryRemove(k, out _) ? 1 : 0;
        }

        return n;
    }

    private void EnsureLoaded()
    {
        if (_loaded || Plugin.Instance is null)
        {
            return;
        }

        lock (_first)
        {
            if (_loaded)
            {
                return;
            }

            try
            {
                var d = JsonFile.Read<Dictionary<string, double>>(PathOnDisk, 64L * 1024 * 1024);
                if (d is not null)
                {
                    foreach (var (k, v) in d)
                    {
                        _first.TryAdd(k, v);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "Reco+: unreadable first-play history, kept as .unreadable, starting from scratch");
            }

            _loaded = true;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _flush.Dispose();
        Flush();
    }
}
