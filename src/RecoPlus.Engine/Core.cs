using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>Normalized sparse vector (feature → weight).</summary>
public sealed class SparseVector
{
    /// <summary>Sorted keys (ordinal) and aligned values, for a dot product by merging.</summary>
    public string[] Keys { get; }

    /// <summary>Values aligned on Keys.</summary>
    public double[] Values { get; }

    /// <summary>Builds the vector.</summary>
    public SparseVector(IEnumerable<KeyValuePair<string, double>> entries)
    {
        var arr = entries.OrderBy(e => e.Key, StringComparer.Ordinal).ToArray();
        Keys = arr.Select(e => e.Key).ToArray();
        Values = arr.Select(e => e.Value).ToArray();
    }

    // ranks of the keys in the shared vocabulary of a batch of vectors (same order as the keys' ordinal order): the
    // merge compares integers instead of strings, in the same order, hence with exactly the same result
    private int[]? _ranks;
    private object? _vocab;

    /// <summary>Attaches the vector to a batch's sorted vocabulary (ranks increasing like the keys).</summary>
    internal void UseVocabulary(object vocab, IReadOnlyDictionary<string, int> rank)
    {
        var r = new int[Keys.Length];
        for (int i = 0; i < r.Length; i++)
        {
            r[i] = rank[Keys[i]];
        }

        (_ranks, _vocab) = (r, vocab);
    }

    /// <summary>Produit scalaire.</summary>
    public double Dot(SparseVector o)
    {
        double s = 0;
        int i = 0, j = 0;
        if (_vocab is not null && ReferenceEquals(_vocab, o._vocab))
        {
            int[] a = _ranks!, b = o._ranks!;
            double[] va = Values, vb = o.Values;
            while (i < a.Length && j < b.Length)
            {
                if (a[i] == b[j])
                {
                    s += va[i] * vb[j];
                    i++;
                    j++;
                }
                else if (a[i] < b[j])
                {
                    i++;
                }
                else
                {
                    j++;
                }
            }

            return s;
        }

        while (i < Keys.Length && j < o.Keys.Length)
        {
            int c = string.CompareOrdinal(Keys[i], o.Keys[j]);
            if (c == 0)
            {
                s += Values[i] * o.Values[j];
                i++;
                j++;
            }
            else if (c < 0)
            {
                i++;
            }
            else
            {
                j++;
            }
        }

        return s;
    }

    /// <summary>Dot product with a dense vector indexed by key.</summary>
    public double Dot(IReadOnlyDictionary<string, double> dense)
    {
        double s = 0;
        for (int i = 0; i < Keys.Length; i++)
        {
            if (dense.TryGetValue(Keys[i], out var v))
            {
                s += Values[i] * v;
            }
        }

        return s;
    }
}

/// <summary>The engine's elementary functions (strictly aligned on the Python prototype, engine.py).</summary>
public static class Core
{
    /// <summary>Seconds per day.</summary>
    public const double Day = 86400.0;

    /// <summary>A date as Unix seconds (an unspecified kind is read as UTC, as Jellyfin stores its dates).</summary>
    public static double Unix(DateTime d) => new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc)).ToUnixTimeMilliseconds() / 1000.0;

    /// <summary>
    /// A Jellyfin « Like » on a title of the watchlist (Seerr and Jellyfin Enhanced copy the list there) is a wish to
    /// watch, not an opinion — as long as the title is not watched: film watched or half watched, series half watched.
    /// Once watched, a « Like » left in place is an opinion (the account could have removed it).
    /// </summary>
    public static bool LikeIsWatchlistIntent(Interaction x, TitleKind? kind)
        => x.Watchlisted > 0 && x.Rating is 1.0
           && !(kind == TitleKind.Series ? x.Completion >= 0.5 : x.Played || x.Completion >= 0.5);

    /// <summary>Signed weight of an interaction: &gt;0 liked, &lt;0 abandoned, 0 neutral (in progress, zapping).</summary>
    public static double Signal(Interaction x, TitleKind kind, int nEpisodes, double now, EngineSettings p)
    {
        bool seenHere = x.Played || x.Episodes > 0 || x.Completion >= p.Zap;
        double last = x.Last != 0 ? x.Last : now;
        double idle = (now - last) / Day;
        double b;
        if (kind == TitleKind.Movie)
        {
            if (x.Played || x.Completion >= p.MovieDone)
            {
                b = 1.0;
            }
            else if (x.Completion < p.Zap || idle < p.AbandonDays)
            {
                b = 0.0; // zapping, or simply in progress (the margin: a film can be watched in two sittings)
            }
            else
            {
                b = -p.AbandonWeight;
            }
        }
        else
        {
            int e = x.Episodes;
            if (e == 0)
            {
                b = 0.0;
            }
            else if (e <= p.SeriesAbandonEpisodes && x.Completion < p.SeriesAbandonFraction
                     && nEpisodes >= p.SeriesMinEpisodes && idle >= p.AbandonDays)
            {
                b = -p.AbandonWeight;
            }
            else if (p.SeriesByTime)
            {
                // time watched: 150 episodes of 15 min do not weigh as much as 150 of 45 min
                double h = x.Hours > 0 ? x.Hours : e * DefaultEpisodeHours;
                b = Math.Min(p.SeriesMaxWeight, Math.Log(1 + h) / Math.Log(1 + p.SeriesFullHours));
            }
            else
            {
                b = Math.Min(p.SeriesMaxWeight, Math.Log(1 + e) / Math.Log(1 + p.SeriesFullEpisodes));
            }
        }

        // Hidden (« not interested »): an explicit refusal, it wins over everything else.
        if (x.Hidden)
        {
            return -p.HiddenWeight;
        }

        // Favorite: the whole series counts fully; a season partly; episodes a little (a liked episode is not a liked
        // series), up to 3 episodes.
        double fav = FavoritePart(x, p);
        if (fav > 0)
        {
            b = Math.Max(b, 0) + (p.FavoriteBoost * fav);
        }

        // Rewatched: a strong signal of a liked title (does not make up for an abandon). A title marked « watched » in bulk is
        // not rewatched: marking again raises the play count without viewing.
        if (x.Rewatch > 0 && b > 0 && !x.Backfill)
        {
            b += p.RewatchBoost * Math.Min(1.0, x.Rewatch);
        }

        // The account's explicit rating: both ways, it comes before what viewing suggests.
        if (x.Rating is double r && r != 0)
        {
            r = Math.Clamp(r, -1.0, 1.0);
            b = r > 0 ? Math.Max(b, 0) + (p.RatingWeight * r) : Math.Min(b, 0) + (p.RatingWeight * r);
        }

        // Liked without being watched here (watched elsewhere): a taste, lighter than a viewing, without a date so never forgotten.
        if (!seenHere && b > 0)
        {
            return b * p.LikedUnseen;
        }

        // Seerr request or watchlist entry of a title never started: a declared intention, SHORT term (its own half-life,
        // cut-off). As soon as the title is watched, that viewing (liked, abandoned…) is what counts.
        if ((x.Requested > 0 || x.Watchlisted > 0) && b == 0 && !x.Played && x.Episodes == 0 && x.Completion < p.Zap && fav == 0)
        {
            return Math.Max(Intent(x.Requested, p.RequestWeight, now, p), Intent(x.Watchlisted, p.WatchlistWeight, now, p));
        }

        if (b > 0)
        {
            double age = Math.Max(0.0, (now - last) / Day);
            double w = p.Decay == DecayKind.Power ? 1.0 / (1.0 + (age / p.HalfLifeDays)) : Math.Pow(0.5, age / p.HalfLifeDays);
            b *= x.Backfill ? p.RecencyFloor : Math.Max(p.RecencyFloor, w); // unknown date: an old taste
        }

        return b;
    }

    /// <summary>Assumed length of an episode of unknown length (hours).</summary>
    public const double DefaultEpisodeHours = 0.75;

    /// <summary>Bulk marking: at least this many titles « started » less than BulkGapSeconds apart.</summary>
    public const int BulkMinTitles = 4;

    /// <summary>Largest gap (seconds) between two titles of a bulk marking.</summary>
    public const double BulkGapSeconds = 120;

    /// <summary>
    /// Finds the titles whose date is unknown: watched without any date, or marked « watched » in bulk (at least
    /// BulkMinTitles watched titles « started » less than BulkGapSeconds from each other — nobody starts 4 films in a few
    /// minutes); a cluster of end dates (« mark as watched » on titles already started) brings the date back to the known
    /// start. Returns the number of titles marked.
    /// </summary>
    public static int MarkBackfill(IEnumerable<Interaction> history)
    {
        var all = history.ToList();
        int n = 0;
        foreach (var x in all)
        {
            if ((x.Played || x.Episodes > 0) && x.Start == 0 && x.Last == 0 && !x.Backfill)
            {
                x.Backfill = true;
                n++;
            }
        }

        var seen = all.Where(x => (x.Played || x.Episodes > 0) && x.Start != 0).OrderBy(x => x.Start).ThenBy(x => x.Title, StringComparer.Ordinal).ToList();
        int i = 0;
        while (i < seen.Count)
        {
            int j = i;
            while (j + 1 < seen.Count && seen[j + 1].Start - seen[j].Start <= BulkGapSeconds)
            {
                j++;
            }

            if (j - i + 1 >= BulkMinTitles)
            {
                for (int k = i; k <= j; k++)
                {
                    if (!seen[k].Backfill)
                    {
                        seen[k].Backfill = true;
                        n++;
                    }
                }
            }

            i = j + 1;
        }

        // « Mark as watched » in bulk on titles already started: the end date is rewritten, not the start. A cluster of ends
        // (same rule) is not a viewing date: the start is kept if it is known and earlier, otherwise the date is
        // unknown.
        var ends = all.Where(x => (x.Played || x.Episodes > 0) && x.Last != 0 && !x.Backfill).OrderBy(x => x.Last).ThenBy(x => x.Title, StringComparer.Ordinal).ToList();
        i = 0;
        while (i < ends.Count)
        {
            int j = i;
            while (j + 1 < ends.Count && ends[j + 1].Last - ends[j].Last <= BulkGapSeconds)
            {
                j++;
            }

            if (j - i + 1 >= BulkMinTitles)
            {
                for (int k = i; k <= j; k++)
                {
                    var x = ends[k];
                    if (x.Start != 0 && x.Start < x.Last - BulkGapSeconds)
                    {
                        x.Last = x.Start;
                    }
                    else
                    {
                        x.Backfill = true;
                        n++;
                    }
                }
            }

            i = j + 1;
        }

        return n;
    }

    /// <summary>Share of the favorite bonus (0..1): series = 1, season = FavSeasonShare, episodes = FavEpisodeShare × min(1, n/3).</summary>
    public static double FavoritePart(Interaction x, EngineSettings p)
    {
        if (x.Favorite)
        {
            return 1.0;
        }

        double s = (x.FavSeasons > 0 ? p.FavSeasonShare : 0.0) + (p.FavEpisodeShare * Math.Min(1.0, x.FavEpisodes / 3.0));
        return Math.Min(1.0, s);
    }

    private static double Intent(double at, double weight, double now, EngineSettings p)
    {
        if (at <= 0)
        {
            return 0.0;
        }

        double age = Math.Max(0.0, (now - at) / Day);
        return age > p.RequestMaxDays ? 0.0 : weight * Math.Pow(0.5, age / p.RequestHalfLifeDays);
    }

    /// <summary>Raw features of a title.</summary>
    public static Dictionary<string, double> Tokens(Title t, EngineSettings p)
    {
        var f = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var g in t.Genres)
        {
            f["g:" + g] = p.FeatGenre;
        }

        foreach (var x in t.Tags)
        {
            f["t:" + x.ToLowerInvariant()] = p.FeatTag;
        }

        foreach (var x in t.Studios.Take(p.StudiosKept))
        {
            f["s:" + x] = p.FeatStudio;
        }

        foreach (var x in Role(t, "Actor").Take(p.Actors))
        {
            f["a:" + x] = p.FeatActor;
        }

        foreach (var x in Role(t, "Director"))
        {
            f["d:" + x] = p.FeatDirector;
        }

        foreach (var x in Role(t, "Writer"))
        {
            f["w:" + x] = p.FeatWriter;
        }

        foreach (var x in Role(t, "Creator"))
        {
            f["c:" + x] = p.FeatCreator;
        }

        if (t.Year is int y && y != 0)
        {
            f["y:" + (FloorDiv(y, 10) * 10).ToString(System.Globalization.CultureInfo.InvariantCulture)] = p.FeatDecade;
        }

        f["k:" + t.Kind] = p.FeatKind;

        // optional: absent from the vector when their weight is zero (vectors identical to those from before)
        if (p.FeatCountry > 0)
        {
            foreach (var x in t.Countries.Take(3))
            {
                f["n:" + x] = p.FeatCountry;
            }
        }

        if (p.FeatLanguage > 0 && !string.IsNullOrWhiteSpace(t.Language))
        {
            f["l:" + t.Language.Trim().ToLowerInvariant()] = p.FeatLanguage;
        }

        return f;
    }

    private static int FloorDiv(int a, int b) => (int)Math.Floor(a / (double)b);

    private static IEnumerable<string> Role(Title t, string role)
        => t.People.TryGetValue(role, out var l) ? l : Enumerable.Empty<string>();

    /// <summary>Normalized content vectors (TF-IDF or BM25), features present in more than half of the titles ignored.</summary>
    public static Dictionary<string, SparseVector> BuildVectors(IReadOnlyDictionary<string, Title> titles, EngineSettings p)
    {
        var raw = titles.ToDictionary(kv => kv.Key, kv => Tokens(kv.Value, p), StringComparer.Ordinal);
        var df = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var f in raw.Values)
        {
            foreach (var k in f.Keys)
            {
                df[k] = df.GetValueOrDefault(k) + 1;
            }
        }

        int n = raw.Count;
        double avg = n == 0 ? 0 : raw.Values.Sum(f => (double)f.Count) / n;
        var vec = new Dictionary<string, SparseVector>(StringComparer.Ordinal);
        foreach (var (tid, f) in raw)
        {
            var v = new List<KeyValuePair<string, double>>();
            double tf = p.Weighting == WeightingScheme.Bm25
                ? (p.Bm25K1 + 1) / (1 + (p.Bm25K1 * (1 - p.Bm25B + (p.Bm25B * f.Count / avg))))
                : 1.0;
            foreach (var (k, w) in f)
            {
                int d = df[k];
                if (!(d < n * 0.5 || k.StartsWith("k:", StringComparison.Ordinal)))
                {
                    continue;
                }

                double idf = p.Weighting == WeightingScheme.Bm25
                    ? Math.Log(1 + ((n - d + 0.5) / (d + 0.5)))
                    : Math.Log((n + 1) / (d + 0.5));
                v.Add(new(k, w * tf * idf));
            }

            double norm = Math.Sqrt(v.Sum(e => e.Value * e.Value));
            if (norm == 0)
            {
                norm = 1.0;
            }

            vec[tid] = new SparseVector(v.Select(e => new KeyValuePair<string, double>(e.Key, e.Value / norm)));
        }

        // the batch's vocabulary, sorted like the keys: dot products on integers (same order, same result)
        var vocab = vec.Values.SelectMany(x => x.Keys).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal)
            .Select((k, i) => (k, i)).ToDictionary(x => x.k, x => x.i, StringComparer.Ordinal);
        var tag = new object();
        foreach (var x in vec.Values)
        {
            x.UseVocabulary(tag, vocab);
        }

        return vec;
    }

    /// <summary>Item-item cosine over liked titles, with shrinkage and a minimum of common viewers.</summary>
    public static Dictionary<string, Dictionary<string, double>> ItemCooc(IEnumerable<IReadOnlyCollection<string>> userPositives, double shrink, int minCommon)
        => ItemCooc(userPositives, shrink, minCommon, null, null);

    /// <summary>
    /// Same computation, reduced to what ONE account's score reads: the rows of <paramref name="rows"/> (its liked titles)
    /// and, in each row, nothing of <paramref name="skipColumns"/> (what it already watched, never a candidate). The values
    /// kept are exactly those of the full computation; the size goes from the square of the household's liked titles to
    /// « the account's liked titles × titles watched together it has not watched » (calibration: one context per case).
    /// </summary>
    public static Dictionary<string, Dictionary<string, double>> ItemCooc(IEnumerable<IReadOnlyCollection<string>> userPositives, double shrink, int minCommon,
        IReadOnlyCollection<string>? rows, IReadOnlyDictionary<string, Interaction>? skipColumns)
    {
        var keep = rows is null ? null : new HashSet<string>(rows, StringComparer.Ordinal);
        var cnt = new Dictionary<string, int>(StringComparer.Ordinal);
        var pair = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        foreach (var items in userPositives)
        {
            foreach (var i in items)
            {
                cnt[i] = cnt.GetValueOrDefault(i) + 1;
            }

            foreach (var i in items)
            {
                if (keep is not null && !keep.Contains(i))
                {
                    continue;
                }

                if (!pair.TryGetValue(i, out var row))
                {
                    pair[i] = row = new Dictionary<string, int>(StringComparer.Ordinal);
                }

                foreach (var j in items)
                {
                    if (!string.Equals(i, j, StringComparison.Ordinal) && (skipColumns is null || !skipColumns.ContainsKey(j)))
                    {
                        row[j] = row.GetValueOrDefault(j) + 1;
                    }
                }
            }
        }

        var res = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        foreach (var (i, row) in pair)
        {
            var r = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var (j, c) in row)
            {
                if (c >= minCommon)
                {
                    r[j] = c / (Math.Sqrt((double)cnt[i] * cnt[j]) + shrink);
                }
            }

            res[i] = r;
        }

        return res;
    }

    /// <summary>T0 = median gap (days) between two consecutive title starts of the same account (RecSys 2015).</summary>
    public static double AutoHalfLife(IEnumerable<IEnumerable<Interaction>> hist, double floor = 30, double fallback = 90, int minGaps = 20)
    {
        var gaps = new List<double>();
        foreach (var h in hist)
        {
            var st = h.Where(x => x.Start != 0).Select(x => x.Start).OrderBy(v => v).ToList();
            for (int i = 1; i < st.Count; i++)
            {
                if (st[i] > st[i - 1])
                {
                    gaps.Add((st[i] - st[i - 1]) / Day);
                }
            }
        }

        if (gaps.Count < minGaps)
        {
            return fallback;
        }

        gaps.Sort();
        return Math.Max(floor, gaps[gaps.Count / 2]);
    }
}
