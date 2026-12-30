using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>Where an experiment stands, from the home activity recorded while it ran.</summary>
public static partial class Experiments
{
    /// <summary>Where an experiment stands.</summary>
    /// <param name="Id">The experiment these results are those of (<see cref="Spec.Id"/>).</param>
    /// <param name="Variants">Result of each variant seen (control group included), in variant order.</param>
    /// <param name="Days">Days it has run (until it was stopped).</param>
    /// <param name="WeeksLeft">Weeks still needed to see a difference of 20 % at the attention received so far: 0 when
    /// enough, infinite without any card seen.</param>
    public sealed record Analysis(string Id, List<VariantResult> Variants, double Days, double WeeksLeft);

    /// <summary>
    /// The experiment's results: each account's events in its sections between <paramref name="since"/> and
    /// <paramref name="until"/> (0: still running), credited to the variant its lists on screen were computed with (drawn
    /// again for that moment: an account not computed since the last change of period still sees the previous value; lists
    /// from before the experiment belong to no variant), scored (<see cref="Score"/>) and compared (<see cref="Compare"/>). Events without an account
    /// (« totals only » mode) cannot be credited to a variant and are left out.
    /// </summary>
    /// <param name="outcome">What followed an opening, for an account (<see cref="HomeActivity.Outcome"/>).</param>
    public static Analysis Analyse(Spec spec, IReadOnlySet<string> sections, double since, double until,
        IReadOnlyDictionary<string, List<HomeActivity.Event>> byUser, Func<string, HomeActivity.Event, (bool Started, bool Finished)> outcome, double now)
    {
        double end = until > 0 ? Math.Min(until, now) : now;
        var accounts = new List<Account>();
        foreach (var (user, events) in byUser.Where(kv => kv.Key != HomeActivity.Anonymous).OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var during = events.Where(e => HomeActivity.Valid(e) && e.T >= since && e.T <= end && e.Made >= since && sections.Contains(HomeRows.StoredSectionOf(e.Row)));
            foreach (var g in during.GroupBy(e => Assign(spec, user, e.Made)).OrderBy(g => g.Key))
            {
                accounts.Add(Score(g.Key, g, e => outcome(user, e)));
            }
        }

        var results = Compare(accounts, spec.Id);
        double days = Math.Max(0, end - since) / Core.Day;
        double attention = results.Sum(r => r.Exposure);
        double rate = attention > 0 ? results.Sum(r => r.Gain) / attention : 0;
        int groups = spec.Variants + (spec.Holdout > 0 ? 1 : 0);
        // attention per week over at least a day: the first hours say little about a whole week
        // the variance as observed, each variant around its own rate
        double variance = attention > 0 ? results.Where(r => r.Exposure > 0).Sum(r => r.StdError * r.StdError * r.Exposure * r.Exposure) / attention : 0;
        double needed = WeeksNeeded(attention / (Math.Max(days, 1) / 7), rate, groups, variance);
        return new Analysis(spec.Id, results, days, double.IsFinite(needed) ? Math.Max(0, needed - (days / 7)) : needed);
    }

    /// <summary>
    /// The server's pace before any experiment: what each account saw and did in each section over the last weeks. Gives the
    /// time an experiment would take in the sections chosen, said before it starts.
    /// </summary>
    public sealed class Pace
    {
        private readonly List<(string User, string Section, HomeActivity.Event Event, (bool Started, bool Finished) Outcome)> _events = new();
        private readonly double _weeks = 1;

        /// <summary>Pace of the last <paramref name="days"/> days of every account's activity.</summary>
        public Pace(IReadOnlyDictionary<string, List<HomeActivity.Event>> byUser,
            Func<string, HomeActivity.Event, (bool Started, bool Finished)> outcome, double now, double days = 28)
        {
            double from = now - (days * Core.Day), oldest = now;
            foreach (var (user, events) in byUser)
            {
                foreach (var g in events.Where(e => HomeActivity.Valid(e) && e.T >= from && e.T <= now).GroupBy(e => HomeRows.StoredSectionOf(e.Row), StringComparer.Ordinal))
                {
                    oldest = Math.Min(oldest, g.Min(e => e.T));
                    _events.AddRange(g.Select(e => (user, g.Key, e, e.Kind == HomeActivity.Open ? outcome(user, e) : default)));
                }
            }

            // over the days actually measured (a measure turned on last week), one week at least
            _weeks = Math.Max(now - oldest, 7 * Core.Day) / (7 * Core.Day);
        }

        /// <summary>
        /// Attention per week, gain per unit of attention and its variance, in these sections (none given: in all).
        /// </summary>
        public (double PerWeek, double Rate, double Variance) In(IReadOnlyCollection<string> sections)
        {
            // over the sections together: a title opened from two of them is watched once
            var accounts = _events.Where(p => sections.Count == 0 || sections.Contains(p.Section)).GroupBy(p => p.User, StringComparer.Ordinal).Select(g =>
            {
                var after = new Dictionary<HomeActivity.Event, (bool, bool)>(ReferenceEqualityComparer.Instance);
                foreach (var p in g)
                {
                    after[p.Event] = p.Outcome;
                }

                return Score(0, g.Select(p => p.Event), e => after[e]);
            }).ToList();
            double exposure = accounts.Sum(a => a.Exposure), rate = exposure > 0 ? accounts.Sum(a => a.Gain) / exposure : 0;
            return (exposure / _weeks, rate, exposure > 0 ? Variance(accounts, exposure, rate) : 0);
        }

        /// <summary>Weeks an experiment comparing <paramref name="groups"/> groups would take in these sections.</summary>
        public double Weeks(IReadOnlyCollection<string> sections, int groups)
            => In(sections) is var (perWeek, rate, variance) ? WeeksNeeded(perWeek, rate, groups, variance) : double.PositiveInfinity;
    }
}
