using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>
/// Experiments on settings (« experiment mode », off by default, not advised on a small household): each account gets a
/// variant of a setting (or stays in the control group, on the current settings), drawn deterministically; its home
/// activity (<see cref="HomeActivity"/>) gives a gain per card shown, corrected for the place; for each variant, the
/// probability of being the best and the time left before concluding are estimated.
/// </summary>
public static partial class Experiments
{
    /// <summary>Gain of a card opened.</summary>
    public const double OpenGain = 1;

    /// <summary>Gain of a request.</summary>
    public const double RequestGain = 2;

    /// <summary>Extra gain of a title opened then started.</summary>
    public const double StartGain = 3;

    /// <summary>Extra gain of a title opened then finished.</summary>
    public const double FinishGain = 5;

    /// <summary>Variant of an account of the control group (current settings).</summary>
    public const int Control = -1;

    /// <summary>Unit of the draw: the account keeps its variant, or changes it at each period.</summary>
    public enum Unit
    {
        /// <summary>One variant per account for the whole experiment (many accounts).</summary>
        Account,

        /// <summary>Variant drawn again at each period (few accounts: each one compares the variants itself).</summary>
        Period,
    }

    /// <summary>What drawing a variant takes.</summary>
    /// <param name="Id">Stable identifier of the experiment (seed).</param>
    /// <param name="Variants">Number of variants (2 to 4).</param>
    /// <param name="Holdout">Share of accounts in the control group (0 to 0.5).</param>
    /// <param name="By">Unit of the draw.</param>
    /// <param name="PeriodDays">Length of a period (unit <see cref="Unit.Period"/>).</param>
    public sealed record Spec(string Id, int Variants, double Holdout, Unit By, int PeriodDays);

    /// <summary>
    /// Variant of an account at a time: <see cref="Control"/> for the control group, otherwise 0 to <c>Variants − 1</c>.
    /// Same experiment, same account, same period: same variant (nothing to remember, nothing drawn from the server's
    /// randomness).
    /// </summary>
    public static int Assign(Spec e, string account, double now)
    {
        int k = Math.Clamp(e.Variants, 1, 4);
        if (Uniform(e.Id + "|" + account + "|holdout") < Math.Clamp(e.Holdout, 0, 0.5))
        {
            return Control;
        }

        string slot = e.By == Unit.Period ? Period(e, now).ToString(CultureInfo.InvariantCulture) : string.Empty;
        return (int)(Exploration.Hash(e.Id + "|" + account + "|" + slot) % (ulong)k);
    }

    /// <summary>Period of a time (0 with one variant per account): the accounts change variant with it.</summary>
    public static long Period(Spec e, double now) => e.By == Unit.Period ? (long)Math.Floor(now / (Math.Max(1, e.PeriodDays) * Core.Day)) : 0;

    /// <summary>Share of attention of a place (position model): the 1st card is always seen, the 10th about once in 3.5.</summary>
    public static double Exposure(int position) => 1.0 / Math.Log2(1 + Math.Max(1, position));

    /// <summary>Result of a variant.</summary>
    /// <param name="Variant">Variant (<see cref="Control"/>: control group).</param>
    /// <param name="Accounts">Accounts that saw it.</param>
    /// <param name="Exposure">Attention received (sum of <see cref="Experiments.Exposure(int)"/> over the cards seen).</param>
    /// <param name="Gain">Total gain.</param>
    /// <param name="Rate">Gain per unit of attention.</param>
    /// <param name="StdError">Standard error of the rate (variability between accounts).</param>
    /// <param name="ProbBest">Probability of being the best.</param>
    public sealed record VariantResult(int Variant, int Accounts, double Exposure, double Gain, double Rate, double StdError, double ProbBest);

    /// <summary>
    /// Activity of an account under a variant: attention received, gain, and the sum of the squared gains of each title
    /// (<paramref name="Squares"/>: a gain made of a few titles worth 9 varies more than one made of many openings worth 1).
    /// </summary>
    public readonly record struct Account(int Variant, double Exposure, double Gain, double Squares = 0);

    /// <summary>
    /// Attention and gain of an account for its events under a variant: a card shown → attention by its place; opened,
    /// requested → gain; opened then started or finished (from the history) → extra gain, once per title.
    /// </summary>
    public static Account Score(int variant, IEnumerable<HomeActivity.Event> events, Func<HomeActivity.Event, (bool Started, bool Finished)> outcome)
    {
        double exposure = 0, single = 0;   // single: squared gains of the events without a title
        var credited = new HashSet<string>(StringComparer.Ordinal);
        var gains = new Dictionary<string, double>(StringComparer.Ordinal);
        void Add(string item, double gain)
        {
            gains[item] = gains.GetValueOrDefault(item) + gain;
            single += item.Length == 0 ? gain * gain : 0;
        }

        foreach (var e in events.Where(HomeActivity.Valid).OrderBy(e => e.T))
        {
            switch (e.Kind)
            {
                case HomeActivity.Shown:
                    exposure += Exposure(e.Pos);
                    break;
                case HomeActivity.Request:
                    Add(e.Item, RequestGain);
                    break;
                case HomeActivity.Open:
                    Add(e.Item, OpenGain);
                    if (e.Item.Length > 0 && credited.Add(e.Item))
                    {
                        var (started, finished) = outcome(e);
                        Add(e.Item, (started ? StartGain : 0) + (finished ? FinishGain : 0));
                    }

                    break;
            }
        }

        return new Account(variant, exposure, gains.Values.Sum(), single + gains.Where(g => g.Key.Length > 0).Sum(g => g.Value * g.Value));
    }

    /// <summary>
    /// Variance of the gain per unit of attention: the larger of what single titles bring (<see cref="Account.Squares"/>) and
    /// of what the differences between accounts show (accounts as clusters); a floor for a single account or identical
    /// ones, otherwise a certainty without grounds.
    /// </summary>
    private static double Variance(IReadOnlyCollection<Account> accounts, double exposure, double rate)
    {
        double between = accounts.Count < 2 ? 0 : accounts.Sum(a => Math.Pow(a.Gain - (rate * a.Exposure), 2)) * accounts.Count / (accounts.Count - 1);
        return new[] { between / exposure, accounts.Sum(a => a.Squares) / exposure, rate, 0.01 }.Max();
    }

    /// <summary>
    /// Result of each variant: rate = total gain / total attention; standard error from the differences between accounts
    /// (a very active account does not make the conclusion alone); probability of being the best by reproducible draws
    /// (the experiment's seed). A variant without attention has a zero rate and no chance of being the best.
    /// </summary>
    public static List<VariantResult> Compare(IReadOnlyList<Account> accounts, string seed, int draws = 4000)
    {
        var groups = accounts.GroupBy(a => a.Variant).OrderBy(g => g.Key).Select(g =>
        {
            var list = g.Where(a => a.Exposure > 0).ToList();
            double exp = list.Sum(a => a.Exposure), gain = list.Sum(a => a.Gain);
            double rate = exp > 0 ? gain / exp : 0;
            double se = exp > 0 ? Math.Sqrt(Variance(list, exp, rate) / exp) : double.PositiveInfinity;
            return (Variant: g.Key, Accounts: list.Count, Exposure: exp, Gain: gain, Rate: rate, Se: se);
        }).ToList();

        var wins = new int[groups.Count];
        var rng = new SplitMix(Exploration.Hash(seed));
        for (int d = 0; d < draws && groups.Count > 0; d++)
        {
            int best = -1;
            double top = double.NegativeInfinity;
            for (int i = 0; i < groups.Count; i++)
            {
                if (groups[i].Exposure <= 0)
                {
                    continue;
                }

                double x = groups[i].Rate + (groups[i].Se * Normal(rng));
                if (x > top)
                {
                    (top, best) = (x, i);
                }
            }

            if (best >= 0)
            {
                wins[best]++;
            }
        }

        return groups.Select((g, i) => new VariantResult(g.Variant, g.Accounts, g.Exposure, g.Gain, g.Rate, g.Se, (double)wins[i] / draws)).ToList();
    }

    /// <summary>
    /// Weeks it would take to see a relative difference <paramref name="lift"/> between variants (risks of 5 % and 20 %),
    /// from the attention received per week, the base rate (without data: 5 %) and the variance of the gain per unit of
    /// attention (without data: the rate, as if every gain were worth 1). Serves the « not advised on this server » warning
    /// and the time left of an experiment.
    /// </summary>
    public static double WeeksNeeded(double exposurePerWeek, double baseRate, int variants, double variance = 0, double lift = 0.2)
    {
        if (exposurePerWeek <= 0)
        {
            return double.PositiveInfinity;
        }

        double r = baseRate > 0 ? baseRate : 0.05;
        double perVariant = 2 * Math.Pow(1.96 + 0.84, 2) * Math.Max(variance, r) / (lift * lift * r * r);
        return perVariant * Math.Max(2, variants) / exposurePerWeek;
    }

    private static double Uniform(string key) => (Exploration.Hash(key) >> 11) * (1.0 / (1UL << 53));

    // standard normal (Box-Muller), from the reproducible generator
    private static double Normal(SplitMix rng)
    {
        double u1 = Math.Max(rng.NextDouble(), 1e-12), u2 = rng.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
}
