using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.RecoPlus.Data;
using Jellyfin.Plugin.RecoPlus.Seerr;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Service;

// Titles outside the library (extended mode): exploration through Seerr, kept candidates, parental rules.
public sealed partial class RecoService
{
    /// <summary>Titres hors bibliothèque pour ce compte : mode étendu actif, et pas coupé par le compte dans sa page (si elle le lui permet).</summary>
    public bool ExtendedFor(string userKey, Configuration.PluginConfiguration cfg)
        => cfg.ExtendedEnabled && !(UserPageAvailable(cfg) && cfg.UserCanSetExtended && _prefs.For(userKey).Extended == false);

    /// <summary>
    /// Retire un titre hors bibliothèque des propositions d'un compte (il vient d'être demandé) : dans la liste gardée,
    /// pas seulement dans la vue de la tranche horaire servie.
    /// </summary>
    public void DropExtended(Guid user, string mediaType, int tmdbId)
    {
        if (_recs.TryGetValue(user.ToString("N"), out var r))
        {
            r.Extended = r.Extended.Where(e => !(e.MediaType == mediaType && e.TmdbId == tmdbId)).ToList();
            Interlocked.Exchange(ref _dirty, 1);
        }
    }

    /// <summary>Recommandations et titres similaires TMDb d'un titre (clé « movie:123 ») ; liste vide pour une clé mal formée.</summary>
    private Task<List<SeerrResult>> Related(SeerrClient cl, string? key, int pages, CancellationToken ct)
        => Exploration.TryTmdbKey(key, out var type, out var tid) ? _seerr.RelatedAsync(cl, type, tid, pages, ct) : Task.FromResult(new List<SeerrResult>());

    /// <summary>Hasard du jour sur le classement des titres hors bibliothèque (réglage borné entre 0 et 1).</summary>
    private static double NoiseOf(Configuration.PluginConfiguration cfg) => double.IsFinite(cfg.ExtendedNoise) ? Math.Clamp(cfg.ExtendedNoise, 0, 1) : 0;

    /// <summary>Œuvre d'un titre aimé pour les pistes d'exploration : sa saga TMDb, sinon le titre lui-même.</summary>
    private static string WorkOf(SeerrDetails d, string id) => d.CollectionId is int c ? "c:" + c : "t:" + id;

    private ExternalRec? ToExternalRec(string id, Dictionary<string, Title> titles, Dictionary<string, string> because, Dictionary<string, string> reasons)
    {
        // id = "tmdb:movie:123"
        if (!Exploration.TryTmdbKey(id, out var kind, out var tmdb))
        {
            return null;
        }

        var d = _seerr.CachedDetails(kind, tmdb);
        var t = titles[id];
        return new ExternalRec
        {
            MediaType = kind,
            TmdbId = tmdb,
            Name = t.Name,
            Year = t.Year,
            PosterPath = d?.PosterPath,
            BackdropPath = d?.BackdropPath,
            Vote = t.Community ?? 0,
            Because = because.GetValueOrDefault(id, string.Empty),
            Reason = reasons.GetValueOrDefault(id, string.Empty),
        };
    }

    private static Title ExternalTitle(SeerrDetails d, string id, Dictionary<string, List<string>> colls)
    {
        var people = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["Actor"] = d.Actors,
            ["Director"] = d.Directors,
            ["Writer"] = d.Writers,
            ["Creator"] = d.Creators,
        };
        if (d.CollectionId is int c)
        {
            var cid = "tmdbc:" + c;
            if (!colls.TryGetValue(cid, out var l))
            {
                colls[cid] = l = new List<string>();
            }

            if (!l.Contains(id))
            {
                l.Add(id);
            }
        }

        return new Title
        {
            Id = id,
            Kind = d.MediaType == "tv" ? TitleKind.Series : TitleKind.Movie,
            Name = d.Name,
            Year = d.Year,
            Genres = d.Genres,
            Tags = d.Keywords,
            Studios = d.Studios,
            People = people,
            Community = d.Vote > 0 ? d.Vote : null,
            Added = null,
            EpisodeCount = d.EpisodeCount,
            External = true,
            Votes = d.VoteCount,
            Released = DateTime.TryParse(d.ReleaseDate, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var rd) ? Unix(rd) : null,
            Language = d.OriginalLanguage,
            Countries = d.Countries,
        };
    }

    /// <summary>Contrôle parental d'un compte, lu comme Jellyfin (et Jellyfin Enhanced) le lit.</summary>
    private sealed record ParentalPolicy(int? Max, int? MaxSub, bool BlockUnratedMovies, bool BlockUnratedSeries, string[] Blocked, string[] Allowed);

    private static ParentalPolicy PolicyOf(User u)
    {
        var unrated = u.GetPreferenceValues<UnratedItem>(PreferenceKind.BlockUnratedItems) ?? Array.Empty<UnratedItem>();
        return new ParentalPolicy(u.MaxParentalRatingScore, u.MaxParentalRatingSubScore, unrated.Contains(UnratedItem.Movie), unrated.Contains(UnratedItem.Series),
            u.GetPreference(PreferenceKind.BlockedTags) ?? Array.Empty<string>(), u.GetPreference(PreferenceKind.AllowedTags) ?? Array.Empty<string>());
    }

    /// <summary>
    /// Titre hors bibliothèque autorisé pour le compte, avec les mêmes règles que Jellyfin Enhanced (qui refuse sinon la
    /// fiche) : classification du pays choisi seulement, titre non classé autorisé sauf si le compte bloque les non classés
    /// de cette sorte, deux plafonds si le compte a un sous-niveau, étiquettes bloquées / autorisées.
    /// </summary>
    private bool ParentalAllowed(ParentalPolicy p, SeerrDetails d, string country)
    {
        if (d.Adult)
        {
            return false;
        }

        int? score = null, sub = null;
        if (d.Certifications.TryGetValue(country, out var cert) && !string.IsNullOrWhiteSpace(cert) && _loc.GetRatingScore(cert, country) is { } rs)
        {
            (score, sub) = (rs.Score, rs.SubScore);
        }

        return Parental.IsAllowed(score, sub, d.MediaType == "tv" ? p.BlockUnratedSeries : p.BlockUnratedMovies, p.Max, p.MaxSub)
               && Parental.TagsAllowed(d.Keywords, d.Genres, p.Blocked, p.Allowed);
    }

    /// <summary>Candidats hors bibliothèque d'un compte : identifiants, accord TMDb, titre aimé d'origine et raison affichée.</summary>
    private sealed record ExtCandidates(
        List<string> Ids, Dictionary<string, double> Agree, Dictionary<string, string> Because, Dictionary<string, string> Reasons,
        Dictionary<string, string> SourceOf, Dictionary<string, int> Found, Dictionary<string, SeerrDetails> Details);

    /// <summary>
    /// Exploration précédente reprise : ses titres hors bibliothèque sont remis dans le jeu de données, sauf ceux qui ne
    /// sont plus à proposer (arrivés dans la bibliothèque, demandés, vus ou marqués depuis).
    /// </summary>
    private static ExtCandidates Reuse(ExtCandidates c, IReadOnlyDictionary<string, Interaction>? h, LibrarySnapshot lib, SeerrSnapshot seerr,
        HashSet<string> wished, Dictionary<string, Title> titles, Dictionary<string, List<string>> colls, Configuration.PluginConfiguration cfg)
    {
        h ??= new Dictionary<string, Interaction>();
        var ids = new List<string>();
        foreach (var id in c.Ids)
        {
            var k = id[5..];
            if (!c.Details.TryGetValue(id, out var d) || lib.ByTmdb.ContainsKey(k) || seerr.Requested.Contains(k) || wished.Contains(k) || Known(h, id, cfg.ProposeMarked))
            {
                continue;
            }

            if (!titles.ContainsKey(id))
            {
                titles[id] = ExternalTitle(d, id, colls);
            }

            ids.Add(id);
        }

        return c with { Ids = ids };
    }

}
