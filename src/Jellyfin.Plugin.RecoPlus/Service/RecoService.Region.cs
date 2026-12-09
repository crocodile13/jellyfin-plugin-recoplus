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
    /// Page de l'utilisateur ouverte : activée par l'administrateur et Plugin Pages installé. Sans elle, les choix enregistrés
    /// par les comptes ne s'appliquent pas (aucune page pour les voir ni les annuler) : le serveur décide.
    /// </summary>
    public static bool UserPageAvailable(Configuration.PluginConfiguration cfg) => cfg.UserPageEnabled && PluginPagesIntegration.Available;

    /// <summary>
    /// Réglages que la page de l'utilisateur propose vraiment : le pays sert aux nouvelles sorties (Seerr) et à l'origine des
    /// titres (facteur du moteur, sans Seerr aussi), les titres hors bibliothèque au mode étendu (Seerr), le refus d'être
    /// mesuré à la mesure de l'activité de l'accueil ; rien sans page.
    /// </summary>
    public static (bool Region, bool Extended, bool Activity) UserPageOffers(Configuration.PluginConfiguration cfg)
        => UserPageAvailable(cfg)
            ? (cfg.UserCanSetRegion && CountryMatters(cfg), cfg.UserCanSetExtended && cfg.ExtendedEnabled && cfg.SeerrEnabled, cfg.UserCanSetActivity && cfg.TrackActivity)
            : (false, false, false);

    /// <summary>La page de l'utilisateur a au moins un réglage à proposer (plugin actif, page disponible).</summary>
    public static bool UserPageOpen(Configuration.PluginConfiguration cfg)
        => cfg.Enabled && UserPageOffers(cfg) is var o && (o.Region || o.Extended || o.Activity);

    /// <summary>Le pays d'un compte sert à quelque chose : nouvelles sorties (Seerr) ou origine des titres (facteur actif).</summary>
    public static bool CountryMatters(Configuration.PluginConfiguration cfg)
        => cfg.SeerrEnabled || (cfg.Engine.WOrigin > 0 && cfg.Engine.OriginPrior > 0);

    /// <summary>
    /// Pays d'un compte (dates des nouvelles sorties) : le sien s'il l'a choisi dans sa page (si elle le lui permet), sinon
    /// celui fixé par l'administrateur, sinon détecté (<see cref="Regions"/>), sinon le pays de repli.
    /// </summary>
    /// <param name="u">Compte.</param>
    /// <param name="cfg">Configuration.</param>
    /// <param name="withChoice">Faux : sans le choix du compte (ce que donnerait « automatique »).</param>
    public RegionGuess RegionOf(Jellyfin.Database.Implementations.Entities.User u, Configuration.PluginConfiguration cfg, bool withChoice = true)
    {
        var p = _prefs.For(u.Id.ToString("N"));
        var (lang, country) = I18n.Metadata();
        // repli : le réglage, sinon le pays des métadonnées du serveur (même laissé aux États-Unis par défaut), sinon les États-Unis
        var fallback = Regions.Clean(cfg.RegionFallback) ?? Regions.Clean(country) ?? "US";
        // pays et langue des métadonnées laissés aux valeurs par défaut de Jellyfin (États-Unis, anglais) : ils ne disent rien
        if (string.Equals(country, "US", StringComparison.OrdinalIgnoreCase) && (lang is null || lang.StartsWith("en", StringComparison.OrdinalIgnoreCase)))
        {
            (lang, country) = (null, null);
        }

        var weights = cfg.RegionWeightsOf();
        var clues = Regions.Clues(p.BrowserZone, p.BrowserLanguages, u.AudioLanguagePreference, u.SubtitleLanguagePreference, country, lang, ServerZone(), p.UiLanguage, weights);
        var chosen = withChoice && UserPageAvailable(cfg) && cfg.UserCanSetRegion && p.Region is not null ? p.Region : cfg.Region;
        return Regions.Detect(chosen, clues, fallback, weights);
    }

    /// <summary>Origines du pays de chaque compte (origine des titres : préférence de départ ; aucune en mode international).</summary>
    private Dictionary<string, IReadOnlyList<string>> HomeOriginsOf(IEnumerable<Jellyfin.Database.Implementations.Entities.User> users, Configuration.PluginConfiguration cfg)
        => users.ToDictionary(u => u.Id.ToString("N"), u => Regions.HomeOrigins(RegionOf(u, cfg)), StringComparer.Ordinal);

    /// <summary>Fuseau horaire IANA de la machine (converti depuis Windows au besoin) ; null s'il est illisible.</summary>
    private static string? ServerZone()
    {
        var id = TimeZoneInfo.Local.Id;
        return TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) ? iana : id;
    }

    /// <summary>Fuseau des heures de visionnage : celui de la configuration (identifiant IANA), sinon celui du serveur.</summary>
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
                // fuseau inconnu : celui du serveur
            }
        }

        return TimeZoneInfo.Local;
    }

    /// <summary>Heure locale d'un instant (secondes Unix), selon le fuseau configuré.</summary>
    internal static Func<double, int> LocalHourFunc(Configuration.PluginConfiguration cfg)
    {
        var tz = Zone(cfg);
        return t => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UnixEpoch.AddSeconds(t), tz).Hour;
    }

    /// <summary>
    /// Langues des pays des comptes (ISO 639-1, les trois plus partagées) : lues en plus pour les nouvelles sorties, dont la
    /// liste générale (triée par popularité mondiale) rate le cinéma de chaque pays (relevé du 6 décembre 2026 : aucun des
    /// films français du box-office de la semaine). Aucune en mode international.
    /// </summary>
    private List<string> LocalLanguages(IEnumerable<Jellyfin.Database.Implementations.Entities.User> users, Configuration.PluginConfiguration cfg)
        => HomeOriginsOf(users, cfg).Values.SelectMany(o => o.Where(x => x.StartsWith("l:", StringComparison.Ordinal)).Select(x => x[2..]).Distinct(StringComparer.Ordinal))
            .Where(l => l.Length == 2).GroupBy(l => l, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key).Take(3).ToList();
}
