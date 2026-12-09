using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RecoPlus.Data;
using Jellyfin.Plugin.RecoPlus.Seerr;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Service;

// The library assembled for a computation (titles, collections, reviews), Playback Reporting dates, sagas.
public sealed partial class RecoService
{
    /// <summary>Dates de Playback Reporting : premier et dernier lancement réels de chaque élément par compte.</summary>
    private sealed record PrDates(IReadOnlyDictionary<(Guid, Guid), double> First, IReadOnlyDictionary<(Guid, Guid), double> Last);

    private PrDates? PlaybackReporting(bool force)
    {
        if (!force && _prCache is not null && DateTime.UtcNow - _prAt < TimeSpan.FromHours(6))
        {
            return _prCache;
        }

        try
        {
            _prCache = ReadPr(out var st);
            Status.PlaybackReporting = st;
        }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or TypeLoadException or DllNotFoundException or TypeInitializationException)
        {
            // pilote SQLite absent de cet environnement : on s'en passe
            Status.PlaybackReporting = Texts.Pack("unavailable ({0})", ex.GetType().Name);
            _prCache = null;
        }

        _prAt = DateTime.UtcNow;
        return _prCache;
    }

    // anciens lancements rattachés au titre actuel (fichiers remplacés par Radarr/Sonarr) : il faut la bibliothèque
    private PrDates ReadPr(out string status)
    {
        var rows = _pr.FirstStarts(out status);
        var lib = _index.Get();
        var movies = HistoryMath.NameIndex(lib.Titles.Values.Where(t => t.Kind == TitleKind.Movie && !t.External).Select(t => (Guid.ParseExact(t.Id, "N"), t.Name)));
        var series = HistoryMath.NameIndex(lib.Titles.Values.Where(t => t.Kind == TitleKind.Series && !t.External).Select(t => (Guid.ParseExact(t.Id, "N"), t.Name)));
        bool Known(Guid g) => lib.Titles.ContainsKey(g.ToString("N")) || lib.EpisodeSeries.ContainsKey(g);
        var map = HistoryMath.MapPlaybackStarts(rows, Known, movies, series, out var remapped);
        if (remapped > 0)
        {
            status = Texts.Pack("{0}, {1} plays from old files reattached", status, remapped);
        }

        return new PrDates(map, HistoryMath.MapPlaybackLasts(rows, Known, movies, series));
    }

    /// <summary>
    /// Données d'un calcul à partir des historiques : titres (copies, date d'ajout effective), sagas, votes TMDb (fiches
    /// Seerr en cache, complétées au calcul complet), demandes et listes de suivi Seerr, masquages et avis de Jellyfin
    /// Enhanced. Sans client Seerr (calibrage), rien n'est demandé à Seerr : seul le cache sert. Modifie les historiques.
    /// </summary>
    private async Task<(Dictionary<string, Title> Titles, Dictionary<string, List<string>> Colls, Dictionary<string, string> TmdbOf,
        Dictionary<string, Dictionary<string, double>> Reviews, Dictionary<string, HashSet<string>> HiddenTmdb)> Assemble(LibrarySnapshot lib,
        Dictionary<string, Dictionary<string, Interaction>> hist, IReadOnlyList<User> users, SeerrSnapshot seerr, SeerrClient? cl, bool full,
        Configuration.PluginConfiguration cfg, CancellationToken ct)
    {
        // titres : copies de la bibliothèque (date d'ajout effective = min(ajout, premier contact connu))
        var titles = lib.Titles.ToDictionary(kv => kv.Key, kv => kv.Value.Copy(), StringComparer.Ordinal);
        foreach (var h in hist.Values)
        {
            foreach (var (tid, x) in h)
            {
                if (x.Start != 0 && titles.TryGetValue(tid, out var t) && (t.Added is null || x.Start < t.Added))
                {
                    t.Added = x.Start;
                }
            }
        }

        var colls = lib.Collections.ToDictionary(kv => kv.Key, kv => kv.Value.ToList(), StringComparer.Ordinal);
        var tmdbOf = lib.ByTmdb.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.Ordinal);

        // confiance dans les notes : nombre de votes TMDb, lu dans les fiches Seerr en cache ; au calcul complet, on
        // complète au plus 150 fiches manquantes (le cache se remplit en quelques nuits, sans charger Seerr)
        if (cfg.UseSeerrVotes)
        {
            var keys = new List<(Title T, string Type, int Tmdb)>();
            foreach (var (id, t) in titles)
            {
                if (!t.External && tmdbOf.TryGetValue(id, out var tk) && Exploration.TryTmdbKey(tk, out var type, out var tid))
                {
                    keys.Add((t, type, tid));
                }
            }

            // au plus 150 fiches manquantes par calcul complet, demandées en parallèle
            if (full && seerr.Ok && cl is not null)
            {
                await Task.WhenAll(keys.Where(k => _seerr.CachedDetails(k.Type, k.Tmdb)?.VoteCount is null).Take(150)
                    .Select(k => _seerr.DetailsAsync(cl, k.Type, k.Tmdb, ct, requireVotes: true))).ConfigureAwait(false);
                _seerr.SaveCache();
            }

            foreach (var (t, type, tmdb) in keys)
            {
                if (_seerr.CachedDetails(type, tmdb)?.VoteCount is int v)
                {
                    t.Votes = v;
                }
            }
        }

        // demandes Seerr → signal (titre voulu) ; titres demandés absents → titres externes (profil seulement)
        if (seerr.Ok)
        {
            // fiches des titres demandés hors bibliothèque : chargées en parallèle d'abord (ensuite lues dans le cache) ;
            // sans client (calibrage) : le cache seul
            await Task.WhenAll(cl is null ? Array.Empty<Task>() : seerr.RequestsByUser.Where(kv => hist.ContainsKey(kv.Key)).SelectMany(kv => kv.Value)
                .Where(r => r.RequestStatus != 3 && !lib.ByTmdb.ContainsKey(r.MediaType + ":" + r.TmdbId))
                .DistinctBy(r => r.MediaType + ":" + r.TmdbId)
                .Select(r => (Task)_seerr.DetailsAsync(cl, r.MediaType, r.TmdbId, ct)).ToArray()).ConfigureAwait(false);

            foreach (var (jf, reqs) in seerr.RequestsByUser)
            {
                if (!hist.TryGetValue(jf, out var h))
                {
                    continue;
                }

                foreach (var r in reqs.Where(r => r.RequestStatus != 3)) // refusées ignorées
                {
                    var key = r.MediaType + ":" + r.TmdbId;
                    string? id = lib.ByTmdb.TryGetValue(key, out var lid) ? lid : null;
                    if (id is null)
                    {
                        var d = cl is null ? _seerr.CachedDetails(r.MediaType, r.TmdbId) : await _seerr.DetailsAsync(cl, r.MediaType, r.TmdbId, ct).ConfigureAwait(false);
                        if (d is null || d.Adult)
                        {
                            continue;
                        }

                        id = "tmdb:" + key;
                        if (!titles.ContainsKey(id))
                        {
                            titles[id] = ExternalTitle(d, id, colls);
                        }
                    }

                    if (!h.TryGetValue(id, out var x))
                    {
                        h[id] = x = new Interaction { Title = id };
                    }

                    x.Requested = x.Requested == 0 ? Unix(r.CreatedAt) : Math.Min(x.Requested, Unix(r.CreatedAt));
                }
            }

            // liste de suivi Seerr : intention plus faible qu'une demande, même traitement (titres de la bibliothèque,
            // ou titres externes déjà connus — on n'interroge pas Seerr pour chaque titre suivi)
            if (cfg.UseSeerrWatchlist)
            {
                foreach (var (jf, list) in seerr.WatchlistByUser)
                {
                    if (!hist.TryGetValue(jf, out var h))
                    {
                        continue;
                    }

                    foreach (var w in list)
                    {
                        var key = w.MediaType + ":" + w.TmdbId;
                        string? id = lib.ByTmdb.TryGetValue(key, out var lid) ? lid : titles.ContainsKey("tmdb:" + key) ? "tmdb:" + key : null;
                        if (id is null)
                        {
                            var d = _seerr.CachedDetails(w.MediaType, w.TmdbId);
                            if (d is null || d.Adult)
                            {
                                continue;
                            }

                            id = "tmdb:" + key;
                            titles[id] = ExternalTitle(d, id, colls);
                        }

                        if (!h.TryGetValue(id, out var x))
                        {
                            h[id] = x = new Interaction { Title = id };
                        }

                        double at = Unix(w.CreatedAt);
                        x.Watchlisted = x.Watchlisted == 0 ? at : Math.Min(x.Watchlisted, at);
                    }
                }
            }
        }

        // un « J'aime » de Jellyfin sur un titre de la liste de suivi pas encore vu n'est pas un avis : c'est la liste de
        // suivi elle-même (que Seerr ou Jellyfin Enhanced reportent dans Jellyfin) ; l'intention compte déjà comme telle.
        // Vu et toujours aimé : un avis. Un avis noté (ci-dessous) reste un avis.
        foreach (var h in hist.Values)
        {
            foreach (var x in h.Values)
            {
                if (Core.LikeIsWatchlistIntent(x, titles.TryGetValue(x.Title, out var wt) ? wt.Kind : null))
                {
                    x.Rating = null;
                }
            }
        }

        // Jellyfin Enhanced : « pas intéressé » (masqué partout) et avis notés — ce que le compte a dit explicitement
        var hiddenTmdb = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var reviews = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        if (cfg.UseJellyfinEnhanced)
        {
            var fb = _je.ReadAll(users.Select(u => u.Id));
            Status.JellyfinEnhanced = _je.State;
            foreach (var (jf, f) in fb)
            {
                if (!hist.TryGetValue(jf, out var h))
                {
                    continue;
                }

                hiddenTmdb[jf] = f.HiddenTmdb;
                Interaction Get(string id) => h.TryGetValue(id, out var x) ? x : h[id] = new Interaction { Title = id };
                foreach (var id in f.HiddenItems.Where(titles.ContainsKey)
                             .Concat(f.HiddenTmdb.Select(k => lib.ByTmdb.GetValueOrDefault(k)).OfType<string>()).Distinct())
                {
                    Get(id).Hidden = true;
                }

                foreach (var (k, stars) in f.Ratings)
                {
                    var id = lib.ByTmdb.TryGetValue(k, out var lid) ? lid : titles.ContainsKey("tmdb:" + k) ? "tmdb:" + k : null;
                    if (id is not null)
                    {
                        Get(id).Rating = HistoryMath.ReviewRating(stars); // un avis prime sur la note ou le pouce Jellyfin
                        if (!reviews.TryGetValue(id, out var by))
                        {
                            reviews[id] = by = new Dictionary<string, double>(StringComparer.Ordinal);
                        }

                        by[jf] = stars;                                    // avis du foyer, pour les autres comptes
                    }
                }
            }
        }
        else
        {
            Status.JellyfinEnhanced = "disabled";
        }

        return (titles, colls, tmdbOf, reviews, hiddenTmdb);
    }

    /// <summary>
    /// Jeu de données pour le calibrage : les mêmes données que le calcul (comptes ignorés exclus, historiques complets,
    /// demandes et listes de suivi Seerr, votes TMDb, masquages et avis de Jellyfin Enhanced), sans aucun appel à Seerr :
    /// ce qui vient de Seerr est lu dans le dernier relevé et dans le cache des fiches.
    /// </summary>
    public async Task<Dataset> BuildCalibrationDatasetAsync(CancellationToken ct = default)
    {
        var cfg = Plugin.Instance!.Configuration;
        var lib = _index.Get();
        var pr = PlaybackReporting(true);
        var users = _users.GetUsers().Where(u => !Excluded(u.Id.ToString("N"))).ToList();
        var hist = new Dictionary<string, Dictionary<string, Interaction>>(StringComparer.Ordinal);
        var rows = _userData.ReadAll();
        foreach (var u in users)
        {
            hist[u.Id.ToString("N")] = _history.Build(u.Id, rows.GetValueOrDefault(u.Id), lib, pr?.First, pr?.Last).ToDictionary(kv => kv.Key, kv => kv.Value.Copy(), StringComparer.Ordinal);
        }

        var seerr = _seerr.Configured ? _seerr.Last : new SeerrSnapshot { Status = "disabled or not configured" };
        var (titles, colls, tmdbOf, reviews, _) = await Assemble(lib, hist, users, seerr, null, false, cfg, ct).ConfigureAwait(false);
        var ds = new Dataset
        {
            Titles = titles,
            Users = hist,
            Collections = colls,
            Reviews = reviews,
            Now = Unix(DateTime.UtcNow),
            LocalHour = LocalHourFunc(cfg),
            HomeOrigins = HomeOriginsOf(users, cfg),
        };
        ApplySagas(ds, lib, tmdbOf);
        return ds;
    }

    /// <summary>
    /// Accord TMDb des titres de la bibliothèque pour chaque compte (<see cref="TmdbSignal"/>) : recommandations et
    /// similaires TMDb de ses titres les plus aimés, lus via Seerr (cache de 3 jours partagé avec le mode étendu, au
    /// rythme borné de Seerr), ramenés aux titres de la bibliothèque. Seerr injoignable : listes vides, rien ne change.
    /// </summary>
    private async Task<Dictionary<string, Dictionary<string, double>>> LibraryAgreement(IReadOnlyList<User> targets, Context ctx,
        LibrarySnapshot lib, Dictionary<string, string> tmdbOf, SeerrClient cl, Configuration.PluginConfiguration cfg, CancellationToken ct)
    {
        int pages = Math.Clamp(cfg.ExtendedPages, 1, 10);
        int n = Math.Clamp(cfg.TmdbLibraryAnchors, 1, 200);
        var anchorsOf = new Dictionary<string, List<(double W, string Key)>>(StringComparer.Ordinal);
        foreach (var u in targets)
        {
            var key = u.Id.ToString("N");
            var sig = ctx.Sig.GetValueOrDefault(key);
            if (sig is null)
            {
                continue;
            }

            anchorsOf[key] = sig.Where(e => e.Value > 0 && ctx.Ds.Titles.TryGetValue(e.Key, out var t) && !t.External && tmdbOf.ContainsKey(e.Key))
                .OrderByDescending(e => e.Value).ThenBy(e => e.Key, StringComparer.Ordinal).Take(n)
                .Select(e => (e.Value, tmdbOf[e.Key])).ToList();
        }

        var keys = anchorsOf.Values.SelectMany(l => l.Select(a => a.Key)).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var fetched = await Task.WhenAll(keys.Select(k =>
        {
            return Related(cl, k, pages, ct);
        })).ConfigureAwait(false);
        _seerr.SaveCache();

        // listes ramenées aux titres de la bibliothèque, dans l'ordre TMDb (recommandations puis similaires), sans doublon
        var lists = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        for (int i = 0; i < keys.Count; i++)
        {
            lists[keys[i]] = fetched[i].Select(r => lib.ByTmdb.GetValueOrDefault(r.MediaType + ":" + r.TmdbId)).OfType<string>()
                .Distinct(StringComparer.Ordinal).ToList();
        }

        var damp = TmdbSignal.Damping(lists.Values);
        var res = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        foreach (var (key, anchors) in anchorsOf)
        {
            res[key] = TmdbSignal.Agreement(anchors.Select(a => (a.W, lists.GetValueOrDefault(a.Key) ?? (IReadOnlyList<string>)Array.Empty<string>())).ToList(), damp);
        }

        int links = lists.Values.Sum(l => l.Count);
        Status.TmdbLibrary = Texts.Pack("{0} liked titles explored, {1} links to the library", keys.Count, links);
        return res;
    }

    /// <summary>
    /// Sagas du calcul (<see cref="Sagas.Refine"/>) : collections TMDb (métadonnées de Jellyfin, sinon fiches Seerr en
    /// cache), collections de Jellyfin cohérentes, suites par le nom ; les collections mélangées deviennent thématiques.
    /// </summary>
    private void ApplySagas(Dataset ds, LibrarySnapshot lib, Dictionary<string, string> tmdbOf)
    {
        var tc = new Dictionary<string, int>(lib.TmdbCollection, StringComparer.Ordinal);
        foreach (var (id, key) in tmdbOf)
        {
            if (!tc.ContainsKey(id) && key.StartsWith("movie:", StringComparison.Ordinal)
                && int.TryParse(key.AsSpan(6), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var tid)
                && _seerr.CachedDetails("movie", tid)?.CollectionId is int c && c > 0)
            {
                tc[id] = c;
            }
        }

        var r = Sagas.Refine(ds.Titles, ds.Collections, tc, Settings.SagaMax);
        ds.Collections.Clear();
        foreach (var (cid, items) in r.Collections)
        {
            ds.Collections[cid] = items;
        }

        ds.Thematic.Clear();
        ds.Thematic.UnionWith(r.Thematic);
        ds.LinkCollections();
    }
}
