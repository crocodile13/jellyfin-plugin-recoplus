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
    /// <summary>Une vue des rangées d'accueil (tranche horaire) et ce qui a servi à la calculer.</summary>
    private sealed class HomeView(int? slot, SlotRecs view, List<string> shaped, List<string> ordered, Dictionary<string, double> sc)
    {
        public int? Slot { get; } = slot;

        public SlotRecs View { get; } = view;

        public List<string> Shaped { get; } = shaped;

        public List<string> Ordered { get; } = ordered;

        public Dictionary<string, double> Sc { get; } = sc;

        public bool Default { get; set; }

        /// <summary>Rangées de cette vue (listes TMDb dans l'ordre du compte).</summary>
        public RowOptions Opts { get; set; } = new();
    }

    /// <summary>
    /// Titres hors bibliothèque sur l'accueil : chaque rangée reçoit ceux qui lui vont selon sa section (ses sortes et ses
    /// filtres, sa liste du moment, ses nouveautés sorties récemment, sa ressemblance au titre aimé si elle est ancrée),
    /// selon son contenu (Seerr seul ou mélange) et sa façon de mélanger ; un titre ne va que dans une rangée. La répartition des rangées est refaite : les
    /// titres de la bibliothèque sortis d'une rangée passent aux suivantes. Met à jour la vue (rangées et composition) et
    /// renvoie les titres placés, leur rangée et leur place.
    /// </summary>
    private static List<(ExternalRec Rec, string Row, int After)> PlaceExternals(Context ctx, IReadOnlyDictionary<string, SparseVector> vec,
        string key, List<string> pinned, List<(string Id, ExternalRec Rec)> general, Dictionary<string, ListPool> pools, HomeView hv,
        Configuration.PluginConfiguration cfg, IReadOnlyDictionary<string, HomeSection> secs, EngineSettings s, IReadOnlyDictionary<string, Exposure>? expo, double noise,
        string noiseSeed, IReadOnlyDictionary<string, Title> titles, double now)
    {
        var rowOpts = hv.Opts;
        // titres hors bibliothèque : ceux de l'exploration (toutes les rangées), puis ceux des listes TMDb (leur rangée seule)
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

        // score commun (ce que bibliothèque et hors bibliothèque ont en commun), même bruit du jour pour les titres hors bibliothèque
        var joint = Recommender.ScoreAll(ctx, vec, key, hv.Ordered.Concat(recs.Select(p => p.Id)).Distinct().ToList(), Recommender.Shared(s), exposure: expo, shared: true);
        var jointExt = Exploration.Noisy(recs.ToDictionary(p => p.Id, p => joint[p.Id], StringComparer.Ordinal), noise, noiseSeed);

        var libKeys = hv.Ordered.Select(id => joint.GetValueOrDefault(id)).OrderBy(x => x).ToArray();

        int discoveryVotes = Math.Clamp(cfg.ExtendedGemMinVotes, 0, 1_000_000);
        var taken = new HashSet<int>();
        var placed = new List<(ExternalRec, string, int)>();
        var layouts = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var pinnedSet = new HashSet<string>(pinned, StringComparer.Ordinal);
        var placing = new Placing(vec, secs, rowOpts, general, recs, poolIdx, pools, joint, jointExt, libKeys, discoveryVotes, taken, placed,
            layouts, pinnedSet, cfg, noiseSeed, titles, now);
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
        HashSet<string> pinnedSet, Configuration.PluginConfiguration cfg, string noiseSeed, IReadOnlyDictionary<string, Title> titles, double now)
    {
        /// <summary>A row's titles outside the library: callback of <see cref="HomeRows.Allocate"/> (see its <c>fit</c>).</summary>
        public int Fit(string row, string? anchor, IReadOnlyList<string> shown)
        {
        if (!secs.TryGetValue(HomeRows.SectionOf(row), out var hs) || hs.Content == RowSource.Local)
        {
            return -1;
        }

        var source = hs.Content;
        // demandes et nouvelles saisons en tête d'une section à épinglés (« Pour toi ») : jamais déplacées
        int skip = hs.Pins && !hs.Anchored && hs.Source == SectionSource.Ranking ? shown.TakeWhile(pinnedSet.Contains).Count() : 0;
        var lib = shown.Skip(skip).ToList();
        var kind = rowOpts.KindOf(row);
        // titres hors bibliothèque possibles : ceux de sa liste du moment (lue avec ses réglages), sinon ceux de
        // l'exploration ; mêmes filtres que ses titres de la bibliothèque (un titre hors bibliothèque n'est dans aucune
        // bibliothèque) ; nouveautés : sorties depuis son nombre de jours ; seuils TMDb (une liste les applique à la lecture)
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
        // goût minimal : un titre hors bibliothèque doit aussi convenir au compte
        double floor = TasteBar(hs.TasteFloor);
        var cand = Enumerable.Range(0, recs.Count).Where(i => !taken.Contains(i) && (fromList ? poolIdx[hs.Id].Contains(i) : i < general.Count)
            && titles.TryGetValue(recs[i].Id, out var t) && Fits(t) && Key(recs[i].Id) >= floor).ToList();
            return cand;
        }

        /// <summary>The row's ranking key (anchored: likeness to the liked title; list: its place blended with taste), and the candidates kept.</summary>
        private (Func<string, double> Rank, List<int> Cand) RankOf(HomeSection hs, string? anchor, List<string> lib, List<int> cand, bool fromList, ListPool? pool)
        {
        // clé de classement : celle de la rangée (section ancrée : surtout la ressemblance avec le titre aimé ; liste du
        // moment : la place dans la liste mêlée au goût du compte, comme pour ses titres de la bibliothèque)
        // score commun ramené à 0..1 parmi les titres de la rangée (bibliothèque et candidats) ; tous égaux : flat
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
            double Sim(string id) => vec.TryGetValue(id, out var v) ? av.Dot(v) : 0;
            cand = cand.Where(i => Sim(recs[i].Id) >= HomeRows.MinSimilarity).ToList();
            var taste = Normalized(0.0);
            double ws = hs.SimilarityShare, wt = HomeRows.Complement(ws);
            rank = id => (ws * Sim(id)) + (wt * taste(id));
        }
        else if (fromList)
        {
            var taste = Normalized(1.0);
            // même tirage du jour que l'ordre des titres de la bibliothèque (Trending.Order) : une seule liste mêlée
            rank = id => Trending.Daily(((1.0 - hs.TasteShare) * pool!.Score.GetValueOrDefault(id)) + (hs.TasteShare * taste(id)), hs.Rotation, noiseSeed + "|" + hs.List + "|" + id);
        }

            return (rank, cand);
        }

        /// <summary>Places the row's titles outside the library among its library titles, and records its composition.</summary>
        private int Lay(string row, HomeSection hs, RowSource source, int skip, List<string> lib, List<int> cand, Func<string, double> rank)
        {
        if (cand.Count == 0)
        {
            return -1; // rien pour cette rangée : la bibliothèque seule
        }

        cand = cand.OrderByDescending(i => rank(recs[i].Id)).ThenBy(i => i).ToList();
        // places découverte : les mieux notés (note fiable, votes minimum des pépites), sinon un 9,2 sur 4 votes passe devant tout
        var discovery = Enumerable.Range(0, cand.Count)
            .Where(j => (titles[recs[cand[j]].Id].Votes ?? 0) >= discoveryVotes)
            .OrderByDescending(j => Exploration.ConfidentRating(titles[recs[cand[j]].Id].Community, titles[recs[cand[j]].Id].Votes))
            .ThenBy(j => j);
        int rsize = hs.Size > 0 ? Math.Clamp(hs.Size, 5, 60) : Math.Clamp(cfg.RowSize, 5, 60);
        var (after, kept) = HomeRows.PlaceRow(lib.Select(rank).ToList(), cand.Select(i => rank(recs[i].Id)).ToList(), source, MixOptions.Of(hs), discovery, rsize - skip);
        // mélange : une rangée trop courte (liste du moment, nouveautés d'un mois calme) est complétée à la suite
        var mine = source == RowSource.Seerr
            ? Enumerable.Range(0, Math.Min(cand.Count, rsize - skip)).ToList()
            : Enumerable.Range(0, cand.Count).Where(j => after[j] < lib.Count).Concat(HomeRows.FillTail(after, lib.Count, kept, rsize - skip)).ToList();
        if (mine.Count == 0)
        {
            return -1;
        }

        // composition : demandes en tête, puis bibliothèque et hors bibliothèque dans l'ordre des places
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

        // goût minimal : score commun du titre de la bibliothèque du compte placé au quantile voulu (0 = aucun ; 0,5 = la
        // médiane ; 1 = le meilleur), interpolé entre deux places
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

    /// <summary>Catégories « Parce que tu as aimé X » : chaque film recommandé va sous le titre aimé dont il est le plus proche.</summary>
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
            double bs = 0.05;
            for (int i = 0; i < cats.Count; i++)
            {
                double sim = vec[cats[i].AnchorId].Dot(vec[id]);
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
