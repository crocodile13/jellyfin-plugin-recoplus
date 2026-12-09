using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>
/// Presentation settings of the lists, applied AFTER ranking: they do not change the engine (neither its evaluation nor
/// calibration), only what is shown.
/// </summary>
public sealed class ListOptions
{
    /// <summary>Top of the list subject to chance and minimums; 0 = automatic: the size of the home rows.</summary>
    public int Window { get; set; }

    /// <summary>Share of the top of the list drawn at random among every title that can be offered (0-50 %).</summary>
    public double RandomPercent { get; set; }

    /// <summary>Minimum number of films in the top of the list.</summary>
    public int MinMovies { get; set; }

    /// <summary>Minimum number of series in the top of the list.</summary>
    public int MinSeries { get; set; }

    /// <summary>Genres never offered, anywhere (case and accent insensitive).</summary>
    public List<string> ExcludedGenres { get; set; } = new();

    /// <summary>Tags and keywords never offered, anywhere (case and accent insensitive).</summary>
    public List<string> ExcludedTags { get; set; } = new();

    /// <summary>Minimum community rating (0-10); 0 = no filter. A title without a rating passes.</summary>
    public double MinCommunityRating { get; set; }

    /// <summary>Minimum release year; 0 = no filter. A title without a year passes.</summary>
    public int MinYear { get; set; }

    // plugin configuration: since 1.5.0, the composition of the top of the list is set in each ranking section; the
    // earlier values are read once (migration), reset to zero, then no longer written (XmlSerializer)

    /// <summary>Written only if it was not migrated.</summary>
    public bool ShouldSerializeWindow() => Window != 0;

    /// <summary>Written only if it was not migrated.</summary>
    public bool ShouldSerializeRandomPercent() => Math.Abs(RandomPercent) > 0;

    /// <summary>Written only if it was not migrated.</summary>
    public bool ShouldSerializeMinMovies() => MinMovies != 0;

    /// <summary>Written only if it was not migrated.</summary>
    public bool ShouldSerializeMinSeries() => MinSeries != 0;

    /// <summary>Copy brought within a safe range.</summary>
    /// <param name="rowSize">Size of the home rows: top of the list when it is automatic (0).</param>
    public ListOptions Sanitized(int rowSize = 20)
    {
        var w = Math.Clamp(Window > 0 ? Window : rowSize, 5, 100);
        var movies = Math.Clamp(MinMovies, 0, w);
        var series = Math.Clamp(MinSeries, 0, w);
        if (movies + series > w)
        {
            // e.g. 15 + 15 out of 20: shared pro rata, films first for the rounding
            movies = (int)Math.Round((double)w * movies / (movies + series), MidpointRounding.AwayFromZero);
            series = w - movies;
        }

        return new ListOptions
        {
            Window = w,
            RandomPercent = double.IsFinite(RandomPercent) ? Math.Clamp(RandomPercent, 0, 50) : 0,
            MinMovies = movies,
            MinSeries = series,
            ExcludedGenres = (ExcludedGenres ?? new()).Select(Normalize).Where(g => g.Length > 0).Distinct().ToList(),
            ExcludedTags = (ExcludedTags ?? new()).Select(Normalize).Where(g => g.Length > 0).Distinct().Take(200).ToList(),
            MinCommunityRating = double.IsFinite(MinCommunityRating) ? Math.Clamp(MinCommunityRating, 0, 10) : 0,
            MinYear = Math.Clamp(MinYear, 0, 3000),
        };
    }

    /// <summary>« Science-Fiction », « science fiction », « Science‑fiction » → « science fiction ».</summary>
    public static string Normalize(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
        {
            return string.Empty;
        }

        var d = s.Trim().ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        var b = new System.Text.StringBuilder(d.Length);
        foreach (var c in d)
        {
            var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat == System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            b.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }

        return string.Join(' ', b.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}

/// <summary>Filters and shaping of the lists (reproducible chance, minimum films and series).</summary>
public static class ListPolicy
{
    /// <summary>The title passes the common filters (genres and tags excluded everywhere, minimum rating, minimum year).</summary>
    public static bool Allows(Title t, ListOptions o)
    {
        if (o.ExcludedGenres.Count > 0 && t.Genres.Any(g => o.ExcludedGenres.Contains(ListOptions.Normalize(g))))
        {
            return false;
        }

        if (o.ExcludedTags.Count > 0 && t.Tags.Any(g => o.ExcludedTags.Contains(ListOptions.Normalize(g))))
        {
            return false;
        }

        if (o.MinCommunityRating > 0 && t.Community is double c && c > 0 && c < o.MinCommunityRating)
        {
            return false;
        }

        return o.MinYear <= 0 || t.Year is not int y || y >= o.MinYear;
    }

    /// <summary>Stable seed for an account and a day: the list does not change at each display, but from one day to the next.</summary>
    public static ulong Seed(string user, DateTime utc)
    {
        // 64-bit FNV-1a: string.GetHashCode changes at each start
        ulong h = 14695981039346656037UL;
        foreach (var ch in user + "|" + utc.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))
        {
            h ^= ch;
            h *= 1099511628211UL;
        }

        return h;
    }

    /// <summary>
    /// Shapes a ranked list: <paramref name="ranked"/> keeps its length and order beyond the top of the list.
    /// 1) chance: a share of the top of the list is replaced by titles drawn from <paramref name="pool"/> (everything that
    ///    can be offered), at places also drawn; 2) minimums: if films or series are missing from the top of the list, the
    ///    best ranked of the missing kind move up in place of the worst ranked of the other.
    /// </summary>
    public static List<string> Shape(IReadOnlyList<string> ranked, IReadOnlyList<string> pool, Func<string, TitleKind?> kind, ListOptions o, ulong seed)
    {
        var list = ranked.Distinct(StringComparer.Ordinal).ToList();
        int w = Math.Min(o.Window, list.Count);
        if (w == 0)
        {
            return list;
        }

        var rng = new SplitMix(seed);

        // 1) hasard
        int nRandom = (int)Math.Round(w * o.RandomPercent / 100.0, MidpointRounding.AwayFromZero);
        if (nRandom > 0)
        {
            var top = new HashSet<string>(list.Take(w), StringComparer.Ordinal);
            var candidates = pool.Where(id => !top.Contains(id)).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList();
            nRandom = Math.Min(nRandom, candidates.Count);
            var picks = Sample(candidates, nRandom, rng);
            var slots = Sample(Enumerable.Range(0, w).ToList(), nRandom, rng).OrderBy(i => i).ToList();

            // the titles moved slide right after the top of the list, in their order
            var displaced = slots.Select(i => list[i]).ToList();
            for (int k = 0; k < slots.Count; k++)
            {
                list[slots[k]] = picks[k];
            }

            var picked = new HashSet<string>(picks, StringComparer.Ordinal);
            var rest = list.Skip(w).Where(id => !picked.Contains(id)).ToList();
            list = list.Take(w).Concat(displaced).Concat(rest).ToList();
        }

        // 2) minimums
        Ensure(list, w, TitleKind.Movie, o.MinMovies, kind, pool);
        Ensure(list, w, TitleKind.Series, o.MinSeries, kind, pool);
        return list;
    }

    private static void Ensure(List<string> list, int w, TitleKind want, int min, Func<string, TitleKind?> kind, IReadOnlyList<string> pool)
    {
        int have = list.Take(w).Count(id => kind(id) == want);
        if (have >= min)
        {
            return;
        }

        var inList = new HashSet<string>(list, StringComparer.Ordinal);
        var donors = list.Skip(w).Where(id => kind(id) == want)
            .Concat(pool.Where(id => !inList.Contains(id) && kind(id) == want))
            .Distinct(StringComparer.Ordinal).Take(min - have).ToList();
        foreach (var d in donors)
        {
            // replaces the last title of the other kind in the top of the list; it slides right after
            int victim = -1;
            for (int i = w - 1; i >= 0; i--)
            {
                if (kind(list[i]) != want)
                {
                    victim = i;
                    break;
                }
            }

            if (victim < 0)
            {
                return;
            }

            var out_ = list[victim];
            list.Remove(d);
            list.RemoveAt(victim);
            list.Insert(Math.Min(w - 1, list.Count), d);
            list.Insert(Math.Min(w, list.Count), out_);
        }
    }

    private static List<T> Sample<T>(List<T> from, int n, SplitMix rng)
    {
        var a = from.ToList();
        for (int i = 0; i < n && i < a.Count; i++)
        {
            int j = i + (int)(rng.Next() % (ulong)(a.Count - i));
            (a[i], a[j]) = (a[j], a[i]);
        }

        return a.Take(n).ToList();
    }

    /// <summary>Reproducible generator (SplitMix64), independent of System.Random's implementation.</summary>
    private sealed class SplitMix
    {
        private ulong _s;

        public SplitMix(ulong seed) => _s = seed;

        public ulong Next()
        {
            ulong z = _s += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }
}
