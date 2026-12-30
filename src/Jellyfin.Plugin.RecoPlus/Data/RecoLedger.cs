using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Ledger of the offers (<see cref="Measurement"/>): for each account, the library titles offered in its rows, with the
/// row and place of the first offer. Fed by each computation, read for the engine status summary. Written to disk later
/// (atomic); nothing in it identifies an account beyond its Jellyfin key.
/// </summary>
public sealed class RecoLedger : PerUserFile<Measurement.Entry>
{
    /// <summary>Ledger of the offers, read on first use.</summary>
    /// <param name="path">Path of the file (null while the plugin is not ready).</param>
    public RecoLedger(Func<string?> path, ILogger<RecoLedger> log)
        : base(path, log, "recommendation ledger", TimeSpan.FromMinutes(5))   // server log, in English: i18n:skip
    {
    }

    /// <summary>Records the rows computed for an account (library titles only).</summary>
    public void Record(string userKey, IReadOnlyDictionary<string, List<string>> rows, Func<string, bool> keep, double now)
    {
        EnsureLoaded();
        lock (Lock)
        {
            if (!ByUser.TryGetValue(userKey, out var m))
            {
                ByUser[userKey] = m = new Dictionary<string, Measurement.Entry>(StringComparer.Ordinal);
            }

            Measurement.Record(m, rows, keep, now);
            Dirty = true;
        }
    }

    /// <summary>Copy of every account's ledger (for the summary, outside the lock).</summary>
    public Dictionary<string, Dictionary<string, Measurement.Entry>> Snapshot()
    {
        EnsureLoaded();
        lock (Lock)
        {
            return ByUser.ToDictionary(
                kv => kv.Key,
                kv => kv.Value.ToDictionary(e => e.Key, e => new Measurement.Entry { Row = e.Value.Row, Position = e.Value.Position, First = e.Value.First, Last = e.Value.Last }, StringComparer.Ordinal),
                StringComparer.Ordinal);
        }
    }

    /// <inheritdoc />
    protected override double LastAt(Measurement.Entry entry) => entry.Last;

    /// <inheritdoc />
    protected override bool Keep(string key, Measurement.Entry entry) => entry.Position > 0 && !string.IsNullOrEmpty(entry.Row) && double.IsFinite(entry.First) && double.IsFinite(entry.Last) && entry.First <= entry.Last;
}
