using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data;
using RecoPlus.Engine;
using HomeSection = RecoPlus.Engine.HomeSection;

namespace Jellyfin.Plugin.RecoPlus.Service;

// Where outside titles land in the rows, and anchor categories.
public sealed partial class RecoService
{
    /// <summary>A view of the home rows (time slot) and what served to compute it.</summary>
    private sealed class HomeView(int? slot, SlotRecs view, List<string> shaped, List<string> ordered, Dictionary<string, double> sc)
    {
        public int? Slot { get; } = slot;

        public SlotRecs View { get; } = view;

        public List<string> Shaped { get; } = shaped;

        public List<string> Ordered { get; } = ordered;

        public Dictionary<string, double> Sc { get; } = sc;

        public bool Default { get; set; }

        /// <summary>Rows of this view (TMDb lists in the account's order).</summary>
        public RowOptions Opts { get; set; } = new();
    }

    /// <summary>
    /// Titles outside the library on the home screen: each row receives those that suit it according to its section (its
    /// kinds and filters, its list of the moment, its recently released new titles, its likeness to the liked title if it
    /// is anchored), its content (Seerr only or a mix) and its way of mixing; a title goes into one row only. The rows'
    /// allocation is done again: the library titles moved out of a row pass to the next ones. Updates the view (rows and
    /// composition) and returns the titles placed, their row and their place.
    /// </summary>
    private static List<(ExternalRec Rec, string Row, int After)> PlaceExternals(Context ctx, IReadOnlyDictionary<string, SparseVector> vec,
        string key, List<string> pinned, List<(string Id, ExternalRec Rec)> general, Dictionary<string, ListPool> pools, HomeView hv,
        Configuration.PluginConfiguration cfg, IReadOnlyDictionary<string, HomeSection> secs, EngineSettings s, IReadOnlyDictionary<string, Exposure>? expo, double noise,
        string noiseSeed, IReadOnlyDictionary<string, Title> titles, double now)
    {
        var rowOpts = hv.Opts;
        // titles outside the library: those of the exploration (every row), then those of the TMDb lists (their row only)
        var recs = general.ToList();
        var index = recs.Select((p, i) => (p.Id, i)).ToDictionary(x => x.Id, x => x.i, StringComparer.Ordinal);
        var poolIdx = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        foreach (var (row, pool) in pools)
        {
            var set = poolIdx[row] = new HashSet<int>();
            foreach (var p in pool.Items)
            {
                if (!index.TryGetValue(p.Id, out var i))
                {
                    index[p.Id] = i = recs.Count;
                    recs.Add(p);
                }

                set.Add(i);
            }
        }

        // common score (what library and outside the library have in common), same noise of the day for the titles outside the library
        var joint = Recommender.ScoreAll(ctx, vec, key, hv.Ordered.Concat(recs.Select(p => p.Id)).Distinct().ToList(), Recommender.Shared(s), exposure: expo, shared: true);
        var jointExt = Exploration.Noisy(recs.ToDictionary(p => p.Id, p => joint[p.Id], StringComparer.Ordinal), noise, noiseSeed);

        var libKeys = hv.Ordered.Select(id => joint.GetValueOrDefault(id)).OrderBy(x => x).ToArray();

        int discoveryVotes = Math.Clamp(cfg.ExtendedGemMinVotes, 0, 1_000_000);
        var taken = new HashSet<int>();
        var placed = new List<(ExternalRec, string, int)>();
        var layouts = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var pinnedSet = new HashSet<string>(pinned, StringComparer.Ordinal);
        var placing = new Placing(vec, secs, rowOpts, general, recs, poolIdx, pools, joint, jointExt, libKeys, discoveryVotes, taken, placed,
            layouts, pinnedSet, cfg, noiseSeed, titles, ctx.Genres, now);
        var home = HomeRows.Allocate(ctx, vec, key, pinned.Concat(hv.Shaped).ToList(), hv.Ordered, hv.Sc, rowOpts, placing.Fit);
        (hv.View.Rows, hv.View.RowAnchors, hv.View.RowAnchorIds, hv.View.Layouts) = (home.Rows, home.Anchors, home.AnchorIds, layouts);
        return placed;
    }

    /// <summary>
    /// One view's placement of titles outside the library (one call of <see cref="PlaceExternals"/>): the candidates, their
    /// common score, what is taken, and the compositions built. Prepared by the caller; never shared.
    /// </summary>
    private sealed class Placing(IReadOnlyDictionary<string, SparseVector> vec, IReadOnlyDictionary<string, HomeSection> secs, RowOptions rowOpts,
        List<(string Id, ExternalRec Rec)> general, List<(string Id, ExternalRec Rec)> recs, Dictionary<string, HashSet<int>> poolIdx,
        Dictionary<string, ListPool> pools, Dictionary<string, double> joint, Dictionary<string, double> jointExt, double[] libKeys,
        int discoveryVotes, HashSet<int> taken, List<(ExternalRec, string, int)> placed, Dictionary<string, List<string>> layouts,
        HashSet<string> pinnedSet, Configuration.PluginConfiguration cfg, string noiseSeed, IReadOnlyDictionary<string, Title> titles, GenreAgreement genres, double now)
    {
        /// <summary>A row's titles outside the library: callback of <see cref="HomeRows.Allocate"/> (see its <c>fit</c>).</summary>
        public int Fit(string row, string? anchor, IReadOnlyList<string> shown)
        {
        if (!secs.TryGetValue(HomeRows.SectionOf(row), out var hs) || hs.Content == RowSource.Local)
        {
            return -1;
        }

        var source = hs.Content;
        // requests and new seasons on top of a section with pins (« For you »): never moved
        int skip = hs.Pins && !hs.Anchored && hs.Source == SectionSource.Ranking ? shown.TakeWhile(pinnedSet.Contains).Count() : 0;
        var lib = shown.Skip(skip).ToList();
        var kind = rowOpts.KindOf(row);
        // possible titles outside the library: those of its list of the moment (read with its settings), otherwise those of the
        // exploration; the same filters as its library titles (a title outside the library is in no library); new titles:
        // released within its number of days; TMDb thresholds (a list applies them when reading)
        var pool = hs.Source == SectionSource.List ? pools.GetValueOrDefault(hs.Id) : null;
        bool fromList = pool is not null;
            var cand = Candidates(hs, kind, fromList);
            Func<string, double> rank;
            (rank, cand) = RankOf(hs, anchor, lib, cand, fromList, pool);
            return Lay(row, hs, source, skip, lib, cand, rank);
        }

        /// <summary>A row's possible titles outside the library: its list's or the exploration's, through its filters and taste floor.</summary>
        private List<int> Candidates(HomeSection hs, KindFilter kind, bool fromList)
        {
        bool ReleasedRecently(Title t) => (t.Released ?? 0) >= now - (hs.NewReleasedDays * Core.Day) && t.Released <= now;
        bool PassesThresholds(Title t) => hs.PassesTmdb(t.Kind == TitleKind.Series, t.Votes, t.Community, t.Released is double rd ? (now - rd) / Core.Day : null, Releases.ConfidentRating);
        bool Fits(Title t)
        {
            if (!Trending.Allows(kind, t.Kind) || (hs.Filtered && !hs.Accepts(t, null)))
            {
                return false;
            }

            return (hs.Source != SectionSource.New || ReleasedRecently(t)) && (fromList || PassesThresholds(t));
        }
        // minimum taste: a title outside the library must suit the account too
        double floor = TasteBar(hs.TasteFloor);
        var cand = Enumerable.Range(0, recs.Count).Where(i => !taken.Contains(i) && (fromList ? poolIdx[hs.Id].Contains(i) : i < general.Count)
            && titles.TryGetValue(recs[i].Id, out var t) && Fits(t) && Key(recs[i].Id) >= floor).ToList();
            return cand;
        }

        /// <summary>The row's ranking key (anchored: likeness to the liked title; list: its place blended with taste), and the candidates kept.</summary>
        private (Func<string, double> Rank, List<int> Cand) RankOf(HomeSection hs, string? anchor, List<string> lib, List<int> cand, bool fromList, ListPool? pool)
        {
        // ranking key: the row's (anchored section: mostly the likeness to the liked title; list of the moment: the place in
        // the list mixed with the account's taste, as for its library titles)
        // common score brought to 0..1 among the row's titles (library and candidates); all equal: flat
        Func<string, double> Normalized(double flat)
        {
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            foreach (var k in lib.Concat(cand.Select(i => recs[i].Id)).Select(Key))
            {
                min = Math.Min(min, k);
                max = Math.Max(max, k);
            }

            double span = max - min;
            return id => span > 0 ? (Key(id) - min) / span : flat;
        }

        Func<string, double> rank = Key;
        if (anchor is not null && vec.TryGetValue(anchor, out var av))
        {
            // like the row's library titles: close enough, with a genre in common, the shared genres weighing in the order
            double Agreement(string id) => genres.Of(titles[anchor], titles[id]);
            double Sim(string id) => vec.TryGetValue(id, out var v) ? GenreAgreement.Weigh(av.Dot(v), Agreement(id)) : 0;
            cand = cand.Where(i => vec.TryGetValue(recs[i].Id, out var v) && av.Dot(v) >= HomeRows.MinSimilarity && Agreement(recs[i].Id) > 0).ToList();
            var taste = Normalized(0.0);
            double ws = hs.SimilarityShare, wt = HomeRows.Complement(ws);
            rank = id => (ws * Sim(id)) + (wt * taste(id));
        }
        else if (fromList)
        {
            var taste = Normalized(1.0);
            // same draw of the day as the order of the library titles (Trending.Order): a single mixed list
            rank = id => Trending.Daily(((1.0 - hs.TasteShare) * pool!.Score.GetValueOrDefault(id)) + (hs.TasteShare * taste(id)), hs.Rotation, noiseSeed + "|" + hs.List + "|" + id);
        }

            return (rank, cand);
        }

        /// <summary>Places the row's titles outside the library among its library titles, and records its composition.</summary>
        private int Lay(string row, HomeSection hs, RowSource source, int skip, List<string> lib, List<int> cand, Func<string, double> rank)
        {
        if (cand.Count == 0)
        {
            return -1; // nothing for this row: the library alone
        }

        cand = cand.OrderByDescending(i => rank(recs[i].Id)).ThenBy(i => i).ToList();
        // discovery slots: the best rated (reliable rating, minimum votes of the gems), otherwise a 9.2 on 4 votes goes ahead of everything
        var discovery = Enumerable.Range(0, cand.Count)
            .Where(j => (titles[recs[cand[j]].Id].Votes ?? 0) >= discoveryVotes)
            .OrderByDescending(j => Exploration.ConfidentRating(titles[recs[cand[j]].Id].Community, titles[recs[cand[j]].Id].Votes))
            .ThenBy(j => j);
        int rsize = hs.RowSize(cfg.RowSize);
        var (after, kept) = HomeRows.PlaceRow(lib.Select(rank).ToList(), cand.Select(i => rank(recs[i].Id)).ToList(), source, MixOptions.Of(hs), discovery, rsize - skip);
        // mix: a row too short (list of the moment, new titles of a quiet month) is completed afterwards
        var mine = source == RowSource.Seerr
            ? Enumerable.Range(0, Math.Min(cand.Count, rsize - skip)).ToList()
            : Enumerable.Range(0, cand.Count).Where(j => after[j] < lib.Count).Concat(HomeRows.FillTail(after, lib.Count, kept, rsize - skip)).ToList();
        if (mine.Count == 0)
        {
            return -1;
        }

        // composition: requests on top, then library and outside the library in the order of the places
        var layout = Enumerable.Repeat(string.Empty, skip).ToList();
        for (int l = 0; l <= kept; l++)
        {
            foreach (var j in mine.Where(j => after[j] == l))
            {
                var rec = recs[cand[j]].Rec;
                layout.Add(rec.MediaType + ":" + rec.TmdbId);
                taken.Add(cand[j]);
                placed.Add((rec, row, l));
            }

            if (l < kept)
            {
                layout.Add(string.Empty);
            }
        }

        layouts[row] = layout;
        return skip + kept;
        }

        private double Key(string id) => jointExt.TryGetValue(id, out var e) ? e : joint.GetValueOrDefault(id);

        // minimum taste: common score of the account's library title placed at the wanted quantile (0 = none; 0.5 = the
        // median; 1 = the best), interpolated between two places
        private double TasteBar(double q)
        {
            if (q <= 0 || libKeys.Length == 0)
            {
                return double.NegativeInfinity;
            }

            double pos = Math.Clamp(q, 0, 1) * (libKeys.Length - 1);
            int lo = (int)Math.Floor(pos);
            int hi = Math.Min(lo + 1, libKeys.Length - 1);
            return libKeys[lo] + ((pos - lo) * (libKeys[hi] - libKeys[lo]));
        }
    }

    /// <summary>« Because you liked X » categories: each recommended movie goes under the liked title it is closest to.</summary>
    private static List<AnchorCategory> Categories(Context ctx, IReadOnlyDictionary<string, SparseVector> vec, string user, List<string> ranked, Dictionary<string, Title> titles)
    {
        var sig = ctx.Sig.GetValueOrDefault(user) ?? new Dictionary<string, double>();
        var hist = ctx.Hist.GetValueOrDefault(user) ?? new Dictionary<string, Interaction>();
        var anchors = sig.Where(e => e.Value > 0 && titles.TryGetValue(e.Key, out var t) && !t.External && t.Kind == TitleKind.Movie)
            .OrderByDescending(e => e.Value).Take(10).Select(e => e.Key).ToList();
        var cats = anchors.Select(a => new AnchorCategory
        {
            AnchorId = a,
            AnchorName = titles[a].Name,
            Recent = hist.TryGetValue(a, out var x) && ctx.Now - x.Last < 30 * Core.Day,
        }).ToList();
        if (cats.Count == 0)
        {
            return cats;
        }

        foreach (var id in ranked.Where(id => titles[id].Kind == TitleKind.Movie))
        {
            int best = -1;
            double bs = 0;
            for (int i = 0; i < cats.Count; i++)
            {
                double content = vec[cats[i].AnchorId].Dot(vec[id]);
                double agreement = content > HomeRows.MinSimilarity ? ctx.Genres.Of(titles[cats[i].AnchorId], titles[id]) : 0;
                double sim = agreement > 0 ? GenreAgreement.Weigh(content, agreement) : 0;
                if (sim > bs)
                {
                    bs = sim;
                    best = i;
                }
            }

            if (best >= 0 && cats[best].Items.Count < 30)
            {
                cats[best].Items.Add(id);
            }
        }

        return cats.Where(c => c.Items.Count > 0).ToList();
    }
}
