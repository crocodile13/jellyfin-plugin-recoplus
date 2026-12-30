using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RecoPlus.Seerr;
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
    private sealed class Account(Job job, Context uc, string key, Dictionary<string, Interaction> h, UserRecs r, List<string> cands, HashSet<string> marked, Dictionary<string, string> versions, Pins.Selection front,
        List<string> homePins, HashSet<string>? hid, HashSet<string> wished, Func<string, bool> nextPart)
    {
        public Job Job { get; } = job;

        public User U => Job.User;

        public Context Uc { get; } = uc;

        public string Key { get; } = key;

        public Dictionary<string, Interaction> H { get; } = h;

        public HashSet<string> Accessible => Job.Accessible;

        public UserRecs R { get; } = r;

        public List<string> Cands { get; } = cands;

        /// <summary>Candidates the account marked (rated, favorite), offered only by the sections that offer them; empty when none does.</summary>
        public HashSet<string> Marked { get; } = marked;

        /// <summary>Candidates that are another version of a title it watched → that title; empty when no section pushes them back.</summary>
        public Dictionary<string, string> Versions { get; } = versions;

        /// <summary>The sections as this account sees them (<see cref="SectionsOf"/>): read everywhere its rows are made.</summary>
        public required IReadOnlyDictionary<string, HomeSection> Sections { get; init; }

        /// <summary>Titles placed in front: the arrived requests, then what is new in what it follows.</summary>
        public Pins.Selection Front { get; } = front;

        public List<string> Pinned => Front.All;

        public List<string> HomePins { get; } = homePins;

        public RowOptions RowOpts => Job.Rows;

        public RegionGuess Region => Job.Region;

        public Dictionary<string, Exposure>? Expo => Job.Exposure;

        /// <summary>One view per time slot (set by <see cref="Rank"/>).</summary>
        public List<HomeView> Views { get; } = new();

        /// <summary>TMDb titles the account hid (Home Screen Sections), « movie:123 »; null: none.</summary>
        public HashSet<string>? Hid { get; } = hid;

        /// <summary>The account's requests and watchlist (« movie:123 »): never offered again outside the library.</summary>
        public HashSet<string> Wished { get; } = wished;

        /// <summary>A saga instalment is offered only if the previous ones are watched (or liked), wherever they are.</summary>
        public Func<string, bool> NextPart { get; } = nextPart;

        // set by Explore
        public ExtCandidates? Ex { get; set; }

        public List<string> ExtIds { get; set; } = new();
    }

    /// <summary>One account of a computation: its lists, stored in the cache, and what was offered to it, measured.</summary>
    private void ComputeAccount(Run run, Job job)
    {
        var r = AccountRecs(run, job);
        var key = job.User.Id.ToString("N");
        _recs[key] = r;
        // measure: what was offered to this account (library titles), for the engine status summary
        _ledger.Record(key, r.Rows, id => run.Titles.TryGetValue(id, out var lt) && !lt.External, run.Now);
        // what happened during the computation, checked once its list is stored (before, it could come in between)
        r.Extended = r.Extended.Where(e => !_seerr.Pending.Contains(e.MediaType + ":" + e.TmdbId)).ToList();
        if (_deleted.ContainsKey(key))
        {
            _recs.TryRemove(key, out _);
            _accountData.Forget(key);
        }
    }

    /// <summary>
    /// An account's lists, rows and titles outside the library: a function of the computation's snapshot and of what was
    /// read for the account before the loop, nothing else (testable without Jellyfin).
    /// </summary>
    internal static UserRecs AccountRecs(Run run, Job job)
    {
        var a = StartAccount(run, job);
        Rank(run, a);
        Explore(run, a);
        KeepPrevious(run, a);
        PlaceListsOnly(run, a);
        var (vec, secs) = (run.Vectors, a.Sections);
        var r = a.R;
        // why each title is there (the title's page, when reached from a Reco+ row)
        r.Reasons = Reasons.For(a.Uc, vec, a.Key, r.Rows, r.RowAnchorIds, a.Front, row => secs.TryGetValue(HomeRows.SectionOf(row), out var rs) && RowReason(rs) is { } why ? Texts.Pack(why) : null);
        return r;
    }

    /// <summary>An account's candidates, pinned titles, rows and country: what every next step reads.</summary>
    private static Account StartAccount(Run run, Job job)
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
        var cands = accessible.Where(id => titles.TryGetValue(id, out var ct0) && !HistoryRules.Known(h, id, run.MarkedOffered, intentAllowed: true) && ListPolicy.Allows(ct0, lo)
                && !Recommender.HeldBack(h.GetValueOrDefault(id), ct0, now, s)
                // title duplicated in the library: a single copy offered, none if one of them is already watched
                && !(lib.Copies.TryGetValue(id, out var cp) && (cp.TakeWhile(o => o != id).Any(accessible.Contains) || cp.Any(o => o != id && HistoryRules.Known(h, o, run.MarkedOffered)))))
            .OrderBy(id => id, StringComparer.Ordinal).ToList();
        // candidates only because a section offers the marked titles: marked themselves, or a copy of a marked one
        bool Marked(string id) => HistoryRules.Known(h, id, false, intentAllowed: true)
            || (lib.Copies.TryGetValue(id, out var mc) && mc.Any(o => o != id && HistoryRules.Known(h, o, false)));
        var marked = run.MarkedOffered ? cands.Where(Marked).ToHashSet(StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
        // other versions of the titles it watched (remake, reboot), looked for only when a section pushes them back
        var versions = run.OtherVersionsAsked ? OtherVersions.Of(titles, h.Where(x => x.Value.Played).Select(x => x.Key), cands) : new Dictionary<string, string>(StringComparer.Ordinal);
        var r = new UserRecs { ComputedAt = run.At, SeerrUserId = seerr.Known ? seerr.UserMap.GetValueOrDefault(key) : job.Previous?.SeerrUserOf(seerr.Server) ?? 0, SeerrServer = seerr.Server };
        // on top: the account's requests that just arrived, then what is new in what it follows (new episodes,
        // new season, next instalment of a saga), for a while
        var urows = rows.GetValueOrDefault(u.Id);
        var pins = Pins.Select(ds, h, uc.Sig.GetValueOrDefault(key) ?? new Dictionary<string, double>(), accessible.Contains,
            id => Guid.TryParse(id, out var sg) && lib.EpisodeDates.TryGetValue(sg, out var ed)
                ? ed.Select(e => new Pins.Episode(e.Added, e.Aired, e.Season, urows is not null && urows.TryGetValue(e.Id, out var er) && er.Played)).ToList()
                : null, now,
            new PinOptions(Math.Clamp(cfg.NewEpisodesPinned, 0, 20), Math.Clamp(cfg.NewEpisodesMaxDays, 1, 365), s.SagaMax, lo, Math.Clamp(cfg.RequestArrivedDays, 0, 30)) { Copies = lib.Copies });
        // put in front, a title is not offered again in its other copy
        cands.RemoveAll(id => !pins.All.Contains(id) && lib.Copies.TryGetValue(id, out var others) && others.Any(pins.All.Contains));
        // arrived request: on top of « For you », of the suggestions (banners), or of both; r.Pinned serves the
        // suggestions, homePins the « For you » row
        var homePins = cfg.HomeArrivedFirst ? pins.All : pins.All.Where(id => !pins.Arrived.Contains(id)).ToList();
        // uses: every pin, each chooses whether to put the arrived requests there (SuggestionsFilter.PinsFor)
        r.Pinned = pins.All;
        r.PinnedArrived = pins.Arrived;

        // what every step outside the library reads, known before any of them (a step never reads it before it is set)
        var progress = new SagaProgress(titles, h, lib.Copies);
        bool NextPart(string id) => !s.Saga || Sagas.IsNextToWatch(ds, id, progress.Seen, s.SagaMax);
        // an arrived request the home screen does not put in front is shown there by no row: the next part waits for it too
        uc.Waiting = progress.Waiting(ds, cands.Except(pins.All.Except(homePins)).ToHashSet(StringComparer.Ordinal), id => accessible.Contains(id) && ListPolicy.Allows(titles[id], lo), s.SagaMax);
        return new Account(job, uc, key, h, r, cands, marked, versions, pins, homePins, run.HiddenTmdb.GetValueOrDefault(key), seerr.Wished(key), NextPart)
        {
            Sections = SectionsOf(run, key),
        };
    }

    /// <summary>The account's lists for each time slot: ranked, shaped, its home rows and the rows its uses read.</summary>
    private static void Rank(Run run, Account a)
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
    /// and series), the full order of the library titles, and the presented lists of the sections that follow the ranking
    /// with a composition of the top of the list, a saga rule or a choice of the marked titles of their own (one per
    /// composition and rules, shared between the sections that have the same; each other ranking computed once, when a
    /// section asks for it).
    /// </summary>
    private sealed class SlotRanking
    {
        private readonly Run _run;
        private readonly Account _a;
        private readonly ulong _topSeed;
        private readonly bool _pinsAhead;
        private readonly List<(ListOptions Top, (bool Saga, bool Marked) Rules, List<string> Presented, List<string> Ordered, List<string> Feed)> _tops = new();
        private readonly Dictionary<(bool Saga, bool Marked), List<string>> _ranked = new();
        private readonly (bool Saga, bool Marked) _main;

        public SlotRanking(Run run, Account a)
        {
            (_run, _a) = (run, a);
            var s = run.Settings;
            Scores = Recommender.ScoreAll(a.Uc, run.Vectors, a.Key, a.Cands, s, tmdbAgreement: run.LibraryAgreement.GetValueOrDefault(a.Key), exposure: a.Expo);
            // the rules of the section composing the presented list (without a marked candidate, offering them changes nothing)
            _main = (s.Saga, run.MarkedPresented || a.Marked.Count == 0);
            Ranked = RankedWith(_main);

            // presentation: chance of the day and minimum movies/series (the taste ranking stays intact for the categories)
            Pool = a.Cands.Where(id => !a.Pinned.Contains(id)).ToList();
            _topSeed = ListPolicy.Seed(a.Key, run.At);
            Shaped = Shape(run.MainTop, _main);
            _pinsAhead = PinsAhead(a.RowOpts);
            Ordered = OrderOf(Shaped, false);
            FeedOrdered = OrderOf(Shaped, true);
        }

        /// <summary>The account's taste for each candidate.</summary>
        public Dictionary<string, double> Scores { get; }

        /// <summary>Ranked library titles, without the pins.</summary>
        public List<string> Ranked { get; }

        /// <summary>Candidates without the pins (the marked ones included when a section offers them).</summary>
        public List<string> Pool { get; }

        /// <summary>The presented list (top of the list composed by the main ranking section).</summary>
        public List<string> Shaped { get; }

        /// <summary>Order of the library titles on the home screen: the presented list, then the rest by score.</summary>
        public List<string> Ordered { get; }

        /// <summary>The same order for the uses (their ranking, without pins in front).</summary>
        public List<string> FeedOrdered { get; }

        // the ranking with these rules and a composition of the top of the list (its chance of the day drawn from the titles
        // those rules offer)
        private List<string> Shape(ListOptions top, (bool Saga, bool Marked) rules) => ListPolicy.Shape(RankedWith(rules), rules.Marked ? Pool : Pool.Where(id => !_a.Marked.Contains(id)).ToList(),
            id => _run.Titles.TryGetValue(id, out var kt) ? (TitleKind?)kt.Kind : null, top, _topSeed);

        // the library titles ranked with a saga rule, with or without the marked ones, without the pins; once per rules
        private List<string> RankedWith((bool Saga, bool Marked) rules)
        {
            if (!_ranked.TryGetValue(rules, out var r))
            {
                var cands = rules.Marked ? _a.Cands : _a.Cands.Where(id => !_a.Marked.Contains(id)).ToList();
                _ranked[rules] = r = Recommender.Rank(_a.Uc, _run.Vectors, cands, Scores, Math.Clamp(_run.Cfg.ListSize, 20, 1000), _run.Settings.WithSaga(rules.Saga), _a.Key,
                    _run.Similarities).Where(id => !_a.Pinned.Contains(id)).ToList();
            }

            return r;
        }

        // order of the library titles: the presented list, then the rest by score; the uses do not depend on
        // what HSS shows the account (feed: their ranking, without pins in front)
        private List<string> OrderOf(List<string> sh, bool feed)
        {
            var shownSet = new HashSet<string>(sh, StringComparer.Ordinal);
            var o = sh.Concat(Pool.Where(id => !shownSet.Contains(id)).OrderByDescending(id => Scores[id]).ThenBy(id => id, StringComparer.Ordinal)).ToList();
            return !feed && _pinsAhead ? _a.HomePins.Where(id => !shownSet.Contains(id)).Concat(o).ToList() : o;
        }

        /// <summary>
        /// A section following the ranking with a composition of the top of the list, a saga rule or a choice of the marked
        /// titles of its own: its presented list and orders; null when it follows the account's.
        /// </summary>
        public OwnOrder? OwnTop(HomeSection hs)
        {
            var cfg = _run.Cfg;
            bool composes = hs.ComposesTop && !HomeSection.SameTop(hs.Top(cfg.RowSize), _run.MainTop);
            var rules = (hs.Saga, hs.ProposeMarked || _a.Marked.Count == 0);
            if (!composes && !(hs.FollowsRanking && rules != _main))
            {
                return null;
            }

            var top = composes ? hs.Top(cfg.RowSize) : _run.MainTop;
            int i = _tops.FindIndex(x => x.Rules == rules && HomeSection.SameTop(x.Top, top));
            if (i < 0)
            {
                var sh = Shape(top, rules);
                _tops.Add((top, rules, _a.HomePins.Concat(sh).ToList(), OrderOf(sh, false), OrderOf(sh, true)));
                i = _tops.Count - 1;
            }

            return new OwnOrder(_tops[i].Presented, _tops[i].Ordered, _tops[i].Feed, composes);
        }
    }

    /// <summary>
    /// A section's own order of the library titles: its presented list (pinned titles first), its orders for the home screen
    /// and for the uses, and whether it composes its top of the list otherwise (or only follows another saga rule).
    /// </summary>
    internal sealed record OwnOrder(List<string> Presented, List<string> Ordered, List<string> Feed, bool Composed);

    /// <summary>What is computed for one time slot: the home rows (and their options), the rows the uses read, the anchored categories.</summary>
    private sealed record SlotRows(RowOptions Opts, HomeRows.Result Home, Dictionary<string, List<string>> Feeds, List<AnchorCategory> Anchored);

    /// <summary>The account's list for one time slot: scored, ranked, shaped; its home rows; the rows its uses read.</summary>
    private static void SlotView(Run run, Account a, int? slot)
    {
        var (s, lib, titles, lists, now) = (run.Settings, run.Library, run.Titles, run.Lists, run.Now);
        var (vec, simIdx, secs) = (run.Vectors, run.Similarities, a.Sections);
        var (uc, key, cands, rowOpts, region) = (a.Uc, a.Key, a.Cands, a.RowOpts, a.Region);
        var rk = new SlotRanking(run, a);
        var sc = rk.Scores;

        // sections of this account: titles of their list of the moment in its order (trend and taste), filters
        var ro = rowOpts.Clone();
        ro.Diversify = SectionDiversify(uc, vec, sc, s, key, simIdx);
        var candSet = cands.ToHashSet(StringComparer.Ordinal);
        string daySeed = key + "|" + Exploration.Day(run.At);
        // same draw of the day for every section reading the same list (seed: the list, not the section)
        IReadOnlyList<string> ListOrder(HomeSection hs, TmdbList tl, IReadOnlySet<string> revivable) => Trending.Order(CapPerKind(hs,
            tl.Ids.Where(id => (candSet.Contains(id) || revivable.Contains(id)) && tl.NewIn(id, region, now, hs.ReleasedDays)), titles),
            tl.Score, sc, hs.TasteShare, hs.Rotation, daySeed + "|" + hs.List);
        // a section of a list of the moment exists only if its list was read (Seerr); its filters on the library titles
        // (unknown libraries, read impossible: that filter has no effect rather than dismissing everything);
        // a section added during the computation waits for the next one
        List<SectionSpec> Complete(RowOptions o, bool feed) => o.Sections.Where(sp => secs.ContainsKey(sp.Id) && (sp.Source != SectionSource.List || lists.ContainsKey(sp.Id))).Select(sp =>
        {
            var hs = lib.Libraries.Count == 0 ? secs[sp.Id].WithoutLibraries() : secs[sp.Id];
            Func<string, bool>? accept = hs.Filtered ? id => titles.TryGetValue(id, out var ct) && hs.Accepts(ct, lib.Libraries.GetValueOrDefault(id) ?? Array.Empty<string>()) : null;
            // the titles the account marked: only in the sections that offer them
            var excluded = hs.ProposeMarked ? NoTitles : a.Marked;
            if (hs.Source != SectionSource.List)
            {
                return SpecOf(hs, new SectionForAccount(null, accept, daySeed, rk.OwnTop(hs), feed, NoTitles, excluded, a.Versions));
            }

            var tl = lists[sp.Id];
            var revivable = hs.LongAgoWatched ? tl.Ids.Where(LongAgoOf(run, a, hs.LongAgoYears)).ToHashSet(StringComparer.Ordinal) : NoTitles;
            return SpecOf(hs, new SectionForAccount(ListOrder(hs, tl, revivable), accept, daySeed, rk.OwnTop(hs), feed, revivable, excluded, a.Versions));
        }).ToList();
        ro.Sections = Complete(rowOpts, false);
        var home = HomeRows.Allocate(uc, vec, key, a.HomePins.Concat(rk.Shaped).ToList(), rk.Ordered, sc, ro);
        var (feeds, anchoredCategories) = Feeds(run, a, ro, rk, Complete);
        AddView(run, a, slot, rk, new SlotRows(ro, home, feeds, anchoredCategories));
    }

    /// <summary>
    /// Whether a title watched very long ago may come back in a section's list of the moment (its setting, off by default):
    /// watched to the end, never abandoned nor hidden, last play at least <paramref name="years"/> ago, still allowed.
    /// </summary>
    private static Func<string, bool> LongAgoOf(Run run, Account a, int years)
    {
        var (lo, titles, now) = (run.ListOptions, run.Titles, run.Now);
        var (uc, key, h, accessible) = (a.Uc, a.Key, a.H, a.Accessible);
        double oldCut = now - (Math.Clamp(years, 1, 50) * 365.25 * Core.Day);
        return id => h.TryGetValue(id, out var ox) && !ox.Hidden && ox.Played && ox.Last > 0 && ox.Last < oldCut
            && uc.Sig.GetValueOrDefault(key)?.GetValueOrDefault(id) >= 0 && accessible.Contains(id) && titles.TryGetValue(id, out var otl) && ListPolicy.Allows(otl, lo);
    }

    /// <summary>The rows each use (suggestions, movies by liked title) reads, computed alone; the anchored categories.</summary>
    private static (Dictionary<string, List<string>> Feeds, List<AnchorCategory> Anchored) Feeds(Run run, Account a, RowOptions ro, SlotRanking rk,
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
            fo.Diversify = ro.Diversify;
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
    private static void AddView(Run run, Account a, int? slot, SlotRanking rk, SlotRows rows)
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
    private static List<string>? PlaceAll(Run run, Account a, List<(string Id, ExternalRec Rec)> general, Dictionary<string, ListPool> pools, double noise, string noiseSeed)
    {
        var (cfg, s, titles, now, vec) = (run.Cfg, run.Settings, run.Titles, run.Now, run.Vectors);
        var secs = a.Sections;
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
    private static void Explore(Run run, Account a)
    {
        var (cfg, s, lo, titles) = (run.Cfg, run.Settings, run.ListOptions, run.Titles);
        var (extCands, vec, simIdx) = (run.ExtendedCandidates, run.Vectors, run.Similarities);
        var (uc, key, r, expo, hid, nextPart) = (a.Uc, a.Key, a.R, a.Expo, a.Hid, a.NextPart);
        var extIds = extCands.TryGetValue(key, out var ex)
            ? ex.Ids.Where(id => ListPolicy.Allows(titles[id], lo) && (hid is null || !hid.Contains(id.StartsWith("tmdb:", StringComparison.Ordinal) ? id[5..] : id)) && nextPart(id)).ToList()
            : new List<string>();
        if (ex is not null && extIds.Count > 0)
        {
            // noise of the day (adjustable): titles of close value change places from one day to the next
            double noise = NoiseOf(cfg);
            string noiseSeed = key + "|" + Exploration.Day(run.At);
            var sc = Exploration.Noisy(Recommender.Score(uc, vec, key, extIds, s, ex.Agree, exposure: expo), noise, noiseSeed);
            var extRanked = Recommender.Rank(uc, vec, extIds, sc, Math.Clamp(cfg.ExtendedCount, 1, 100), s, key, simIdx);
            var recs = extRanked.Select(id => (Id: id, Rec: ToExternalRec(run.Details, id, titles, ex.Because, ex.Reasons))).Where(p => p.Rec is not null).ToList();
            foreach (var p in recs)
            {
                p.Rec!.Source = ex.SourceOf.GetValueOrDefault(p.Id, string.Empty);
            }

            r.Extended = recs.Select(p => p.Rec!).ToList();
            r.ExtendedAt = run.At;
            var pools = ListPools(run, a);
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
        (a.Ex, a.ExtIds) = (ex, extIds);
    }

    /// <summary>No exploration for the account this time: its previous titles outside the library stay, minus what changed.</summary>
    private static void KeepPrevious(Run run, Account a)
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
        if (a.Job.Extended && !extCands.ContainsKey(key) && a.Job.Previous is { } prevRecs)
        {
            var policy = PolicyOf(u);
            var country = cfg.ClassificationCountry();
            r.Extended = prevRecs.Extended.Where(e =>
            {
                var k = e.MediaType + ":" + e.TmdbId;
                var d = run.Details(e.MediaType, e.TmdbId);
                if (run.Titles.TryGetValue("tmdb:" + k, out var t) && !ListPolicy.Allows(t, run.ListOptions))
                {
                    return false;   // the filters common to every list changed since
                }

                return !HistoryRules.Known(h, "tmdb:" + k, run.MarkedPresented) && !lib.ByTmdb.ContainsKey(k) && !seerr.Requested.Contains(k) && !wished.Contains(k) && hid?.Contains(k) != true
                       && !(d is not null && SeerrMedia.Handled(d.MediaStatus)) && StillAllowed(run.Rating, policy, d, country);
            }).Select(e => e.Copy()).ToList();   // copies: the previous list is still served during the computation
            r.Sources = prevRecs.Sources;
            r.ExtendedAt = prevRecs.ExtendedAt;
            // their place in the rows too (a row recomputed since is composed again without what disappeared)
            var still = r.Extended.Select(e => e.MediaType + ":" + e.TmdbId).ToHashSet(StringComparer.Ordinal);
            r.Layouts = prevRecs.Layouts.ToDictionary(kv => kv.Key, kv => kv.Value.Where(t => t.Length == 0 || still.Contains(t)).ToList(), StringComparer.Ordinal);
        }
    }

    /// <summary>No exploration: the lists of the moment still get their titles outside the library, kept ones placed again.</summary>
    private static void PlaceListsOnly(Run run, Account a)
    {
        var (cfg, titles) = (run.Cfg, run.Titles);
        var key = a.Key;
        var r = a.R;
        var ex = a.Ex;
        var extIds = a.ExtIds;
        // no exploration for this account: the lists of the moment still receive their titles outside the library,
        // and the titles outside the library kept are placed again with them (rows composed again)
        if (a.Job.Extended && !(ex is not null && extIds.Count > 0))
        {
            var pools = ListPools(run, a);
            if (pools.Count > 0)
            {
                // a title a list of the moment gave comes back only through the list: gone from it, it is no taste of the account
                r.Extended.RemoveAll(e => e.Source == ExternalRec.ListSource);
                var kept = r.Extended.Select(e => (Id: "tmdb:" + e.MediaType + ":" + e.TmdbId, Rec: e)).Where(p => titles.ContainsKey(p.Id)).ToList();
                foreach (var (_, e) in kept)
                {
                    (e.Row, e.After) = (string.Empty, -1);   // placed again below, or no longer in a row
                }

                double noise = NoiseOf(cfg);
                PlaceAll(run, a, kept, pools, noise, key + "|" + Exploration.Day(run.At));
            }
        }
    }
}
