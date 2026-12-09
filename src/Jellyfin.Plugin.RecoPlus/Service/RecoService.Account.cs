using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using RecoPlus.Engine;
using HomeSection = RecoPlus.Engine.HomeSection;

namespace Jellyfin.Plugin.RecoPlus.Service;

// One account of a computation, step by step: candidates and pins, ranking per time slot, titles outside the library.
public sealed partial class RecoService
{
    /// <summary>
    /// One account being computed (one thread): its inputs, then what each step of <see cref="ComputeAccount"/> adds, in
    /// order. Never shared between threads.
    /// </summary>
    private sealed class Account(User u, Context uc, string key, Dictionary<string, Interaction> h, HashSet<string> accessible, UserRecs r,
        List<string> cands, List<string> pinned, List<string> homePins, RowOptions rowOpts, RegionGuess region, Dictionary<string, Exposure>? expo)
    {
        public User U { get; } = u;

        public Context Uc { get; } = uc;

        public string Key { get; } = key;

        public Dictionary<string, Interaction> H { get; } = h;

        public HashSet<string> Accessible { get; } = accessible;

        public UserRecs R { get; } = r;

        public List<string> Cands { get; } = cands;

        public List<string> Pinned { get; } = pinned;

        public List<string> HomePins { get; } = homePins;

        public RowOptions RowOpts { get; } = rowOpts;

        public RegionGuess Region { get; } = region;

        public Dictionary<string, Exposure>? Expo { get; } = expo;

        /// <summary>One view per time slot (set by <see cref="Rank"/>).</summary>
        public List<HomeView> Views { get; } = new();

        // set by Explore
        public HashSet<string>? Hid { get; set; }

        public HashSet<string> Wished { get; set; } = new(StringComparer.Ordinal);

        public Func<string, bool> NextPart { get; set; } = _ => true;

        public ExtCandidates? Ex { get; set; }

        public List<string> ExtIds { get; set; } = new();
    }

    /// <summary>One account of a computation: its lists, rows and titles outside the library, stored in the cache.</summary>
    private void ComputeAccount(Run run, Job job)
    {
        var a = StartAccount(run, job);
        Rank(run, a);
        Explore(run, a);
        KeepPrevious(run, a);
        PlaceListsOnly(run, a);
        var (titles, now, vec, secs) = (run.Titles, run.Now, run.Vectors, run.Sections);
        var uc = a.Uc;
        var key = a.Key;
        var r = a.R;
        var pinned = a.Pinned;
        // why each title is there (the title's page, when reached from a Reco+ row)
        r.Reasons = Reasons.For(uc, vec, key, r.Rows, r.RowAnchorIds, pinned, row => secs.TryGetValue(HomeRows.SectionOf(row), out var rs) && RowReason(rs) is { } why ? Texts.Pack(why) : null);
        _recs[key] = r;
        // measure: what was offered to this account (library titles), for the engine status summary
        _ledger.Record(key, r.Rows, id => titles.TryGetValue(id, out var lt) && !lt.External, now);
    }

    /// <summary>An account's candidates, pinned titles, rows and country: what every next step reads.</summary>
    private Account StartAccount(Run run, Job job)
    {
        var (cfg, s, lib, lo, seerr) = (run.Cfg, run.Settings, run.Library, run.ListOptions, run.Seerr);
        var (hist, rows, titles, now, ds) = (run.Histories, run.UserData, run.Titles, run.Now, run.Dataset);
        var ctx = run.Context;
        var u = job.User;
        var uc = ctx.Fork(); // time slot specific to this computation, the rest shared (read only)
        var key = u.Id.ToString("N");
        var h = hist[key];
        var accessible = job.Accessible;
        // a requested or set-aside title is offered nowhere while it is « held » (less than a half-life since the
        // request or the arrival): the account already knows it wants it
        var cands = accessible.Where(id => titles.TryGetValue(id, out var ct0) && !HistoryRules.Known(h, id, cfg.ProposeMarked, intentAllowed: true) && ListPolicy.Allows(ct0, lo)
                && !Recommender.HeldBack(h.GetValueOrDefault(id), ct0, now, s)
                // title duplicated in the library: a single copy offered, none if one of them is already watched
                && !(lib.Copies.TryGetValue(id, out var cp) && (cp.TakeWhile(o => o != id).Any(accessible.Contains) || cp.Any(o => o != id && HistoryRules.Known(h, o, cfg.ProposeMarked)))))
            .OrderBy(id => id, StringComparer.Ordinal).ToList();
        var r = new UserRecs { ComputedAt = DateTime.UtcNow, SeerrUserId = seerr.UserMap.GetValueOrDefault(key) };
        // on top: the account's requests that just arrived, then what is new in what it follows (new episodes,
        // new season, next instalment of a saga), for a while
        // episodes the account has not watched yet: a replaced file (better version) of a watched episode is
        // not something new
        var urows = rows.GetValueOrDefault(u.Id);
        var pinned = Pins.Select(ds, h, uc.Sig.GetValueOrDefault(key) ?? new Dictionary<string, double>(), accessible.Contains,
            id => Guid.TryParse(id, out var sg) && lib.EpisodeDates.TryGetValue(sg, out var ed)
                ? ed.Where(e => !(urows is not null && urows.TryGetValue(e.Id, out var er) && er.Played)).Select(e => (e.Added, e.Aired)).ToList()
                : null, now,
            new PinOptions(Math.Clamp(cfg.NewEpisodesPinned, 0, 20), Math.Clamp(cfg.NewEpisodesMaxDays, 1, 365), s.SagaMax, lo, Math.Clamp(cfg.RequestArrivedDays, 0, 30)));
        // arrived request: on top of « For you », of the suggestions (banners), or of both; r.Pinned serves the
        // suggestions, homePins the « For you » row
        var arrivedPins = pinned.Where(id => h.TryGetValue(id, out var px) && titles.TryGetValue(id, out var pt) && Pins.Arrived(px, pt)).ToHashSet(StringComparer.Ordinal);
        var homePins = cfg.HomeArrivedFirst ? pinned : pinned.Where(id => !arrivedPins.Contains(id)).ToList();
        // uses: every pin, each chooses whether to put the arrived requests there (SuggestionsFilter.PinsFor)
        r.Pinned = pinned;
        r.PinnedArrived = pinned.Where(arrivedPins.Contains).ToList();
        // rows HSS shows to this account: the others « reserve » no title
        var rowOpts = job.Rows;
        // account's country: release dates of the new releases row
        var region = job.Region;

        // shown without being opened (only what the account really saw on screen)
        var expo = cfg.TrackImpressions && s.WImpression > 0 ? _impressions.For(key, now) : null;
        return new Account(u, uc, key, h, accessible, r, cands, pinned, homePins, rowOpts, region, expo);
    }

    /// <summary>The account's lists for each time slot: ranked, shaped, its home rows and the rows its uses read.</summary>
    private void Rank(Run run, Account a)
    {
        var s = run.Settings;
        var uc = a.Uc;
        var cands = a.Cands;
        if (cands.Count > 0)
        {
            // time of day: one list per time slot, served by the hour of the request
            var slots = s.WTimeOfDay > 0 ? new int?[] { 0, 1, 2, 3 } : new int?[] { null };
            foreach (var slot in slots)
            {
                uc.Slot = slot;
                SlotView(run, a, slot);
            }

            uc.Slot = null;
        }
    }

    /// <summary>
    /// An account's ranking for one time slot: scores, ranked list, the presented list (chance of the day, minimum movies
    /// and series), the full order of the library titles, and the presented lists of the sections that compose their top
    /// of the list otherwise (one per composition, shared between the sections that have the same).
    /// </summary>
    private sealed class SlotRanking
    {
        private readonly Run _run;
        private readonly Account _a;
        private readonly ulong _topSeed;
        private readonly bool _pinsAhead;
        private readonly List<(ListOptions Top, List<string> Presented, List<string> Ordered, List<string> Feed)> _tops = new();

        public SlotRanking(Run run, Account a)
        {
            (_run, _a) = (run, a);
            var (cfg, s) = (run.Cfg, run.Settings);
            Scores = Recommender.ScoreAll(a.Uc, run.Vectors, a.Key, a.Cands, s, tmdbAgreement: run.LibraryAgreement.GetValueOrDefault(a.Key), exposure: a.Expo);
            Ranked = Recommender.Rank(a.Uc, run.Vectors, a.Cands, Scores, Math.Clamp(cfg.ListSize, 20, 1000), s, a.Key, run.Similarities).Where(id => !a.Pinned.Contains(id)).ToList();

            // presentation: chance of the day and minimum movies/series (the taste ranking stays intact for the categories)
            Pool = a.Cands.Where(id => !a.Pinned.Contains(id)).ToList();
            _topSeed = ListPolicy.Seed(a.Key, DateTime.UtcNow);
            Shaped = Shape(run.MainTop);
            _pinsAhead = PinsAhead(a.RowOpts);
            Ordered = OrderOf(Shaped, false);
            FeedOrdered = OrderOf(Shaped, true);
        }

        /// <summary>The account's taste for each candidate.</summary>
        public Dictionary<string, double> Scores { get; }

        /// <summary>Ranked library titles, without the pins.</summary>
        public List<string> Ranked { get; }

        /// <summary>Candidates without the pins.</summary>
        public List<string> Pool { get; }

        /// <summary>The presented list (top of the list composed by the main ranking section).</summary>
        public List<string> Shaped { get; }

        /// <summary>Order of the library titles on the home screen: the presented list, then the rest by score.</summary>
        public List<string> Ordered { get; }

        /// <summary>The same order for the uses (their ranking, without pins in front).</summary>
        public List<string> FeedOrdered { get; }

        /// <summary>The ranking with a composition of the top of the list.</summary>
        public List<string> Shape(ListOptions top) => ListPolicy.Shape(Ranked, Pool, id => _run.Titles.TryGetValue(id, out var kt) ? (TitleKind?)kt.Kind : null, top, _topSeed);

        // order of the library titles: the presented list, then the rest by score; the uses do not depend on
        // what HSS shows the account (feed: their ranking, without pins in front)
        private List<string> OrderOf(List<string> sh, bool feed)
        {
            var shownSet = new HashSet<string>(sh, StringComparer.Ordinal);
            var o = sh.Concat(Pool.Where(id => !shownSet.Contains(id)).OrderByDescending(id => Scores[id]).ThenBy(id => id, StringComparer.Ordinal)).ToList();
            return !feed && _pinsAhead ? _a.HomePins.Where(id => !shownSet.Contains(id)).Concat(o).ToList() : o;
        }

        /// <summary>A ranking section composing its top of the list otherwise: its own presented list and orders; null for the main composition.</summary>
        public (List<string> Presented, List<string> Ordered, List<string> Feed)? OwnTop(HomeSection hs)
        {
            var cfg = _run.Cfg;
            if (!hs.ComposesTop || HomeSection.SameTop(hs.Top(cfg.RowSize), _run.MainTop))
            {
                return null;
            }

            var top = hs.Top(cfg.RowSize);
            foreach (var x in _tops.Where(x => HomeSection.SameTop(x.Top, top)))
            {
                return (x.Presented, x.Ordered, x.Feed);
            }

            var sh = Shape(top);
            _tops.Add((top, _a.HomePins.Concat(sh).ToList(), OrderOf(sh, false), OrderOf(sh, true)));
            return (_tops[^1].Presented, _tops[^1].Ordered, _tops[^1].Feed);
        }
    }

    /// <summary>What is computed for one time slot: the home rows (and their options), the rows the uses read, the anchored categories.</summary>
    private sealed record SlotRows(RowOptions Opts, HomeRows.Result Home, Dictionary<string, List<string>> Feeds, List<AnchorCategory> Anchored);

    /// <summary>The account's list for one time slot: scored, ranked, shaped; its home rows; the rows its uses read.</summary>
    private void SlotView(Run run, Account a, int? slot)
    {
        var (cfg, s, lib, titles, lists, now) = (run.Cfg, run.Settings, run.Library, run.Titles, run.Lists, run.Now);
        var (vec, simIdx, secs) = (run.Vectors, run.Similarities, run.Sections);
        var (uc, key, cands, rowOpts, region) = (a.Uc, a.Key, a.Cands, a.RowOpts, a.Region);
        var rk = new SlotRanking(run, a);
        var sc = rk.Scores;

        // sections of this account: titles of their list of the moment in its order (trend and taste), filters
        var ro = rowOpts.Clone();
        ro.Diversify = SectionDiversify(uc, vec, sc, s, key, simIdx);
        var candSet = cands.ToHashSet(StringComparer.Ordinal);
        var longAgo = LongAgoOf(run, a);
        string daySeed = key + "|" + Exploration.Day(DateTime.UtcNow);
        // same draw of the day for every section reading the same list (seed: the list, not the section)
        IReadOnlyList<string> ListOrder(HomeSection hs, TmdbList tl) => Trending.Order(CapPerKind(hs, tl.Ids.Where(id => (candSet.Contains(id) || longAgo(id)) && tl.NewIn(id, region, now, hs.ReleasedDays)), titles),
            tl.Score, sc, hs.TasteShare, hs.Rotation, daySeed + "|" + hs.List);
        ro.Revivable = cfg.ListsLongAgoWatched ? lists.Values.SelectMany(tl => tl.Ids).Where(longAgo).ToHashSet(StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
        // a section of a list of the moment exists only if its list was read (Seerr); its filters on the library titles
        // (unknown libraries, read impossible: that filter has no effect rather than dismissing everything);
        // a section added during the computation waits for the next one
        List<SectionSpec> Complete(RowOptions o, bool feed) => o.Sections.Where(sp => secs.ContainsKey(sp.Id) && (sp.Source != SectionSource.List || lists.ContainsKey(sp.Id))).Select(sp =>
        {
            var hs = lib.Libraries.Count == 0 ? secs[sp.Id].WithoutLibraries() : secs[sp.Id];
            Func<string, bool>? accept = hs.Filtered ? id => titles.TryGetValue(id, out var ct) && hs.Accepts(ct, lib.Libraries.GetValueOrDefault(id) ?? Array.Empty<string>()) : null;
            var own = rk.OwnTop(hs);
            return SpecOf(hs, hs.Source == SectionSource.List ? ListOrder(hs, lists[sp.Id]) : null, accept, daySeed, own?.Presented, feed ? own?.Feed : own?.Ordered);
        }).ToList();
        ro.Sections = Complete(rowOpts, false);
        var home = HomeRows.Allocate(uc, vec, key, a.HomePins.Concat(rk.Shaped).ToList(), rk.Ordered, sc, ro);
        var (feeds, anchoredCategories) = Feeds(run, a, ro, rk, Complete);
        AddView(run, a, slot, rk, new SlotRows(ro, home, feeds, anchoredCategories));
    }

    /// <summary>
    /// Whether a title watched very long ago may come back in the account's lists (setting, off by default): watched to
    /// the end, never abandoned nor hidden, last play old enough, still allowed.
    /// </summary>
    private static Func<string, bool> LongAgoOf(Run run, Account a)
    {
        var (cfg, lo, titles, now) = (run.Cfg, run.ListOptions, run.Titles, run.Now);
        var (uc, key, h, accessible) = (a.Uc, a.Key, a.H, a.Accessible);
        double oldCut = now - (Math.Clamp(cfg.ListsLongAgoYears, 1, 50) * 365.25 * Core.Day);
        return id => cfg.ListsLongAgoWatched && h.TryGetValue(id, out var ox) && !ox.Hidden && ox.Played && ox.Last > 0 && ox.Last < oldCut
            && uc.Sig.GetValueOrDefault(key)?.GetValueOrDefault(id) >= 0 && accessible.Contains(id) && titles.TryGetValue(id, out var otl) && ListPolicy.Allows(otl, lo);
    }

    /// <summary>The rows each use (suggestions, movies by liked title) reads, computed alone; the anchored categories.</summary>
    private (Dictionary<string, List<string>> Feeds, List<AnchorCategory> Anchored) Feeds(Run run, Account a, RowOptions ro, SlotRanking rk,
        Func<RowOptions, bool, List<SectionSpec>> complete)
    {
        var (cfg, titles, vec) = (run.Cfg, run.Titles, run.Vectors);
        var uc = a.Uc;
        var key = a.Key;
        var homePins = a.HomePins;
        // uses (suggestions, movie recommendations): the sections they read, computed alone, as if they were the only
        // rows (neither cut by the others nor dependent on what HSS shows the account); library titles only. The
        // presented list (« For you »): Ranked itself.
        var feeds = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var anchoredCategories = new List<AnchorCategory>();
        foreach (var fs in FeedSections(cfg))
        {
            var fo = FeedOptions(cfg, fs);
            fo.Revivable = ro.Revivable;
            fo.Diversify = ro.Diversify;
            fo.Saga = ro.Saga;          // saga rule of the setting, as on the home screen
            fo.SagaMax = ro.SagaMax;
            fo.Sections = complete(fo, true);
            var alone = HomeRows.Allocate(uc, vec, key, homePins.Concat(rk.Shaped).ToList(), rk.FeedOrdered, rk.Scores, fo);
            var forms = FeedForms(cfg, fs).ToList();
            feeds[fs] = HomeRows.RoundRobin(forms.Select(f => (IReadOnlyList<string>)(alone.Rows.GetValueOrDefault(f) ?? new List<string>())).ToList());
            if (fs == Configuration.PluginConfiguration.AnchoredFeed)
            {
                // one category per anchored row: its liked title, its movies
                anchoredCategories = forms.Where(f => alone.AnchorIds.ContainsKey(f) && alone.Rows.GetValueOrDefault(f) is { Count: > 0 })
                    .Select(f => new AnchorCategory
                    {
                        AnchorId = alone.AnchorIds[f], AnchorName = alone.Anchors[f],
                        Items = alone.Rows[f].Where(id => titles.TryGetValue(id, out var mt) && mt.Kind == TitleKind.Movie).ToList(),
                    })
                    .Where(c => c.Items.Count > 0).ToList();
            }
        }

        return (feeds, anchoredCategories);
    }

    /// <summary>The view of one time slot kept for the account; the slot of the hour is also its default view.</summary>
    private void AddView(Run run, Account a, int? slot, SlotRanking rk, SlotRows rows)
    {
        var (titles, now, vec) = (run.Titles, run.Now, run.Vectors);
        var uc = a.Uc;
        var key = a.Key;
        var r = a.R;
        var views = a.Views;
        var view = new SlotRecs
        {
            Ranked = rk.Shaped,
            Taste = rk.Shaped.ToDictionary(id => id, id => Math.Round(rk.Scores[id], 5), StringComparer.Ordinal),
            Rows = rows.Home.Rows,
            RowAnchors = rows.Home.Anchors,
            RowAnchorIds = rows.Home.AnchorIds,
            Feeds = rows.Feeds,
        };
        views.Add(new HomeView(slot, view, rk.Shaped, rk.Ordered, rk.Scores) { Opts = rows.Opts });
        if (slot is int sl)
        {
            r.Slots[sl] = view;
        }

        if (slot is null || slot == uc.Ds.HourOf(now) / 6)
        {
            // default view (and the only view without time of day)
            (r.Ranked, r.Taste, r.Rows, r.RowAnchors, r.RowAnchorIds, r.Feeds) = (view.Ranked, view.Taste, view.Rows, view.RowAnchors, view.RowAnchorIds, view.Feeds);
            r.MovieCategories = Categories(uc, vec, key, rk.Ranked, titles);
            r.AnchoredCategories = rows.Anchored;
            views[^1].Default = true;
        }
    }

    // home: titles outside the library in the rows that receive them, for each view (time slot);
    // returns the source of each title placed in the default view (preview summary)
    private List<string>? PlaceAll(Run run, Account a, List<(string Id, ExternalRec Rec)> general, Dictionary<string, ListPool> pools, double noise, string noiseSeed)
    {
        var (cfg, s, titles, now, vec) = (run.Cfg, run.Settings, run.Titles, run.Now, run.Vectors);
        var secs = run.Sections;
        var uc = a.Uc;
        var key = a.Key;
        var r = a.R;
        var homePins = a.HomePins;
        var expo = a.Expo;
        var views = a.Views;
        if (!cfg.AnyExternalRow() || views.Count == 0)
        {
            return null;
        }

        List<string>? from = null;
        foreach (var hv in views)
        {
            uc.Slot = hv.Slot;
            var placed = PlaceExternals(uc, vec, key, homePins, general, pools, hv, cfg, secs, s, expo, noise, noiseSeed, titles, now);
            if (hv.Default)
            {
                (r.Rows, r.RowAnchors, r.RowAnchorIds, r.Layouts) = (hv.View.Rows, hv.View.RowAnchors, hv.View.RowAnchorIds, hv.View.Layouts);
                var known = r.Extended.Select(e => e.MediaType + ":" + e.TmdbId).ToHashSet(StringComparer.Ordinal);
                foreach (var (rec, row, after) in placed)
                {
                    (rec.Row, rec.After) = (row, after);
                    if (known.Add(rec.MediaType + ":" + rec.TmdbId))
                    {
                        r.Extended.Add(rec);   // title of a TMDb list: served to the client like the others
                    }
                }

                from = placed.Select(x => x.Rec.Source).ToList();
            }
        }

        uc.Slot = null;
        return from;
    }


    /// <summary>Titles outside the library explored for the account: ranked, placed in the rows, sources counted.</summary>
    private void Explore(Run run, Account a)
    {
        var (cfg, s, lib, lo, seerr) = (run.Cfg, run.Settings, run.Library, run.ListOptions, run.Seerr);
        var (titles, hiddenTmdb, lists, ds) = (run.Titles, run.HiddenTmdb, run.Lists, run.Dataset);
        var (extCands, vec, simIdx, secs) = (run.ExtendedCandidates, run.Vectors, run.Similarities, run.Sections);
        var u = a.U;
        var uc = a.Uc;
        var key = a.Key;
        var h = a.H;
        var r = a.R;
        var rowOpts = a.RowOpts;
        var region = a.Region;
        var expo = a.Expo;
        var hid = hiddenTmdb.GetValueOrDefault(key);
        var wished = seerr.Wished(key);   // the account's requests and watchlist: never offered again outside the library
        // saga: an instalment outside the library only if the previous ones are watched (or liked), wherever they are
        var usig = uc.Sig.GetValueOrDefault(key) ?? new Dictionary<string, double>();
        bool SeenPart(string p) => (h.TryGetValue(p, out var px) && titles.TryGetValue(p, out var pt) && HomeRows.Watched(px, pt)) || usig.GetValueOrDefault(p) > 0;
        bool NextPart(string id) => !s.Saga || Sagas.IsNextToWatch(ds, id, SeenPart, s.SagaMax);
        var extIds = extCands.TryGetValue(key, out var ex)
            ? ex.Ids.Where(id => ListPolicy.Allows(titles[id], lo) && (hid is null || !hid.Contains(id.StartsWith("tmdb:", StringComparison.Ordinal) ? id[5..] : id)) && NextPart(id)).ToList()
            : new List<string>();
        if (ex is not null && extIds.Count > 0)
        {
            // noise of the day (adjustable): titles of close value change places from one day to the next
            double noise = NoiseOf(cfg);
            string noiseSeed = key + "|" + Exploration.Day(DateTime.UtcNow);
            var sc = Exploration.Noisy(Recommender.Score(uc, vec, key, extIds, s, ex.Agree, exposure: expo), noise, noiseSeed);
            var extRanked = Recommender.Rank(uc, vec, extIds, sc, Math.Clamp(cfg.ExtendedCount, 1, 100), s, key, simIdx);
            var recs = extRanked.Select(id => (Id: id, Rec: ToExternalRec(id, titles, ex.Because, ex.Reasons))).Where(p => p.Rec is not null).ToList();
            foreach (var p in recs)
            {
                p.Rec!.Source = ex.SourceOf.GetValueOrDefault(p.Id, string.Empty);
            }

            r.Extended = recs.Select(p => p.Rec!).ToList();
            r.ExtendedAt = DateTime.UtcNow;
            var pools = ListPools(u, region, h, hid, lists, rowOpts, secs, titles, lib, seerr, cfg, lo, NextPart);
            var placedFrom = PlaceAll(run, a, recs.Select(p => (p.Id, p.Rec!)).ToList(), pools, noise, noiseSeed);

            // summary per source (preview): found, detailed and allowed, offered, placed in the row
            // lists of the moment: « found » = their titles outside the library the account may be offered (before the minimum taste)
            var found = new Dictionary<string, int>(ex.Found, StringComparer.Ordinal);
            int inLists = pools.Values.Sum(p => p.Items.Count);
            if (inLists > 0)
            {
                found[ExternalRec.ListSource] = inLists;
            }

            r.Sources = Exploration.Stats(found, extIds.Select(id => ex.SourceOf.GetValueOrDefault(id, string.Empty)), r.Extended.Select(e => e.Source), placedFrom);
        }
        (a.Hid, a.Wished, a.NextPart, a.Ex, a.ExtIds) = (hid, wished, NextPart, ex, extIds);
    }

    /// <summary>No exploration for the account this time: its previous titles outside the library stay, minus what changed.</summary>
    private void KeepPrevious(Run run, Account a)
    {
        var (cfg, lib, seerr, extCands) = (run.Cfg, run.Library, run.Seerr, run.ExtendedCandidates);
        var u = a.U;
        var key = a.Key;
        var h = a.H;
        var r = a.R;
        var hid = a.Hid;
        var wished = a.Wished;
        // no exploration for this account (inactive, or Seerr unreachable): its previous titles outside the library stay
        // (without what changed since: watched, hidden, requested, arrived in the library, or forbidden to the account)
        if (ExtendedFor(key, cfg) && !extCands.ContainsKey(key) && _recs.TryGetValue(key, out var prevRecs))
        {
            var policy = PolicyOf(u);
            var country = cfg.ClassificationCountry();
            r.Extended = prevRecs.Extended.Where(e =>
            {
                var k = e.MediaType + ":" + e.TmdbId;
                var d = _seerr.CachedDetails(e.MediaType, e.TmdbId);
                return !HistoryRules.Known(h, "tmdb:" + k, cfg.ProposeMarked) && !lib.ByTmdb.ContainsKey(k) && !seerr.Requested.Contains(k) && !wished.Contains(k) && hid?.Contains(k) != true
                       && (d is null || (d.MediaStatus is not (2 or 3 or 4 or 5 or 6) && ParentalAllowed(policy, d, country)));
            }).Select(e => e.Copy()).ToList();   // copies: the previous list is still served during the computation
            r.Sources = prevRecs.Sources;
            r.ExtendedAt = prevRecs.ExtendedAt;
            // their place in the rows too (a row recomputed since is composed again without what disappeared)
            var still = r.Extended.Select(e => e.MediaType + ":" + e.TmdbId).ToHashSet(StringComparer.Ordinal);
            r.Layouts = prevRecs.Layouts.ToDictionary(kv => kv.Key, kv => kv.Value.Where(t => t.Length == 0 || still.Contains(t)).ToList(), StringComparer.Ordinal);
        }
    }

    /// <summary>No exploration: the lists of the moment still get their titles outside the library, kept ones placed again.</summary>
    private void PlaceListsOnly(Run run, Account a)
    {
        var (cfg, lib, lo, seerr, titles) = (run.Cfg, run.Library, run.ListOptions, run.Seerr, run.Titles);
        var (lists, secs) = (run.Lists, run.Sections);
        var u = a.U;
        var key = a.Key;
        var h = a.H;
        var r = a.R;
        var rowOpts = a.RowOpts;
        var region = a.Region;
        var hid = a.Hid;
        var NextPart = a.NextPart;
        var ex = a.Ex;
        var extIds = a.ExtIds;
        // no exploration for this account: the lists of the moment still receive their titles outside the library,
        // and the titles outside the library kept are placed again with them (rows composed again)
        if (ExtendedFor(key, cfg) && !(ex is not null && extIds.Count > 0))
        {
            var pools = ListPools(u, region, h, hid, lists, rowOpts, secs, titles, lib, seerr, cfg, lo, NextPart);
            if (pools.Count > 0)
            {
                var kept = r.Extended.Select(e => (Id: "tmdb:" + e.MediaType + ":" + e.TmdbId, Rec: e)).Where(p => titles.ContainsKey(p.Id)).ToList();
                foreach (var (_, e) in kept)
                {
                    (e.Row, e.After) = (string.Empty, -1);   // placed again below, or no longer in a row
                }

                double noise = NoiseOf(cfg);
                PlaceAll(run, a, kept, pools, noise, key + "|" + Exploration.Day(DateTime.UtcNow));
            }
        }
    }
}
