using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Home activity of each account (<see cref="HomeActivity"/>), only when the administrator turned it on: events bounded
/// in number and age, written later (atomic). Each section's settings are kept once per fingerprint (key
/// <see cref="SettingsKey"/>), to know with which settings each event happened.
/// </summary>
public sealed class ActivityStore : PerUserFile<HomeActivity.Event>
{
    /// <summary>Key reserved for the sections' settings (never an account key: those are in « N » format).</summary>
    public const string SettingsKey = "~settings";

    /// <summary>Most sets of settings kept.</summary>
    public const int MaxSettings = 500;

    /// <summary>Events accepted per call.</summary>
    public const int MaxPerCall = 300;

    private readonly Dictionary<string, int> _today = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _shownToday = new(StringComparer.Ordinal);
    private long _day;
    private long _totals;

    /// <summary>Home activity, read on first use.</summary>
    /// <param name="path">Path of the file (null while the plugin is not ready).</param>
    public ActivityStore(Func<string?> path, ILogger<ActivityStore> log)
        : base(path, log, "home activity", TimeSpan.FromMinutes(2))   // server log, in English: i18n:skip
    {
    }

    /// <summary>Fingerprint of a section's settings (8 characters): the same for the same settings, title included.</summary>
    public static string Fingerprint(HomeSection s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SettingsJson(s))))[..8].ToLowerInvariant();

    private static string SettingsJson(HomeSection s)
    {
        var c = s.Copy();
        c.Id = string.Empty;   // a section duplicated with the same settings has the same fingerprint
        return JsonSerializer.Serialize(c);
    }

    /// <summary>
    /// Records an account's events; in « totals only » mode (not <paramref name="perAccount"/>), under
    /// <see cref="HomeActivity.Anonymous"/> and without a title, each account adding at most a tenth of the room a day (one
    /// alone would otherwise push the others' out). In that mode nothing links an event to its account or to its title: neither
    /// its key in the file nor the time of the account's lists. Invalid events are ignored; beyond <paramref name="maxPerUser"/> or <paramref name="days"/> days, the oldest are
    /// forgotten.
    /// </summary>
    /// <param name="made">When the account's lists on screen were computed (<see cref="HomeActivity.Event.Made"/>).</param>
    /// <returns>Number of events taken into account.</returns>
    public int Record(string userKey, IEnumerable<HomeActivity.Event> events, Func<string, HomeSection?> sectionOf, bool perAccount, double days, int maxPerUser, double now, double made = 0)
    {
        EnsureLoaded();
        int n = 0;
        lock (Lock)
        {
            NewDay(now);
            int room = perAccount ? MaxPerCall : Math.Max(0, (maxPerUser / 10) - _today.GetValueOrDefault(userKey));
            var key = perAccount ? userKey : HomeActivity.Anonymous;
            if (!ByUser.TryGetValue(key, out var m))
            {
                ByUser[key] = m = new Dictionary<string, HomeActivity.Event>(StringComparer.Ordinal);
            }

            var shown = _shownToday.TryGetValue(userKey, out var cards) ? cards : _shownToday[userKey] = new(StringComparer.Ordinal);
            foreach (var raw in events.Take(MaxPerCall))
            {
                raw.T = now;   // dated by the server: the browser's clock does not count
                // a card seen counts once a day per title, whatever the number of tabs and reloads (counted in memory only)
                var section = HomeActivity.Valid(raw) ? sectionOf(raw.Row) : null;
                var item = ImpressionStore.Normalize(raw.Item);
                if (section is null || item is null || n >= room || (raw.Kind == HomeActivity.Shown && (shown.Count >= maxPerUser || !shown.Add(item))))
                {
                    continue;
                }

                var fp = Fingerprint(section);
                var e = new HomeActivity.Event { T = now, Kind = raw.Kind, Row = raw.Row, Pos = raw.Pos, Ext = raw.Ext, Item = perAccount ? item : string.Empty, Fp = fp, Made = perAccount ? Math.Floor(made) : 0 };
                m[perAccount ? KeyOf(e) : TotalsKey()] = e;
                RememberSettings(section, fp, now);
                n++;
            }

            if (!perAccount)
            {
                _today[userKey] = _today.GetValueOrDefault(userKey) + n;
            }

            Trim(m, now - (days * Core.Day), maxPerUser);
            Dirty |= n > 0;
        }

        return n;
    }

    /// <summary>Forgets what exceeds the age or number kept, for every account (at each full computation).</summary>
    public void Expire(double days, int maxPerUser, double now)
    {
        EnsureLoaded();
        lock (Lock)
        {
            foreach (var (u, m) in ByUser)
            {
                if (u != SettingsKey)
                {
                    Dirty |= Trim(m, now - (days * Core.Day), maxPerUser);
                }
            }
        }
    }

    /// <summary>Events of each account (copy, without the settings).</summary>
    public Dictionary<string, List<HomeActivity.Event>> Snapshot()
    {
        EnsureLoaded();
        lock (Lock)
        {
            return ByUser.Where(kv => kv.Key != SettingsKey).ToDictionary(kv => kv.Key, kv => kv.Value.Values.OrderBy(e => e.T).ToList(), StringComparer.Ordinal);
        }
    }

    /// <summary>Settings kept: fingerprint → (section, settings as JSON, first time seen).</summary>
    public Dictionary<string, (string Section, string Json, double First)> Settings()
    {
        EnsureLoaded();
        lock (Lock)
        {
            return (ByUser.GetValueOrDefault(SettingsKey) ?? new()).ToDictionary(kv => kv.Key, kv => (kv.Value.Row, kv.Value.Item, kv.Value.T), StringComparer.Ordinal);
        }
    }

    /// <inheritdoc />
    protected override bool Reserved(string key) => key is SettingsKey or HomeActivity.Anonymous;

    /// <inheritdoc />
    protected override double LastAt(HomeActivity.Event entry) => entry.T;

    /// <inheritdoc />
    protected override bool Keep(string key, HomeActivity.Event entry)
        => entry.Kind is not null && entry.Row is not null && entry.Item is not null && entry.Fp is not null
            && (entry.Kind == "settings" ? entry.Item.Length is > 0 and <= 16384 && entry.Row.Length <= 48 : HomeActivity.Valid(entry));

    /// <inheritdoc />
    /// <remarks>Totals written up to 1.8.1: their keys held the title. They get neutral ones.</remarks>
    protected override void AfterLoad()
    {
        if (!ByUser.TryGetValue(HomeActivity.Anonymous, out var m))
        {
            return;
        }

        if (m.Values.Any(e => e.Made > 0) || m.Keys.Any(k => !k.StartsWith('#')))
        {
            var events = m.Values.OrderBy(e => e.T).ToList();
            m.Clear();
            foreach (var e in events)
            {
                e.Made = 0;
                m[TotalsKey()] = e;
            }

            Dirty = true;
            return;
        }

        _totals = m.Keys.Select(k => long.TryParse(k.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).DefaultIfEmpty(0).Max();
    }

    private static string KeyOf(HomeActivity.Event e) => FormattableString.Invariant($"{e.T:F0}:{e.Kind}:{e.Row}:{e.Item}");

    // under the lock: a number, nothing else
    private string TotalsKey() => "#" + (++_totals).ToString(CultureInfo.InvariantCulture);

    // under the lock: what is counted by day starts again: the room each account took in the totals and the cards it saw
    // (in memory only, never written: the file of the totals names nobody)
    private void NewDay(double now)
    {
        long day = (long)Math.Floor(now / Core.Day);
        if (day != _day)
        {
            _day = day;
            _today.Clear();
            _shownToday.Clear();
        }
    }

    /// <inheritdoc />
    protected override void Forgotten(string? key)
    {
        if (key is null)
        {
            _today.Clear();
            _shownToday.Clear();
            return;
        }

        _today.Remove(key);
        _shownToday.Remove(key);
    }

    // under the lock: the settings of a fingerprint, once (the item keeps the JSON, the row keeps the section)
    private void RememberSettings(HomeSection section, string fp, double now)
    {
        if (!ByUser.TryGetValue(SettingsKey, out var all))
        {
            ByUser[SettingsKey] = all = new Dictionary<string, HomeActivity.Event>(StringComparer.Ordinal);
        }

        if (all.ContainsKey(fp))
        {
            return;
        }

        all[fp] = new HomeActivity.Event { Kind = "settings", Row = section.Id, Item = SettingsJson(section), T = now };
        foreach (var old in all.OrderBy(kv => kv.Value.T).Take(Math.Max(0, all.Count - MaxSettings)).Select(kv => kv.Key).ToList())
        {
            all.Remove(old);
        }
    }

    private static bool Trim(Dictionary<string, HomeActivity.Event> m, double before, int max)
    {
        var drop = m.Where(kv => kv.Value.T < before).Select(kv => kv.Key)
            .Concat(m.OrderByDescending(kv => kv.Value.T).Skip(Math.Max(1, max)).Select(kv => kv.Key)).Distinct(StringComparer.Ordinal).ToList();
        foreach (var k in drop)
        {
            m.Remove(k);
        }

        return drop.Count > 0;
    }
}
