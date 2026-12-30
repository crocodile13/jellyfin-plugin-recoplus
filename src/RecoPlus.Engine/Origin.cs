using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>
/// A title's origin (original language, production country) and an account's familiarity with it: the share of its
/// liked titles with that origin, plus a starting preference for its country's language (<see cref="Dataset.HomeOrigins"/>
/// : <see cref="EngineSettings.OriginPrior"/> virtual titles, none in international mode). A title takes the familiarity
/// of its most familiar origin; the ingredient is that gap to the candidates' mean: a French comedy rises a little for a
/// French account, a drama from a country it never watches goes down a little, and an account that watches many Korean
/// series keeps Korean series. Same computation in the prototype (parity).
/// </summary>
public static class Origin
{
    /// <summary>
    /// Virtual liked titles of no origin, counted beside those of the account's country: the starting preference is a hint, not
    /// everything known of the account. Without them it made the whole familiarity of an account without history, and nine of
    /// its first twenty titles out of ten came from its own country; three with them, the replayed cases of the other accounts
    /// unchanged (0.2665 and 0.2663). Without a country (international mode) nothing is favored at the start: none.
    /// </summary>
    public const double Unknown = 5.0;

    /// <summary>A title's origins: « l:fr » (original language, two letters) and « c:france » (production country).</summary>
    public static List<string> Keys(Title t)
    {
        var res = new List<string>();
        var lang = (t.Language ?? string.Empty).Trim().ToLowerInvariant();
        if (lang.Length >= 2)
        {
            res.Add("l:" + lang[..2]);
        }

        foreach (var c in t.Countries)
        {
            var k = "c:" + (c ?? string.Empty).Trim().ToLowerInvariant();
            if (k.Length > 2 && !res.Contains(k))
            {
                res.Add(k);
            }
        }

        return res;
    }

    /// <summary>
    /// Familiarity gap of each candidate to the mean of the candidates of known origin (0 for a candidate without a known
    /// origin, or without any possible familiarity).
    /// </summary>
    /// <param name="liked">The account's liked titles and their weight (positive signal).</param>
    public static double[] Deviation(Dataset ds, string user, IEnumerable<KeyValuePair<string, double>> liked, IReadOnlyList<string> cands, double prior)
    {
        var h = new Dictionary<string, double>(StringComparer.Ordinal);
        double total = 0;
        foreach (var (t, s) in liked)
        {
            if (!ds.Titles.TryGetValue(t, out var title))
            {
                continue;
            }

            var keys = Keys(title);
            if (keys.Count == 0)
            {
                continue;
            }

            total += s;
            foreach (var k in keys)
            {
                h[k] = h.GetValueOrDefault(k) + s;
            }
        }

        var homes = (ds.HomeOrigins.GetValueOrDefault(user) ?? Array.Empty<string>())
            .Select(x => (x ?? string.Empty).Trim().ToLowerInvariant()).Where(x => x.Length > 2).Distinct(StringComparer.Ordinal).ToList();
        double p = Math.Max(0.0, prior);
        double denom = total + (homes.Count > 0 ? p + Unknown : 0.0);
        var res = new double[cands.Count];
        if (!double.IsFinite(denom) || denom <= 0)
        {
            return res;
        }

        // each origin of the country (its languages, its name) gets the whole preference: France also has Breton or Occitan,
        // Switzerland four languages; shared, the preference for French would be diluted
        double Fam(string k) => (h.GetValueOrDefault(k) + (homes.Contains(k) ? p : 0.0)) / denom;
        var f = new double?[cands.Count];
        double sum = 0;
        int n = 0;
        for (int i = 0; i < cands.Count; i++)
        {
            if (ds.Titles.TryGetValue(cands[i], out var t) && Keys(t) is { Count: > 0 } keys)
            {
                double best = 0;
                foreach (var k in keys)
                {
                    best = Math.Max(best, Fam(k));
                }

                f[i] = best;
                sum += best;
                n++;
            }
        }

        double mean = n > 0 ? sum / n : 0.0;
        for (int i = 0; i < cands.Count; i++)
        {
            res[i] = f[i] is double v ? v - mean : 0.0;
        }

        return res;
    }
}
