using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>
/// TMDb agreement for library titles: the « recommendations » (and « similar ») TMDb publishes for each title, drawn
/// from the activity of all its users, serve as « watched together » from outside — what the few accounts of a server
/// cannot learn alone, and which exists as soon as a title arrives.
/// <para>
/// For an account, a candidate B receives, from each liked title A whose TMDb list contains B, the taste weight of A
/// multiplied by a decay with B's place in the list (1/√(1 + place)); the sum is divided by the sum of the weights
/// (0..1). A title recommended everywhere (a worldwide hit) is damped like a too frequent word (IDF):
/// log(1 + N / df) / log(1 + N), N = known lists, df = lists that contain it.
/// </para>
/// </summary>
public static class TmdbSignal
{
    /// <summary>Damping of each title by the number of lists that cite it (1 = never cited elsewhere).</summary>
    public static Dictionary<string, double> Damping(IEnumerable<IReadOnlyList<string>> lists)
    {
        var df = new Dictionary<string, int>(StringComparer.Ordinal);
        int n = 0;
        foreach (var l in lists)
        {
            n++;
            foreach (var id in l.Distinct(StringComparer.Ordinal))
            {
                df[id] = df.GetValueOrDefault(id) + 1;
            }
        }

        double den = Math.Log(1.0 + n);
        return df.ToDictionary(kv => kv.Key, kv => den > 0 ? Math.Log(1.0 + ((double)n / kv.Value)) / den : 1.0, StringComparer.Ordinal);
    }

    /// <summary>
    /// Agreement of each cited title: sum weighted by taste and place, divided by the sum of the weights, damped.
    /// </summary>
    /// <param name="anchors">The account's liked titles: weight (positive signal) and ordered TMDb list (library titles).</param>
    /// <param name="damping">Damping per title (<see cref="Damping"/>); missing = 1.</param>
    public static Dictionary<string, double> Agreement(IReadOnlyList<(double Weight, IReadOnlyList<string> Related)> anchors,
        IReadOnlyDictionary<string, double>? damping = null)
    {
        var res = new Dictionary<string, double>(StringComparer.Ordinal);
        double tot = anchors.Where(a => a.Weight > 0 && double.IsFinite(a.Weight)).Sum(a => a.Weight);
        if (tot <= 0)
        {
            return res;
        }

        foreach (var (w, rel) in anchors)
        {
            if (!(w > 0) || !double.IsFinite(w))
            {
                continue;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < rel.Count; i++)
            {
                if (seen.Add(rel[i]))
                {
                    res[rel[i]] = res.GetValueOrDefault(rel[i]) + (w / Math.Sqrt(1.0 + i));
                }
            }
        }

        foreach (var id in res.Keys.ToList())
        {
            double d = damping is not null && damping.TryGetValue(id, out var dv) ? dv : 1.0;
            res[id] = Math.Clamp(res[id] / tot * d, 0.0, 1.0);
        }

        return res;
    }
}
