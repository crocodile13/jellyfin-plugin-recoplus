using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Per-account ledger (title → entry), read on first use and written to disk later (timer, shutdown, forgetting an
/// account), atomically. Common base of the titles shown (<see cref="ImpressionStore"/>) and of the ledger of offers
/// (<see cref="RecoLedger"/>): locks, validated read, writing and forgetting accounts in one place.
/// </summary>
/// <typeparam name="TEntry">What is kept for a title.</typeparam>
public abstract class PerUserFile<TEntry> : IDisposable
    where TEntry : class
{
    /// <summary>Largest size of the file read back.</summary>
    private const long MaxBytes = 64 * 1024 * 1024;

    /// <summary>Size from which the oldest entries are forgotten: what is written can always be read back.</summary>
    internal long Budget { get; init; } = MaxBytes * 9 / 10;

    private readonly Func<string?> _path;
    private readonly ILogger _log;
    private readonly string _what;
    private readonly object _writeLock = new();
    private readonly Timer _flush;
    private bool _loaded;

    /// <summary>Ledger read on first use.</summary>
    /// <param name="path">Path of the file (null while the plugin is not ready).</param>
    /// <param name="log">Server log.</param>
    /// <param name="what">What the file holds, for the log (English).</param>
    /// <param name="flushEvery">Gap between two delayed writes.</param>
    protected PerUserFile(Func<string?> path, ILogger log, string what, TimeSpan flushEvery)
    {
        _path = path;
        _log = log;
        _what = what;
        _flush = Faults.Repeat(() => Flush(), log, flushEvery, flushEvery);
    }

    /// <summary>Lock of the data (<see cref="ByUser"/>, <see cref="Dirty"/>).</summary>
    protected object Lock { get; } = new();

    /// <summary>Each account's entries (account key → title → entry), under <see cref="Lock"/>.</summary>
    protected Dictionary<string, Dictionary<string, TEntry>> ByUser { get; } = new(StringComparer.Ordinal);

    /// <summary>Changed since the last write (under <see cref="Lock"/>).</summary>
    protected bool Dirty { get; set; }

    /// <summary>Forgets the accounts that no longer exist (only those of <paramref name="users"/> stay).</summary>
    /// <returns>Number of accounts forgotten.</returns>
    public int Retain(IReadOnlySet<string> users)
    {
        EnsureLoaded();
        lock (Lock)
        {
            var gone = ByUser.Keys.Where(u => !users.Contains(u) && !Reserved(u)).ToList();
            foreach (var u in gone)
            {
                ByUser.Remove(u);
            }

            Dirty |= gone.Count > 0;
            return gone.Count;
        }
    }

    /// <summary>Forgets what last counted before <paramref name="before"/> (Unix seconds), for every account, even one no longer computed.</summary>
    public void ForgetBefore(double before)
    {
        EnsureLoaded();
        lock (Lock)
        {
            foreach (var m in ByUser.Where(u => !Reserved(u.Key)).Select(u => u.Value))
            {
                foreach (var old in m.Where(kv => LastAt(kv.Value) < before).Select(kv => kv.Key).ToList())
                {
                    Dirty |= m.Remove(old);
                }
            }
        }
    }

    /// <summary>Under the lock: data erased for this account (null: every account); what is only in memory goes too.</summary>
    protected virtual void Forgotten(string? key)
    {
    }

    /// <summary>Forgets every account (erasure asked by the administrator); writes right away.</summary>
    /// <returns>Number of accounts forgotten.</returns>
    public int ForgetAll()
    {
        EnsureLoaded();
        int n;
        lock (Lock)
        {
            n = ByUser.Count;
            ByUser.Clear();
            Forgotten(null);
            Dirty = true;
        }

        Flush();
        return n;
    }

    /// <summary>Forgets the given accounts (erasure asked by the administrator); writes right away.</summary>
    /// <returns>Number of accounts that had data.</returns>
    public int ForgetUsers(IEnumerable<string> userKeys)
    {
        EnsureLoaded();
        int n = 0;
        lock (Lock)
        {
            foreach (var u in userKeys)
            {
                n += ByUser.Remove(u) ? 1 : 0;
                Forgotten(u);
            }

            Dirty |= n > 0;
        }

        Flush();
        return n;
    }

    /// <summary>Writes to disk if needed (atomic). Returns whether the content is on disk (false: the write failed, tried again later).</summary>
    public bool Flush()
    {
        // one write at a time, content included (timer, shutdown, forgetting an account): the same temporary file, and never
        // older content written after newer
        lock (_writeLock)
        {
            var path = _path();
            if (path is null)
            {
                return true;   // no data folder yet: nothing kept to write
            }

            string json;
            lock (Lock)
            {
                if (!Dirty)
                {
                    return true;
                }

                json = JsonSerializer.Serialize(ByUser);
                for (long size = Encoding.UTF8.GetByteCount(json); size > Budget && ForgetOldest(1 - (0.9 * Budget / size)) > 0; size = Encoding.UTF8.GetByteCount(json))
                {
                    _log.LogWarning("Reco+: the {What} file is full, its oldest entries are forgotten", _what);
                    json = JsonSerializer.Serialize(ByUser);
                }

                Dirty = false;
            }

            try
            {
                JsonFile.Write(path, json);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lock (Lock)
                {
                    Dirty = true;
                }

                _log.LogWarning(ex, "Reco+: could not write the {What}", _what);
                return false;
            }
        }
    }

    // under the lock: the oldest entries of every account together, reserved keys aside; returns how many
    private int ForgetOldest(double share)
    {
        var all = ByUser.Where(u => u.Key == HomeActivity.Anonymous || !Reserved(u.Key)).SelectMany(u => u.Value.Select(e => (User: u.Key, e.Key, At: LastAt(e.Value)))).OrderBy(e => e.At).ToList();
        int n = (int)Math.Ceiling(all.Count * share);
        foreach (var (user, key, _) in all.Take(n))
        {
            ByUser[user].Remove(key);
        }

        return Math.Min(n, all.Count);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Stops the timer and writes what is left.</summary>
    /// <param name="disposing">Call from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _flush.Dispose();
            Flush();
        }
    }

    /// <summary>Key that is not an account's (never forgotten by <see cref="Retain"/>).</summary>
    protected virtual bool Reserved(string key) => false;

    /// <summary>When an entry last counted (Unix seconds): a file too large forgets the oldest.</summary>
    protected abstract double LastAt(TEntry entry);

    /// <summary>Entry read back from the file that is acceptable: a hand-edited file lets nothing invalid through.</summary>
    protected abstract bool Keep(string key, TEntry entry);

    /// <summary>Once the file is read, under <see cref="Lock"/>: what an older version wrote is brought up to date.</summary>
    protected virtual void AfterLoad()
    {
    }

    /// <summary>Reads the file on first use (once); unreadable: start from scratch, and the log says so.</summary>
    protected void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        var path = _path();
        lock (Lock)
        {
            if (_loaded || path is null)
            {
                return;
            }

            _loaded = true;
            try
            {
                foreach (var (u, m) in JsonFile.Read<Dictionary<string, Dictionary<string, TEntry>>>(path, MaxBytes) ?? new())
                {
                    if (m is not null)
                    {
                        ByUser.TryAdd(u, m.Where(kv => kv.Value is not null && Keep(kv.Key, kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _log.LogWarning("Reco+: unreadable {What} file ({Type}), kept as .unreadable, starting from scratch", _what, ex.GetType().Name);
            }

            AfterLoad();
        }
    }
}
