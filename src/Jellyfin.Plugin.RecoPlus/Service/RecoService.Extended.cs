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

    /// <summary>
    /// Candidats hors bibliothèque, de plusieurs sources fusionnées à parts équilibrées : recommandations et titres
    /// similaires des titres aimés, volets manquants des sagas, filmographies des auteurs récurrents, et les mieux notés
    /// des thèmes, genres, studios, langues préférés et de tout TMDb. Les listes triées par note sont lues à des pages
    /// tirées au hasard du jour. Seuls les titres retenus ont une fiche détaillée ; le moteur les classe ensuite tous de la
    /// même façon.
    /// </summary>
    private async Task<ExtCandidates> ExtendedCandidates(
        User u, Context ctx, LibrarySnapshot lib, Dictionary<string, string> tmdbOf, SeerrSnapshot seerr, SeerrClient cl,
        Dictionary<string, Title> titles, Dictionary<string, List<string>> colls, Configuration.PluginConfiguration cfg, CancellationToken ct)
    {
        var key = u.Id.ToString("N");
        var day = Exploration.Day(DateTime.UtcNow);
        var sig = ctx.Sig.GetValueOrDefault(key) ?? new Dictionary<string, double>();
        var anchors = sig.Where(e => e.Value > 0).OrderByDescending(e => e.Value)
            .Select(e => (Id: e.Key, Tmdb: tmdbOf.GetValueOrDefault(e.Key) ?? (e.Key.StartsWith("tmdb:", StringComparison.Ordinal) ? e.Key[5..] : null), Weight: e.Value))
            .Where(a => a.Tmdb is not null)
            .Take(Math.Clamp(cfg.ExtendedAnchors, 1, 500))
            .ToList();
        var seen = ctx.Hist.GetValueOrDefault(key) ?? new Dictionary<string, Interaction>();
        string AnchorName(string id) => titles.TryGetValue(id, out var at) ? at.Name : string.Empty;
        // toutes sources : une note TMDb ne veut rien dire avec une poignée de votes (courts métrages, avant-premières,
        // titres pas encore sortis notés par quelques fans)
        int minVotesAll = Math.Clamp(cfg.ExtendedMinVotesAll, 0, 1_000_000);
        int minRuntime = Math.Clamp(cfg.ExtendedMinRuntime, 0, 600);
        string today = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var wished = seerr.Wished(key);   // demandes et liste de suivi : le compte les veut déjà (fiche en cache ou non)
        bool Skip(SeerrResult r, string k)
            => r.Adult || r.MediaStatus is 2 or 3 or 4 or 5 or 6 || lib.ByTmdb.ContainsKey(k) || seerr.Requested.Contains(k) || wished.Contains(k)
               || Known(seen, "tmdb:" + k, cfg.ProposeMarked)
               || (r.VoteCount > 0 && r.VoteCount < minVotesAll);   // peu de votes connus dès la liste : pas la peine d'en demander la fiche

        // pistes par source : titre → (score dans la source, raison) ; on garde la meilleure piste d'un titre dans une source
        var bySource = new Dictionary<string, Dictionary<string, (double Score, string Reason)>>(StringComparer.Ordinal);
        void Add(string source, SeerrResult r, double score, string reason)
        {
            var k = r.MediaType + ":" + r.TmdbId;
            if (Skip(r, k))
            {
                return;
            }

            if (!bySource.TryGetValue(source, out var m))
            {
                bySource[source] = m = new Dictionary<string, (double, string)>(StringComparer.Ordinal);
            }

            if (!m.TryGetValue(k, out var cur) || score > cur.Score)
            {
                m[k] = (score, reason);
            }
        }

        // 1) recommandations et similaires des titres aimés (en parallèle ; Seerr est limité à 4 appels simultanés)
        int pages = Math.Clamp(cfg.ExtendedPages, 1, 10);
        var related = await Task.WhenAll(anchors.Select(a =>
        {
            return Related(cl, a.Tmdb, pages, ct);
        })).ConfigureAwait(false);
        var count = new Dictionary<string, int>(StringComparer.Ordinal);
        var because = new Dictionary<string, string>(StringComparer.Ordinal);
        var becauseTpl = new Dictionary<string, string>(StringComparer.Ordinal);   // « tu as aimé » ou « tu attends »
        for (int ai = 0; ai < anchors.Count; ai++)
        {
            var a = anchors[ai];
            foreach (var r in related[ai].DistinctBy(x => x.MediaType + ":" + x.TmdbId))
            {
                var k = r.MediaType + ":" + r.TmdbId;
                if (Skip(r, k))
                {
                    continue;
                }

                count[k] = count.GetValueOrDefault(k) + 1;
                if (because.TryAdd("tmdb:" + k, AnchorName(a.Id)))
                {
                    becauseTpl["tmdb:" + k] = Exploration.BecauseTemplate(seen.GetValueOrDefault(a.Id));
                }
                // proposé par les titres les plus aimés, par plusieurs titres aimés, puis le mieux noté (départage)
                var cur = bySource.TryGetValue("related", out var rm) && rm.TryGetValue(k, out var c) ? c.Score : 0;
                Add("related", r, cur + a.Weight + (r.Vote * 1e-4), string.Empty);
            }
        }

        // 2) fiches des titres aimés : leurs genres, thèmes, auteurs, studios, langue et saga orientent l'exploration
        bool needLiked = cfg.ExtendedByGenre || cfg.ExtendedByKeyword || cfg.ExtendedCrossings || cfg.ExtendedGems || cfg.ExtendedSagas || cfg.ExtendedByPeople || cfg.ExtendedByStudio || cfg.ExtendedByLanguage;
        var likedDetails = needLiked
            ? await Task.WhenAll(anchors.Select(a =>
            {
                return Exploration.TryTmdbKey(a.Tmdb, out var type, out var tid) ? _seerr.DetailsAsync(cl, type, tid, ct) : Task.FromResult<SeerrDetails?>(null);
            })).ConfigureAwait(false)
            : Array.Empty<SeerrDetails?>();
        var liked = anchors.Zip(likedDetails).Where(x => x.Second is not null).Select(x => (A: x.First, D: x.Second!)).ToList();

        var rated = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sortBy"] = "vote_average.desc",
            ["voteAverageGte"] = Math.Clamp(cfg.ExtendedMinRating, 0, 10).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture),
            ["voteCountGte"] = Math.Clamp(cfg.ExtendedMinVotes, 0, 1_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["language"] = "all",                                  // langue d'ORIGINE : toutes (sauf la source « langues »)
        };
        int dPages = Math.Clamp(cfg.ExtendedDiscoverPages, 1, 10), depth = Math.Clamp(cfg.ExtendedDiscoverDepth, 1, 50);
        var discoverJobs = new List<(string Source, string Type, Dictionary<string, string> Query, int Pages, double Weight, string Reason)>();
        void Discover(string source, string type, Dictionary<string, string> extra, double weight, string reason, int? pagesOverride = null)
        {
            var q = new Dictionary<string, string>(rated, StringComparer.Ordinal);
            foreach (var (k, v) in extra)
            {
                q[k] = v;
            }

            discoverJobs.Add((source, type, q, pagesOverride ?? dPages, weight, reason));
        }

        string[] types = { "movie", "tv" };
        if (cfg.ExtendedTopRated)
        {
            var votes = Math.Clamp(cfg.ExtendedTopRatedMinVotes, 0, 1_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (var t in types)
            {
                Discover("top", t, new Dictionary<string, string> { ["voteCountGte"] = votes }, 1, Texts.Pack("Among the top rated"), Math.Clamp(cfg.ExtendedTopRatedPages, 1, 10));
            }
        }

        // pistes les plus fortes des titres aimés : genres, thèmes, langues d'origine (partagées par plusieurs sources)
        var genreNames = liked.SelectMany(x => x.D.GenreRefs).GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First().Name.ToLowerInvariant());
        var keywordNames = liked.SelectMany(x => x.D.KeywordRefs).GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First().Name);
        int genreCount = Math.Max(cfg.ExtendedByGenre ? Math.Clamp(cfg.ExtendedGenres, 0, 20) : 0, Math.Max(cfg.ExtendedGems ? Math.Clamp(cfg.ExtendedGemGenres, 0, 20) : 0, cfg.ExtendedCrossings ? 5 : 0));
        var topGenres = Exploration.Top(liked.Select(x => (x.D.GenreRefs.Select(g => g.Id), x.A.Weight, WorkOf(x.D, x.A.Id))), 1, genreCount);
        var topKeywords = Exploration.Top(liked.Select(x => (x.D.KeywordRefs.Where(g => Exploration.IsThemeKeyword(g.Name)).Select(g => g.Id), x.A.Weight, WorkOf(x.D, x.A.Id))), 2, Math.Max(cfg.ExtendedByKeyword ? Math.Clamp(cfg.ExtendedKeywords, 0, 50) : 0, cfg.ExtendedCrossings ? 5 : 0));
        double likedTotal = Math.Max(1e-9, liked.Sum(x => x.A.Weight));
        var topLanguages = liked.Where(x => !string.IsNullOrEmpty(x.D.OriginalLanguage)).GroupBy(x => x.D.OriginalLanguage!.ToLowerInvariant())
            .Select(g => (Item: g.Key, Weight: g.Sum(x => x.A.Weight) / likedTotal))
            .Where(g => g.Weight * 100 >= Math.Clamp(cfg.ExtendedLanguageMinShare, 1, 100))
            .OrderByDescending(g => g.Weight).ThenBy(g => g.Item, StringComparer.Ordinal).ToList();
        string LanguageLabel(string code) => Exploration.LanguageNames.TryGetValue(code, out var ln) ? Texts.Translatable(ln) : code;   // nom traduit au rendu
        string Inv(int v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);

        if (cfg.ExtendedByGenre)
        {
            foreach (var (gid, w) in topGenres.Take(Math.Clamp(cfg.ExtendedGenres, 0, 20)))
            {
                foreach (var t in types)
                {
                    var genreIds = Exploration.GenreFor(gid, t).ToList();
                    if (genreIds.Count > 0)
                    {
                        Discover("genre", t, new Dictionary<string, string> { ["genre"] = string.Join("|", genreIds) }, w, Texts.Pack("Highly rated in {0}", genreNames[gid]));
                    }
                }
            }
        }

        if (cfg.ExtendedByKeyword)
        {
            foreach (var (kid, w) in topKeywords.Take(Math.Clamp(cfg.ExtendedKeywords, 0, 50)))
            {
                foreach (var t in types)
                {
                    Discover("keyword", t, new Dictionary<string, string> { ["keywords"] = Inv(kid) }, w, Texts.Pack("On the theme “{0}”", keywordNames[kid]));
                }
            }
        }

        // croisements : genre × thème et genre × langue d'origine (hors anglais, déjà majoritaire partout), listes plus
        // étroites donc moins de votes exigés
        if (cfg.ExtendedCrossings && topGenres.Count > 0)
        {
            static List<(T Item, double Weight)> Norm<T>(IEnumerable<(T Item, double Weight)> l)
            {
                var x = l.ToList();
                double m = x.Count == 0 ? 1 : Math.Max(1e-9, x.Max(e => e.Weight));
                return x.Select(e => (e.Item, e.Weight / m)).ToList();
            }

            int maxCross = Math.Clamp(cfg.ExtendedCrossingsMax, 0, 30);
            var g5 = Norm(topGenres.Take(5));
            var byKeyword = Exploration.Pairs(g5, Norm(topKeywords.Take(5)), maxCross)
                .Select(p => (Genre: p.A, Extra: "keywords", Value: Inv(p.B), p.Weight, Reason: Texts.Pack("Highly rated in {0}, theme “{1}”", genreNames[p.A], keywordNames[p.B])));
            var byLanguage = Exploration.Pairs(g5, Norm(topLanguages.Where(l => l.Item != "en").Take(3)), maxCross)
                .Select(p => (Genre: p.A, Extra: "language", Value: p.B, p.Weight, Reason: Texts.Pack("Highly rated in {0}, in {1} (original language)", genreNames[p.A], LanguageLabel(p.B))));
            var votes = Inv(Math.Clamp(cfg.ExtendedMinVotes, 0, 1_000_000) / 2);
            foreach (var c in byKeyword.Concat(byLanguage).OrderByDescending(c => c.Weight).Take(maxCross))
            {
                foreach (var t in types)
                {
                    var genreIds = Exploration.GenreFor(c.Genre, t).ToList();
                    if (genreIds.Count > 0)
                    {
                        Discover("cross", t, new Dictionary<string, string> { ["genre"] = string.Join("|", genreIds), [c.Extra] = c.Value, ["voteCountGte"] = votes }, c.Weight, c.Reason);
                    }
                }
            }
        }

        // pépites : très bien notées mais peu connues (peu de votes), tous genres et dans les genres préférés
        if (cfg.ExtendedGems)
        {
            int lo = Math.Clamp(cfg.ExtendedGemMinVotes, 0, 1_000_000), hi = Math.Max(lo, Math.Clamp(cfg.ExtendedGemMaxVotes, 0, 1_000_000));
            var gem = new Dictionary<string, string>
            {
                ["voteAverageGte"] = Math.Clamp(cfg.ExtendedGemMinRating, 0, 10).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture),
                ["voteCountGte"] = Inv(lo),
                ["voteCountLte"] = Inv(hi),
            };
            foreach (var t in types)
            {
                // pépites tous genres : seulement pour un compte dont on connaît déjà des goûts (sans aucun titre aimé,
                // une pépite tirée au hasard dans tout TMDb n'a aucune raison d'être là ; les mieux notés restent)
                if (liked.Count > 0)
                {
                    Discover("gems", t, gem, 1, Texts.Pack("Little-known gem"));
                }

                foreach (var (gid, w) in topGenres.Take(Math.Clamp(cfg.ExtendedGemGenres, 0, 20)))
                {
                    var genreIds = Exploration.GenreFor(gid, t).ToList();
                    if (genreIds.Count > 0)
                    {
                        Discover("gems", t, new Dictionary<string, string>(gem) { ["genre"] = string.Join("|", genreIds) }, 1 + w, Texts.Pack("Little-known gem in {0}", genreNames[gid]));
                    }
                }
            }
        }

        if (cfg.ExtendedByStudio && liked.Count > 0)
        {
            int min = Math.Clamp(cfg.ExtendedStudioMinTitles, 1, 50), max = Math.Clamp(cfg.ExtendedStudios, 0, 30);
            foreach (var t in types)
            {
                var mine = liked.Where(x => x.D.MediaType == t).ToList();
                var names = mine.SelectMany(x => x.D.StudioRefs).GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First().Name);
                foreach (var (sid, w) in Exploration.Top(mine.Select(x => (x.D.StudioRefs.Select(g => g.Id), x.A.Weight, WorkOf(x.D, x.A.Id))), min, max))
                {
                    var id = sid.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    Discover("studio", t, new Dictionary<string, string> { [t == "tv" ? "network" : "studio"] = id }, w, Texts.Pack(t == "tv" ? "From the {0} network" : "From the {0} studio", names[sid]));
                }
            }
        }

        if (cfg.ExtendedByLanguage)
        {
            foreach (var (code, share) in topLanguages)
            {
                foreach (var t in types)
                {
                    Discover("language", t, new Dictionary<string, string> { ["language"] = code }, share, Texts.Pack("Highly rated in {0} (original language)", LanguageLabel(code)));
                }
            }
        }

        // listes de découverte : la page 1 et des pages tirées au hasard du jour (propres au compte), en parallèle
        var jobPages = discoverJobs.Select((j, i) => (Job: j, Pages: Exploration.DailyPages($"{key}|{day}|{j.Source}|{j.Type}|{i}", j.Pages, depth))).ToList();
        var lists = await Task.WhenAll(jobPages.Select(jp => Task.WhenAll(jp.Pages.Select(pg => _seerr.DiscoverAsync(cl, jp.Job.Type, jp.Job.Query, pg, ct))))).ConfigureAwait(false);
        for (int ji = 0; ji < jobPages.Count; ji++)
        {
            var job = jobPages[ji].Job;
            int rank = 0;
            foreach (var r in lists[ji].SelectMany(l => l))
            {
                Add(job.Source, r, job.Weight / (1.0 + (0.05 * rank++)), job.Reason);
            }
        }

        // sagas : volets manquants (ordre de sortie), avant les autres d'une même saga
        if (cfg.ExtendedSagas)
        {
            var sagas = liked.Where(x => x.D.CollectionId is not null).GroupBy(x => x.D.CollectionId!.Value)
                .Select(g => (Id: g.Key, Weight: g.Sum(x => x.A.Weight), Anchor: AnchorName(g.OrderByDescending(x => x.A.Weight).First().A.Id))).ToList();
            var parts = await Task.WhenAll(sagas.Select(sg => _seerr.CollectionAsync(cl, sg.Id, ct))).ConfigureAwait(false);
            for (int si = 0; si < sagas.Count; si++)
            {
                int rank = 0;
                foreach (var r in parts[si])
                {
                    Add("saga", r, sagas[si].Weight / (1.0 + (0.1 * rank++)), Texts.Pack("In the {0} saga", sagas[si].Anchor));
                }
            }
        }

        // auteurs : réalisateurs, créateurs, scénaristes récurrents → le reste de leur filmographie
        if (cfg.ExtendedByPeople && liked.Count > 0)
        {
            var names = liked.SelectMany(x => x.D.PeopleRefs).GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First().Name);
            var people = Exploration.Top(liked.Select(x => (x.D.PeopleRefs.Select(g => g.Id), x.A.Weight, WorkOf(x.D, x.A.Id))), Math.Clamp(cfg.ExtendedPeopleMinTitles, 1, 50), Math.Clamp(cfg.ExtendedPeople, 0, 50));
            var works = await Task.WhenAll(people.Select(pp => _seerr.PersonWorksAsync(cl, pp.Item, ct))).ConfigureAwait(false);
            for (int pi = 0; pi < people.Count; pi++)
            {
                // seulement ce qui partage un genre avec les titres aimés qui ont désigné la personne
                var pg = liked.Where(x => x.D.PeopleRefs.Any(g => g.Id == people[pi].Item)).SelectMany(x => x.D.GenreRefs.Select(g => g.Id)).Distinct().ToList();
                foreach (var r in works[pi].Where(r => Exploration.SharesGenre(pg, r.Genres, r.MediaType)))
                {
                    Add("people", r, people[pi].Weight * (0.5 + (r.Vote / 20.0)), Texts.Pack("By {0}", names[people[pi].Item]));
                }
            }
        }

        // fusion à parts équilibrées (aucune source ne prend tout), puis fiches détaillées du budget seulement
        static IReadOnlyList<string> Ordered(Dictionary<string, (double Score, string Reason)>? m)
            => m is null ? Array.Empty<string>() : m.OrderByDescending(kv => kv.Value.Score).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key).ToList();
        var sources = new List<Exploration.Source>
        {
            new("related", Ordered(bySource.GetValueOrDefault("related")), 3),
            new("saga", Ordered(bySource.GetValueOrDefault("saga")), 2),
            new("people", Ordered(bySource.GetValueOrDefault("people")), 2),
            new("cross", Ordered(bySource.GetValueOrDefault("cross")), 1),
            new("keyword", Ordered(bySource.GetValueOrDefault("keyword")), 1),
            new("gems", Ordered(bySource.GetValueOrDefault("gems")), 1),
            new("genre", Ordered(bySource.GetValueOrDefault("genre")), 1),
            new("studio", Ordered(bySource.GetValueOrDefault("studio")), 1),
            new("language", Ordered(bySource.GetValueOrDefault("language")), 1),
            new("top", Ordered(bySource.GetValueOrDefault("top")), 1),
        };
        var merged = Exploration.Merge(sources, Math.Clamp(cfg.ExtendedDetails, 10, 2000));
        var details = await Task.WhenAll(merged.Select(m =>
        {
            return Exploration.TryTmdbKey(m.Key, out var type, out var tid) ? _seerr.DetailsAsync(cl, type, tid, ct) : Task.FromResult<SeerrDetails?>(null);
        })).ConfigureAwait(false);

        var policy = PolicyOf(u);
        var country = cfg.ClassificationCountry();
        var ids = new List<string>();
        var agree = new Dictionary<string, double>(StringComparer.Ordinal);
        var reasons = new Dictionary<string, string>(StringComparer.Ordinal);
        var sourceOf = new Dictionary<string, string>(StringComparer.Ordinal);
        var kept = new Dictionary<string, SeerrDetails>(StringComparer.Ordinal);
        for (int i = 0; i < merged.Count; i++)
        {
            var (k, source) = merged[i];
            var d = details[i];
            if (d is null || d.MediaStatus is 2 or 3 or 4 or 5 or 6 || !ParentalAllowed(policy, d, country)
                || (d.VoteCount ?? 0) < minVotesAll
                || (minRuntime > 0 && d.Runtime is int rt && rt < minRuntime)   // court métrage (durée inconnue : gardé)
                || Exploration.IsReEdit(d.KeywordRefs.Select(x => x.Name))     // remontage de films existants
                || d.ReleaseDate is null || string.CompareOrdinal(d.ReleaseDate, today) > 0)   // pas encore sorti
            {
                continue;
            }

            var id = "tmdb:" + k;
            if (!titles.ContainsKey(id))
            {
                titles[id] = ExternalTitle(d, id, colls);
            }

            ids.Add(id);
            kept[id] = d;
            sourceOf[id] = source;
            agree[id] = count.GetValueOrDefault(k) / (double)Math.Max(1, anchors.Count);
            reasons[id] = source == "related"
                ? (because.TryGetValue(id, out var b) && b.Length > 0 ? Texts.Pack(becauseTpl.GetValueOrDefault(id, "Because you liked {0}"), b) : string.Empty)
                : bySource[source][k].Reason;
        }

        var found = bySource.ToDictionary(kv => kv.Key, kv => kv.Value.Count, StringComparer.Ordinal);
        return new ExtCandidates(ids, agree, because, reasons, sourceOf, found, kept);
    }
}
