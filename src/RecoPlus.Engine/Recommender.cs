using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>Everything known at the instant Now (no later information).</summary>
public sealed class Context
{
    /// <summary>Builds the context: each user's signals, liked titles, « watched together ».</summary>
    public Context(Dataset ds, double now, IReadOnlyDictionary<string, Dictionary<string, Interaction>> hist, EngineSettings p)
        : this(ds, now, hist, p, null)
    {
    }

    /// <summary>
    /// Context that will only score <paramref name="onlyFor"/> (calibration: one context per case, kept for every case):
    /// « watched together » reduced to what its score reads (<see cref="Core.ItemCooc(IEnumerable{IReadOnlyCollection{string}}, double, int, IReadOnlyCollection{string}?, IReadOnlyDictionary{string, Interaction}?)"/>),
    /// same score as with the full context. Null: full.
    /// </summary>
    public Context(Dataset ds, double now, IReadOnlyDictionary<string, Dictionary<string, Interaction>> hist, EngineSettings p, string? onlyFor)
    {
        Ds = ds;
        Now = now;
        P = p;
        Hist = hist;
        Sig = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        foreach (var (u, h) in hist)
        {
            var s = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var (tid, x) in h)
            {
                var t = ds.Titles[tid];
                s[tid] = Core.Signal(x, t.Kind, t.EpisodeCount, now, p);
            }

            Sig[u] = s;
        }

        Pos = Sig.ToDictionary(kv => kv.Key, kv => (IReadOnlyCollection<string>)kv.Value.Where(e => e.Value > 0).Select(e => e.Key).ToList(), StringComparer.Ordinal);
        Cooc = onlyFor is not null && Pos.TryGetValue(onlyFor, out var mine) && hist.TryGetValue(onlyFor, out var seen)
            ? Core.ItemCooc(Pos.Values, p.Shrink, p.MinCommon, mine, seen)
            : Core.ItemCooc(Pos.Values, p.Shrink, p.MinCommon);
    }

    private Context(Context c)
    {
        (Ds, Now, P, Hist, Sig, Pos, Cooc) = (c.Ds, c.Now, c.P, c.Hist, c.Sig, c.Pos, c.Cooc);
        Slot = c.Slot;
    }

    /// <summary>
    /// Copy that shares everything (read-only) except the time slot: one computation per thread, without redoing the
    /// signals nor « watched together ».
    /// </summary>
    public Context Fork() => new(this);

    /// <summary>Dataset.</summary>
    public Dataset Ds { get; }

    /// <summary>Reference time.</summary>
    public double Now { get; }

    /// <summary>Settings.</summary>
    public EngineSettings P { get; }

    /// <summary>Historique connu.</summary>
    public IReadOnlyDictionary<string, Dictionary<string, Interaction>> Hist { get; }

    /// <summary>Signed signals per user.</summary>
    public Dictionary<string, Dictionary<string, double>> Sig { get; }

    /// <summary>Liked titles per user.</summary>
    public Dictionary<string, IReadOnlyCollection<string>> Pos { get; }

    /// <summary>« Watched together » similarity.</summary>
    public Dictionary<string, Dictionary<string, double>> Cooc { get; }

    /// <summary>Time slot imposed (0-3) for the « time of day » term; null = that of Now.</summary>
    public int? Slot { get; set; }

    /// <summary>Time slot of the computation.</summary>
    public int CurrentSlot => Slot ?? Recommender.Slot(Ds.HourOf(Now));
}

/// <summary>Detail of a score (for the preview and diagnosis).</summary>
public readonly record struct ScoreParts(double Taste, double Fresh, double Popularity, double Quality, double Tmdb, double Release = 0);

/// <summary>Score and final list.</summary>
public static class Recommender
{
    /// <summary>
    /// Rating out of 10 from the chosen source; missing = 6.5 (neutral). A zero rating counts as missing. The community
    /// rating is pulled toward 6.5 the more it rests on few votes (Bayesian mean, priorVotes).
    /// </summary>
    public static double Quality(Title t, RatingSource src, double priorVotes = 0)
    {
        double? comm = t.Community is double cm && cm != 0 ? cm : null;
        if (comm is double c0 && priorVotes > 0 && t.Votes is int nv && nv >= 0)
        {
            comm = ((nv * c0) + (priorVotes * 6.5)) / (nv + priorVotes);
        }

        double? crit = t.Critic is double cr && cr != 0 ? cr / 10.0 : null;
        double? v = src switch
        {
            RatingSource.Critic => crit ?? comm,
            RatingSource.Best => comm is null ? crit : crit is null ? comm : Math.Max(comm.Value, crit.Value),
            RatingSource.Mean => comm is null ? crit : crit is null ? comm : (comm.Value + crit.Value) / 2.0,
            _ => comm,
        };
        return v ?? 6.5;
    }

    /// <summary>
    /// The household's reviews of a title, without the account's own, brought to -1..+1: Bayesian mean of the stars with
    /// <paramref name="prior"/> neutral reviews (3) — a single 5-star review weighs little, five agreeing reviews fully.
    /// </summary>
    public static double Household(Dataset ds, string title, string user, double prior)
    {
        if (!ds.Reviews.TryGetValue(title, out var by))
        {
            return 0.0;
        }

        double sum = 0;
        int n = 0;
        foreach (var (u, stars) in by)
        {
            if (!string.Equals(u, user, StringComparison.Ordinal))
            {
                sum += stars;
                n++;
            }
        }

        return n == 0 ? 0.0 : Math.Clamp((((sum + (prior * 3.0)) / (n + prior)) - 3.0) / 2.0, -1.0, 1.0);
    }

    /// <summary>
    /// Raw components of each candidate's score (before weighting): profile, closest liked title, watched together,
    /// likeness to abandons, current taste, then the bases of the reserved bonuses.
    /// </summary>
    public sealed class Components
    {
        internal Components(int n)
        {
            Cen = new double[n];
            Ms = new double[n];
            Col = new double[n];
            Neg = new double[n];
            St = new double[n];
            Fr = new double[n];
            Pop = new double[n];
            Q = new double[n];
            Tm = new double[n];
            Re = new double[n];
            Hh = new double[n];
            Tod = new double[n];
            Or = new double[n];
        }

        /// <summary>Familiarity gap with the title's origin (language, country; <see cref="Origin"/>).</summary>
        public double[] Or { get; }

        /// <summary>Closeness to the liked titles watched in the same time slot.</summary>
        public double[] Tod { get; }

        /// <summary>Closeness to the mean profile.</summary>
        public double[] Cen { get; }

        /// <summary>Closeness to the closest liked title.</summary>
        public double[] Ms { get; }

        /// <summary>Vus ensemble.</summary>
        public double[] Col { get; }

        /// <summary>Likeness to the closest abandoned title.</summary>
        public double[] Neg { get; }

        /// <summary>Closeness to the current taste.</summary>
        public double[] St { get; }

        /// <summary>Novelty (0..1).</summary>
        public double[] Fr { get; }

        /// <summary>Popularity in the household (0..1).</summary>
        public double[] Pop { get; }

        /// <summary>Note (-1..1).</summary>
        public double[] Q { get; }

        /// <summary>Accord TMDb (0..1).</summary>
        public double[] Tm { get; }

        /// <summary>Recent release (0..1).</summary>
        public double[] Re { get; }

        /// <summary>Household reviews (-1..1).</summary>
        public double[] Hh { get; }
    }

    /// <summary>Computes the raw components (the mean profile depends on WNegative, the rest does not).</summary>
    /// <param name="signals">Optional: the account's signals to use instead of its own (see <see cref="ScoreAll"/>).</param>
    public static Components Compute(Context ctx, IReadOnlyDictionary<string, SparseVector> vec, string user,
        IReadOnlyList<string> cands, EngineSettings w, IReadOnlyDictionary<string, double>? tmdbAgreement = null, SimilarityIndex? sim = null,
        IReadOnlyDictionary<string, double>? signals = null)
    {
        var T = ctx.Ds.Titles;
        var sig = signals ?? (ctx.Sig.TryGetValue(user, out var su) ? su : new Dictionary<string, double>());
        var pos = sig.Where(e => e.Value > 0).ToList();
        var neg = sig.Where(e => e.Value < 0).Select(e => new KeyValuePair<string, double>(e.Key, -e.Value)).ToList();

        static (Dictionary<string, double> V, double N) Profile(IEnumerable<(double S, SparseVector V)> plus, IEnumerable<(double S, SparseVector V)> minus)
        {
            var p = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var (s, v) in plus)
            {
                for (int i = 0; i < v.Keys.Length; i++)
                {
                    p[v.Keys[i]] = p.GetValueOrDefault(v.Keys[i]) + (s * v.Values[i]);
                }
            }

            foreach (var (s, v) in minus)
            {
                for (int i = 0; i < v.Keys.Length; i++)
                {
                    p[v.Keys[i]] = p.GetValueOrDefault(v.Keys[i]) - (s * v.Values[i]);
                }
            }

            double n = Math.Sqrt(p.Values.Sum(x => x * x));
            if (n == 0)
            {
                n = 1.0;
            }

            foreach (var k in p.Keys.ToList())
            {
                p[k] /= n;
            }

            return (p, n);
        }

        var posVec = pos.Where(e => vec.ContainsKey(e.Key)).Select(e => (S: e.Value, V: vec[e.Key])).ToList();
        var negVec = neg.Where(e => vec.ContainsKey(e.Key)).Select(e => (S: e.Value, V: vec[e.Key])).ToList();
        var (prof, pn) = Profile(posVec, negVec.Select(e => (w.WNegative * e.S, e.V)));

        // current taste: the ShortTermTitles latest liked titles (last activity), profile of the liked ones only
        var hist = ctx.Hist.TryGetValue(user, out var hu) ? hu : null;
        var shortIds = w.WShortTerm > 0
            ? pos.Where(e => vec.ContainsKey(e.Key))
                .OrderByDescending(e => hist is not null && hist.TryGetValue(e.Key, out var x) ? x.Last : 0)
                .ThenBy(e => e.Key, StringComparer.Ordinal)
                .Take(w.ShortTermTitles).ToList()
            : new List<KeyValuePair<string, double>>();
        var (stProf, stn) = Profile(shortIds.Select(e => (e.Value, vec[e.Key])), Enumerable.Empty<(double, SparseVector)>());

        // time of day: liked titles watched in the same slot as now (start or last play)
        var todProf = new Dictionary<string, double>(StringComparer.Ordinal);
        if (w.WTimeOfDay > 0 && hist is not null)
        {
            int slot = ctx.CurrentSlot;
            var inSlot = new List<(double, SparseVector)>();
            foreach (var (t, sv) in pos)
            {
                if (!vec.TryGetValue(t, out var tv) || !hist.TryGetValue(t, out var x) || x.Backfill)
                {
                    continue;
                }

                double m = (x.Start != 0 && Slot(ctx.Ds.HourOf(x.Start)) == slot ? 0.5 : 0) + (x.Last != 0 && x.Last <= ctx.Now && Slot(ctx.Ds.HourOf(x.Last)) == slot ? 0.5 : 0);
                if (m > 0)
                {
                    inSlot.Add((sv * m, tv));
                }
            }

            todProf = Profile(inSlot, Enumerable.Empty<(double, SparseVector)>()).V;
        }

        double tot = pos.Sum(e => e.Value);
        if (tot == 0)
        {
            tot = 1.0;
        }

        double maxPos = pos.Count > 0 ? pos.Max(e => e.Value) : 1.0;
        var othersPop = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (u, s) in ctx.Pos)
        {
            if (string.Equals(u, user, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var t in s)
            {
                othersPop[t] = othersPop.GetValueOrDefault(t) + 1;
            }
        }

        int maxPop = othersPop.Count > 0 ? othersPop.Values.Max() : 1;

        // with the index: same computations, dot products read from precomputed rows
        (double S, double[] R)[]? posRows = null, negRows = null, stRows = null;
        if (sim is not null && ReferenceEquals(sim.Vectors, vec))
        {
            posRows = pos.Where(e => vec.ContainsKey(e.Key)).Select(e => (e.Value, sim.Row(e.Key)!)).ToArray();
            negRows = neg.Where(e => vec.ContainsKey(e.Key)).Select(e => (e.Value, sim.Row(e.Key)!)).ToArray();
            stRows = shortIds.Select(e => (e.Value, sim.Row(e.Key)!)).ToArray();
            if (posRows.Any(r => r.R is null) || negRows.Any(r => r.R is null) || stRows.Any(r => r.R is null))
            {
                posRows = negRows = stRows = null; // the index's memory budget reached: direct computation
            }
        }

        var c = new Components(cands.Count);
        for (int ci = 0; ci < cands.Count; ci++)
        {
            var id = cands[ci];
            var v = vec[id];
            int col0 = sim?.Column(id) ?? -1;
            double cen, ms = 0, negPen = 0, st = 0;
            if (posRows is not null && negRows is not null && stRows is not null && col0 >= 0)
            {
                // prof·v = (Σ s·(t·v) − WNeg·Σ s·(n·v)) / |prof|
                double dotv = 0;
                foreach (var (s, r) in posRows)
                {
                    dotv += s * r[col0];
                }

                foreach (var (s, r) in negRows)
                {
                    dotv -= w.WNegative * s * r[col0];
                }

                cen = dotv / pn;
                if (posRows.Length > 0)
                {
                    ms = double.NegativeInfinity;
                    foreach (var (s, r) in posRows)
                    {
                        ms = Math.Max(ms, s * r[col0]);
                    }

                    ms /= maxPos;
                }

                if (negRows.Length > 0)
                {
                    negPen = double.NegativeInfinity;
                    foreach (var (s, r) in negRows)
                    {
                        negPen = Math.Max(negPen, s * r[col0]);
                    }
                }

                if (stRows.Length > 0)
                {
                    double d = 0;
                    foreach (var (s, r) in stRows)
                    {
                        d += s * r[col0];
                    }

                    st = d / stn;
                }
            }
            else
            {
                cen = v.Dot(prof);
                if (posVec.Count > 0)
                {
                    ms = double.NegativeInfinity;
                    foreach (var (s, pv) in posVec)
                    {
                        ms = Math.Max(ms, s * pv.Dot(v));
                    }

                    ms /= maxPos;
                }

                if (negVec.Count > 0)
                {
                    negPen = double.NegativeInfinity;
                    foreach (var (s, nv) in negVec)
                    {
                        negPen = Math.Max(negPen, s * nv.Dot(v));
                    }
                }

                if (shortIds.Count > 0)
                {
                    st = v.Dot(stProf);
                }
            }

            double col = 0;
            foreach (var (t, s) in pos)
            {
                if (ctx.Cooc.TryGetValue(t, out var row) && row.TryGetValue(id, out var cv))
                {
                    col += s * cv;
                }
            }

            var tc = T[id];
            c.Cen[ci] = cen;
            c.Ms[ci] = ms;
            c.Col[ci] = col / tot;
            c.Neg[ci] = negPen;
            c.St[ci] = st;
            c.Tod[ci] = todProf.Count > 0 ? v.Dot(todProf) : 0;
            // popularity: in the household, and TMDb trend of the moment (probabilistic OR: either can carry it alone)
            double house = Math.Log(1 + othersPop.GetValueOrDefault(id)) / Math.Log(1 + maxPop);
            double trend = ctx.Ds.Trending.TryGetValue(id, out var tr) ? Math.Clamp(tr, 0.0, 1.0) * Math.Clamp(w.TrendingShare, 0.0, 1.0) : 0.0;
            c.Pop[ci] = trend > 0 ? 1.0 - ((1.0 - house) * (1.0 - trend)) : house;
            c.Q[ci] = Math.Clamp((Quality(tc, w.Rating, w.RatingPriorVotes) - 6.5) / 2.0, -1.0, 1.0);
            c.Hh[ci] = Household(ctx.Ds, id, user, w.HouseholdPrior);
            double rel = tc.Released ?? 0;
            c.Re[ci] = rel != 0 ? Math.Exp(-Math.Max(0.0, (ctx.Now - rel) / Core.Day) / w.ReleaseDays) : 0.0;
            double added = tc.Added ?? 0;
            c.Fr[ci] = added != 0 ? Math.Exp(-Math.Max(0.0, (ctx.Now - added) / Core.Day) / w.FreshDays) : 0.0;
            c.Tm[ci] = tmdbAgreement is not null && tmdbAgreement.TryGetValue(id, out var a) ? a : 0.0;
        }

        if (w.WOrigin > 0)
        {
            var dev = Origin.Deviation(ctx.Ds, user, pos, cands, w.OriginPrior);
            Array.Copy(dev, c.Or, dev.Length);
        }

        return c;
    }

    /// <summary>
    /// Settings to compare library titles with titles outside the library (free mix): only the ingredients both have
    /// (profile, closest liked title, abandons, current taste, time of day, quality, recent release, showings). Watched
    /// together, novelty, popularity, household and TMDb agreement exist on one side only and would skew the comparison;
    /// the learned correction relies on them and is therefore set aside too.
    /// </summary>
    public static EngineSettings Shared(EngineSettings w)
    {
        var r = w.Clone();
        r.WCollab = 0;
        r.WFresh = 0;
        r.WPopularity = 0;
        r.WHousehold = 0;
        r.WTmdbAgreement = 0;
        r.Neural = null;
        return r.Sanitized();
    }

    /// <summary>A candidate's taste: the only judge of the order before the bonuses.</summary>
    public static double Taste(Components c, int i, EngineSettings w)
        => (w.WCentroid * c.Cen[i]) + (w.WMaxSim * c.Ms[i]) + (w.WCollab * c.Col[i]) - (w.WNegative * c.Neg[i]) + (w.WShortTerm * c.St[i]) + (w.WTimeOfDay * c.Tod[i])
           + (w.WOrigin * c.Or[i]);

    /// <summary>Time slot: 0 night (0-6 h), 1 morning (6-12 h), 2 afternoon (12-18 h), 3 evening (18-24 h).</summary>
    public static int Slot(int hour) => Math.Clamp(hour, 0, 23) / 6;

    /// <summary>Rank of each candidate by taste (stable: candidates' order on a tie) and safeguard factor.</summary>
    public static double[] Gate(double[] taste, int gateTop)
    {
        var order = Enumerable.Range(0, taste.Length).OrderByDescending(i => taste[i]).ToArray();
        var g = new double[taste.Length];
        int top = Math.Max(1, gateTop);
        for (int r = 0; r < order.Length; r++)
        {
            g[order[r]] = Math.Max(0.0, 1.0 - ((double)r / top));
        }

        return g;
    }

    /// <summary>
    /// Share taken off the score of a title shown without being opened: 1 − e^(−days/ImpressionDays), halved every
    /// ImpressionRecoveryDays since the last showing; × WImpression.
    /// </summary>
    public static double ImpressionPenalty(Exposure e, double now, EngineSettings w)
    {
        if (w.WImpression <= 0 || e.Days <= 0)
        {
            return 0.0;
        }

        double age = Math.Max(0.0, (now - e.Last) / Core.Day);
        return w.WImpression * (1.0 - Math.Exp(-e.Days / w.ImpressionDays)) * Math.Pow(0.5, age / w.ImpressionRecoveryDays);
    }

    /// <summary>
    /// Score of each candidate. Taste (profile, closest liked title, watched together, likeness to abandons, current taste)
    /// alone decides the order; novelty, popularity, quality, TMDb agreement, recent release and household reviews are
    /// multiplicative bonuses reserved to the GateTop first by taste (safeguard always on). Finally, a title already shown
    /// without being opened loses a share of its score.
    /// </summary>
    /// <param name="tmdbAgreement">Optional: candidate → share of the liked titles for which TMDb recommends it (extended mode).</param>
    /// <param name="exposure">Optional: showings without opening, per title.</param>
    /// <param name="signals">Optional: the account's signals to use instead of its own.</param>
    /// <param name="prior">Weight of the prior of an account starting out (<see cref="ColdStart"/>); 0 = none.</param>
    /// <param name="priorPopularity">
    /// Share of popularity in that prior (the rest: the community rating). 0 to compare library titles with titles outside
    /// the library (<see cref="Shared"/>): popularity exists on one side only.
    /// </param>
    public static Dictionary<string, double> Score(Context ctx, IReadOnlyDictionary<string, SparseVector> vec, string user,
        IReadOnlyList<string> cands, EngineSettings w, IReadOnlyDictionary<string, double>? tmdbAgreement = null,
        Dictionary<string, ScoreParts>? parts = null, SimilarityIndex? sim = null, IReadOnlyDictionary<string, Exposure>? exposure = null,
        IReadOnlyDictionary<string, double>? signals = null, double prior = 0, double priorPopularity = ColdStartPopularity)
    {
        var c = Compute(ctx, vec, user, cands, w, tmdbAgreement, sim, signals);
        var taste = new double[cands.Count];
        for (int i = 0; i < taste.Length; i++)
        {
            taste[i] = Taste(c, i, w);
        }

        var gate = Gate(taste, w.GateTop);
        double wf = Math.Min(w.WFresh, EngineSettings.FreshCeiling);
        var outp = new Dictionary<string, double>(cands.Count, StringComparer.Ordinal);
        var feat = new double[ChoiceModel.K];
        for (int ci = 0; ci < cands.Count; ci++)
        {
            double g = gate[ci];
            double tp = Math.Max(taste[ci], 0.0);
            double sc = taste[ci] + (tp * g * ((wf * c.Fr[ci]) + (w.WPopularity * c.Pop[ci]) + (w.WQuality * c.Q[ci]) + (w.WTmdbAgreement * c.Tm[ci]) + (w.WRelease * c.Re[ci]) + (w.WHousehold * c.Hh[ci])));
            if (w.Neural is { Length: NeuralNet.Size } net && w.WNeural > 0)
            {
                // learned correction (« neural network » calibration) on the score's 10 ingredients
                double b = tp * g;
                var x = feat;
                x[0] = c.Cen[ci];
                x[1] = c.Ms[ci];
                x[2] = c.Col[ci];
                x[3] = -c.Neg[ci];
                x[4] = c.St[ci];
                x[5] = b * c.Fr[ci];
                x[6] = b * c.Pop[ci];
                x[7] = b * c.Q[ci];
                x[8] = b * c.Re[ci];
                x[9] = b * c.Hh[ci];
                sc += w.WNeural * NeuralNet.Residual(net, x);
            }

            if (prior > 0)
            {
                // prior without a known taste: what the household watches, then the community rating
                sc += prior * ((priorPopularity * c.Pop[ci]) + ((1.0 - priorPopularity) * (c.Q[ci] + 1.0) / 2.0));
            }

            if (exposure is not null && exposure.TryGetValue(cands[ci], out var ex))
            {
                sc -= ImpressionPenalty(ex, ctx.Now, w) * Math.Abs(sc);
            }

            outp[cands[ci]] = sc;
            parts?.TryAdd(cands[ci], new ScoreParts(taste[ci], tp * g * wf * c.Fr[ci], tp * g * w.WPopularity * c.Pop[ci], tp * g * w.WQuality * c.Q[ci], tp * g * w.WTmdbAgreement * c.Tm[ci], tp * g * w.WRelease * c.Re[ci]));
        }

        return outp;
    }

    /// <summary>
    /// Share of the score kept by a title requested (Seerr) or on the watchlist, never watched: 0 right after (the account
    /// already knows it wants it, it is not a discovery), then 1 − ½^(age / half-life of a request): the longer it stays
    /// unwatched, the more sense a reminder makes. The age starts at the request, or at the title's arrival in the library
    /// if later (a title requested a year ago that arrived yesterday is news the account was waiting for, not something
    /// forgotten). 1 for any other title, and for a requested title that arrived in the library after the request: it
    /// spends a few days in front (<see cref="PinOptions.ArrivedDays"/>), then takes the place of any title again (the
    /// maintainer's choice).
    /// </summary>
    public static double IntentFactor(Interaction? x, Title? t, double now, EngineSettings w)
    {
        double at = x is null ? 0 : Math.Max(x.Requested, x.Watchlisted);
        if (at <= 0 || (t is not null && Pins.Arrived(x!, t)))
        {
            return 1.0;
        }

        at = Math.Max(at, t?.Added ?? 0);

        double age = Math.Max(0.0, (now - at) / Core.Day);
        return 1.0 - Math.Pow(0.5, age / Math.Max(1.0, w.RequestHalfLifeDays));
    }

    /// <summary>
    /// Requested title or one put aside still « held back »: less than a half-life since the request or the arrival
    /// (<see cref="IntentFactor"/> under ½). It is offered in no row — not even a small row (new titles, « Because … »)
    /// where its reduced score would not be enough to keep it out.
    /// </summary>
    public static bool HeldBack(Interaction? x, Title? t, double now, EngineSettings w) => IntentFactor(x, t, now, w) < 0.5;

    /// <summary>
    /// <see cref="Score"/> for a list that may hold titles requested or on the watchlist (never watched): those are scored
    /// without their own signal (otherwise they would look perfectly like themselves), then reduced by
    /// <see cref="IntentFactor"/>. The other titles keep their normal score.
    /// </summary>
    /// <param name="shared">Common ranking library / outside the library (<see cref="Shared"/>): prior without popularity.</param>
    public static Dictionary<string, double> ScoreAll(Context ctx, IReadOnlyDictionary<string, SparseVector> vec, string user,
        IReadOnlyList<string> cands, EngineSettings w, IReadOnlyDictionary<string, double>? tmdbAgreement = null, SimilarityIndex? sim = null,
        IReadOnlyDictionary<string, Exposure>? exposure = null, bool shared = false)
    {
        double prior = ColdStart(ctx.Sig.TryGetValue(user, out var s0) ? s0 : null);
        double priorPop = shared ? 0.0 : ColdStartPopularity;
        var sc = Score(ctx, vec, user, cands, w, tmdbAgreement, null, sim, exposure, null, prior, priorPop);
        var hist = ctx.Hist.TryGetValue(user, out var h) ? h : null;
        if (hist is null)
        {
            return sc;
        }

        var wanted = cands.Where(id => hist.TryGetValue(id, out var x) && (x.Requested > 0 || x.Watchlisted > 0)).ToHashSet(StringComparer.Ordinal);
        if (wanted.Count == 0)
        {
            return sc;
        }

        var sig = ctx.Sig.TryGetValue(user, out var su) ? su : new Dictionary<string, double>();
        var without = sig.Where(kv => !wanted.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var alone = Score(ctx, vec, user, cands, w, tmdbAgreement, null, sim, exposure, without, prior, priorPop);
        foreach (var id in wanted)
        {
            double v = alone[id];
            sc[id] = v - ((1.0 - IntentFactor(hist[id], ctx.Ds.Titles.GetValueOrDefault(id), ctx.Now, w)) * Math.Abs(v));
        }

        return sc;
    }

    /// <summary>Taste mass (sum of positive signals) at which the prior of an account starting out weighs only half.</summary>
    public const double ColdStartMass = 2.0;

    /// <summary>Weight of the prior for an account without any known taste.</summary>
    public const double ColdStartWeight = 0.3;

    /// <summary>Share of popularity in the prior of an account starting out (the rest: the community rating).</summary>
    public const double ColdStartPopularity = 0.6;

    /// <summary>
    /// Weight of the prior of an account starting out: without a known taste, every title has the same taste score and the
    /// safeguard reserves no bonus, the order would be arbitrary. What the household watches and the community rating are
    /// then added, with a weight ColdStartWeight / (1 + (m / ColdStartMass)²) where m is the account's taste mass: full for
    /// a new account, half around two liked titles, negligible after (a continuous function, no steps).
    /// </summary>
    public static double ColdStart(IReadOnlyDictionary<string, double>? signals)
    {
        double m = signals is null ? 0 : signals.Values.Where(v => v > 0).Sum();
        return ColdStartWeight / (1.0 + ((m / ColdStartMass) * (m / ColdStartMass)));
    }

    /// <summary>
    /// The most precise collection (the smallest, at least 2 titles) containing t: a saga first, a thematic grouping
    /// (<see cref="Dataset.Thematic"/>) only lacking one.
    /// </summary>
    public static (int Size, string Id)? Franchise(Dataset ds, string t)
    {
        (int, string)? best = null;
        bool bestThematic = true;
        foreach (var c in ds.Titles[t].Collections)
        {
            int n = ds.Collections.TryGetValue(c, out var l) ? l.Count : 0;
            bool th = ds.Thematic.Contains(c);
            if (n >= 2 && (best is null || (bestThematic && !th) || (th == bestThematic && n < best.Value.Item1)))
            {
                best = (n, c);
                bestThematic = th;
            }
        }

        return best;
    }

    /// <summary>
    /// Ranking + diversity + saga rule: a single entry per saga (two per thematic grouping), and for a saga the first part
    /// not yet watched rather than a part in the middle. Diversity follows <see cref="EngineSettings.Diversity"/> (fixed,
    /// personalized or calibrated) when the account is given, otherwise it is fixed.
    /// </summary>
    /// <param name="sim">Optional: index of dot products (same vectors), to go faster.</param>
    public static List<string> Rank(Context ctx, IReadOnlyDictionary<string, SparseVector> vec, IReadOnlyList<string> cands,
        IReadOnlyDictionary<string, double> sc, int k, EngineSettings w, string? user = null, SimilarityIndex? sim = null)
    {
        var dot = Dotter(vec, sim);
        var ranked = Enumerable.Range(0, cands.Count).OrderByDescending(i => sc[cands[i]]).Select(i => cands[i]).ToList();
        var mode = user is null ? DiversityMode.Fixed : w.Diversity;
        if (mode == DiversityMode.Fixed && w.Mmr <= 0 && !w.Saga)
        {
            return ranked.Take(k).ToList();
        }

        var pool = ranked.Take(k * 8).ToList();
        if (mode == DiversityMode.Personalized && HistorySimilarity(ctx, vec, user!) is double target)
        {
            // several diversity strengths; the list kept is the one whose internal likeness is closest to that of the account's
            // history (on a tie, the base strength)
            List<string>? best = null;
            double bestGap = double.PositiveInfinity;
            foreach (var f in PersonalFactors)
            {
                var l = Greedy(ctx, cands, pool, k, w, new MmrPicker(sc, dot, w.Mmr * f));
                double gap = Math.Abs(ListSimilarity(dot, l.Take(ShownForVariety).ToList()) - target);
                if (gap < bestGap - 1e-12)
                {
                    (best, bestGap) = (l, gap);
                }
            }

            return best!;
        }

        if (mode == DiversityMode.Calibrated && GenreDistribution(ctx, user!) is { Count: > 0 } p)
        {
            return Greedy(ctx, cands, pool, k, w, new CalibratedPicker(sc, ctx.Ds.Titles, p, w.CalibrationStrength, pool));
        }

        return Greedy(ctx, cands, pool, k, w, new MmrPicker(sc, dot, w.Mmr));
    }

    /// <summary>Dot product between two titles: read from the index if it covers these vectors, computed otherwise (same value).</summary>
    private static Func<string, string, double> Dotter(IReadOnlyDictionary<string, SparseVector> vec, SimilarityIndex? sim)
    {
        if (sim is null || !ReferenceEquals(sim.Vectors, vec))
        {
            return (a, b) => vec[a].Dot(vec[b]);
        }

        return (a, b) =>
        {
            int c = sim.Column(b);
            return c >= 0 && sim.Row(a) is { } r ? r[c] : vec[a].Dot(vec[b]);
        };
    }

    /// <summary>Personalized diversity: variety is judged on the start of the list, the part that is shown.</summary>
    public const int ShownForVariety = 20;

    /// <summary>Strengths tried by the personalized diversity (multiples of Mmr), the base strength first.</summary>
    internal static readonly double[] PersonalFactors = { 1.0, 0.5, 2.0, 0.0, 4.0 };

    /// <summary>
    /// Mean likeness between the account's liked titles (the 30 strongest), weighted by their signals; null if it has
    /// fewer than 3 (not enough to judge its variety).
    /// </summary>
    public static double? HistorySimilarity(Context ctx, IReadOnlyDictionary<string, SparseVector> vec, string user)
    {
        if (!ctx.Sig.TryGetValue(user, out var sig))
        {
            return null;
        }

        var pos = sig.Where(e => e.Value > 0 && vec.ContainsKey(e.Key)).OrderByDescending(e => e.Value).ThenBy(e => e.Key, StringComparer.Ordinal)
            .Take(30).Select(e => (S: e.Value, V: vec[e.Key])).ToList();
        if (pos.Count < 3)
        {
            return null;
        }

        double num = 0, den = 0;
        for (int i = 0; i < pos.Count; i++)
        {
            for (int j = i + 1; j < pos.Count; j++)
            {
                double ww = pos[i].S * pos[j].S;
                num += ww * pos[i].V.Dot(pos[j].V);
                den += ww;
            }
        }

        return den > 0 ? num / den : null;
    }

    /// <summary>Mean likeness between the titles of a list.</summary>
    public static double ListSimilarity(IReadOnlyDictionary<string, SparseVector> vec, IReadOnlyList<string> l)
        => ListSimilarity((a, b) => vec[a].Dot(vec[b]), l);

    private static double ListSimilarity(Func<string, string, double> dot, IReadOnlyList<string> l)
    {
        double s = 0;
        int n = 0;
        for (int i = 0; i < l.Count; i++)
        {
            for (int j = i + 1; j < l.Count; j++)
            {
                s += dot(l[i], l[j]);
                n++;
            }
        }

        return n == 0 ? 0 : s / n;
    }

    /// <summary>Distribution of the genres of what the account likes (each title shared among its genres, weighted by its signal).</summary>
    public static Dictionary<string, double> GenreDistribution(Context ctx, string user)
    {
        var p = new Dictionary<string, double>(StringComparer.Ordinal);
        if (!ctx.Sig.TryGetValue(user, out var sig))
        {
            return p;
        }

        double tot = 0;
        foreach (var (t, s) in sig.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            if (s <= 0 || !ctx.Ds.Titles.TryGetValue(t, out var tt) || tt.Genres.Count == 0)
            {
                continue;
            }

            var gs = tt.Genres.Distinct(StringComparer.Ordinal).ToList();
            foreach (var g in gs)
            {
                p[g] = p.GetValueOrDefault(g) + (s / gs.Count);
            }

            tot += s;
        }

        foreach (var g in p.Keys.ToList())
        {
            p[g] /= tot;
        }

        return p;
    }

    /// <summary>Greedy choice of a list's next title.</summary>
    private interface IPicker
    {
        int Pick(List<string> pool);

        void Added(string id, List<string> pool);
    }

    /// <summary>MMR: score − λ × greatest likeness to the list already built.</summary>
    private sealed class MmrPicker : IPicker
    {
        private readonly IReadOnlyDictionary<string, double> _sc;
        private readonly Func<string, string, double> _dot;
        private readonly double _l;
        private readonly Dictionary<string, double> _pen = new(StringComparer.Ordinal);

        public MmrPicker(IReadOnlyDictionary<string, double> sc, Func<string, string, double> dot, double lambda)
        {
            _sc = sc;
            _dot = dot;
            _l = lambda;
        }

        public int Pick(List<string> pool)
        {
            int bi = 0;
            double bv = double.NegativeInfinity;
            for (int i = 0; i < pool.Count; i++)
            {
                double val = _sc[pool[i]] - (_l * (_pen.TryGetValue(pool[i], out var pv) ? pv : 0.0));
                if (val > bv)
                {
                    bv = val;
                    bi = i;
                }
            }

            return bi;
        }

        public void Added(string id, List<string> pool)
        {
            if (_l <= 0)
            {
                return;
            }

            foreach (var c in pool)
            {
                double s = _dot(id, c);
                if (!_pen.TryGetValue(c, out var cur) || s > cur)
                {
                    _pen[c] = s;
                }
            }
        }
    }

    /// <summary>
    /// Calibrated (Steck, RecSys 2018): (1 − λ) × normalized score − λ × KL(p ‖ q̃), p = genres of the history,
    /// q̃ = (1 − α) q(list) + α p, α = 0.01.
    /// </summary>
    private sealed class CalibratedPicker : IPicker
    {
        private const double Alpha = 0.01;
        private readonly IReadOnlyDictionary<string, double> _sc;
        private readonly IReadOnlyDictionary<string, Title> _titles;
        private readonly Dictionary<string, double> _p;
        private readonly string[] _genres;
        private readonly double _l;
        private readonly double _min;
        private readonly double _span;
        private readonly Dictionary<string, double> _q = new(StringComparer.Ordinal);
        private int _n;

        public CalibratedPicker(IReadOnlyDictionary<string, double> sc, IReadOnlyDictionary<string, Title> titles, Dictionary<string, double> p, double lambda, List<string> pool)
        {
            _sc = sc;
            _titles = titles;
            _p = p;
            _genres = p.Keys.OrderBy(g => g, StringComparer.Ordinal).ToArray();
            _l = lambda;
            _min = pool.Count > 0 ? pool.Min(c => sc[c]) : 0;
            double max = pool.Count > 0 ? pool.Max(c => sc[c]) : 0;
            _span = max - _min;
        }

        private double Kl(Title? extra)
        {
            var eg = extra is null ? null : extra.Genres.Distinct(StringComparer.Ordinal).ToList();
            int n = _n + (eg is { Count: > 0 } ? 1 : 0);
            double kl = 0;
            foreach (var g in _genres)
            {
                double q = _q.GetValueOrDefault(g);
                if (eg is { Count: > 0 } && eg.Contains(g, StringComparer.Ordinal))
                {
                    q += 1.0 / eg.Count;
                }

                q = n > 0 ? q / n : 0;
                double pg = _p[g];
                kl += pg * Math.Log(pg / (((1 - Alpha) * q) + (Alpha * pg)));
            }

            return kl;
        }

        public int Pick(List<string> pool)
        {
            int bi = 0;
            double bv = double.NegativeInfinity;
            for (int i = 0; i < pool.Count; i++)
            {
                double sn = _span > 0 ? (_sc[pool[i]] - _min) / _span : 0;
                double val = ((1 - _l) * sn) - (_l * Kl(_titles[pool[i]]));
                if (val > bv)
                {
                    bv = val;
                    bi = i;
                }
            }

            return bi;
        }

        public void Added(string id, List<string> pool)
        {
            var gs = _titles[id].Genres.Distinct(StringComparer.Ordinal).ToList();
            if (gs.Count == 0)
            {
                return;
            }

            _n++;
            foreach (var g in gs)
            {
                _q[g] = _q.GetValueOrDefault(g) + (1.0 / gs.Count);
            }
        }
    }

    private static List<string> Greedy(Context ctx, IReadOnlyList<string> cands, List<string> poolIn, int k, EngineSettings w, IPicker picker)
    {
        var T = ctx.Ds.Titles;
        var cset = new HashSet<string>(cands, StringComparer.Ordinal);
        var pool = poolIn.ToList();
        var outp = new List<string>();
        var outSet = new HashSet<string>(StringComparer.Ordinal);
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        var deferred = new List<string>();
        while (pool.Count > 0 && outp.Count < k)
        {
            int bi = picker.Pick(pool);
            var best = pool[bi];
            pool.RemoveAt(bi);
            if (w.Saga)
            {
                // sequel whose beginning is missing from the library: after everything else
                if (Sagas.IsOrphanSequel(ctx.Ds, best))
                {
                    deferred.Add(best);
                    continue;
                }

                var fr = Franchise(ctx.Ds, best);
                if (fr is { } f)
                {
                    bool saga = Sagas.IsSaga(ctx.Ds, f, w.SagaMax);
                    if (used.GetValueOrDefault(f.Id) >= (saga ? 1 : 2))
                    {
                        continue;
                    }

                    if (saga)
                    {
                        // the first part not yet watched, film or series (the series first when the film continues it)
                        string? first = null;
                        (int, string)? fk = null;
                        foreach (var t in ctx.Ds.Collections[f.Id])
                        {
                            if (!cset.Contains(t))
                            {
                                continue;
                            }

                            var key = (T[t].Year ?? 9999, T[t].Name);
                            if (fk is null || key.Item1 < fk.Value.Item1 || (key.Item1 == fk.Value.Item1 && string.CompareOrdinal(key.Name, fk.Value.Item2) < 0))
                            {
                                fk = key;
                                first = t;
                            }
                        }

                        if (first is not null && !outSet.Contains(first))
                        {
                            best = first;
                        }
                    }

                    used[f.Id] = used.GetValueOrDefault(f.Id) + 1;
                }
            }

            if (outSet.Add(best))
            {
                outp.Add(best);
                picker.Added(best, pool);
            }
        }

        foreach (var d in deferred)
        {
            if (outp.Count >= k)
            {
                break;
            }

            if (outSet.Add(d))
            {
                outp.Add(d);
            }
        }

        return outp;
    }
}
