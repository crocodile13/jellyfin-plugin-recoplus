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
                var (exposure, gain) = Score(g, e => outcome(user, e));
                accounts.Add(new Account(g.Key, exposure, gain));
            }
        }

        var results = Compare(accounts, spec.Id);
        double days = Math.Max(0, end - since) / Core.Day;
        double attention = results.Sum(r => r.Exposure);
        double rate = attention > 0 ? results.Sum(r => r.Gain) / attention : 0;
        int groups = spec.Variants + (spec.Holdout > 0 ? 1 : 0);
        // attention per week over at least a day: the first hours say little about a whole week
        double needed = WeeksNeeded(attention / (Math.Max(days, 1) / 7), rate, groups);
        return new Analysis(spec.Id, results, days, double.IsFinite(needed) ? Math.Max(0, needed - (days / 7)) : needed);
    }

    /// <summary>
    /// The server's pace before any experiment: attention per week and gain per unit of attention over the last
    /// <paramref name="days"/> days of every account's activity (one week at least). Gives the time an experiment would
    /// take (<see cref="WeeksNeeded"/>), said before it starts.
    /// </summary>
    public static (double PerWeek, double Rate) Pace(IReadOnlyDictionary<string, List<HomeActivity.Event>> byUser,
        Func<string, HomeActivity.Event, (bool Started, bool Finished)> outcome, double now, double days = 28)
    {
        double from = now - (days * Core.Day), exposure = 0, gain = 0, oldest = now;
        foreach (var (user, events) in byUser)
        {
            var recent = events.Where(e => HomeActivity.Valid(e) && e.T >= from && e.T <= now).ToList();
            oldest = recent.Count > 0 ? Math.Min(oldest, recent.Min(e => e.T)) : oldest;
            var (x, g) = Score(recent, e => outcome(user, e));
            (exposure, gain) = (exposure + x, gain + g);
        }

        // over the days actually measured (a measure turned on last week), one week at least
        double weeks = Math.Max(now - oldest, 7 * Core.Day) / (7 * Core.Day);
        return (exposure / weeks, exposure > 0 ? gain / exposure : 0);
    }
}
