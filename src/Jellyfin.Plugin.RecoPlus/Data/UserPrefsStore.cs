using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Each account's settings (its Reco+ page, Plugin Pages) and clues to its country reported by its browser (time zone,
/// languages). Only the signed-in account writes its own: the identity comes from the session token. Each value is
/// checked (shape, length, number); vanished accounts are forgotten. Written to disk at each change (atomic): changes
/// are rare, a report identical to the previous one writes nothing.
/// </summary>
public sealed partial class UserPrefsStore : IDisposable
{
    /// <summary>Browser languages kept (the first ones, by order of preference).</summary>
    public const int MaxLanguages = 4;

    private readonly Func<string?> _path;
    private readonly ILogger<UserPrefsStore> _log;
    private readonly object _lock = new();
    private readonly object _saveLock = new();   // two writes at once would fight over the temporary file
    private readonly Dictionary<string, Prefs> _byUser = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _lastReport = new(StringComparer.Ordinal);   // in memory only
    private bool _loaded;

    // writes gathered: a change takes effect at once in memory, the file is written at most once per SaveInterval (an
    // account flipping its settings in a loop rewrote every account's file each time); forgetting an account is written
    // right away; a failed write is tried again
    private DateTime _lastSave = DateTime.MinValue;
    private Timer? _later;

    /// <summary>Store of the accounts' preferences, read on first use.</summary>
    /// <param name="path">Path of the file (null while the plugin is not ready).</param>
    public UserPrefsStore(Func<string?> path, ILogger<UserPrefsStore> log)
    {
        _path = path;
        _log = log;
    }

    /// <summary>An account's settings and clues.</summary>
    public sealed class Prefs
    {
        /// <summary>Countries chosen by the account (« FR », « FR,BE », « * » international); null = detected.</summary>
        public string? Region { get; set; }

        /// <summary>Titles outside the library for this account; null = like the server.</summary>
        public bool? Extended { get; set; }

        /// <summary>Home activity: false = the account refuses to be measured; null = like the server.</summary>
        public bool? Activity { get; set; }

        /// <summary>The browser's IANA time zone (only a known zone, tied to a country).</summary>
        public string? BrowserZone { get; set; }

        /// <summary>The browser's languages (BCP 47 tags), by order of preference.</summary>
        public List<string>? BrowserLanguages { get; set; }

        /// <summary>Language of the Jellyfin interface in the browser (BCP 47 tag).</summary>
        public string? UiLanguage { get; set; }

        /// <summary>Copy (nothing shared with the store).</summary>
        public Prefs Clone() => new() { Region = Region, Extended = Extended, Activity = Activity, BrowserZone = BrowserZone, BrowserLanguages = BrowserLanguages?.ToList(), UiLanguage = UiLanguage };
    }

    [GeneratedRegex("^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{1,8}){0,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex LanguagePattern();

    /// <summary>An acceptable language tag (« fr-FR », « pt-BR », « zh-Hant-TW »); null otherwise.</summary>
    public static string? CleanLanguage(string? tag)
    {
        var t = tag?.Trim().Replace('_', '-');
        return t is { Length: > 0 and <= 35 } && LanguagePattern().IsMatch(t) ? t : null;
    }

    /// <summary>Acceptable zone: a known IANA zone, tied to a country; null otherwise.</summary>
    public static string? CleanZone(string? zone) => Regions.OfTimeZone(zone) is not null ? zone!.Trim() : null;

    /// <summary>An account's settings and clues (copy; empty if it has nothing).</summary>
    public Prefs For(string userKey)
    {
        EnsureLoaded();
        lock (_lock)
        {
            return _byUser.TryGetValue(userKey, out var p) ? p.Clone() : new Prefs();
        }
    }

    /// <summary>Reports of one account: at most one written per this interval (a looping client does not wear the disk).</summary>
    public TimeSpan ReportInterval { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Shortest time between two writes of the file (changes in between are written together at its end).</summary>
    public TimeSpan SaveInterval { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Clues reported by the signed-in account's browser. Returns true if they changed (and were kept).</summary>
    public bool Report(string userKey, string? zone, IEnumerable<string?>? languages, string? ui = null)
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            if (_lastReport.TryGetValue(userKey, out var last) && now - last < ReportInterval)
            {
                return false;
            }

            _lastReport[userKey] = now;
        }

        var z = CleanZone(zone);
        var langs = (languages ?? Array.Empty<string?>()).Take(20).Select(CleanLanguage).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxLanguages).ToList();
        // a browser that says nothing useful (« UTC » from a protected browser, no Intl) does not erase the known clue
        return Change(userKey, p =>
        {
            var zone = z ?? p.BrowserZone;
            var l = langs.Count > 0 ? langs : p.BrowserLanguages;
            var u = CleanLanguage(ui) ?? p.UiLanguage;
            bool same = p.BrowserZone == zone && p.UiLanguage == u
                        && (p.BrowserLanguages ?? new List<string>()).SequenceEqual(l ?? new List<string>(), StringComparer.Ordinal);
            (p.BrowserZone, p.BrowserLanguages, p.UiLanguage) = (zone, l, u);
            return !same;
        });
    }

    /// <summary>The account refuses (false) or accepts (null) the measure of its home activity.</summary>
    public void SetActivity(string userKey, bool? activity) => Change(userKey, p =>
    {
        var before = p.Activity;
        p.Activity = activity is false ? false : null;
        return before != p.Activity;
    });

    /// <summary>
    /// Settings chosen by the signed-in account on its page; only those the administrator opens to it are written
    /// (<paramref name="canRegion"/>, <paramref name="canExtended"/>). A malformed country is refused (false).
    /// </summary>
    public bool Set(string userKey, string? region, bool? extended, bool canRegion, bool canExtended)
    {
        string? r = null;
        if (canRegion && !string.IsNullOrWhiteSpace(region) && (r = Regions.NormalizeSpec(region)) is null)
        {
            return false;
        }

        Change(userKey, p =>
        {
            var before = (p.Region, p.Extended);
            if (canRegion)
            {
                p.Region = r;
            }

            if (canExtended)
            {
                p.Extended = extended;
            }

            return before != (p.Region, p.Extended);
        });
        return true;
    }

    /// <summary>Forgets the accounts that no longer exist (only those of <paramref name="users"/> stay).</summary>
    public int Retain(IReadOnlySet<string> users) => Forget(u => !users.Contains(u));

    /// <summary>Forgets a deleted account, on disk right away.</summary>
    public int ForgetUser(string userKey) => Forget(u => u == userKey);

    private int Forget(Func<string, bool> drop)
    {
        EnsureLoaded();
        List<string> gone;
        lock (_lock)
        {
            gone = _byUser.Keys.Where(drop).ToList();
            foreach (var u in gone)
            {
                _byUser.Remove(u);
            }

            foreach (var u in _lastReport.Keys.Where(drop).ToList())
            {
                _lastReport.Remove(u);
            }
        }

        if (gone.Count > 0)
        {
            Save();   // forgotten personal data: written right away
        }

        return gone.Count;
    }

    private bool Change(string userKey, Func<Prefs, bool> edit)
    {
        EnsureLoaded();
        bool changed;
        lock (_lock)
        {
            if (!_byUser.TryGetValue(userKey, out var p))
            {
                p = new Prefs();
            }

            changed = edit(p);
            if (p.Region is null && p.Extended is null && p.Activity is null && p.BrowserZone is null && p.BrowserLanguages is null && p.UiLanguage is null)
            {
                changed |= _byUser.Remove(userKey);
            }
            else
            {
                _byUser[userKey] = p;
            }
        }

        if (changed)
        {
            SaveSoon();
        }

        return changed;
    }

    // written now if the last write is old enough, otherwise once at the end of the interval
    private void SaveSoon()
    {
        lock (_saveLock)
        {
            var wait = _lastSave + SaveInterval - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                _later ??= new Timer(_ => Save(), null, wait, Timeout.InfiniteTimeSpan);
                return;
            }
        }

        Save();
    }

    /// <summary>Writes what is pending (shutdown).</summary>
    public void Dispose()
    {
        bool pending;
        lock (_saveLock)
        {
            pending = _later is not null;
        }

        if (pending)
        {
            Save();
        }
    }

    private void Save()
    {
        var path = _path();
        if (path is null)
        {
            return;
        }

        lock (_saveLock)
        {
            _later?.Dispose();
            _later = null;
            _lastSave = DateTime.UtcNow;
            string json;
            lock (_lock)
            {
                json = JsonSerializer.Serialize(_byUser);
            }

            try
            {
                JsonFile.Write(path, json);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "Reco+: could not write the user preferences, tried again later");
                _later = new Timer(_ => Save(), null, SaveInterval, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        var path = _path();
        lock (_lock)
        {
            if (_loaded || path is null)
            {
                return;
            }

            _loaded = true;
            try
            {
                if (JsonFile.Read<Dictionary<string, Prefs>>(path, 4 * 1024 * 1024) is { } d)
                {
                    foreach (var (u, p) in d)
                    {
                        if (p is null || !Guid.TryParseExact(u, "N", out _))
                        {
                            continue;
                        }

                        // read back as if it had just been sent: a hand-edited file lets nothing invalid through
                        var langs = p.BrowserLanguages?.Take(MaxLanguages).Select(CleanLanguage).OfType<string>().ToList();
                        _byUser[u] = new Prefs
                        {
                            Region = Regions.NormalizeSpec(p.Region),
                            Extended = p.Extended,
                            Activity = p.Activity is false ? false : null,
                            BrowserZone = CleanZone(p.BrowserZone),
                            BrowserLanguages = langs is { Count: > 0 } ? langs : null,
                            UiLanguage = CleanLanguage(p.UiLanguage),
                        };
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _log.LogWarning("Reco+: unreadable user preferences file ({Type}), kept as .unreadable, starting from scratch", ex.GetType().Name);
            }
        }
    }
}
