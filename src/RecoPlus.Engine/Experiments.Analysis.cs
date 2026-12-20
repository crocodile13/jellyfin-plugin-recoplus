using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>Where an experiment stands, from the home activity recorded while it ran.</summary>
public static partial class Experiments
{
    /// <summary>Where an experiment stands.</summary>
    /// <param name="Variants">Result of each variant seen (control group included), in variant order.</param>
    /// <param name="Days">Days it has run (until it was stopped).</param>
    /// <param name="WeeksLeft">Weeks still needed to see a difference of 20 % at the attention received so far: 0 when
    /// enough, infinite without any card seen.</param>
    public sealed record Analysis(List<VariantResult> Variants, double Days, double WeeksLeft);

    /// <summary>
    /// The experiment's results: each account's events in its sections between <paramref name="since"/> and
    /// <paramref name="until"/> (0: still running), credited to the variant the account had at that moment (drawn again,
    /// nothing remembered), scored (<see cref="Score"/>) and compared (<see cref="Compare"/>). Events without an account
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
            var during = events.Where(e => HomeActivity.Valid(e) && e.T >= since && e.T <= end && sections.Contains(HomeRows.SectionOf(e.Row)));
            foreach (var g in during.GroupBy(e => Assign(spec, user, e.T)).OrderBy(g => g.Key))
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
        return new Analysis(results, days, double.IsFinite(needed) ? Math.Max(0, needed - (days / 7)) : needed);
    }
}
