using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// What each account saw on screen without opening it. Fed only by the web interface script, when a Reco+ row is
/// really shown to the signed-in account (card visible at least one second, tab in the foreground): a computation, a
/// page never opened or another account never count. One day of showing at most per title and per day; opening the
/// title resets its counter. Written to disk later (atomic).
/// </summary>
public sealed partial class ImpressionStore : PerUserFile<ImpressionStore.Entry>
{
    /// <summary>Titles kept per account (the oldest showings are forgotten beyond).</summary>
    public const int MaxPerUser = 3000;

    /// <summary>Titles accepted per call.</summary>
    public const int MaxPerCall = 100;

    /// <summary>An older showing is forgotten (days).</summary>
    public const double ForgetDays = 365;

    /// <summary>Store of the titles shown, read on first use.</summary>
    /// <param name="path">Path of the file (null while the plugin is not ready).</param>
    public ImpressionStore(Func<string?> path, ILogger<ImpressionStore> log)
        : base(path, log, "impressions", TimeSpan.FromMinutes(2))
    {
    }

    /// <summary>A title shown to an account.</summary>
    public sealed class Entry
    {
        /// <summary>Jours distincts d'affichage.</summary>
        public int Days { get; set; }

        /// <summary>Day (UTC, days since 1970) of the last showing counted.</summary>
        public long LastDay { get; set; }

        /// <summary>Dernier affichage (secondes Unix).</summary>
        public double Last { get; set; }
    }

    [GeneratedRegex("^(?:[0-9a-f]{32}|tmdb:(?:movie|tv):[0-9]{1,9})$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    /// <summary>Acceptable title identifier (Jellyfin in « N » format, or « tmdb:movie:123 » / « tmdb:tv:123 »).</summary>
    public static string? Normalize(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 40)
        {
            return null;
        }

        var s = id.Trim().ToLowerInvariant();
        if (Guid.TryParse(s, out var g))
        {
            s = g.ToString("N");
        }

        return IdPattern().IsMatch(s) ? s : null;
    }

    /// <summary>Records titles seen on screen and titles opened (reset). Returns the number of titles taken into account.</summary>
    public int Record(string userKey, IEnumerable<string?>? shown, IEnumerable<string?>? opened, double now)
    {
        EnsureLoaded();
        long day = (long)Math.Floor(now / 86400.0);
        int n = 0;
        lock (Lock)
        {
            if (!ByUser.TryGetValue(userKey, out var m))
            {
                ByUser[userKey] = m = new Dictionary<string, Entry>(StringComparer.Ordinal);
            }

            foreach (var id in (opened ?? Array.Empty<string>()).Select(Normalize).OfType<string>().Distinct(StringComparer.Ordinal).Take(MaxPerCall))
            {
                n += m.Remove(id) ? 1 : 0;
            }

            var openedSet = (opened ?? Array.Empty<string>()).Select(Normalize).OfType<string>().ToHashSet(StringComparer.Ordinal);
            foreach (var id in (shown ?? Array.Empty<string>()).Select(Normalize).OfType<string>().Distinct(StringComparer.Ordinal).Take(MaxPerCall))
            {
                if (openedSet.Contains(id))
                {
                    continue; // opened in the same batch: not a « no »
                }

                if (!m.TryGetValue(id, out var e))
                {
                    m[id] = e = new Entry();
                }

                if (e.LastDay != day)
                {
                    e.Days++;
                    e.LastDay = day;
                }

                e.Last = Math.Max(e.Last, now);
                n++;
            }

            if (m.Count > MaxPerUser)
            {
                foreach (var old in m.OrderBy(kv => kv.Value.Last).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(m.Count - MaxPerUser).Select(kv => kv.Key).ToList())
                {
                    m.Remove(old);
                }
            }

            Dirty = true;
        }

        return n;
    }

    /// <summary>An account's showings, for the engine (those of the last year; the others are erased at each full computation).</summary>
    public Dictionary<string, Exposure> For(string userKey, double now)
    {
        EnsureLoaded();
        lock (Lock)
        {
            return ByUser.TryGetValue(userKey, out var m)
                ? m.Where(kv => now - kv.Value.Last < ForgetDays * 86400.0).ToDictionary(kv => kv.Key, kv => new Exposure(kv.Value.Days, kv.Value.Last), StringComparer.Ordinal)
                : new Dictionary<string, Exposure>(StringComparer.Ordinal);
        }
    }

    /// <inheritdoc />
    protected override double LastAt(Entry entry) => entry.Last;

    /// <inheritdoc />
    protected override bool Keep(string key, Entry entry) => Normalize(key) == key && entry.Days > 0 && double.IsFinite(entry.Last);
}
