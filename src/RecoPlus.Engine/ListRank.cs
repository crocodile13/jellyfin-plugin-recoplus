using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>
/// Rang de liste (<see cref="ListRanking.Blend"/>) : chaque titre d'une liste du moment est classé par rapport aux autres
/// titres lus de la même liste, pas contre un seuil fixe : rang de son public (popularité TMDb) et rang de sa qualité (note
/// fiable, ramenée vers la moyenne quand elle repose sur peu de votes), mêlés selon la part de la note ; la meilleure part
/// est gardée. S'adapte seul à l'époque, au pays et à la taille de la liste (relevé TMDb de décembre 2026, tendances de la
/// semaine : 10 titres du box-office sur 11 gardés à 70 %, contre 9 avec les seuils fixes ; à confirmer sur un second relevé).
/// </summary>
public static class ListRank
{
    /// <summary>Un titre lu : popularité TMDb, note TMDb (moyenne des votes) et nombre de votes.</summary>
    public readonly record struct Item(double Popularity, double Rating, int Votes);

    /// <summary>
    /// Indices des titres gardés, du mieux au moins bien classé (égalité : l'ordre de lecture).
    /// </summary>
    /// <param name="items">Titres dans l'ordre de lecture.</param>
    /// <param name="qualityShare">Part de la note face au public (0 = public seul, 1 = note seule).</param>
    /// <param name="keepShare">Part gardée (au moins un titre).</param>
    /// <param name="confident">Note fiable d'une note et de son nombre de votes.</param>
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

    /// <summary>Rang centile de chaque valeur dans la liste : part des valeurs inférieures ou égales (égalités au même rang).</summary>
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

    // nombre de valeurs triées inférieures ou égales à x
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
