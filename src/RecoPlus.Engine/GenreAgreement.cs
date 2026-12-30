using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>
/// How far two titles share their genres, to say that one is like the other (« Because you liked … », « More like this »).
/// The content likeness alone follows the people: one actor or director in common is enough to put « Jurassic Park » under
/// « Catch Me If You Can », or « Alien » under a James Bond. Measured on a real library (1,145 titles, 33 accounts): 6 % of the
/// titles of these rows had no genre in common with their starting title, and weighing the likeness by the genres brings
/// back more of the other titles the same account liked (0.776 to 0.796). The ranking of an account does not use it: no gain
/// measured there.
/// </summary>
public sealed class GenreAgreement
{
    /// <summary>Share of the likeness kept by two titles without a common genre.</summary>
    public const double Least = 0.25;

    /// <summary>Agreement supposed when a title has no genre at all (badly identified, incomplete metadata).</summary>
    public const double Unknown = 0.5;

    /// <summary>
    /// TMDb leaves the grouped genres of the series in English whatever the language (« Action &amp; Adventure », « War &amp;
    /// Politics », « Sci-Fi &amp; Fantasy ») while those of the movies are translated: one name for each, in the languages of
    /// the interface.
    /// </summary>
    private static readonly Dictionary<string, string> OneName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Aventure"] = "Adventure", ["Abenteuer"] = "Adventure", ["Aventura"] = "Adventure",
        ["Guerre"] = "War", ["Kriegsfilm"] = "War", ["Bélica"] = "War",
        ["Sci-Fi"] = "Science Fiction", ["Science-Fiction"] = "Science Fiction", ["Ciencia ficción"] = "Science Fiction",
    };

    private readonly Dictionary<string, double> _weight;
    private readonly double _rarest;

    /// <summary>Weighs each genre by its rarity among these titles: « Western » in common says more than « Drama ».</summary>
    public GenreAgreement(IEnumerable<Title> titles)
    {
        var count = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int n = 0;
        foreach (var t in titles)
        {
            n++;
            foreach (var g in Parts(t))
            {
                count[g] = count.GetValueOrDefault(g) + 1;
            }
        }

        _rarest = Math.Log(n + 2);
        _weight = count.ToDictionary(kv => kv.Key, kv => Math.Log((n + 2.0) / (kv.Value + 0.5)), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Agreement of two titles: 0 without a common genre, 1 with the same genres, <see cref="Unknown"/> if one has none.</summary>
    public double Of(Title a, Title b)
    {
        var (x, y) = (Parts(a), Parts(b));
        if (x.Count == 0 || y.Count == 0)
        {
            return Unknown;
        }

        double common = 0, nx = 0, ny = 0;
        foreach (var g in x)
        {
            double w = Weight(g);
            nx += w * w;
            if (y.Contains(g))
            {
                common += w * w;
            }
        }

        foreach (var g in y)
        {
            double w = Weight(g);
            ny += w * w;
        }

        return common / Math.Sqrt(nx * ny);
    }

    /// <summary>The content likeness of two titles, weighed by their genre agreement.</summary>
    public static double Weigh(double likeness, double agreement) => likeness * (Least + ((1 - Least) * Math.Sqrt(Math.Clamp(agreement, 0, 1))));

    private double Weight(string genre) => _weight.GetValueOrDefault(genre, _rarest);

    /// <summary>A title's genres; TMDb groups those of the series (« Action &amp; Adventure »): each part counts, as for the movies.</summary>
    private static HashSet<string> Parts(Title t)
        => t.Genres.SelectMany(g => g.Split('&', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Select(g => OneName.GetValueOrDefault(g, g)).ToHashSet(StringComparer.OrdinalIgnoreCase);
}
