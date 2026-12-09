using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Integration;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Service;

// Country and time zone of each account, and what the users page offers.
public sealed partial class RecoService
{
    /// <summary>
    /// Users page open: turned on by the administrator and Plugin Pages installed. Without it, the choices saved by the
    /// accounts do not apply (no page to see or undo them): the server decides.
    /// </summary>
    public static bool UserPageAvailable(Configuration.PluginConfiguration cfg) => cfg.UserPageEnabled && PluginPagesIntegration.Available;

    /// <summary>
    /// Settings the users page really offers: the country serves new releases (Seerr) and the titles' origin (engine factor,
    /// without Seerr too), titles outside the library the extended mode (Seerr), the refusal to be measured the measure of
    /// home activity; nothing without a page.
    /// </summary>
    public static (bool Region, bool Extended, bool Activity) UserPageOffers(Configuration.PluginConfiguration cfg)
        => UserPageAvailable(cfg)
            ? (cfg.UserCanSetRegion && CountryMatters(cfg), cfg.UserCanSetExtended && cfg.ExtendedEnabled && cfg.SeerrEnabled, cfg.UserCanSetActivity && cfg.TrackActivity)
            : (false, false, false);

    /// <summary>The users page has at least one setting to offer (plugin on, page available).</summary>
    public static bool UserPageOpen(Configuration.PluginConfiguration cfg)
        => cfg.Enabled && UserPageOffers(cfg) is var o && (o.Region || o.Extended || o.Activity);

    /// <summary>An account's country serves something: new releases (Seerr) or the titles' origin (factor on).</summary>
    public static bool CountryMatters(Configuration.PluginConfiguration cfg)
        => cfg.SeerrEnabled || (cfg.Engine.WOrigin > 0 && cfg.Engine.OriginPrior > 0);

    /// <summary>
    /// An account's country (dates of new releases): its own if it chose it on its page (if the page allows it), otherwise
    /// the one set by the administrator, otherwise detected (<see cref="Regions"/>), otherwise the fallback country.
    /// </summary>
    /// <param name="u">Account.</param>
    /// <param name="cfg">Configuration.</param>
    /// <param name="withChoice">False: without the account's choice (what « automatic » would give).</param>
    public RegionGuess RegionOf(Jellyfin.Database.Implementations.Entities.User u, Configuration.PluginConfiguration cfg, bool withChoice = true)
    {
        var p = _prefs.For(u.Id.ToString("N"));
        var (lang, country) = I18n.Metadata();
        // fallback: the setting, otherwise the country of the server's metadata (even left to the United States by default), otherwise the United States
        var fallback = Regions.Clean(cfg.RegionFallback) ?? Regions.Clean(country) ?? "US";
        // country and language of the metadata left to Jellyfin's defaults (United States, English): they say nothing
        if (string.Equals(country, "US", StringComparison.OrdinalIgnoreCase) && (lang is null || lang.StartsWith("en", StringComparison.OrdinalIgnoreCase)))
        {
            (lang, country) = (null, null);
        }

        var weights = cfg.RegionWeightsOf();
        var clues = Regions.Clues(p.BrowserZone, p.BrowserLanguages, u.AudioLanguagePreference, u.SubtitleLanguagePreference, country, lang, ServerZone(), p.UiLanguage, weights);
        var chosen = withChoice && UserPageAvailable(cfg) && cfg.UserCanSetRegion && p.Region is not null ? p.Region : cfg.Region;
        return Regions.Detect(chosen, clues, fallback, weights);
    }

    /// <summary>Origins of each account's country (the titles' origin: starting preference; none in international mode).</summary>
    private Dictionary<string, IReadOnlyList<string>> HomeOriginsOf(IEnumerable<Jellyfin.Database.Implementations.Entities.User> users, Configuration.PluginConfiguration cfg)
        => users.ToDictionary(u => u.Id.ToString("N"), u => Regions.HomeOrigins(RegionOf(u, cfg)), StringComparer.Ordinal);

    /// <summary>The machine's IANA time zone (converted from Windows if needed); null if it is unreadable.</summary>
    private static string? ServerZone()
    {
        var id = TimeZoneInfo.Local.Id;
        return TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) ? iana : id;
    }

    /// <summary>Time zone of the viewing hours: the configuration's (IANA identifier), otherwise the server's.</summary>
    internal static TimeZoneInfo Zone(Configuration.PluginConfiguration cfg)
    {
        var id = cfg.TimeZone?.Trim() ?? string.Empty;
        var cached = _zone;
        if (cached is not null && cached.Value.Id == id)
        {
            return cached.Value.Zone;
        }

        var z = FindZone(cfg);
        _zone = (id, z);
        return z;
    }

    private static TimeZoneInfo FindZone(Configuration.PluginConfiguration cfg)
    {
        if (!string.IsNullOrWhiteSpace(cfg.TimeZone))
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(cfg.TimeZone.Trim());
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                // unknown time zone: the server's
            }
        }

        return TimeZoneInfo.Local;
    }

    /// <summary>Local hour of an instant (Unix seconds), by the configured time zone.</summary>
    internal static Func<double, int> LocalHourFunc(Configuration.PluginConfiguration cfg)
    {
        var tz = Zone(cfg);
        return t => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UnixEpoch.AddSeconds(t), tz).Hour;
    }

    /// <summary>
    /// Languages of the accounts' countries (ISO 639-1, the three most shared): read on top for new releases, whose general
    /// list (sorted by worldwide popularity) misses each country's cinema (survey of 6 December 2026: none of the French
    /// films of the week's box office). None in international mode.
    /// </summary>
    private List<string> LocalLanguages(IEnumerable<Jellyfin.Database.Implementations.Entities.User> users, Configuration.PluginConfiguration cfg)
        => HomeOriginsOf(users, cfg).Values.SelectMany(o => o.Where(x => x.StartsWith("l:", StringComparison.Ordinal)).Select(x => x[2..]).Distinct(StringComparer.Ordinal))
            .Where(l => l.Length == 2).GroupBy(l => l, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key).Take(3).ToList();
}
