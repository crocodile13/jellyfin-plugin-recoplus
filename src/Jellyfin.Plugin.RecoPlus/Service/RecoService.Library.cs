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
    /// <summary>Playback Reporting dates: real first and last start of each item per account.</summary>
    private sealed record PrDates(IReadOnlyDictionary<(Guid, Guid), double> First, IReadOnlyDictionary<(Guid, Guid), double> Last)
    {
        /// <summary>Up to when these dates are complete (<see cref="HistoryMath.LastPlay"/>).</summary>
        public double Until { get; init; }
    }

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
            // SQLite driver missing from this environment: do without it
            Status.PlaybackReporting = Texts.Pack("unavailable ({0})", ex.GetType().Name);
            _prCache = null;
        }

        _prAt = DateTime.UtcNow;
        return _prCache;
    }

    // old starts attached to the current title (files replaced by Radarr/Sonarr): the library is needed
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

        // an uninstalled Playback Reporting leaves its database: complete up to its newest play (a day of margin), not up to now
        double until = Math.Min(Core.Unix(DateTime.UtcNow), rows.Select(x => x.Last).DefaultIfEmpty(0).Max() + Core.Day);
        return new PrDates(map, HistoryMath.MapPlaybackLasts(rows, Known, movies, series)) { Until = until };
    }

    /// <summary>
    /// The titles of a computation and what is known of them: each title (copies of the library, effective date added, TMDb
    /// votes), the sagas, the TMDb identifier of each library title, the accounts' reviews and the TMDb titles each account
    /// hid (Jellyfin Enhanced).
    /// </summary>
    private sealed record Catalogue(Dictionary<string, Title> Titles, Dictionary<string, List<string>> Collections, Dictionary<string, string> TmdbOf,
        Dictionary<string, Dictionary<string, double>> Reviews, Dictionary<string, HashSet<string>> HiddenTmdb);

    /// <summary>
    /// A computation's catalogue from the histories: titles (copies, effective date added), sagas, TMDb votes (Seerr detail
    /// pages in cache, completed at the full computation), Seerr requests and watchlists, Jellyfin Enhanced hidden items and
    /// reviews. Without a Seerr client (calibration), nothing is asked of Seerr: only the cache serves. Modifies the histories.
    /// </summary>
    private async Task<Catalogue> Assemble(LibrarySnapshot lib,
        Dictionary<string, Dictionary<string, Interaction>> hist, IReadOnlyList<User> users, SeerrSnapshot seerr, SeerrClient? cl, bool full,
        Configuration.PluginConfiguration cfg, CancellationToken ct)
    {
        // titles: copies of the library (effective date added = min(addition, first known contact))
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

        var cat = new Catalogue(titles, lib.Collections.ToDictionary(kv => kv.Key, kv => kv.Value.ToList(), StringComparer.Ordinal),
            lib.ByTmdb.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.Ordinal),
            new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal), new Dictionary<string, HashSet<string>>(StringComparer.Ordinal));

        // trust in the ratings: number of TMDb votes, read in the cached Seerr detail pages; at the full computation, at most
        // 150 missing pages are completed (the cache fills in a few nights, without loading Seerr)
        if (cfg.UseSeerrVotes)
        {
            await ReadVotes(cat, seerr, cl, full, ct).ConfigureAwait(false);
        }

        // Seerr requests → signal (title wanted); requested titles missing → external titles (profile only)
        if (seerr.Known)
        {
            await AddRequests(cat, lib, hist, seerr, cl, ct).ConfigureAwait(false);
            if (cfg.UseSeerrWatchlist)
            {
                AddWatchlists(cat, lib, hist, seerr);
            }
        }

        LikesOnTheWatchlistAreIntentions(cat, hist);

        // Jellyfin Enhanced: « not interested » (hidden everywhere) and rated reviews — what the account said explicitly
        if (cfg.UseJellyfinEnhanced)
        {
            AddJellyfinEnhanced(cat, lib, hist, users);
        }
        else
        {
            Status.JellyfinEnhanced = "disabled";
        }

        return cat;
    }

    // the TMDb votes of the library titles, from the cached detail pages (150 missing ones completed at a full computation)
    private async Task ReadVotes(Catalogue cat, SeerrSnapshot seerr, SeerrClient? cl, bool full, CancellationToken ct)
    {
        var keys = new List<(Title T, string Type, int Tmdb)>();
        foreach (var (id, t) in cat.Titles)
        {
            if (!t.External && cat.TmdbOf.TryGetValue(id, out var tk) && Exploration.TryTmdbKey(tk, out var type, out var tid))
            {
                keys.Add((t, type, tid));
            }
        }

        // at most 150 missing detail pages per full computation, asked in parallel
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

    // each account's Seerr requests: the title wanted (a requested title outside the library becomes an external title)
    private async Task AddRequests(Catalogue cat, LibrarySnapshot lib, Dictionary<string, Dictionary<string, Interaction>> hist, SeerrSnapshot seerr,
        SeerrClient? cl, CancellationToken ct)
    {
        // detail pages of the requested titles outside the library: loaded in parallel first (then read from the cache);
        // without a client (calibration): the cache only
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

            foreach (var r in reqs.Where(r => r.RequestStatus != 3)) // declined ones ignored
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
                    if (!cat.Titles.ContainsKey(id))
                    {
                        cat.Titles[id] = ExternalTitle(d, id, cat.Collections);
                    }
                }

                if (!h.TryGetValue(id, out var x))
                {
                    h[id] = x = new Interaction { Title = id };
                }

                x.Requested = x.Requested > 0 ? Math.Min(x.Requested, Core.Unix(r.CreatedAt)) : Core.Unix(r.CreatedAt);   // the first request; 0 = none yet
            }
        }

    }

    // Seerr watchlist: an intention weaker than a request, same treatment (library titles, or external titles already known —
    // Seerr is not queried for each followed title)
    private void AddWatchlists(Catalogue cat, LibrarySnapshot lib, Dictionary<string, Dictionary<string, Interaction>> hist, SeerrSnapshot seerr)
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
                string? id = lib.ByTmdb.TryGetValue(key, out var lid) ? lid : cat.Titles.ContainsKey("tmdb:" + key) ? "tmdb:" + key : null;
                if (id is null)
                {
                    var d = _seerr.CachedDetails(w.MediaType, w.TmdbId);
                    if (d is null || d.Adult)
                    {
                        continue;
                    }

                    id = "tmdb:" + key;
                    cat.Titles[id] = ExternalTitle(d, id, cat.Collections);
                }

                if (!h.TryGetValue(id, out var x))
                {
                    h[id] = x = new Interaction { Title = id };
                }

                double at = Core.Unix(w.CreatedAt);
                x.Watchlisted = x.Watchlisted > 0 ? Math.Min(x.Watchlisted, at) : at;   // the first date; 0 = none yet
            }
        }
    }

    // a Jellyfin « Like » on a watchlist title not watched yet is not an opinion: it is the watchlist itself (which Seerr or
    // Jellyfin Enhanced copy into Jellyfin); the intention already counts as such. Watched and still liked: an opinion. A
    // rated review stays an opinion.
    private static void LikesOnTheWatchlistAreIntentions(Catalogue cat, Dictionary<string, Dictionary<string, Interaction>> hist)
    {
        var intents = hist.Values.SelectMany(h => h.Values)
            .Where(x => Core.LikeIsWatchlistIntent(x, cat.Titles.TryGetValue(x.Title, out var wt) ? wt.Kind : null)).ToList();
        foreach (var x in intents)
        {
            x.Rating = null;
        }
    }

    // Jellyfin Enhanced: titles each account hid (« not interested ») and its rated reviews, also kept for the household
    private void AddJellyfinEnhanced(Catalogue cat, LibrarySnapshot lib, Dictionary<string, Dictionary<string, Interaction>> hist, IReadOnlyList<User> users)
    {
        var fb = _je.ReadAll(users.Select(u => u.Id));
        Status.JellyfinEnhanced = _je.State;
        foreach (var (jf, f) in fb)
        {
            if (!hist.TryGetValue(jf, out var h))
            {
                continue;
            }

            cat.HiddenTmdb[jf] = f.HiddenTmdb;
            Interaction Get(string id) => h.TryGetValue(id, out var x) ? x : h[id] = new Interaction { Title = id };
            foreach (var id in f.HiddenItems.Where(cat.Titles.ContainsKey)
                         .Concat(f.HiddenTmdb.Select(k => lib.ByTmdb.GetValueOrDefault(k)).OfType<string>()).Distinct())
            {
                Get(id).Hidden = true;
            }

            foreach (var (k, stars) in f.Ratings)
            {
                var id = lib.ByTmdb.TryGetValue(k, out var lid) ? lid : cat.Titles.ContainsKey("tmdb:" + k) ? "tmdb:" + k : null;
                if (id is not null)
                {
                    Get(id).Rating = HistoryMath.ReviewRating(stars); // a review comes before the Jellyfin rating or thumb
                    if (!cat.Reviews.TryGetValue(id, out var by))
                    {
                        cat.Reviews[id] = by = new Dictionary<string, double>(StringComparer.Ordinal);
                    }

                    by[jf] = stars;                                    // household reviews, for the other accounts
                }
            }
        }
    }


    /// <summary>
    /// Dataset for calibration: the same data as the computation (ignored accounts excluded, full histories, Seerr requests
    /// and watchlists, TMDb votes, Jellyfin Enhanced hidden items and reviews), without any call to Seerr: what comes from
    /// Seerr is read from the last read and from the detail pages cache.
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
            hist[u.Id.ToString("N")] = _history.Build(u.Id, rows.GetValueOrDefault(u.Id), lib, pr?.First, pr?.Last, pr?.Until ?? 0).ToDictionary(kv => kv.Key, kv => kv.Value.Copy(), StringComparer.Ordinal);
        }

        var seerr = _seerr.Configured ? _seerr.Last : new SeerrSnapshot { Status = "disabled or not configured" };
        var cat = await Assemble(lib, hist, users, seerr, null, false, cfg, ct).ConfigureAwait(false);
        var ds = new Dataset
        {
            Titles = cat.Titles,
            Users = hist,
            Collections = cat.Collections,
            Reviews = cat.Reviews,
            Now = Core.Unix(DateTime.UtcNow),
            LocalHour = LocalHourFunc(cfg),
            HomeOrigins = HomeOriginsOf(users, cfg),
        };
        ApplySagas(ds, lib, cat.TmdbOf);
        return ds;
    }

    /// <summary>
    /// TMDb agreement of the library titles for each account (<see cref="TmdbSignal"/>): TMDb recommendations and similar
    /// titles of its most liked titles, read through Seerr (3-day cache shared with the extended mode, at Seerr's bounded
    /// pace), brought back to the library titles. Seerr unreachable: empty lists, nothing changes.
    /// </summary>
    private async Task<Dictionary<string, Dictionary<string, double>>> LibraryAgreement(IReadOnlyList<User> targets, Corpus corpus, SeerrClient cl,
        CancellationToken ct)
    {
        int pages = Math.Clamp(corpus.Cfg.ExtendedPages, 1, 10);
        int n = Math.Clamp(corpus.Cfg.TmdbLibraryAnchors, 1, 200);
        var anchorsOf = new Dictionary<string, List<(double W, string Key)>>(StringComparer.Ordinal);
        foreach (var key in targets.Select(u => u.Id.ToString("N")))
        {
            var sig = corpus.Context.Sig.GetValueOrDefault(key);
            if (sig is null)
            {
                continue;
            }

            anchorsOf[key] = sig.Where(e => e.Value > 0 && corpus.Context.Ds.Titles.TryGetValue(e.Key, out var t) && !t.External && corpus.TmdbOf.ContainsKey(e.Key))
                .OrderByDescending(e => e.Value).ThenBy(e => e.Key, StringComparer.Ordinal).Take(n)
                .Select(e => (e.Value, corpus.TmdbOf[e.Key])).ToList();
        }

        var keys = anchorsOf.Values.SelectMany(l => l.Select(a => a.Key)).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var fetched = await Task.WhenAll(keys.Select(k =>
        {
            return Related(cl, k, pages, ct);
        })).ConfigureAwait(false);
        _seerr.SaveCache();

        // lists brought back to the library titles, in TMDb order (recommendations then similar), without duplicates
        var lists = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        for (int i = 0; i < keys.Count; i++)
        {
            lists[keys[i]] = fetched[i].Select(r => corpus.Library.ByTmdb.GetValueOrDefault(r.MediaType + ":" + r.TmdbId)).OfType<string>()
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
    /// Sagas of the computation (<see cref="Sagas.Refine"/>): TMDb collections (Jellyfin metadata, otherwise cached Seerr
    /// detail pages), consistent Jellyfin collections, sequels by name; mixed collections become thematic.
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
