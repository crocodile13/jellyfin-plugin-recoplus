using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RecoPlus.Data;
using Jellyfin.Plugin.RecoPlus.Seerr;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Service;

// Exploration of the catalogue outside the library for one account: leads per source, merged, detailed, kept.
public sealed partial class RecoService
{
    private static readonly string[] ExploredTypes = { "movie", "tv" };

    /// <summary>A liked title's name (for « Because you liked … »), empty if unknown.</summary>
    private static string NameOf(Dictionary<string, Title> titles, string id) => titles.TryGetValue(id, out var at) ? at.Name : string.Empty;

    /// <summary>An original language's name, translated when rendered (the code itself if unknown).</summary>
    private static string LanguageLabel(string code) => Exploration.LanguageNames.TryGetValue(code, out var ln) ? Texts.Translatable(ln) : code;

    private static string Inv(int v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The strongest leads of an account's liked titles.</summary>
    private sealed record Profile(Dictionary<int, string> GenreNames, Dictionary<int, string> KeywordNames, List<(int Item, double Weight)> TopGenres,
        List<(int Item, double Weight)> TopKeywords, List<(string Item, double Weight)> TopLanguages);

    /// <summary>
    /// One account's exploration in progress (one call of <see cref="ExtendedCandidates"/>, never shared): leads per source,
    /// which liked titles cite each related title, and the discovery searches planned.
    /// </summary>
    private sealed class Leads(LibrarySnapshot lib, SeerrSnapshot seerr, Dictionary<string, Interaction> seen, HashSet<string> wished,
        Dictionary<string, Title> titles, bool proposeMarked, int minVotesAll)
    {
        /// <summary>Fewest TMDb votes a title outside the library needs, from any source.</summary>
        public int MinVotesAll => minVotesAll;

        /// <summary>Leads per source: title → (score in the source, reason); the best lead of a title in a source is kept.</summary>
        public Dictionary<string, Dictionary<string, (double Score, string Reason)>> BySource { get; } = new(StringComparer.Ordinal);

        /// <summary>The liked titles (identifiers, the most liked first) whose TMDb recommendations or similar titles hold each title.</summary>
        public Dictionary<string, List<string>> CitedBy { get; } = new(StringComparer.Ordinal);

        /// <summary>« Because you liked … » (or « you're waiting for … ») a title; empty if there is none, or without a name.</summary>
        public string BecauseOf(string? likedId)
            => likedId is not null && NameOf(titles, likedId) is { Length: > 0 } name ? Texts.Pack(Exploration.BecauseTemplate(seen.GetValueOrDefault(likedId)), name) : string.Empty;

        public List<(string Source, string Type, Dictionary<string, string> Query, int Pages, double Weight, string Reason)> Jobs { get; } = new();

        /// <summary>Base query of the rated discovery searches.</summary>
        public Dictionary<string, string> Rated { get; set; } = new(StringComparer.Ordinal);

        public int Pages { get; set; } = 1;

            public bool Skip(SeerrResult r, string k)
                => r.Adult || SeerrMedia.Handled(r.MediaStatus) || lib.ByTmdb.ContainsKey(k) || seerr.Requested.Contains(k) || wished.Contains(k)
                   || HistoryRules.Known(seen, "tmdb:" + k, proposeMarked)
                   || (r.VoteCount > 0 && r.VoteCount < minVotesAll);   // few votes known from the list already: no need to ask for its details

            public void Add(string source, SeerrResult r, double score, string reason)
            {
                var k = r.MediaType + ":" + r.TmdbId;
                if (Skip(r, k))
                {
                    return;
                }

                if (!BySource.TryGetValue(source, out var m))
                {
                    BySource[source] = m = new Dictionary<string, (double, string)>(StringComparer.Ordinal);
                }

                if (!m.TryGetValue(k, out var cur) || score > cur.Score)
                {
                    m[k] = (score, reason);
                }
            }

            public void Discover(string source, string type, Dictionary<string, string> extra, double weight, string reason, int? pagesOverride = null)
            {
                var q = new Dictionary<string, string>(Rated, StringComparer.Ordinal);
                foreach (var (k, v) in extra)
                {
                    q[k] = v;
                }

                Jobs.Add((source, type, q, pagesOverride ?? Pages, weight, reason));
            }
    }

    /// <summary>
    /// Candidates outside the library, from several sources merged in balanced shares: recommendations and similar titles
    /// of the liked titles, missing instalments of sagas, filmographies of recurring authors, and the best rated of the
    /// favourite themes, genres, studios, languages and of all of TMDb. The lists sorted by rating are read at pages drawn
    /// by the chance of the day. Only the titles kept get detailed information; the engine then ranks them all the same
    /// way.
    /// </summary>
    private async Task<ExtCandidates> ExtendedCandidates(User u, Corpus corpus, SeerrClient cl, CancellationToken ct)
    {
        var cfg = corpus.Cfg;
        var key = u.Id.ToString("N");
        var day = Exploration.Day(corpus.At);
        var sig = corpus.Context.Sig.GetValueOrDefault(key) ?? new Dictionary<string, double>();
        var anchors = sig.Where(e => e.Value > 0).OrderByDescending(e => e.Value)
            .Select(e => (Id: e.Key, Tmdb: corpus.TmdbOf.GetValueOrDefault(e.Key) ?? (e.Key.StartsWith("tmdb:", StringComparison.Ordinal) ? e.Key[5..] : null), Weight: e.Value))
            .Where(a => a.Tmdb is not null)
            .Take(Math.Clamp(cfg.ExtendedAnchors, 1, 500))
            .ToList();
        var seen = corpus.Context.Hist.GetValueOrDefault(key) ?? new Dictionary<string, Interaction>();
        // every source: a TMDb rating means nothing with a handful of votes (short films, previews, titles not released yet
        // rated by a few fans)
        int minVotesAll = Math.Clamp(cfg.ExtendedMinVotesAll, 0, 1_000_000);
        var wished = corpus.Seerr.Wished(key);   // requests and watchlist: the account already wants them (details cached or not)
        var leads = new Leads(corpus.Library, corpus.Seerr, seen, wished, corpus.Titles, cfg.PresentedOffersMarked(), minVotesAll);
        await RelatedLeads(leads, cl, anchors, cfg, ct).ConfigureAwait(false);

        // 2) details of the liked titles: their genres, themes, authors, studios, language and saga orient the exploration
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
            ["language"] = "all",                                  // ORIGINAL language: all (except the « languages » source)
        };
        int dPages = Math.Clamp(cfg.ExtendedDiscoverPages, 1, 10), depth = Math.Clamp(cfg.ExtendedDiscoverDepth, 1, 50);
        (leads.Rated, leads.Pages) = (rated, dPages);
        if (cfg.ExtendedTopRated)
        {
            var votes = Math.Clamp(cfg.ExtendedTopRatedMinVotes, 0, 1_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (var t in ExploredTypes)
            {
                leads.Discover("top", t, new Dictionary<string, string> { ["voteCountGte"] = votes }, 1, Texts.Pack("Among the top rated"), Math.Clamp(cfg.ExtendedTopRatedPages, 1, 10));
            }
        }
        var profile = ProfileOf(liked, cfg);
        PlanTopics(leads, profile, cfg);
        PlanCrossings(leads, profile, cfg);
        PlanGems(leads, profile, liked, cfg);
        PlanStudiosAndLanguages(leads, profile, liked, cfg);
        await RunDiscovery(leads, cl, key, day, depth, ct).ConfigureAwait(false);
        await SagaLeads(leads, cl, liked, corpus.Titles, cfg, ct).ConfigureAwait(false);
        await PeopleLeads(leads, cl, liked, cfg, ct).ConfigureAwait(false);
        return await Detailed(u, leads, cl, anchors.Count, liked.ToDictionary(x => x.A.Id, x => x.D, StringComparer.Ordinal), corpus, ct).ConfigureAwait(false);
    }

    /// <summary>Leads 1: TMDb recommendations and similar titles of the liked titles, counted per liked title that cites them.</summary>
    private async Task RelatedLeads(Leads leads, SeerrClient cl, List<(string Id, string? Tmdb, double Weight)> anchors,
        Configuration.PluginConfiguration cfg, CancellationToken ct)
    {
        // 1) recommendations and similar titles of the liked titles (in parallel; Seerr is limited to 4 simultaneous calls)
        int pages = Math.Clamp(cfg.ExtendedPages, 1, 10);
        var related = await Task.WhenAll(anchors.Select(a =>
        {
            return Related(cl, a.Tmdb, pages, ct);
        })).ConfigureAwait(false);
        for (int ai = 0; ai < anchors.Count; ai++)
        {
            var a = anchors[ai];
            foreach (var r in related[ai].DistinctBy(x => x.MediaType + ":" + x.TmdbId))
            {
                var k = r.MediaType + ":" + r.TmdbId;
                if (leads.Skip(r, k))
                {
                    continue;
                }

                if (!leads.CitedBy.TryGetValue(k, out var citing))
                {
                    leads.CitedBy[k] = citing = new List<string>();
                }

                citing.Add(a.Id);
                // offered by the most liked titles, by several liked titles, then the best rated (tie-break)
                var cur = leads.BySource.TryGetValue("related", out var rm) && rm.TryGetValue(k, out var c) ? c.Score : 0;
                leads.Add("related", r, cur + a.Weight + (r.Vote * 1e-4), string.Empty);
            }
        }
    }

    /// <summary>The strongest leads of the liked titles: genres, themes and original languages (shared by several sources).</summary>
    private static Profile ProfileOf(List<((string Id, string? Tmdb, double Weight) A, SeerrDetails D)> liked, Configuration.PluginConfiguration cfg)
    {
        // strongest leads of the liked titles: genres, themes, original languages (shared by several sources)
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

        return new Profile(genreNames, keywordNames, topGenres, topKeywords, topLanguages);
    }

    /// <summary>Searches planned: the favorite genres and the recurring themes.</summary>
    private static void PlanTopics(Leads leads, Profile profile, Configuration.PluginConfiguration cfg)
    {
        if (cfg.ExtendedByGenre)
        {
            foreach (var (gid, w) in profile.TopGenres.Take(Math.Clamp(cfg.ExtendedGenres, 0, 20)))
            {
                foreach (var t in ExploredTypes)
                {
                    var genreIds = Exploration.GenreFor(gid, t).ToList();
                    if (genreIds.Count > 0)
                    {
                        leads.Discover("genre", t, new Dictionary<string, string> { ["genre"] = string.Join("|", genreIds) }, w, Texts.Pack("Highly rated in {0}", profile.GenreNames[gid]));
                    }
                }
            }
        }

        if (cfg.ExtendedByKeyword)
        {
            foreach (var (kid, w) in profile.TopKeywords.Take(Math.Clamp(cfg.ExtendedKeywords, 0, 50)))
            {
                foreach (var t in ExploredTypes)
                {
                    leads.Discover("keyword", t, new Dictionary<string, string> { ["keywords"] = Inv(kid) }, w, Texts.Pack("On the theme “{0}”", profile.KeywordNames[kid]));
                }
            }
        }
    }

    /// <summary>Searches planned: crossings of the strongest leads (genre × theme, genre × original language).</summary>
    private static void PlanCrossings(Leads leads, Profile profile, Configuration.PluginConfiguration cfg)
    {
        // crossings: genre × theme and genre × original language (except English, already the majority everywhere), narrower
        // lists hence fewer votes required
        if (cfg.ExtendedCrossings && profile.TopGenres.Count > 0)
        {
            static List<(T Item, double Weight)> Norm<T>(IEnumerable<(T Item, double Weight)> l)
            {
                var x = l.ToList();
                double m = x.Count == 0 ? 1 : Math.Max(1e-9, x.Max(e => e.Weight));
                return x.Select(e => (e.Item, e.Weight / m)).ToList();
            }

            int maxCross = Math.Clamp(cfg.ExtendedCrossingsMax, 0, 30);
            var g5 = Norm(profile.TopGenres.Take(5));
            var byKeyword = Exploration.Pairs(g5, Norm(profile.TopKeywords.Take(5)), maxCross)
                .Select(p => (Genre: p.A, Extra: "keywords", Value: Inv(p.B), p.Weight, Reason: Texts.Pack("Highly rated in {0}, theme “{1}”", profile.GenreNames[p.A], profile.KeywordNames[p.B])));
            var byLanguage = Exploration.Pairs(g5, Norm(profile.TopLanguages.Where(l => l.Item != "en").Take(3)), maxCross)
                .Select(p => (Genre: p.A, Extra: "language", Value: p.B, p.Weight, Reason: Texts.Pack("Highly rated in {0}, in {1} (original language)", profile.GenreNames[p.A], LanguageLabel(p.B))));
            var votes = Inv(Math.Clamp(cfg.ExtendedMinVotes, 0, 1_000_000) / 2);
            foreach (var c in byKeyword.Concat(byLanguage).OrderByDescending(c => c.Weight).Take(maxCross))
            {
                foreach (var t in ExploredTypes)
                {
                    var genreIds = Exploration.GenreFor(c.Genre, t).ToList();
                    if (genreIds.Count > 0)
                    {
                        leads.Discover("cross", t, new Dictionary<string, string> { ["genre"] = string.Join("|", genreIds), [c.Extra] = c.Value, ["voteCountGte"] = votes }, c.Weight, c.Reason);
                    }
                }
            }
        }
    }

    /// <summary>Searches planned: little-known gems, across all genres and in the favorite genres.</summary>
    private static void PlanGems(Leads leads, Profile profile, List<((string Id, string? Tmdb, double Weight) A, SeerrDetails D)> liked, Configuration.PluginConfiguration cfg)
    {
        // gems: very well rated but little known (few votes), all genres and in the favourite genres
        if (cfg.ExtendedGems)
        {
            int lo = Math.Clamp(cfg.ExtendedGemMinVotes, 0, 1_000_000), hi = Math.Max(lo, Math.Clamp(cfg.ExtendedGemMaxVotes, 0, 1_000_000));
            var gem = new Dictionary<string, string>
            {
                ["voteAverageGte"] = Math.Clamp(cfg.ExtendedGemMinRating, 0, 10).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture),
                ["voteCountGte"] = Inv(lo),
                ["voteCountLte"] = Inv(hi),
            };
            foreach (var t in ExploredTypes)
            {
                // gems of all genres: only for an account whose tastes are already known (without any liked title, a gem drawn at
                // random from all of TMDb has no reason to be there; the best rated stay)
                if (liked.Count > 0)
                {
                    leads.Discover("gems", t, gem, 1, Texts.Pack("Little-known gem"));
                }

                foreach (var (gid, w) in profile.TopGenres.Take(Math.Clamp(cfg.ExtendedGemGenres, 0, 20)))
                {
                    var genreIds = Exploration.GenreFor(gid, t).ToList();
                    if (genreIds.Count > 0)
                    {
                        leads.Discover("gems", t, new Dictionary<string, string>(gem) { ["genre"] = string.Join("|", genreIds) }, 1 + w, Texts.Pack("Little-known gem in {0}", profile.GenreNames[gid]));
                    }
                }
            }
        }
    }

    /// <summary>Searches planned: recurring studios and networks, original languages that weigh in the liked titles.</summary>
    private static void PlanStudiosAndLanguages(Leads leads, Profile profile, List<((string Id, string? Tmdb, double Weight) A, SeerrDetails D)> liked, Configuration.PluginConfiguration cfg)
    {
        if (cfg.ExtendedByStudio && liked.Count > 0)
        {
            int min = Math.Clamp(cfg.ExtendedStudioMinTitles, 1, 50), max = Math.Clamp(cfg.ExtendedStudios, 0, 30);
            foreach (var t in ExploredTypes)
            {
                var mine = liked.Where(x => x.D.MediaType == t).ToList();
                var names = mine.SelectMany(x => x.D.StudioRefs).GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First().Name);
                foreach (var (sid, w) in Exploration.Top(mine.Select(x => (x.D.StudioRefs.Select(g => g.Id), x.A.Weight, WorkOf(x.D, x.A.Id))), min, max))
                {
                    var id = sid.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    leads.Discover("studio", t, new Dictionary<string, string> { [t == "tv" ? "network" : "studio"] = id }, w, FromName(leads, t == "tv" ? "From the {0} network" : "From the {0} studio", names[sid], mine.First(x => x.D.StudioRefs.Any(g => g.Id == sid)), cfg));
                }
            }
        }

        if (cfg.ExtendedByLanguage)
        {
            foreach (var (code, share) in profile.TopLanguages)
            {
                foreach (var t in ExploredTypes)
                {
                    leads.Discover("language", t, new Dictionary<string, string> { ["language"] = code }, share, Texts.Pack("Highly rated in {0} (original language)", LanguageLabel(code)));
                }
            }
        }
    }

    /// <summary>
    /// « By … », « From the … studio »; TMDb keeps some names in their own script (an author in Japanese) whatever the
    /// language asked: the most liked title that led there is named instead, unless the reader reads that script.
    /// </summary>
    private static string FromName(Leads leads, string template, string name, ((string Id, string? Tmdb, double Weight) A, SeerrDetails D) liked, Configuration.PluginConfiguration cfg)
        => SeerrClient.OtherScript(name, liked.D.OriginalLanguage, cfg.TmdbLanguage()) && leads.BecauseOf(liked.A.Id) is { Length: > 0 } because ? because : Texts.Pack(template, name);

    /// <summary>Runs the planned searches (page 1 and pages drawn by the account's chance of the day), in parallel.</summary>
    private async Task RunDiscovery(Leads leads, SeerrClient cl, string key, string day, int depth, CancellationToken ct)
    {
        // discovery lists: page 1 and pages drawn by the chance of the day (specific to the account), in parallel
        var jobPages = leads.Jobs.Select((j, i) => (Job: j, Pages: Exploration.DailyPages($"{key}|{day}|{j.Source}|{j.Type}|{i}", j.Pages, depth))).ToList();
        var lists = await Task.WhenAll(jobPages.Select(jp => Task.WhenAll(jp.Pages.Select(pg => _seerr.DiscoverAsync(cl, jp.Job.Type, jp.Job.Query, pg, ct))))).ConfigureAwait(false);
        for (int ji = 0; ji < jobPages.Count; ji++)
        {
            var job = jobPages[ji].Job;
            int rank = 0;
            foreach (var r in lists[ji].SelectMany(l => l))
            {
                leads.Add(job.Source, r, job.Weight / (1.0 + (0.05 * rank++)), job.Reason);
            }
        }
    }

    /// <summary>Leads: missing parts of the sagas with a liked title.</summary>
    private async Task SagaLeads(Leads leads, SeerrClient cl, List<((string Id, string? Tmdb, double Weight) A, SeerrDetails D)> liked, Dictionary<string, Title> titles,
        Configuration.PluginConfiguration cfg, CancellationToken ct)
    {
        // sagas: missing instalments (release order), before the others of the same saga
        if (cfg.ExtendedSagas)
        {
            var sagas = liked.Where(x => x.D.CollectionId is not null).GroupBy(x => x.D.CollectionId!.Value)
                .Select(g => (Id: g.Key, Weight: g.Sum(x => x.A.Weight), Anchor: NameOf(titles, g.OrderByDescending(x => x.A.Weight).First().A.Id))).ToList();
            var parts = await Task.WhenAll(sagas.Select(sg => _seerr.CollectionAsync(cl, sg.Id, ct))).ConfigureAwait(false);
            for (int si = 0; si < sagas.Count; si++)
            {
                int rank = 0;
                foreach (var r in parts[si])
                {
                    leads.Add("saga", r, sagas[si].Weight / (1.0 + (0.1 * rank++)), Texts.Pack("In the {0} saga", sagas[si].Anchor));
                }
            }
        }
    }

    /// <summary>Leads: the rest of the filmography of the recurring directors, creators and writers.</summary>
    private async Task PeopleLeads(Leads leads, SeerrClient cl, List<((string Id, string? Tmdb, double Weight) A, SeerrDetails D)> liked, Configuration.PluginConfiguration cfg, CancellationToken ct)
    {
        // authors: recurring directors, creators, writers → the rest of their filmography
        if (cfg.ExtendedByPeople && liked.Count > 0)
        {
            var names = liked.SelectMany(x => x.D.PeopleRefs).GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First().Name);
            var people = Exploration.Top(liked.Select(x => (x.D.PeopleRefs.Select(g => g.Id), x.A.Weight, WorkOf(x.D, x.A.Id))), Math.Clamp(cfg.ExtendedPeopleMinTitles, 1, 50), Math.Clamp(cfg.ExtendedPeople, 0, 50));
            var works = await Task.WhenAll(people.Select(pp => _seerr.PersonWorksAsync(cl, pp.Item, ct))).ConfigureAwait(false);
            for (int pi = 0; pi < people.Count; pi++)
            {
                // only what shares a genre with the liked titles that pointed to the person
                var theirs = liked.Where(x => x.D.PeopleRefs.Any(g => g.Id == people[pi].Item)).ToList();
                var pg = theirs.SelectMany(x => x.D.GenreRefs.Select(g => g.Id)).Distinct().ToList();
                var reason = FromName(leads, "By {0}", names[people[pi].Item], theirs[0], cfg);
                foreach (var r in works[pi].Where(r => Exploration.SharesGenre(pg, r.Genres, r.MediaType)))
                {
                    leads.Add("people", r, people[pi].Weight * (0.5 + (r.Vote / 20.0)), reason);
                }
            }
        }
    }

    /// <summary>Balanced merge of the sources, detail pages within the budget, and the titles kept (allowed, released, long enough).</summary>
    private async Task<ExtCandidates> Detailed(User u, Leads leads, SeerrClient cl, int anchorCount, Dictionary<string, SeerrDetails> liked, Corpus corpus, CancellationToken ct)
    {
        var cfg = corpus.Cfg;
        int minRuntime = Math.Clamp(cfg.ExtendedMinRuntime, 0, 600);   // short films dismissed
        string today = corpus.At.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        // merge in balanced shares (no source takes everything), then detailed information for the budget only
        static IReadOnlyList<string> Ordered(Dictionary<string, (double Score, string Reason)>? m)
            => m is null ? Array.Empty<string>() : m.OrderByDescending(kv => kv.Value.Score).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key).ToList();
        var sources = new List<Exploration.Source>
        {
            new("related", Ordered(leads.BySource.GetValueOrDefault("related")), 3),
            new("saga", Ordered(leads.BySource.GetValueOrDefault("saga")), 2),
            new("people", Ordered(leads.BySource.GetValueOrDefault("people")), 2),
            new("cross", Ordered(leads.BySource.GetValueOrDefault("cross")), 1),
            new("keyword", Ordered(leads.BySource.GetValueOrDefault("keyword")), 1),
            new("gems", Ordered(leads.BySource.GetValueOrDefault("gems")), 1),
            new("genre", Ordered(leads.BySource.GetValueOrDefault("genre")), 1),
            new("studio", Ordered(leads.BySource.GetValueOrDefault("studio")), 1),
            new("language", Ordered(leads.BySource.GetValueOrDefault("language")), 1),
            new("top", Ordered(leads.BySource.GetValueOrDefault("top")), 1),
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
        var (because, reasons) = (new Dictionary<string, string>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal));
        var sourceOf = new Dictionary<string, string>(StringComparer.Ordinal);
        var kept = new Dictionary<string, SeerrDetails>(StringComparer.Ordinal);
        for (int i = 0; i < merged.Count; i++)
        {
            var (k, source) = merged[i];
            var d = details[i];
            if (d is null || SeerrMedia.Handled(d.MediaStatus) || !ParentalAllowed(_loc.GetRatingScore, policy, d, country)
                || (d.VoteCount ?? 0) < leads.MinVotesAll
                || (minRuntime > 0 && d.Runtime is int rt && rt < minRuntime)   // short film (unknown duration: kept)
                || Exploration.IsReEdit(d.KeywordRefs.Select(x => x.Name))     // a re-edit of existing films
                || d.ReleaseDate is null || string.CompareOrdinal(d.ReleaseDate, today) > 0)   // not released yet
            {
                continue;
            }

            var id = "tmdb:" + k;
            if (!corpus.Titles.ContainsKey(id))
            {
                corpus.Titles[id] = ExternalTitle(d, id, corpus.Collections);
            }

            ids.Add(id);
            kept[id] = d;
            sourceOf[id] = source;
            var citing = leads.CitedBy.GetValueOrDefault(k) ?? new List<string>();
            agree[id] = citing.Count / (double)Math.Max(1, anchorCount);
            because[id] = citing.Count > 0 ? NameOf(corpus.Titles, citing[0]) : string.Empty;
            var told = Exploration.LikedTitleToName(source, citing.Select<string, (string, IReadOnlyList<int>?)>(a => (a, liked.GetValueOrDefault(a)?.GenreRefs.Select(g => g.Id).ToList())),
                d.GenreRefs.Select(g => g.Id).ToList(), d.MediaType);
            reasons[id] = leads.BecauseOf(told) is { Length: > 0 } you ? you : leads.BySource[source][k].Reason;   // « related » has no reason of its own
        }

        var found = leads.BySource.ToDictionary(kv => kv.Key, kv => kv.Value.Count, StringComparer.Ordinal);
        return new ExtCandidates(ids, agree, because, reasons, sourceOf, found, kept);
    }
}
