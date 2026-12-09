using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace RecoPlus.Engine;

/// <summary>Un cas d'évaluation : un compte a adopté un nouveau titre à l'instant T0.</summary>
public readonly record struct EvalEvent(string User, string Target, double T0);

/// <summary>Result of an evaluation.</summary>
public sealed class EvalResult
{
    /// <summary>Nombre de cas.</summary>
    public int Events { get; init; }

    /// <summary>Comptes concernés.</summary>
    public int Accounts { get; init; }

    /// <summary>Share of the cases where the adopted title was among the first 10.</summary>
    public double Hit10 { get; init; }

    /// <summary>Idem, 20 premiers.</summary>
    public double Hit20 { get; init; }

    /// <summary>Success per case (top 10), in event order.</summary>
    public required bool[] PerEvent10 { get; init; }

    /// <summary>Success per case (top 20).</summary>
    public required bool[] PerEvent20 { get; init; }

    /// <summary>Rank gain per case, 1 / log2(1 + rank) (calibration v2; empty otherwise).</summary>
    public double[] PerEventGain { get; init; } = Array.Empty<double>();

    /// <summary>Ranking quality: weighted mean gain (calibration v2).</summary>
    public double Gain { get; init; }
}

/// <summary>A calibration step, for display.</summary>
public sealed record CalibrationStep(string Parameter, string Value, double Hit10, double Hit20, bool Kept);

/// <summary>Calibration result.</summary>
/// <summary>How far a method may move from the current setting, according to cross-validation.</summary>
public enum CalibrationPrudence
{
    /// <summary>Automatique : prudent.</summary>
    Auto,

    /// <summary>The best step in cross-validation, even by a little.</summary>
    Best,

    /// <summary>The shortest within one standard error of the best (1-SE rule).</summary>
    Prudent,

    /// <summary>The shortest within two standard errors of the best.</summary>
    VeryPrudent
}

/// <summary>Settings of the calibration itself; 0 (or Auto) = automatic value.</summary>
public sealed class CalibrationOptions
{
    /// <summary>Groups of accounts for cross-validation (2 to 10); 0 = auto (√accounts, see <see cref="Calibrator.FoldCount(int)"/>).</summary>
    public int Folds { get; set; }

    /// <summary>Groups for the slider search and the network (long); 0 = auto (√(2 × groups), see <see cref="Calibrator.SlowFoldCount"/>).</summary>
    public int SlowFolds { get; set; }

    /// <summary>Groups to choose the regularization inside each group; 0 = auto (2).</summary>
    public int InnerFolds { get; set; }

    /// <summary>Choice of the step of the path.</summary>
    public CalibrationPrudence Prudence { get; set; }

    /// <summary>Passes of the slider search; 0 = auto (2).</summary>
    public int Passes { get; set; }

    /// <summary>Refinements (golden section) per setting; 0 = auto (4).</summary>
    public int Refine { get; set; }

    /// <summary>Minimum gain in cross-validation to recommend (%); 0 = auto (1 %).</summary>
    public double MinGainPercent { get; set; }

    /// <summary>Effective groups for these cases.</summary>
    public int FoldsFor(IReadOnlyList<Calibrator.Case> cases)
    {
        int accounts = cases.Select(c => c.Ev.User).Distinct(StringComparer.Ordinal).Count();
        int k = Folds >= 2 ? Folds : Calibrator.FoldCount(cases);
        return Math.Clamp(k, 2, Math.Max(2, Math.Min(10, accounts)));
    }

    /// <summary>Effective groups of the long methods.</summary>
    public int SlowFoldsFor(IReadOnlyList<Calibrator.Case> cases)
    {
        int k = FoldsFor(cases);
        return SlowFolds >= 2 ? Math.Min(SlowFolds, k) : Calibrator.SlowFoldCount(k);
    }

    /// <summary>Effective groups of the nested regularization choice.</summary>
    public int InnerFoldsEff => InnerFolds >= 2 ? Math.Min(InnerFolds, 10) : 2;

    /// <summary>Standard errors tolerated under the best step.</summary>
    public double SeMultiplier => Prudence switch { CalibrationPrudence.Best => 0, CalibrationPrudence.VeryPrudent => 2, _ => 1 };

    /// <summary>Passes effectives.</summary>
    public int PassesEff => Passes >= 1 ? Math.Min(Passes, 5) : 2;

    /// <summary>Affinages effectifs.</summary>
    public int RefineEff => Refine >= 1 ? Math.Min(Refine, 12) : 4;

    /// <summary>Gain minimal effectif (part, pas %).</summary>
    public double MinGain => MinGainPercent > 0 ? Math.Min(MinGainPercent, 50) / 100.0 : Calibrator.MinPracticalGain;
}

public sealed class CalibrationReport
{
    /// <summary>Groups of accounts for cross-validation (effective).</summary>
    public int Folds { get; init; }

    /// <summary>Gain minimal pour recommander (part).</summary>
    public double MinGain { get; init; } = Calibrator.MinPracticalGain;

    /// <summary>Score of the current setting.</summary>
    public required EvalResult Current { get; init; }

    /// <summary>Score of the proposed setting.</summary>
    public required EvalResult Proposed { get; init; }

    /// <summary>Réglage proposé.</summary>
    public required EngineSettings ProposedSettings { get; init; }

    /// <summary>95 % confidence interval of the top-10 gap (proposed − current), bootstrap by account.</summary>
    public (double Low, double High) DeltaCi { get; init; }

    /// <summary>Étapes essayées.</summary>
    public required List<CalibrationStep> Steps { get; init; }

    /// <summary>True if the gain is sure enough to be recommended.</summary>
    public bool Recommended { get; init; }

    /// <summary>Explication, emballée (<see cref="Texts.Pack"/>) : voir <see cref="VerdictIn"/>.</summary>
    public required string Verdict { get; init; }

    /// <summary>Verdict rendered in a language (« fr », « en »).</summary>
    public string VerdictIn(string lang) => Texts.Render(Verdict, lang);

    /// <summary>Quality gap in cross-validation over accounts (proposed learned without the account − current).</summary>
    public double CvDelta { get; init; }

    /// <summary>Méthode retenue.</summary>
    public CalibrationMethod Method { get; init; }

    /// <summary>Result of each method tried.</summary>
    public List<MethodResult> Methods { get; init; } = new();
}

/// <summary>Result of a calibration method.</summary>
public sealed class MethodResult
{
    /// <summary>Méthode.</summary>
    public CalibrationMethod Method { get; init; }

    /// <summary>Nom affiché.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Proposed setting (learned on the whole history).</summary>
    public required EngineSettings Settings { get; init; }

    /// <summary>Score of the proposed setting on the whole history.</summary>
    public required EvalResult Result { get; init; }

    /// <summary>Changements proposés.</summary>
    public List<CalibrationStep> Steps { get; init; } = new();

    /// <summary>Gap in cross-validation over accounts.</summary>
    public double CvDelta { get; init; }

    /// <summary>CI95 of that gap.</summary>
    public (double Low, double High) Ci { get; init; }

    /// <summary>History sufficient, borderline or insufficient for this method.</summary>
    public string Sufficiency { get; init; } = string.Empty;

    /// <summary>Sure, generalizable gain of at least <see cref="Calibrator.MinPracticalGain"/>.</summary>
    public bool Recommended { get; set; }

    /// <summary>The method changed nothing in the current setting.</summary>
    public bool NoChange { get; set; }

    /// <summary>The method's path: quality gap with the current one, on the whole history, at each step (0 = current).</summary>
    public double[] FitPath { get; init; } = Array.Empty<double>();

    /// <summary>Same in cross-validation: learned without each group of accounts, measured on it.</summary>
    public double[] CvPath { get; init; } = Array.Empty<double>();

    /// <summary>Gain of each case, out of sample, at each step of the path (0 = current): serves the honest choice.</summary>
    internal double[][] Oof { get; init; } = Array.Empty<double[]>();

    /// <summary>Étape retenue (règle 1-SE ; 0 = garder l'actuel).</summary>
    public int Picked { get; init; }
}

/// <summary>
/// Temporal evaluation and manual calibration: each time an account started a new title, was the title in the
/// recommendations computed just before, with only what was known then?
/// </summary>
public static class Calibrator
{
    /// <summary>Minimum gain (relative, in cross-validation) to recommend a setting: below it, nothing visible.</summary>
    public const double MinPracticalGain = 0.01;

    /// <summary>Titles adopted before the first case evaluated.</summary>
    public const int MinTrain = 4;

    /// <summary>Below this number of cases, no setting is proposed.</summary>
    public const int MinEvents = 50;

    private static bool Adopted(Interaction x, TitleKind k) => k == TitleKind.Movie ? x.Played : x.Episodes >= 3;

    /// <summary>
    /// Title already wanted before being started (requested or on the watchlist): the account had found it alone; in
    /// reality it is not offered (already known) but placed in front when it arrives. Not a ranking choice: not a case.
    /// </summary>
    private static bool WantedBefore(Interaction x) => (x.Requested > 0 && x.Requested < x.Start) || (x.Watchlisted > 0 && x.Watchlisted < x.Start);

    /// <summary>Evaluation cases (stable order: accounts then dates).</summary>
    public static List<EvalEvent> Events(Dataset ds)
    {
        var ev = new List<EvalEvent>();
        foreach (var (u, h) in ds.Users)
        {
            var ad = h.Values.Where(x => !x.Backfill && ds.Titles.TryGetValue(x.Title, out var t) && !t.External && Adopted(x, t.Kind))
                .OrderBy(x => x.Start).ToList();
            for (int i = 0; i < ad.Count; i++)
            {
                if (i >= MinTrain && ad[i].Start != 0 && !WantedBefore(ad[i]))
                {
                    ev.Add(new EvalEvent(u, ad[i].Title, ad[i].Start));
                }
            }
        }

        return ev;
    }

    /// <summary>
    /// History known just before <paramref name="now"/>, with nothing later: a title started before but continued after is
    /// seen as it was (in progress: last activity brought back to <paramref name="now"/>, film not finished yet); a
    /// request or a watchlist entry counts from its date, even without viewing; later, it does not exist yet. (Favorites
    /// and ratings have no date: kept as they are for a title already started.)
    /// </summary>
    public static Dictionary<string, Dictionary<string, Interaction>> Snapshot(Dataset ds, double now)
    {
        var res = new Dictionary<string, Dictionary<string, Interaction>>(ds.Users.Count, StringComparer.Ordinal);
        foreach (var (u, h) in ds.Users)
        {
            var m = new Dictionary<string, Interaction>(StringComparer.Ordinal);
            foreach (var (k, x) in h)
            {
                bool started = x.Backfill || (x.Start != 0 && x.Start < now);
                bool asked = x.Requested > 0 && x.Requested < now, listed = x.Watchlisted > 0 && x.Watchlisted < now;
                if (!started && !asked && !listed)
                {
                    continue;
                }

                bool ongoing = started && !x.Backfill && x.Last > now;
                if (started && !ongoing && (x.Requested == 0 || asked) && (x.Watchlisted == 0 || listed))
                {
                    m[k] = x; // nothing later: as is
                    continue;
                }

                var c = x.Copy();
                if (!started)
                {
                    // only wanted at that date: nothing of the viewing nor the opinion to come
                    (c.Start, c.Last, c.Completion, c.Played, c.Episodes, c.Plays, c.Rewatch, c.Hours) = (0, 0, 0, false, 0, 0, 0, 0);
                    (c.Favorite, c.FavSeasons, c.FavEpisodes, c.Rating, c.Hidden) = (false, 0, 0, null, false);
                }
                else if (ongoing)
                {
                    c.Last = now;
                    if (ds.Titles.TryGetValue(k, out var t) && t.Kind == TitleKind.Movie)
                    {
                        (c.Played, c.Completion, c.Rewatch) = (false, 0, 0); // film in progress at that date
                    }
                }

                c.Requested = asked ? x.Requested : 0;
                c.Watchlisted = listed ? x.Watchlisted : 0;
                m[k] = c;
            }

            res[u] = m;
        }

        return res;
    }

    /// <summary>Évalue un réglage.</summary>
    public static EvalResult Evaluate(Dataset ds, IReadOnlyDictionary<string, SparseVector> vec, IReadOnlyList<EvalEvent> ev,
        EngineSettings s, CancellationToken ct = default)
    {
        var h10 = new bool[ev.Count];
        var h20 = new bool[ev.Count];
        for (int i = 0; i < ev.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (u, target, t0) = ev[i];
            var hist = Snapshot(ds, t0 - 1);
            var ctx = new Context(ds, t0 - 1, hist, s, u);
            var seen = hist[u];
            var cands = ds.Titles.Values.Where(t => !t.External && !seen.ContainsKey(t.Id) && (t.Added ?? 0) <= t0).Select(t => t.Id).ToList();
            var sc = Recommender.Score(ctx, vec, u, cands, s);
            var list = Recommender.Rank(ctx, vec, cands, sc, 20, s, u);
            int r = list.IndexOf(target);
            h10[i] = r >= 0 && r < 10;
            h20[i] = r >= 0 && r < 20;
        }

        int n = Math.Max(ev.Count, 1);
        return new EvalResult
        {
            Events = ev.Count,
            Accounts = ev.Select(e => e.User).Distinct().Count(),
            Hit10 = h10.Count(b => b) / (double)n,
            Hit20 = h20.Count(b => b) / (double)n,
            PerEvent10 = h10,
            PerEvent20 = h20,
        };
    }

    /// <summary>95 % confidence interval of the gap (a − b) on the top 10, bootstrap drawing accounts.</summary>
    public static (double Low, double High) BootstrapCi(IReadOnlyList<EvalEvent> ev, bool[] a, bool[] b, int rounds = 2000, int seed = 0)
        => BootstrapByAccount(ev.Count, i => ev[i].User, _ => 1.0, i => (a[i] ? 1 : 0) - (b[i] ? 1 : 0), rounds, seed);

    /// <summary>
    /// CI95 of a weighted mean by bootstrap drawing accounts (with replacement, as many as accounts): the cases of one
    /// account are not independent. Deterministic for a given seed.
    /// </summary>
    private static (double Low, double High) BootstrapByAccount(int n, Func<int, string> userOf, Func<int, double> weight, Func<int, double> value, int rounds, int seed)
    {
        var users = Enumerable.Range(0, n).Select(userOf).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (users.Count == 0)
        {
            return (0, 0);
        }

        var by = users.ToDictionary(u => u, u => Enumerable.Range(0, n).Where(i => userOf(i) == u).ToArray(), StringComparer.Ordinal);
        var rng = new Random(seed);
        var d = new double[rounds];
        for (int r = 0; r < rounds; r++)
        {
            double sw = 0, s = 0;
            for (int k = 0; k < users.Count; k++)
            {
                foreach (var i in by[users[rng.Next(users.Count)]])
                {
                    sw += weight(i);
                    s += weight(i) * value(i);
                }
            }

            d[r] = sw > 0 ? s / sw : 0;
        }

        Array.Sort(d);
        return (d[(int)(rounds * 0.025)], d[(int)(rounds * 0.975)]);
    }

    // ------------------------------------------------------------------ calibrage (v2)

    /// <summary>Titles already adopted for a case to count (its weight then grows with that history).</summary>
    public const int MinPrior = 2;

    /// <summary>A calibration case: the event, the number of titles adopted before it, its weight.</summary>
    public readonly record struct Case(EvalEvent Ev, int Prior, double Weight, bool Adopted = true);

    /// <summary>Weight of a case « started without being adopted » (film stopped, series at 1 or 2 episodes): a click, not a confirmed choice.</summary>
    public const double StartedWeight = 0.5;

    private static bool Started(Interaction x, TitleKind k) => k == TitleKind.Movie ? x.Played || x.Completion >= 0.05 : x.Episodes >= 1;

    /// <summary>
    /// Calibration cases: each title started (known date, not bulk marking) when the account had already adopted at least
    /// <see cref="MinPrior"/> titles (those with an unknown date count as known forever).
    /// Weight = trust in the history (n / (n + 3): an account starting out counts less) × balance between accounts
    /// (1 / √cases of the account: a heavy viewer does not decide alone) × <see cref="StartedWeight"/> for a title started
    /// but not adopted. Weights brought to a mean of 1.
    /// </summary>
    public static List<Case> Cases(Dataset ds)
    {
        var raw = new List<(EvalEvent Ev, int Prior, double W)>();
        foreach (var (u, h) in ds.Users)
        {
            int prior = h.Values.Count(x => x.Backfill && ds.Titles.TryGetValue(x.Title, out var t) && !t.External && Adopted(x, t.Kind));
            var started = h.Values.Where(x => !x.Backfill && x.Start != 0 && ds.Titles.TryGetValue(x.Title, out var t) && !t.External && Started(x, t.Kind))
                .OrderBy(x => x.Start).ThenBy(x => x.Title, StringComparer.Ordinal).ToList();
            foreach (var x in started)
            {
                bool adopted = Adopted(x, ds.Titles[x.Title].Kind);
                if (prior >= MinPrior && !WantedBefore(x))
                {
                    raw.Add((new EvalEvent(u, x.Title, x.Start), prior, adopted ? 1.0 : StartedWeight));
                }

                if (adopted)
                {
                    prior++;
                }
            }
        }

        var perUser = raw.GroupBy(r => r.Ev.User).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var w = raw.Select(r => r.W * r.Prior / (r.Prior + 3.0) / Math.Sqrt(perUser[r.Ev.User])).ToArray();
        double mean = w.Length == 0 ? 1 : w.Average();
        return raw.Select((r, i) => new Case(r.Ev, r.Prior, w[i] / mean, r.W >= 1.0)).ToList();
    }

    /// <summary>
    /// Context of each case (history at that date, signals, « watched together », candidates), kept as long as the settings
    /// that change it do not move: the search mostly tries score weights, which do not touch it. Only one version kept at
    /// a time, and at most <see cref="Budget"/> entries in all (signals, « watched together », candidates): beyond, a
    /// case's context is computed again each time instead of being kept (slower, same results). Without this cap, a server
    /// with a big history kept tens of GB (one full context per case).
    /// </summary>
    public sealed class ContextCache
    {
        // settings that only serve the score or the ranking (never the signals nor « watched together »): ignored in the
        // key; forgetting one only misses the cache
        private static readonly System.Reflection.PropertyInfo[] ScoreOnly = new[]
        {
            nameof(EngineSettings.WCentroid), nameof(EngineSettings.WMaxSim), nameof(EngineSettings.WCollab), nameof(EngineSettings.WNegative),
            nameof(EngineSettings.WPopularity), nameof(EngineSettings.WQuality), nameof(EngineSettings.WFresh), nameof(EngineSettings.WTmdbAgreement),
            nameof(EngineSettings.WRelease), nameof(EngineSettings.WHousehold), nameof(EngineSettings.WOrigin), nameof(EngineSettings.OriginPrior),
            nameof(EngineSettings.WShortTerm), nameof(EngineSettings.WTimeOfDay),
            nameof(EngineSettings.WImpression), nameof(EngineSettings.WNeural), nameof(EngineSettings.Neural), nameof(EngineSettings.Mmr),
            nameof(EngineSettings.Diversity), nameof(EngineSettings.CalibrationStrength), nameof(EngineSettings.GateTop), nameof(EngineSettings.SagaMax),
            nameof(EngineSettings.FreshDays), nameof(EngineSettings.ReleaseDays), nameof(EngineSettings.Rating), nameof(EngineSettings.RatingPriorVotes),
            nameof(EngineSettings.HouseholdPrior), nameof(EngineSettings.ShortTermTitles),
        }.Select(n => typeof(EngineSettings).GetProperty(n)!).ToArray();

        private static readonly EngineSettings Defaults = new();
        private readonly object _lock = new();
        private string? _key;
        private System.Collections.Concurrent.ConcurrentDictionary<EvalEvent, (Context Ctx, List<string> Cands)> _m = new();
        private long _cost;

        /// <summary>Most entries kept (about 50 bytes each: a few hundred MB).</summary>
        public long Budget { get; init; } = 6_000_000;

        /// <summary>Entrées actuellement gardées (tests).</summary>
        public long Cost => Interlocked.Read(ref _cost);

        /// <summary>Entries a context would keep (signals, « watched together », candidates).</summary>
        public static long CostOf(Context ctx, List<string> cands)
            => ctx.Cooc.Values.Sum(r => (long)r.Count + 1) + ctx.Sig.Values.Sum(r => (long)r.Count) + cands.Count;

        internal static string KeyOf(EngineSettings s)
        {
            var c = s.Clone();
            foreach (var p in ScoreOnly)
            {
                p.SetValue(c, p.GetValue(Defaults));
            }

            return System.Text.Json.JsonSerializer.Serialize(c);
        }

        internal (Context Ctx, List<string> Cands) Get(Dataset ds, EvalEvent e, EngineSettings s, string key)
        {
            System.Collections.Concurrent.ConcurrentDictionary<EvalEvent, (Context, List<string>)> m;
            lock (_lock)
            {
                if (_key != key)
                {
                    (_key, _m, _cost) = (key, new(), 0);
                }

                m = _m;
            }

            if (m.TryGetValue(e, out var known))
            {
                return known;
            }

            var hist = Snapshot(ds, e.T0 - 1);
            var made = (new Context(ds, e.T0 - 1, hist, s, e.User), Candidates(ds, hist[e.User], e.T0));
            long cost = CostOf(made.Item1, made.Item2);
            lock (_lock)
            {
                // kept only within the budget, and only if the version did not change meanwhile
                if (ReferenceEquals(m, _m) && _cost + cost <= Budget && m.TryAdd(e, made))
                {
                    _cost += cost;
                }
            }

            return made;
        }
    }

    /// <summary>
    /// Evaluates a setting on cases, with a fine measure: the RANK of the adopted title among all the candidates (final
    /// list for the first 20, score beyond), gain = 1 / log2(1 + rank). Far more statistical power than a simple « in the
    /// top 10 or not ».
    /// </summary>
    public static EvalResult EvaluateRanks(Dataset ds, SimilarityIndex sim, IReadOnlyList<Case> cases, EngineSettings s, CancellationToken ct = default,
        ContextCache? contexts = null)
    {
        string? ckey = contexts is null ? null : ContextCache.KeyOf(s);
        var vec = sim.Vectors;
        var h10 = new bool[cases.Count];
        var h20 = new bool[cases.Count];
        var gain = new double[cases.Count];
        // independent cases: in parallel (setting « Threads », half the cores by default)
        var po = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Cpu.Degree, CancellationToken = ct };
        System.Threading.Tasks.Parallel.For(0, cases.Count, po, i =>
        {
            var (u, target, t0) = cases[i].Ev;
            Context ctx;
            List<string> cands;
            if (contexts is not null)
            {
                (ctx, cands) = contexts.Get(ds, cases[i].Ev, s, ckey!);
            }
            else
            {
                var hist = Snapshot(ds, t0 - 1);
                ctx = new Context(ds, t0 - 1, hist, s, u);
                cands = Candidates(ds, hist[u], t0);
            }

            var sc = Recommender.Score(ctx, vec, u, cands, s, sim: sim);
            var list = Recommender.Rank(ctx, vec, cands, sc, 20, s, u, sim);
            int r = list.IndexOf(target);
            int rank;
            if (r >= 0)
            {
                rank = r + 1;
            }
            else if (sc.TryGetValue(target, out var st))
            {
                var inList = new HashSet<string>(list, StringComparer.Ordinal);
                rank = list.Count + 1 + sc.Count(kv => !inList.Contains(kv.Key) && kv.Value > st);
            }
            else
            {
                rank = cands.Count + 1;
            }

            h10[i] = rank <= 10;
            h20[i] = rank <= 20;
            gain[i] = 1.0 / Math.Log2(1 + rank);
        });

        int n = Math.Max(cases.Count, 1);
        double ws = cases.Sum(c => c.Weight);
        return new EvalResult
        {
            Events = cases.Count,
            Accounts = cases.Select(c => c.Ev.User).Distinct().Count(),
            Hit10 = h10.Count(b => b) / (double)n,
            Hit20 = h20.Count(b => b) / (double)n,
            PerEvent10 = h10,
            PerEvent20 = h20,
            PerEventGain = gain,
            Gain = ws > 0 ? cases.Select((c, k) => c.Weight * gain[k]).Sum() / ws : 0,
        };
    }

    /// <summary>A case's candidates: library titles not started yet and already arrived at T0.</summary>
    public static List<string> Candidates(Dataset ds, IReadOnlyDictionary<string, Interaction> seen, double t0)
        => ds.Titles.Values.Where(t => !t.External && !seen.ContainsKey(t.Id) && (t.Added ?? 0) <= t0).Select(t => t.Id).ToList();

    /// <summary>Two halves by ACCOUNT (alternated by number of cases): a gain must hold on different people.</summary>
    public static Dictionary<string, int> Folds(IReadOnlyList<Case> cases) => Folds(cases, 2);

    /// <summary>Groups of accounts for cross-validation (assigned in turn, from the most active accounts to the least).</summary>
    public static Dictionary<string, int> Folds(IReadOnlyList<Case> cases, int k)
    {
        var users = cases.GroupBy(c => c.Ev.User).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).ToList();
        return users.Select((u, i) => (u, i % Math.Max(2, k))).ToDictionary(x => x.u, x => x.Item2, StringComparer.Ordinal);
    }

    /// <summary>
    /// Number of groups of accounts for cross-validation, a continuous function of the number of accounts n: k = √n rounded
    /// (as many groups as accounts per group: each learning sees 1 − 1/√n of the accounts, and each measure covers √n
    /// accounts), between 2 and 10, never more than n. 4 accounts → 2, 9 → 3, 16 → 4, 25 → 5, 100 → 10.
    /// </summary>
    public static int FoldCount(IReadOnlyList<Case> cases)
        => FoldCount(cases.Select(c => c.Ev.User).Distinct(StringComparer.Ordinal).Count());

    /// <summary>Voir <see cref="FoldCount(IReadOnlyList{Case})"/>.</summary>
    public static int FoldCount(int accounts)
        => Math.Clamp((int)Math.Round(Math.Sqrt(Math.Max(0, accounts)), MidpointRounding.AwayFromZero), 2, Math.Max(2, Math.Min(10, accounts)));

    /// <summary>
    /// Groups of the long methods (slider search, network: all learning redone per group), a continuous function of the
    /// cross-validation groups k: √(2k) rounded, between 2 and k. k = 2 → 2, 5 → 3, 10 → 4.
    /// </summary>
    public static int SlowFoldCount(int folds)
        => Math.Clamp((int)Math.Round(Math.Sqrt(2.0 * Math.Max(2, folds)), MidpointRounding.AwayFromZero), 2, Math.Max(2, folds));

    /// <summary>
    /// Chooses a value by cross-validation over accounts: for each value, learned without a group and measured on it
    /// (weighted mean gain). On a tie or without enough cases, the last of the list (the most cautious).
    /// </summary>
    public static T SelectByCv<T>(IReadOnlyList<Case> cases, IReadOnlyList<T> values, Func<List<Case>, List<Case>, T, double> trainTest, int folds = 0)
    {
        int k = folds >= 2 ? folds : FoldCount(cases);
        var fold = Folds(cases, k);
        var parts = Enumerable.Range(0, k).Select(f => cases.Where(c => fold[c.Ev.User] == f).ToList()).ToArray();
        if (parts.Any(p => p.Count < 5) || cases.Count - parts.Max(p => p.Count) < 10)
        {
            return values[^1];
        }

        T best = values[^1];
        double bestG = double.NegativeInfinity;
        foreach (var v in values.Reverse())
        {
            double sw = 0, sg = 0;
            for (int f = 0; f < k; f++)
            {
                var train = cases.Where(c => fold[c.Ev.User] != f).ToList();
                double w = parts[f].Sum(c => c.Weight);
                sw += w;
                sg += trainTest(train, parts[f], v) * w;
            }

            double g = sw > 0 ? sg / sw : 0;
            if (g > bestG + 1e-9)
            {
                (bestG, best) = (g, v);
            }
        }

        return best;
    }

    /// <summary>A continuous parameter explored: safe bounds, scale (log for multiplicative weights), zero tried or not.</summary>
    /// <param name="When">Optional: the setting has an effect only if this condition is true (otherwise it is not explored).</param>
    public sealed record Knob(string Name, Func<EngineSettings, double> Get, Action<EngineSettings, double> Set, double Lo, double Hi, bool Log, bool Integer, bool TryZero,
        Func<EngineSettings, bool>? When = null);

    /// <summary>Un choix discret exploré.</summary>
    public sealed record Choice(string Name, object[] Values, Func<EngineSettings, object> Get, Action<EngineSettings, object> Set);

    /// <summary>Continuous parameters explored (bounded; the safeguard cannot be tuned, novelty is capped).</summary>
    public static IReadOnlyList<Knob> Knobs { get; } = new List<Knob>
    {
        new("Half-life (days)", s => s.HalfLifeDays, (s, v) => s.HalfLifeDays = v, 20, 730, true, false, false),
        new("Minimum weight of an old title", s => s.RecencyFloor, (s, v) => s.RecencyFloor = v, 0, 0.6, false, false, true),
        new("Closest liked title", s => s.WMaxSim, (s, v) => s.WMaxSim = v, 0.25, 6, true, false, false),
        new("Overall tastes", s => s.WCentroid, (s, v) => s.WCentroid = v, 0.25, 4, true, false, false),
        new("Watched together", s => s.WCollab, (s, v) => s.WCollab = v, 0.05, 2, true, false, true),
        new("Shrinkage", s => s.Shrink, (s, v) => s.Shrink = v, 1, 60, true, false, true),
        new("Favorites", s => s.FavoriteBoost, (s, v) => s.FavoriteBoost = v, 0.1, 3, true, false, true),
        new("Abandons", s => s.AbandonWeight, (s, v) => s.AbandonWeight = v, 0.05, 1.5, true, false, true),
        new("Distance from abandons", s => s.WNegative, (s, v) => s.WNegative = v, 0.05, 2, true, false, true),
        new("Rewatches", s => s.RewatchBoost, (s, v) => s.RewatchBoost = v, 0.05, 1.5, true, false, true),
        new("Account ratings and reviews", s => s.RatingWeight, (s, v) => s.RatingWeight = v, 0.1, 2, true, false, true),
        new("Freshness", s => s.WFresh, (s, v) => s.WFresh = v, 0.1, EngineSettings.FreshCeiling, true, false, true),
        new("Freshness scale (days)", s => s.FreshDays, (s, v) => s.FreshDays = v, 10, 180, true, false, false, s => s.WFresh > 0),
        new("Popularity", s => s.WPopularity, (s, v) => s.WPopularity = v, 0.05, 2, true, false, true),
        new("Rating", s => s.WQuality, (s, v) => s.WQuality = v, 0.02, 1.5, true, false, true),
        new("Recent release", s => s.WRelease, (s, v) => s.WRelease = v, 0.05, 2, true, false, true),
        new("Recent release scale (days)", s => s.ReleaseDays, (s, v) => s.ReleaseDays = v, 60, 1500, true, false, false, s => s.WRelease > 0),
        new("Bonuses reserved for the top N", s => s.GateTop, (s, v) => s.GateTop = (int)Math.Round(v), 20, 150, true, true, false),
        new("Diversity", s => s.Mmr, (s, v) => s.Mmr = v, 0.02, 1, true, false, true, s => s.Diversity != DiversityMode.Calibrated),
        new("Calibrated diversity strength", s => s.CalibrationStrength, (s, v) => s.CalibrationStrength = v, 0.05, 0.8, false, false, false, s => s.Diversity == DiversityMode.Calibrated),
        new("Current taste", s => s.WShortTerm, (s, v) => s.WShortTerm = v, 0.05, 2, true, false, true),
        new("Time of day", s => s.WTimeOfDay, (s, v) => s.WTimeOfDay = v, 0.05, 2, true, false, true),
        new("Current taste titles", s => s.ShortTermTitles, (s, v) => s.ShortTermTitles = (int)Math.Round(v), 2, 15, true, true, false, s => s.WShortTerm > 0),
        new("Household reviews", s => s.WHousehold, (s, v) => s.WHousehold = v, 0.05, 2, true, false, true),
        new("Title origin", s => s.WOrigin, (s, v) => s.WOrigin = v, 0.05, 2, true, false, true),
        new("Genres", s => s.FeatGenre, (s, v) => s.FeatGenre = v, 0.25, 3, true, false, false),
        new("Keywords", s => s.FeatTag, (s, v) => s.FeatTag = v, 0.05, 2, true, false, true),
        new("Studios", s => s.FeatStudio, (s, v) => s.FeatStudio = v, 0.05, 2, true, false, true),
        new("Actors", s => s.FeatActor, (s, v) => s.FeatActor = v, 0.05, 2, true, false, true),
        new("Directors", s => s.FeatDirector, (s, v) => s.FeatDirector = v, 0.1, 3, true, false, true),
        new("Decade", s => s.FeatDecade, (s, v) => s.FeatDecade = v, 0.05, 2, true, false, true),
        new("Movie or series", s => s.FeatKind, (s, v) => s.FeatKind = v, 0.05, 2, true, false, true),
        new("Original language", s => s.FeatLanguage, (s, v) => s.FeatLanguage = v, 0.05, 1.5, true, false, true),
        new("Production countries", s => s.FeatCountry, (s, v) => s.FeatCountry = v, 0.05, 1, true, false, true),
    };

    /// <summary>Choix discrets explorés.</summary>
    public static IReadOnlyList<Choice> Choices { get; } = new List<Choice>
    {
        new("Decay", new object[] { DecayKind.Exponential, DecayKind.Power }, s => s.Decay, (s, v) => s.Decay = (DecayKind)v),
        new("Content weighting", new object[] { WeightingScheme.TfIdf, WeightingScheme.Bm25 }, s => s.Weighting, (s, v) => s.Weighting = (WeightingScheme)v),
        new("Rating used", new object[] { RatingSource.Community, RatingSource.Critic, RatingSource.Best, RatingSource.Mean }, s => s.Rating, (s, v) => s.Rating = (RatingSource)v),
        new("Diversity", new object[] { DiversityMode.Fixed, DiversityMode.Personalized, DiversityMode.Calibrated }, s => s.Diversity, (s, v) => s.Diversity = (DiversityMode)v),
    };

    /// <summary>Key of the vectors: only these settings change the vectors' content.</summary>
    private static string VecKey(EngineSettings s) => string.Join('|', s.Weighting, s.Bm25K1, s.Bm25B, s.FeatGenre, s.FeatTag, s.FeatStudio, s.FeatActor,
        s.FeatDirector, s.FeatWriter, s.FeatCreator, s.FeatDecade, s.FeatKind, s.FeatLanguage, s.FeatCountry, s.Actors, s.StudiosKept);

    /// <summary>
    /// Index of dot products per set of vectors, in bounded number: each value tried of a content setting gives other
    /// vectors, and keeping every index blows up memory. The one of the current settings is kept (always served again) and
    /// the few last used; an index dropped is simply computed again if it comes back.
    /// </summary>
    public sealed class SimCache
    {
        private const int Keep = 3;
        private readonly string _pinned;
        private readonly Dictionary<string, (SimilarityIndex Sim, long Used)> _m = new(StringComparer.Ordinal);
        private long _clock;

        public SimCache(string pinned) => _pinned = pinned;

        public SimilarityIndex Get(string key, Func<Dictionary<string, SparseVector>> vectors)
        {
            lock (_m)
            {
                if (_m.TryGetValue(key, out var e))
                {
                    _m[key] = (e.Sim, ++_clock);
                    return e.Sim;
                }
            }

            var sim = new SimilarityIndex(vectors());
            lock (_m)
            {
                _m[key] = (sim, ++_clock);
                while (_m.Count > Keep + 1)
                {
                    var old = _m.Where(kv => kv.Key != _pinned && kv.Key != key).OrderBy(kv => kv.Value.Used).First().Key;
                    _m.Remove(old);
                }
            }

            return sim;
        }
    }

    /// <summary>Optimizer: coordinate search, grid then golden section per parameter, safeguard of the two halves.</summary>
    private sealed class Search
    {
        private const double Eps = 1e-4;
        private readonly Dataset _ds;
        private readonly List<Case> _cases;
        private readonly int[][] _halves;
        private readonly SimCache _sims;
        private readonly ContextCache? _contexts;
        private readonly Dictionary<string, EvalResult> _memo = new(StringComparer.Ordinal);
        private readonly CancellationToken _ct;
        private readonly Action _tick;

        public Search(Dataset ds, List<Case> cases, SimCache sims, Action tick, CancellationToken ct, ContextCache? contexts = null)
        {
            _contexts = contexts;
            _ds = ds;
            _cases = cases;
            _sims = sims;
            _tick = tick;
            _ct = ct;
            var side = Folds(cases);
            _halves = new[]
            {
                Enumerable.Range(0, cases.Count).Where(i => side[cases[i].Ev.User] == 0).ToArray(),
                Enumerable.Range(0, cases.Count).Where(i => side[cases[i].Ev.User] == 1).ToArray(),
            };
        }

        public List<CalibrationStep> Steps { get; } = new();

        /// <summary>Setting after each change kept, in order (the search's path).</summary>
        public List<EngineSettings> Path { get; } = new();

        public EvalResult Eval(EngineSettings s)
        {
            s = s.Sanitized();
            var key = System.Text.Json.JsonSerializer.Serialize(s);
            if (_memo.TryGetValue(key, out var r))
            {
                return r;
            }

            var vk = VecKey(s);
            var sim = _sims.Get(vk, () => Core.BuildVectors(_ds.Titles, s));

            _tick();
            return _memo[key] = EvaluateRanks(_ds, sim, _cases, s, _ct, _contexts);
        }

        public double Half(EvalResult r, int h)
        {
            double sw = 0, sg = 0;
            foreach (var i in _halves[h])
            {
                sw += _cases[i].Weight;
                sg += _cases[i].Weight * r.PerEventGain[i];
            }

            return sw > 0 ? sg / sw : 0;
        }

        private bool Better(EvalResult cand, EvalResult best)
            => cand.Gain > best.Gain + Eps && Half(cand, 0) >= Half(best, 0) - 1e-12 && Half(cand, 1) >= Half(best, 1) - 1e-12;

        public (EngineSettings S, EvalResult R) Run(EngineSettings start, int passes, int refine)
        {
            var best = start.Sanitized();
            var bestRes = Eval(best);
            for (int pass = 0; pass < passes; pass++)
            {
                bool changed = false;
                foreach (var c in Choices)
                {
                    foreach (var v in c.Values)
                    {
                        var cand = best.Clone();
                        c.Set(cand, v);
                        var r = Eval(cand);
                        if (Better(r, bestRes))
                        {
                            (best, bestRes, changed) = (cand.Sanitized(), r, true);
                            Steps.Add(new CalibrationStep(c.Name, Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty, r.Hit10, r.Hit20, true));
                            Path.Add(best);
                        }
                    }
                }

                foreach (var k in Knobs)
                {
                    if (k.When is not null && !k.When(best))
                    {
                        continue;
                    }

                    var (s, r, moved) = Tune(k, best, bestRes, refine);
                    if (moved)
                    {
                        (best, bestRes, changed) = (s, r, true);
                        Steps.Add(new CalibrationStep(k.Name, k.Get(s).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), r.Hit10, r.Hit20, true));
                        Path.Add(best);
                    }
                }

                if (!changed)
                {
                    break;
                }
            }

            return (best, bestRes);
        }

        // grid of 5 points (+ current value, + 0 if allowed), then golden section around the best point
        private (EngineSettings, EvalResult, bool) Tune(Knob k, EngineSettings best, EvalResult bestRes, int refine)
        {
            double To(double v) => k.Log ? Math.Log(v) : v;
            double From(double x) => k.Log ? Math.Exp(x) : x;
            double Fix(double v) => k.Integer ? Math.Round(Math.Clamp(v, k.Lo, k.Hi)) : Math.Clamp(v, k.Lo, k.Hi);
            EngineSettings With(double v)
            {
                var c = best.Clone();
                k.Set(c, v);
                return c;
            }

            double cur = k.Get(best);
            var tried = new SortedDictionary<double, EvalResult>();
            EvalResult At(double v)
            {
                v = v == 0 ? 0 : Fix(v);
                if (!tried.TryGetValue(v, out var r))
                {
                    tried[v] = r = Eval(With(v));
                }

                return r;
            }

            double a = To(k.Lo), b = To(k.Hi);
            for (int g = 0; g < 5; g++)
            {
                At(From(a + ((b - a) * g / 4.0)));
            }

            if (cur > 0)
            {
                At(cur);
            }

            if (k.TryZero)
            {
                At(0);
            }

            // golden section between the neighbours of the grid's best point (excluding 0)
            var pos = tried.Where(kv => kv.Key > 0).OrderBy(kv => kv.Key).ToList();
            int bi = pos.Select((kv, i) => (kv.Value.Gain, i)).OrderByDescending(x => x.Gain).First().i;
            double lo = To(pos[Math.Max(0, bi - 1)].Key), hi = To(pos[Math.Min(pos.Count - 1, bi + 1)].Key);
            const double Phi = 0.6180339887498949;
            double x1 = hi - (Phi * (hi - lo)), x2 = lo + (Phi * (hi - lo));
            for (int it = 0; it < refine && hi - lo > 1e-6; it++)
            {
                var f1 = At(From(x1)).Gain;
                var f2 = At(From(x2)).Gain;
                if (f1 >= f2)
                {
                    hi = x2;
                    x2 = x1;
                    x1 = hi - (Phi * (hi - lo));
                }
                else
                {
                    lo = x1;
                    x1 = x2;
                    x2 = lo + (Phi * (hi - lo));
                }
            }

            var winner = tried.OrderByDescending(kv => kv.Value.Gain).First();
            if (winner.Key != cur && Better(winner.Value, bestRes))
            {
                var s = With(winner.Key).Sanitized();
                return (s, winner.Value, true);
            }

            return (best, bestRes, false);
        }
    }

    /// <summary>History a method needs: level (« sufficient », « borderline », « insufficient ») and explanation.</summary>
    public static (string Level, string Message) Sufficiency(CalibrationMethod m, int cases)
    {
        // usual rule: 10 to 20 cases per tuned parameter
        (int Params, int Good, int Min) need = m switch
        {
            CalibrationMethod.ChoiceModel => (ChoiceModel.Weights.Count, ChoiceModel.Weights.Count * 10, ChoiceModel.Weights.Count * 5),
            CalibrationMethod.Coordinate => (Knobs.Count + Choices.Count, (Knobs.Count + Choices.Count) * 20, (Knobs.Count + Choices.Count) * 6),
            CalibrationMethod.Neural => (NeuralNet.Size, NeuralNet.Size * 10, NeuralNet.Size * 3),
            _ => (ChoiceModel.Weights.Count, ChoiceModel.Weights.Count * 10, MinEvents),
        };
        if (cases < MinEvents || cases < need.Min)
        {
            return ("insufficient", Texts.Pack("{0} cases for {1} settings: not enough history, calibration won't propose anything reliable (at least {2} cases needed, ideally {3}).", cases, need.Params, Math.Max(MinEvents, need.Min), need.Good));
        }

        return cases < need.Good
            ? ("borderline", Texts.Pack("{0} cases for {1} settings: just enough to try, but a gain will have to be clear to be recommended (ideally {2} cases).", cases, need.Params, need.Good))
            : ("sufficient", Texts.Pack("{0} cases for {1} settings: enough history.", cases, need.Params));
    }

    /// <summary>
    /// Calibration: each method kept proposes a setting learned on the whole history, then is judged in cross-validation
    /// over accounts (learned without a group of accounts, measured on it, for each group). In automatic mode, the method
    /// that generalizes best is kept. A setting is recommended only if this out-of-sample gain is sure (CI95 &gt; 0).
    /// Nothing is applied here.
    /// </summary>
    public static CalibrationReport Calibrate(Dataset ds, EngineSettings current, IProgress<double>? progress = null, CancellationToken ct = default,
        int passes = 0, int refine = 0, CalibrationMethod method = CalibrationMethod.Auto, CalibrationOptions? options = null)
    {
        var opt = options ?? new CalibrationOptions();
        passes = passes > 0 ? passes : opt.PassesEff;
        refine = refine > 0 ? refine : opt.RefineEff;
        double minGain = opt.MinGain;
        current = current.Sanitized();
        var cases = Cases(ds);
        var sims = new SimCache(VecKey(current));
        bool coord = method is CalibrationMethod.Auto or CalibrationMethod.Coordinate;
        bool choice = method is CalibrationMethod.Auto or CalibrationMethod.ChoiceModel;
        bool neural = method is CalibrationMethod.Auto or CalibrationMethod.Neural;
        int kf = opt.FoldsFor(cases), kc = opt.SlowFoldsFor(cases), ki = opt.InnerFoldsEff;
        // progress: number of evaluations planned (the search often stops before its second pass: high estimate)
        int perRun = (Choices.Sum(c => c.Values.Length) + (Knobs.Count * (7 + refine * 2))) * passes;
        int perChoice = (ChoiceModel.Kappas.Count * kf) + 1 + (kf * ((ChoiceModel.Kappas.Count * ki) + 4));
        int perNeural = (NeuralNet.Kappas.Count * kc) + 1 + (kc * ((NeuralNet.Kappas.Count * ki) + 4));
        // one evaluation = 1; one choice-model learning ≈ 10; one network training ≈ 50 (measured durations)
        const double ChoiceUnit = 10, NeuralUnit = 50;
        double budget = (coord ? perRun * (1 + kc) : 0) + (choice ? perChoice * ChoiceUnit : 0) + (neural ? perNeural * NeuralUnit : 0) + 1, done = 0;
        void Report(double units)
        {
            done += units;
            progress?.Report(Math.Min(99.0, 100.0 * done / budget));
        }

        void Tick() => Report(1);
        void TickChoice() => Report(ChoiceUnit);
        void TickNeural() => Report(NeuralUnit);

        var contexts = new ContextCache();
        var full = new Search(ds, cases, sims, Tick, ct, contexts);
        var cur = full.Eval(current);
        if (cases.Count < MinEvents)
        {
            return new CalibrationReport
            {
                Current = cur,
                Proposed = cur,
                ProposedSettings = current,
                Steps = new List<CalibrationStep>(),
                Recommended = false,
                Method = method,
                Verdict = Texts.Pack("Only {0} usable cases (minimum {1}): not enough history to propose reliable settings.", cases.Count, MinEvents),
            };
        }

        var baseG = cur.PerEventGain;
        var results = new List<MethodResult>();

        // A method = a path of settings further and further from the current one (search: each change kept; learned models:
        // a quarter, half, the whole way to the learned setting). Cross-validation over accounts (k groups) measures each step
        // of the path learned without the group, on that group; the shortest step whose gain is within one standard error of
        // the best is kept (« 1-SE » rule: without clear proof, move less), 0 = stay at the current one. The proposed setting
        // is that step of the path learned on the whole history.
        MethodResult Judge(CalibrationMethod m, string name, IReadOnlyList<EngineSettings> fullPath, Func<int, List<CalibrationStep>> stepsUpTo,
            Func<List<Case>, IReadOnlyList<EngineSettings>> learnPath, int k)
        {
            var fold = Folds(cases, k);
            int n = fullPath.Count;
            var oof = Enumerable.Range(0, n + 1).Select(_ => (double[])baseG.Clone()).ToArray();
            for (int f = 0; f < k; f++)
            {
                var train = cases.Where(c => fold[c.Ev.User] != f).ToList();
                var testIdx = Enumerable.Range(0, cases.Count).Where(i => fold[cases[i].Ev.User] == f).ToList();
                if (train.Count < 10 || testIdx.Count == 0)
                {
                    continue;
                }

                var path = learnPath(train);
                var test = new Search(ds, testIdx.Select(i => cases[i]).ToList(), sims, Tick, ct, contexts);
                for (int step = 1; step <= n && path.Count > 0; step++)
                {
                    var r = test.Eval(path[Math.Min(step, path.Count) - 1]);   // memoized: a missing step costs nothing
                    for (int t = 0; t < testIdx.Count; t++)
                    {
                        oof[step][testIdx[t]] = r.PerEventGain[t];
                    }
                }
            }

            var all = Enumerable.Range(0, cases.Count).ToList();
            var delta = oof.Select(o => Weighted(cases, all, i => o[i] - baseG[i])).ToArray();
            int best = Enumerable.Range(0, n + 1).OrderByDescending(x => delta[x]).ThenBy(x => x).First();
            var bestCi = BootstrapDelta(cases, oof[best], baseG);
            double se = opt.SeMultiplier * Math.Max(0, (bestCi.High - bestCi.Low) / (2 * 1.96));
            int pick = Enumerable.Range(0, n + 1).First(x => delta[x] >= delta[best] - se);
            var proposed = pick == 0 ? current : fullPath[pick - 1];
            var fit = new double[n + 1];
            for (int step = 1; step <= n; step++)
            {
                fit[step] = full.Eval(fullPath[step - 1]).Gain - cur.Gain;   // already measured during the search: memoized
            }

            return new MethodResult
            {
                FitPath = fit,
                CvPath = delta,
                Picked = pick,
                Method = m,
                Name = name,
                Settings = proposed,
                Result = full.Eval(proposed),
                Steps = pick == 0 ? new List<CalibrationStep>() : stepsUpTo(pick),
                CvDelta = delta[pick],
                Ci = pick == 0 ? (0, 0) : BootstrapDelta(cases, oof[pick], baseG),
                Oof = oof,
                Sufficiency = Sufficiency(m, cases.Count).Level,
            };
        }

        // path of a learned model: a quarter, half, then the whole way from the current setting to the learned one
        static IReadOnlyList<EngineSettings> Shrunk(Func<double, EngineSettings> at) => new[] { at(0.25), at(0.5), at(1.0) };

        if (coord)
        {
            full.Run(current, passes, refine);
            var path = full.Path.ToList();
            var steps = full.Steps.ToList();
            results.Add(Judge(CalibrationMethod.Coordinate, "Slider search", path, upTo => steps.Take(upTo).ToList(),
                train =>
                {
                    var sr = new Search(ds, train, sims, Tick, ct, contexts);
                    sr.Run(current, passes, refine);
                    return sr.Path;
                }, kc));   // a full search per group: 3 groups at most (duration)
        }

        if (choice || neural)
        {
            // a single set of vectors: choice model and network learn only the score, not the content
            var vk = VecKey(current);
            var sim = sims.Get(vk, () => Core.BuildVectors(ds.Titles, current));

            var cache = new ChoiceModel.FeatureCache(current);
            if (choice)
            {
                var kappa = ChoiceModel.SelectKappa(ds, sim, cases, current, TickChoice, ct, cache, folds: kf);
                var learned = ChoiceModel.Learn(ds, sim, cases, current, kappa, ct, cache: cache);
                TickChoice();
                List<CalibrationStep> StepsOf(EngineSettings s) => ChoiceModel.Weights.Where(w => Math.Abs(w.Get(s) - w.Get(current)) >= 1e-3)
                    .Select(w => new CalibrationStep(w.Name, w.Get(s).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), 0, 0, true)).ToList();
                var path = Shrunk(a => ChoiceModel.Toward(current, learned, a));
                results.Add(Judge(CalibrationMethod.ChoiceModel, "Learned choice model", path, upTo => StepsOf(path[upTo - 1]),
                    train =>
                    {
                        var l = ChoiceModel.Learn(ds, sim, train, current, ChoiceModel.SelectKappa(ds, sim, train, current, TickChoice, ct, cache, folds: ki), ct, cache: cache);
                        return Shrunk(a => ChoiceModel.Toward(current, l, a));
                    }, kf));
            }

            if (neural)
            {
                var kappa = NeuralNet.SelectKappa(ds, sim, cases, current, TickNeural, ct, cache, folds: kc);
                var net = NeuralNet.Train(ds, sim, cases, current, kappa, ct, cache: cache);
                TickNeural();
                EngineSettings Scaled(double[] w, double a)
                {
                    var r = NeuralNet.With(current, w);
                    r.WNeural = a;
                    return r.Sanitized();
                }

                var path = Shrunk(a => Scaled(net, a));
                results.Add(Judge(CalibrationMethod.Neural, "Neural network (experimental)", path,
                    upTo => new List<CalibrationStep>
                    {
                        new("Learned correction (neural network)", Texts.Pack("{0} parameters, regularization {1}, strength {2}", NeuralNet.Size, kappa.ToString(System.Globalization.CultureInfo.InvariantCulture), path[upTo - 1].WNeural.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)), 0, 0, true),
                    },
                    train =>
                    {
                        var w = NeuralNet.Train(ds, sim, train, current, NeuralNet.SelectKappa(ds, sim, train, current, TickNeural, ct, cache, folds: ki), ct, cache: cache);
                        return Shrunk(a => Scaled(w, a));
                    }, kc));   // long training: 3 groups at most
            }
        }

        progress?.Report(100);
        foreach (var r in results)
        {
            r.NoChange = System.Text.Json.JsonSerializer.Serialize(r.Settings.Sanitized()) == System.Text.Json.JsonSerializer.Serialize(current);
            r.Recommended = !r.NoChange && r.Result.Gain > cur.Gain + 1e-9 && r.CvDelta > 0 && r.Ci.Low > 0
                            && r.CvDelta / Math.Max(cur.Gain, 1e-9) >= minGain;
        }

        // the method kept: recommended first, then best generalization (cross-validation)
        var pick = results.OrderByDescending(r => r.Recommended).ThenByDescending(r => r.CvDelta).First();

        // The step of each path and the method are chosen on the out-of-sample measures themselves: the winner's gain is
        // thus a little flattering (the best of several noisy draws). Honest gain of the whole procedure: for each group of
        // accounts, the same choice redone without it, judged on it (without learning anything again). That gain is the one
        // announced, and it must be sure to recommend.
        var honest = HonestSelection(cases, baseG, results.Select(r => r.Oof).ToList(), kf, opt.SeMultiplier);
        if (pick.Recommended && !(honest.Delta > 0 && honest.Ci.Low > 0 && honest.Delta / Math.Max(cur.Gain, 1e-9) >= minGain))
        {
            pick.Recommended = false;
        }
        string Pct(double x) => (x * 100).ToString("+0.0;-0.0", System.Globalization.CultureInfo.InvariantCulture) + " %";
        double rel(double x) => x / Math.Max(cur.Gain, 1e-9);
        bool improved = pick.Result.Gain > cur.Gain + 1e-9;
        // packed texts (Texts.Pack): translated when shown, in the reader's language
        string lead = results.Count > 1 ? Texts.Pack("{0} (the best of {1} methods): ", Texts.Translatable(pick.Name), results.Count) : string.Empty;
        bool sureButTiny = !pick.Recommended && improved && honest.Delta > 0 && honest.Ci.Low > 0;
        string verdict = pick.NoChange || !improved
            ? Texts.Pack("no settings do better than the current ones: keeping the current settings.")
            : sureButTiny
                ? Texts.Pack("real but negligible gain ({0} in cross-validation, 95% CI [{1}, {2}], less than {3}): nothing visible, no need to apply it.", Pct(rel(honest.Delta)), Pct(rel(honest.Ci.Low)), Pct(rel(honest.Ci.High)), Pct(minGain).TrimStart('+'))
            : pick.Recommended
                ? Texts.Pack("likely gain that generalizes: learned without each group of accounts, it does better on that group ({0} ranking quality, 95% CI [{1}, {2}]).", Pct(rel(honest.Delta)), Pct(rel(honest.Ci.Low)), Pct(rel(honest.Ci.High)))
                : Texts.Pack("gain on this history ({0}), but it doesn't generalize to accounts that weren't used to learn it (cross-validation {1}, 95% CI [{2}, {3}]): applying it is not recommended.", Pct(rel(pick.Result.Gain - cur.Gain)), Pct(rel(honest.Delta)), Pct(rel(honest.Ci.Low)), Pct(rel(honest.Ci.High)));
        return new CalibrationReport
        {
            Folds = kf,
            MinGain = minGain,
            Current = cur,
            Proposed = pick.Result,
            ProposedSettings = pick.Settings,
            DeltaCi = honest.Ci,
            Steps = pick.Steps,
            Recommended = pick.Recommended,
            Verdict = lead.Length > 0 ? Texts.Pack("{0}{1}", lead, verdict) : verdict,
            CvDelta = honest.Delta,
            Method = pick.Method,
            Methods = results,
        };
    }

    /// <summary>
    /// Honest gain of a choice procedure (step of the path by the 1-SE rule, then best method) applied to out-of-sample
    /// measures: for each group of accounts, the choice is redone on the other groups and judged on this one.
    /// <paramref name="paths"/>: for each method, the gain of each case at each step (0 = current).
    /// Returns the weighted gap to the current setting and its CI95 (bootstrap by account).
    /// </summary>
    public static (double Delta, (double Low, double High) Ci) HonestSelection(IReadOnlyList<Case> cases, double[] baseG, IReadOnlyList<double[][]> paths, int k, double seMultiplier)
    {
        var fold = Folds(cases, Math.Max(2, k));
        var sel = (double[])baseG.Clone();
        for (int f = 0; f < Math.Max(2, k); f++)
        {
            var trainIdx = Enumerable.Range(0, cases.Count).Where(i => fold[cases[i].Ev.User] != f).ToList();
            var testIdx = Enumerable.Range(0, cases.Count).Where(i => fold[cases[i].Ev.User] == f).ToList();
            if (trainIdx.Count == 0 || testIdx.Count == 0)
            {
                continue;
            }

            var trainCases = trainIdx.Select(i => cases[i]).ToList();
            double[] Sub(double[] a) => trainIdx.Select(i => a[i]).ToArray();
            var subBase = Sub(baseG);
            double bestValue = 0;
            double[]? chosen = null;
            foreach (var oof in paths.Where(p => p.Length > 0))
            {
                var d = oof.Select(o => Weighted(cases, trainIdx, i => o[i] - baseG[i])).ToArray();
                int best = Enumerable.Range(0, d.Length).OrderByDescending(x => d[x]).ThenBy(x => x).First();
                var ci = BootstrapDelta(trainCases, Sub(oof[best]), subBase);
                double se = seMultiplier * Math.Max(0, (ci.High - ci.Low) / (2 * 1.96));
                int pick = Enumerable.Range(0, d.Length).First(x => d[x] >= d[best] - se);
                if (pick > 0 && d[pick] > bestValue)
                {
                    bestValue = d[pick];
                    chosen = oof[pick];
                }
            }

            if (chosen is not null)
            {
                foreach (var i in testIdx)
                {
                    sel[i] = chosen[i];
                }
            }
        }

        var all = Enumerable.Range(0, cases.Count).ToList();
        return (Weighted(cases, all, i => sel[i] - baseG[i]), BootstrapDelta(cases, sel, baseG));
    }

    private static double Weighted(IReadOnlyList<Case> cases, IEnumerable<int> idx, Func<int, double> f)
    {
        double sw = 0, s = 0;
        foreach (var i in idx)
        {
            sw += cases[i].Weight;
            s += cases[i].Weight * f(i);
        }

        return sw > 0 ? s / sw : 0;
    }

    /// <summary>CI95 of the mean weighted gap (a − b), bootstrap drawing accounts.</summary>
    public static (double Low, double High) BootstrapDelta(IReadOnlyList<Case> cases, double[] a, double[] b, int rounds = 2000, int seed = 0)
        => BootstrapByAccount(cases.Count, i => cases[i].Ev.User, i => cases[i].Weight, i => a[i] - b[i], rounds, seed);
}
