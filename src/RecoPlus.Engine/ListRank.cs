using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>
/// List rank (<see cref="ListRanking.Blend"/>): each title of a list of the moment is ranked against the other titles
/// read from the same list, not against a fixed threshold: rank of its audience (TMDb popularity) and rank of its quality
/// (reliable rating, pulled toward the mean when it rests on few votes), blended by the rating share; the best share is
/// kept. Adapts by itself to the era, the country and the list size (TMDb survey of December 2026, trending of the week:
/// 10 box-office titles out of 11 kept at 70 %, against 9 with fixed thresholds; to confirm on a second survey).
/// </summary>
public static class ListRank
{
    /// <summary>A title read: TMDb popularity, TMDb rating (mean of the votes) and number of votes.</summary>
    public readonly record struct Item(double Popularity, double Rating, int Votes);

    /// <summary>
    /// Indices of the kept titles, from best to least ranked (ties: reading order).
    /// </summary>
    /// <param name="items">Titles in reading order.</param>
    /// <param name="qualityShare">Share of the rating against the audience (0 = audience only, 1 = rating only).</param>
    /// <param name="keepShare">Share kept (at least one title).</param>
    /// <param name="confident">Reliable rating from a rating and its number of votes.</param>
    public static List<int> Order(IReadOnlyList<Item> items, double qualityShare, double keepShare, Func<double, int, double> confident)
    {
        int n = items.Count;
        if (n == 0)
        {
            return new List<int>();
        }

        double q = Math.Clamp(qualityShare, 0, 1), keep = Math.Clamp(keepShare, 0, 1);
        var audience = Percentiles(items.Select(x => x.Popularity).ToList());
        var quality = Percentiles(items.Select(x => confident(x.Rating, x.Votes)).ToList());
        var score = Enumerable.Range(0, n).Select(i => ((1 - q) * audience[i]) + (q * quality[i])).ToList();
        int kept = Math.Max(1, (int)Math.Round(n * keep));
        return Enumerable.Range(0, n).OrderByDescending(i => score[i]).ThenBy(i => i).Take(kept).ToList();
    }

    /// <summary>Percentile rank of each value in the list: share of the values lower or equal (ties at the same rank).</summary>
    public static List<double> Percentiles(IReadOnlyList<double> values)
    {
        var sorted = values.Select(v => double.IsFinite(v) ? v : 0).OrderBy(v => v).ToList();
        return values.Select(v =>
        {
            double x = double.IsFinite(v) ? v : 0;
            int le = UpperBound(sorted, x);
            return (double)le / sorted.Count;
        }).ToList();
    }

    // number of sorted values lower than or equal to x
    private static int UpperBound(List<double> sorted, double x)
    {
        int lo = 0, hi = sorted.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (sorted[mid] <= x)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }
}
