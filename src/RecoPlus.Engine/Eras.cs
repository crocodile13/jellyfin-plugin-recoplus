using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>
/// Era correction of TMDb votes: TMDb mostly grew after 2008, so a 1975 classic has far fewer votes than a 2015 film of
/// comparable fame (survey of 6 December 2026: no film before 1990 except The Godfather among the 40 most voted). Each
/// title is compared with the titles of its era: an era's reference is the median of the votes of its most voted titles,
/// read on TMDb, interpolated continuously from one era to the next by release year; a title's votes are divided by
/// (reference of its year / highest reference) ^ strength.
/// </summary>
public static class Eras
{
    /// <summary>Release date ranges read for the references (years included).</summary>
    public static IReadOnlyList<(int From, int To)> Windows { get; } = new[]
    {
        (1900, 1959), (1960, 1979), (1980, 1989), (1990, 1999), (2000, 2009), (2010, 2019), (2020, 2100),
    };

    /// <summary>Most voted titles of an era whose median makes its reference.</summary>
    public const int ReferenceTop = 20;

    /// <summary>An era's reference: its middle year and the median of the votes of its most voted titles.</summary>
    /// <param name="MidYear">Middle year of the range (up to the current year for the last one).</param>
    /// <param name="Votes">Median of the votes of its <see cref="ReferenceTop"/> most voted titles.</param>
    public sealed record Reference(double MidYear, double Votes);

    /// <summary>Middle year of a range, the last one stopping at the current year.</summary>
    public static double MidYear((int From, int To) w, int currentYear) => (w.From + Math.Min(w.To, Math.Max(w.From, currentYear))) / 2.0;

    /// <summary>Median of the votes of the <see cref="ReferenceTop"/> most voted titles (0 without a title).</summary>
    public static double ReferenceOf(IEnumerable<int> votes)
    {
        var top = votes.Where(v => v > 0).OrderByDescending(v => v).Take(ReferenceTop).ToList();
        if (top.Count == 0)
        {
            return 0;
        }

        return top.Count % 2 == 1 ? top[top.Count / 2] : (top[(top.Count / 2) - 1] + top[top.Count / 2]) / 2.0;
    }

    /// <summary>
    /// Factor of a title released in <paramref name="year"/>: (reference of its year / highest reference) ^
    /// <paramref name="strength"/>, between 0 and 1; the reference of a year between two era middles is interpolated
    /// (in logarithm), before the first middle that of the first era. Only eras before the most voted one are raised: after
    /// it, few votes means « too recent to have proven itself », not « before TMDb's rise » (integration of 7 December 2026:
    /// series from 2026 were entering the best rated of all time).
    /// 1 (no correction) without a year, without a reference, at zero strength, or from the most voted era on.
    /// </summary>
    public static double Factor(IReadOnlyList<Reference> refs, int? year, double strength)
    {
        var r = refs.Where(x => x.Votes > 0 && double.IsFinite(x.Votes)).OrderBy(x => x.MidYear).ToList();
        if (year is not int y || r.Count == 0 || !double.IsFinite(strength) || strength <= 0)
        {
            return 1;
        }

        var top = r.MaxBy(x => x.Votes)!;
        double max = top.Votes, peak = top.MidYear;
        if (y >= peak)
        {
            return 1;
        }

        double logRef;
        if (y <= r[0].MidYear)
        {
            logRef = Math.Log(r[0].Votes);
        }
        else
        {
            int i = r.FindLastIndex(x => x.MidYear <= y);
            var (a, b) = (r[i], r[i + 1]);
            double t = (y - a.MidYear) / (b.MidYear - a.MidYear);
            logRef = Math.Log(a.Votes) + (t * (Math.Log(b.Votes) - Math.Log(a.Votes)));
        }

        return Math.Exp(Math.Clamp(strength, 0, 1) * (logRef - Math.Log(max)));
    }

    /// <summary>Era-corrected votes: the votes divided by the year's factor (rounded).</summary>
    public static int Adjusted(int votes, double factor) => factor > 0 && factor < 1 ? (int)Math.Min(int.MaxValue, Math.Round(votes / factor)) : votes;
}
