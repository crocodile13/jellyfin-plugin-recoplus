using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RecoPlus.Data;
using Jellyfin.Plugin.RecoPlus.Seerr;
using RecoPlus.Engine;
using HomeSection = RecoPlus.Engine.HomeSection;

namespace Jellyfin.Plugin.RecoPlus.Service;

// TMDb lists (trending, popular, releases, upcoming) read through Seerr, and the pools built from them.
public sealed partial class RecoService
{
    /// <summary>Titles outside the library of a TMDb list section for an account: titles (in the list's order), intensity, settings.</summary>
    private sealed record ListPool(List<(string Id, ExternalRec Rec)> Items, Dictionary<string, double> Score, HomeSection Section);

    /// <summary>
    /// Titles outside the library of the TMDb lists an account may be offered, for the active sections shown that receive
    /// them (one pool per section, its list read with its settings): not watched, not already requested nor hidden, not
    /// arrived meanwhile, allowed by its parental control and the lists' filters. Extended mode only (cards and Request
    /// button).
    /// </summary>
    private Dictionary<string, ListPool> ListPools(User u, RegionGuess region, Dictionary<string, Interaction> h, HashSet<string>? hidden, Dictionary<string, TmdbList> lists,
        RowOptions rowOpts, IReadOnlyDictionary<string, HomeSection> secs, Dictionary<string, Title> titles, LibrarySnapshot lib, SeerrSnapshot seerr,
        Configuration.PluginConfiguration cfg, ListOptions lo, Func<string, bool> nextPart)
    {
        var res = new Dictionary<string, ListPool>(StringComparer.Ordinal);
        if (!ExtendedFor(u.Id.ToString("N"), cfg))
        {
            return res;
        }

        double now = Core.Unix(DateTime.UtcNow);
        var policy = PolicyOf(u);
        var country = cfg.ClassificationCountry();
        var wished = seerr.Wished(u.Id.ToString("N"));
        int minRuntime = Math.Clamp(cfg.ExtendedMinRuntime, 0, 600);   // short films dismissed, as for the exploration
        foreach (var (id, tl) in lists)
        {
            // section switched off (read for a use), shown nowhere, library only, or without titles outside the library
            if (rowOpts.Section(id) is null || !secs.TryGetValue(id, out var hs) || hs.Content == RowSource.Local || !RowShown(rowOpts, id) || tl.External.Count == 0)
            {
                continue;
            }

            int size = hs.Size > 0 ? Math.Clamp(hs.Size, 5, 60) : Math.Clamp(cfg.RowSize, 5, 60);
            string reason = RowReason(hs) ?? string.Empty;
            var items = new List<(string, ExternalRec)>();
            var noBecause = new Dictionary<string, string>();
            foreach (var x in CapPerKind(hs, tl.External.Where(e => tl.NewIn(e, region, now, hs.ReleasedDays)), titles))
            {
                var k = x[5..];
                var d = Exploration.TryTmdbKey(k, out var type, out var tid) ? _seerr.CachedDetails(type, tid) : null;
                if (d is null || !titles.TryGetValue(x, out var t) || HistoryRules.Known(h, x, cfg.ProposeMarked) || lib.ByTmdb.ContainsKey(k) || seerr.Requested.Contains(k) || wished.Contains(k)
                    || hidden?.Contains(k) == true || d.MediaStatus is 2 or 3 or 4 or 5 or 6 || !ListPolicy.Allows(t, lo) || !ParentalAllowed(policy, d, country)
                    || (minRuntime > 0 && d.Runtime is int rt && rt < minRuntime) || Exploration.IsReEdit(d.KeywordRefs.Select(kw => kw.Name)) || !nextPart(x))
                {
                    continue;
                }

                if (ToExternalRec(x, titles, noBecause, new Dictionary<string, string> { [x] = reason }) is { } rec)
                {
                    rec.Source = ExternalRec.ListSource;
                    items.Add((x, rec));
                }

                // pool of the draw of the day: wider when the list renews itself
                if (items.Count >= size * (2 + (int)Math.Ceiling(4 * hs.Rotation)))
                {
                    break;
                }
            }

            res[id] = new ListPool(items, tl.Score, hs);
        }

        return res;
    }

    /// <summary>Upcoming: titles read at most, per kind, before keeping the most awaited.</summary>
    private const int UpcomingMaxRead = 100;

    /// <summary>
    /// A TMDb list of the moment for a row: its titles (library identifier, otherwise « tmdb:kind:id »), their intensity
    /// 0..1 (<see cref="Trending.Scores"/>) and those missing from the library, details loaded, from the strongest to the
    /// weakest.
    /// </summary>
    private sealed record TmdbList(List<string> Ids, Dictionary<string, double> Score, List<string> External)
    {
        /// <summary>
        /// New releases: release dates of each title (per country for movies, main date otherwise); null for the other lists,
        /// where any title fits.
        /// </summary>
        public Dictionary<string, (IReadOnlyDictionary<string, string>? Local, string? Primary)>? Released { get; init; }

        /// <summary>The title has its place for an account of this country: always, except in the new releases (released there recently).</summary>
        public bool NewIn(string id, RegionGuess region, double now, int days)
            => Released is null || (Released.TryGetValue(id, out var r) && Releases.IsNew(Releases.For(region, r.Local, r.Primary), now, days));
    }

    /// <summary>
    /// New releases: days read before the window (TMDb main date), because a movie often comes out in a country months
    /// after its first release in the world (festival, country of origin).
    /// </summary>
    private const int ReleasesLeadDays = 180;

    /// <summary>TMDb filters of the new releases row (dates, votes, rating), read through Seerr.</summary>
    private static string ReleasesQuery(string type, int days, DateTime today)
    {
        string D(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var from = today.AddDays(-(Math.Clamp(days, 1, 365) + (type == "movie" ? ReleasesLeadDays : 0)));
        var q = type == "movie"
            ? "primaryReleaseDateGte=" + D(from) + "&primaryReleaseDateLte=" + D(today)
            : "firstAirDateGte=" + D(from) + "&firstAirDateLte=" + D(today);
        // votes and rating filtered afterwards, by age and as a reliable rating (TMDb would filter them raw)
        return q + "&sortBy=popularity.desc";
    }

    /// <summary>
    /// References of the eras of a kind (era correction of the « of all time » lists): for each range of release dates,
    /// the median of the votes of its most voted titles (one discovery page, cached 6 hours).
    /// </summary>
    private async Task<List<Eras.Reference>> EraReferences(SeerrClient cl, string list, string type, CancellationToken ct)
    {
        var res = new List<Eras.Reference>();
        foreach (var w in Eras.Windows)
        {
            var page = await _seerr.ListAsync(cl, list, "sortBy=vote_count.desc&" + EraRange(type, w), type, 1, ct).ConfigureAwait(false);
            res.Add(new Eras.Reference(Eras.MidYear(w, DateTime.UtcNow.Year), Eras.ReferenceOf(page.Where(r => r.MediaType == type && !r.Adult).Select(r => r.VoteCount))));
        }

        return res;
    }

    // range of release dates of an era, for the discovery (movies: release; series: first air date)
    private static string EraRange(string type, (int From, int To) w)
    {
        var (gte, lte) = type == "movie" ? ("primaryReleaseDateGte", "primaryReleaseDateLte") : ("firstAirDateGte", "firstAirDateLte");
        return FormattableString.Invariant($"{gte}={w.From}-01-01&{lte}={w.To}-12-31");
    }

    // year of a yyyy-mm-dd date (null: unreadable)
    private static int? YearOf(string? date)
        => date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var y) && y > 1800 ? y : null;

    /// <summary>
    /// TMDb lists through Seerr (cached 6 h, shared), one per list section of the moment that is active or read by a use,
    /// with its settings (period, titles read, thresholds); movies and series read separately, each in TMDb's order. Two
    /// sections with the same read settings share the same read. Details of titles outside the library are loaded only if
    /// the section receives them (extended mode). Also returns the trends that enter popularity
    /// (<c>Dataset.Trending</c>): those of the first trending section, otherwise those of the week at default settings.
    /// </summary>
    private async Task<(Dictionary<string, TmdbList> Lists, Dictionary<string, double> Trend)> TmdbListsAsync(SeerrClient cl, LibrarySnapshot lib, Dictionary<string, Title> titles,
        Dictionary<string, List<string>> colls, Configuration.PluginConfiguration cfg, IReadOnlyList<string> localLanguages, CancellationToken ct)
    {
        var res = new Dictionary<string, TmdbList>(StringComparer.Ordinal);
        var lr = new ListRead(cl, lib, titles, colls, localLanguages, ct);
        var counts = new Dictionary<string, int[]>(StringComparer.Ordinal);
        var sections = cfg.Sections();
        // section switched off: its list is not read, except the one a use reads (even switched off on the home screen)
        var feeds = FeedSections(cfg).SelectMany(f => FeedTargets(cfg, f)).Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var wanted = sections.Where(x => x.Source == SectionSource.List && (x.Enabled || feeds.Contains(x.Id))).ToList();
        // trends in popularity (Dataset.Trending): the first trending section, read even when switched off
        var trendSource = cfg.Engine.TrendingShare > 0
            ? sections.FirstOrDefault(x => x.Source == SectionSource.List && x.List == HomeRows.Tendances) ?? HomeSection.Preset(HomeRows.Tendances).Sanitized()
            : null;
        if (trendSource is not null && !wanted.Any(x => x.Id == trendSource.Id))
        {
            wanted.Add(trendSource);
        }

        TmdbList? trendList = null;
        foreach (var hs in wanted)
        {
            // a real section (not the default read of the trends for popularity)
            bool real = sections.Contains(hs);
            var (tl, raw) = await ReadList(lr, hs, real && cfg.ExtendedEnabled && hs.Content != RowSource.Local).ConfigureAwait(false);
            if (real)
            {
                res[hs.Id] = tl;
                counts[hs.Id] = new[] { raw, tl.Ids.Count, tl.Ids.Count(id => !id.StartsWith("tmdb:", StringComparison.Ordinal)), tl.External.Count };
            }

            if (ReferenceEquals(hs, trendSource))
            {
                trendList = tl;
            }
        }

        _seerr.SaveCache();
        Status.TmdbLists = Texts.Pack("{0} titles read (trending, popular, new releases, upcoming), {1} in the library", lr.Read, lr.InLib);
        Status.TmdbListCounts = counts;
        return (res, trendList?.Score ?? new Dictionary<string, double>(StringComparer.Ordinal));
    }

    /// <summary>
    /// One read of the TMDb lists for a computation: what every list read shares, the lists already read (sections reading
    /// the same list with the same settings share one read) and the counts for the status.
    /// </summary>
    private sealed class ListRead(SeerrClient cl, LibrarySnapshot lib, Dictionary<string, Title> titles, Dictionary<string, List<string>> colls,
        IReadOnlyList<string> localLanguages, CancellationToken ct)
    {
        public SeerrClient Cl { get; } = cl;

        public LibrarySnapshot Lib { get; } = lib;

        public Dictionary<string, Title> Titles { get; } = titles;

        public Dictionary<string, List<string>> Colls { get; } = colls;

        public IReadOnlyList<string> LocalLanguages { get; } = localLanguages;

        public CancellationToken Ct { get; } = ct;

        public Dictionary<string, (TmdbList List, int Raw)> Memo { get; } = new(StringComparer.Ordinal);

        public int Read { get; set; }

        public int InLib { get; set; }
    }

    /// <summary>A list of the moment read for a section (shared with every section reading it with the same settings).</summary>
    private async Task<(TmdbList, int)> ReadList(ListRead lr, HomeSection hs, bool external)
    {
        var (cl, lib, titles, colls, localLanguages, ct) = (lr.Cl, lr.Lib, lr.Titles, lr.Colls, lr.LocalLanguages, lr.Ct);
        // upcoming: not released yet, so neither votes nor rating (survey: 0 votes for all); expectation (popularity) and taste sort them
        bool upcoming = hs.List == HomeRows.AVenir, releases = hs.List == HomeRows.Sorties;
        var th = hs.Copy();
        if (upcoming)
        {
            (th.MinVotesMovies, th.MinVotesSeries, th.MinTmdbRating) = (0, 0, 0);
        }

        string key = string.Join('|', hs.List, hs.Window, hs.ListCount, hs.Rotation.ToString("R", CultureInfo.InvariantCulture), releases ? hs.ReleasedDays : 0,
            th.MinPopularity.ToString("R", CultureInfo.InvariantCulture), th.MinVotesMovies, th.MinVotesSeries, th.MinTmdbRating.ToString("R", CultureInfo.InvariantCulture),
            th.LibraryThresholds, external, hs.SeriesSeasonDays, hs.EraCorrection.ToString("R", CultureInfo.InvariantCulture), releases ? string.Join(',', localLanguages) : string.Empty, hs.Ranking, hs.QualityShare.ToString("R", CultureInfo.InvariantCulture), hs.KeepShare.ToString("R", CultureInfo.InvariantCulture));
        if (lr.Memo.TryGetValue(key, out var done))
        {
            return done;
        }

        int count = hs.ListCount, raw = 0;
        var perKind = new List<IReadOnlyList<string>>();
        var dates = new Dictionary<string, string?>(StringComparer.Ordinal);   // new releases: main date per TMDb key
        foreach (var type in new[] { "movie", "tv" })
        {
            var (kindIds, kindRaw) = await ReadKind(lr, hs, th, type, upcoming, releases, count, dates).ConfigureAwait(false);
            raw += kindRaw;
            perKind.Add(kindIds);
        }

        var score = Trending.Scores(perKind.ToArray());
        var ids = score.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key).ToList();
        lr.Read += ids.Count;
        lr.InLib += ids.Count(id => !id.StartsWith("tmdb:", StringComparison.Ordinal));

        // titles outside the library: details (cached) only if the section receives them
        var externalIds = new List<string>();
        if (external)
        {
            var ext = ids.Where(id => id.StartsWith("tmdb:", StringComparison.Ordinal)).ToList();
            var details = await Task.WhenAll(ext.Select(id =>
            {
                return Exploration.TryTmdbKey(id, out var type, out var tid)
                    ? _seerr.DetailsAsync(cl, type, tid, ct)
                    : Task.FromResult<SeerrDetails?>(null);
            })).ConfigureAwait(false);
            for (int i = 0; i < ext.Count; i++)
            {
                if (details[i] is { } d)
                {
                    if (!titles.ContainsKey(ext[i]))
                    {
                        titles[ext[i]] = ExternalTitle(d, ext[i], colls);
                    }

                    externalIds.Add(ext[i]);
                }
            }
        }

        var tl = new TmdbList(ids, score, externalIds) { Released = releases ? await ReleaseDates(cl, ids, lib, dates, ct).ConfigureAwait(false) : null };
        lr.Memo[key] = (tl, raw);
        return (tl, raw);
    }

    /// <summary>One kind (films or series) of a list of the moment: read with its thresholds, merged with its extra reads, ranked, kept.</summary>
    private async Task<(List<string> Ids, int Raw)> ReadKind(ListRead lr, HomeSection hs, HomeSection th, string type, bool upcoming, bool releases,
        int count, Dictionary<string, string?> dates)
    {
        var (cl, lib, localLanguages, ct) = (lr.Cl, lr.Lib, lr.LocalLanguages, lr.Ct);
        int raw = 0;
        var (list, query) = ListQuery(hs, th, type);
        // upcoming: TMDb's list is not sorted by interest; three times more are read and the most awaited kept (TMDb
        // popularity). Trending and popular are already in TMDb's order.
        // new releases: part of the movies read is not released yet in the account's country, more are read
        // renewal of the day: a wider pool to draw from (up to 3 times more at 1)
        int want = upcoming || releases ? Math.Min(3 * count, UpcomingMaxRead) : (int)Math.Round(count * (1 + (2 * hs.Rotation)));
        // only the titles that count (popularity, votes by age and kind, reliable rating); those dismissed take no room: at
        // most twice as many pages are read to keep the number wanted. Library titles pass, unless the thresholds apply to
        // them too (new releases: that is what makes the row)
        double nowUnix = Core.Unix(DateTime.UtcNow);
        // era correction (setting of the section, « of all time » lists): votes compared with those of the titles of the
        // same era, references read on TMDb (one page per range, cached)
        bool era = hs.EraCorrection > 0 && hs.List is HomeRows.Populaires or HomeRows.Meilleurs;
        var refs = era ? await EraReferences(cl, list, type, ct).ConfigureAwait(false) : new List<Eras.Reference>();
        double FactorOf(SeerrResult r) => Eras.Factor(refs, YearOf(r.Date), hs.EraCorrection);
        int VotesOf(SeerrResult r) => era ? Eras.Adjusted(r.VoteCount, FactorOf(r)) : r.VoteCount;
        bool Counts(SeerrResult r) => (!th.LibraryThresholds && lib.ByTmdb.ContainsKey(r.MediaType + ":" + r.TmdbId))
            || (r.Popularity >= th.MinPopularity && th.PassesTmdb(r.MediaType == "tv", VotesOf(r), r.Vote, Releases.AgeDays(r.Date, nowUnix), Releases.ConfidentRating));
        // one read: the titles that count, up to `need`, reading at most twice as many pages
        async Task<List<SeerrResult>> Read(string q, int need, string? original = null)
        {
            var res = new List<SeerrResult>();
            for (int p = 1; p <= 2 * ((need + 19) / 20) && res.Count < need; p++)
            {
                var items = await _seerr.ListAsync(cl, list, q, type, p, ct, original).ConfigureAwait(false);
                if (items.Count == 0)
                {
                    break;
                }

                raw += items.Count;
                res.AddRange(items.Where(r => r.MediaType == type && !r.Adult && Counts(r)));
            }

            return res;
        }

        List<SeerrResult> found;
        if (era && hs.List == HomeRows.Meilleurs)
        {
            // the best rated, era by era: the minimum votes of each lowered by its factor, then all
            // together by rating
            int min = type == "movie" ? th.MinVotesMovies : th.MinVotesSeries;
            found = new List<SeerrResult>();
            foreach (var w in Eras.Windows)
            {
                double f = Eras.Factor(refs, (int)Math.Round(Eras.MidYear(w, DateTime.UtcNow.Year)), hs.EraCorrection);
                found.AddRange(await Read("sortBy=vote_average.desc&voteCountGte=" + Math.Max(50, (int)Math.Round(min * f)).ToString(CultureInfo.InvariantCulture)
                    + "&" + EraRange(type, w), (want + 2) / 3).ConfigureAwait(false));
            }

            found = found.DistinctBy(r => r.TmdbId).OrderByDescending(r => r.Vote).ThenByDescending(VotesOf).ToList();
        }
        else
        {
            found = await Read(query, want).ConfigureAwait(false);
            if (era)
            {
                // the most popular: the general list and the most voted of each era, by corrected votes
                foreach (var w in Eras.Windows)
                {
                    found.AddRange(await Read(query + "&" + EraRange(type, w), 40).ConfigureAwait(false));
                }

                found = found.DistinctBy(r => r.TmdbId).OrderByDescending(VotesOf).ThenByDescending(r => r.VoteCount).Take(want).ToList();
            }
        }

        found = await WithExtras(hs, type, query, want, releases, localLanguages, found, Read).ConfigureAwait(false);
        return (await RankKind(lr, hs, type, upcoming, releases, count, want, nowUnix, found, dates).ConfigureAwait(false), raw);
    }

    /// <summary>The Seerr list a section reads for a kind, and its query.</summary>
    private static (string List, string Query) ListQuery(HomeSection hs, HomeSection th, string type) => hs.List switch
    {
        HomeRows.Tendances => ("trending", "mediaType=" + type + "&timeWindow=" + (hs.Window == TrendWindow.Day ? "day" : "week")),
        // the most popular of all time: the most voted on TMDb (the popularity of the moment duplicated the trends)
        HomeRows.Populaires => (type == "movie" ? "movies" : "tv", "sortBy=vote_count.desc"),
        // the best rated of all time: sorted by rating, with the section's minimum votes sent to TMDb (otherwise the rating of
        // titles with three votes); 50 at least, even set to 0
        HomeRows.Meilleurs => (type == "movie" ? "movies" : "tv", "sortBy=vote_average.desc&voteCountGte="
            + Math.Max(50, type == "movie" ? th.MinVotesMovies : th.MinVotesSeries).ToString(CultureInfo.InvariantCulture)),
        HomeRows.Sorties => (type == "movie" ? "movies" : "tv", ReleasesQuery(type, hs.ReleasedDays, DateTime.UtcNow.Date)),
        _ => (type == "movie" ? "movies/upcoming" : "tv/upcoming", string.Empty),
    };

    /// <summary>A kind's extra reads (all-time family titles, releases in the accounts' languages), merged at one title each for two of the main read.</summary>
    private static async Task<List<SeerrResult>> WithExtras(HomeSection hs, string type, string query, int want, bool releases,
        IReadOnlyList<string> localLanguages, List<SeerrResult> found, Func<string, int, string?, Task<List<SeerrResult>>> read)
    {
        // extra reads, merged at one title from each for two of the general list (balanced merge of the exploration): the most
        // popular of all time, animation and family (same sort; survey of 6 December 2026: neither Frozen, nor The Lion King,
        // nor Toy Story among the 40 most voted); the new releases, those in the language of the accounts' countries (each
        // country's cinema)
        var extra = new List<(string Name, List<SeerrResult> Items)>();
        if (hs.List == HomeRows.Populaires)
        {
            extra.Add(("family", await read(query + "&genre=" + (type == "movie" ? "16|10751" : "16|10762|10751"), (want + 1) / 2, null).ConfigureAwait(false)));
        }
        else if (releases)
        {
            foreach (var l in localLanguages)
            {
                extra.Add(("l:" + l, await read(query, (want + 1) / 2, l).ConfigureAwait(false)));
            }
        }

        if (extra.Count > 0)
        {
            static string K(SeerrResult r) => r.MediaType + ":" + r.TmdbId;
            var byKey = found.Concat(extra.SelectMany(e => e.Items)).GroupBy(K).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            found = Exploration.Merge(new[] { new Exploration.Source("all", found.Select(K).ToList(), 2) }
                .Concat(extra.Select(e => new Exploration.Source(e.Name, e.Items.Select(K).ToList(), 1))).ToList(), want + (extra.Count * want / 2))
                .Select(m => byKey[m.Key]).ToList();
        }

        return found;
    }

    /// <summary>A kind's titles in the section's order: stale series moved back, relative ranks if set, kept up to the size.</summary>
    private async Task<List<string>> RankKind(ListRead lr, HomeSection hs, string type, bool upcoming, bool releases, int count, int want, double nowUnix,
        List<SeerrResult> found, Dictionary<string, string?> dates)
    {
        var (cl, lib, ct) = (lr.Cl, lr.Lib, lr.Ct);
        // series without a recent season (setting of the section): they move back, without being removed; start of the
        // current season read in the details (cached); unreadable details: no move back
        if (type == "tv" && hs.SeriesSeasonDays > 0 && found.Count > 0)
        {
            var seasons = await Task.WhenAll(found.Select(r => _seerr.DetailsAsync(cl, "tv", r.TmdbId, ct))).ConfigureAwait(false);
            var stale = found.Where((r, i) => seasons[i] is { } d && !Releases.SeasonFresh(d.SeasonStart, nowUnix, hs.SeriesSeasonDays))
                .Select(r => r.TmdbId).ToHashSet();
            found = Releases.Demote(found, r => stale.Contains(r.TmdbId));
        }

        // relative ranks (setting of the section): audience and rating mixed, the best share kept; upcoming has neither
        // rating nor votes: popularity alone (expectation) ranks it in both cases
        var ranked = upcoming ? found.Select((r, i) => (r, i)).OrderByDescending(x => x.r.Popularity).ThenBy(x => x.i).Select(x => x.r)
            : hs.Ranking == ListRanking.Blend
                ? ListRank.Order(found.Select(r => new ListRank.Item(r.Popularity, r.Vote, r.VoteCount)).ToList(), hs.QualityShare, hs.KeepShare, Releases.ConfidentRating).Select(i => found[i])
                : found;
        int keep = releases ? want : upcoming ? count : want;
        if (releases)
        {
            foreach (var f in found)
            {
                dates.TryAdd(f.MediaType + ":" + f.TmdbId, f.Date);
            }
        }

        // new releases: everything read stays, the sorting by country (NewIn) only comes afterwards, account by account
        return ranked.Select(r => r.MediaType + ":" + r.TmdbId).Distinct(StringComparer.Ordinal).Take(keep)
            .Select(k => lib.ByTmdb.TryGetValue(k, out var lid) ? lid : "tmdb:" + k).ToList();
    }

    /// <summary>
    /// Release dates of the titles of the new releases row: per country for movies (TMDb details, cached, read for those of
    /// the library too), main date otherwise (series, unreadable details).
    /// </summary>
    private async Task<Dictionary<string, (IReadOnlyDictionary<string, string>? Local, string? Primary)>> ReleaseDates(SeerrClient cl, List<string> ids,
        LibrarySnapshot lib, Dictionary<string, string?> dates, CancellationToken ct)
    {
        var keyOf = lib.ByTmdb.ToLookup(kv => kv.Value, kv => kv.Key, StringComparer.Ordinal);
        var keys = ids.Select(id => (Id: id, Key: id.StartsWith("tmdb:", StringComparison.Ordinal) ? id[5..] : keyOf[id].FirstOrDefault(dates.ContainsKey)))
            .Where(x => x.Key is not null).ToList();
        var details = await Task.WhenAll(keys.Select(x => Exploration.TryTmdbKey(x.Key!, out var type, out var tid) && type == "movie"
            ? _seerr.DetailsAsync(cl, type, tid, ct, requireLocalReleases: true)
            : Task.FromResult<SeerrDetails?>(null))).ConfigureAwait(false);
        var res = new Dictionary<string, (IReadOnlyDictionary<string, string>? Local, string? Primary)>(StringComparer.Ordinal);
        for (int i = 0; i < keys.Count; i++)
        {
            res[keys[i].Id] = (details[i]?.LocalReleases, dates.GetValueOrDefault(keys[i].Key!) ?? details[i]?.ReleaseDate);
        }

        return res;
    }
}
