using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>
/// Exploration of the catalogue outside the library (extended mode): choosing the leads to explore (genres, themes,
/// authors, studios, languages) from the liked titles, pages drawn at random each day, balanced merging of the sources
/// and reproducible noise. Everything is deterministic for an account and a day: the row changes from one day to the
/// next, not at each display.
/// </summary>
public static class Exploration
{
    /// <summary>
    /// Should an account's Seerr exploration be redone at this full computation? Yes if it has no title outside the
    /// library, if its titles are placed in no row that takes them, if they are more than <paramref name="refreshDays"/>
    /// days old (or from before the date was recorded), or if it was active within <paramref name="activeDays"/> days: a
    /// play, or simply a sign-in. Otherwise its previous titles stay (exploration is the long part).
    /// </summary>
    /// <param name="prevCount">Titles outside the library kept.</param>
    /// <param name="prevPlaced">At least one is placed in a row (or no row takes them).</param>
    /// <param name="prevAt">Date of the last exploration (Unix seconds), null if unknown.</param>
    /// <param name="lastActivity">The account's last Jellyfin activity (sign-in), null if unknown.</param>
    /// <param name="lastPlay">Last play (Unix seconds, 0 if none).</param>
    /// <param name="now">Now (Unix seconds).</param>
    /// <param name="activeDays">Activity window (0 = always explore).</param>
    /// <param name="refreshDays">Largest age of the titles kept.</param>
    public static bool Due(int prevCount, bool prevPlaced, double? prevAt, double? lastActivity, double lastPlay, double now, double activeDays, double refreshDays)
    {
        if (activeDays <= 0 || prevCount == 0 || !prevPlaced || prevAt is not { } at || now - at > refreshDays * Core.Day)
        {
            return true;
        }

        double since = now - (activeDays * Core.Day);
        return lastPlay >= since || (lastActivity is { } la && la >= since);
    }

    /// <summary>
    /// Sentence explaining an offer that came from a starting title (template to translate, {0} = that title): « Because you
    /// liked » if it was watched or liked, « Because you're waiting for » if it is only requested or on the watchlist —
    /// saying « you liked » about a title never watched would be wrong.
    /// </summary>
    public static string BecauseTemplate(Interaction? x)
    {
        bool viewed = x is not null && (x.Played || x.Episodes > 0 || x.Completion > 0);
        bool liked = x is not null && (x.Favorite || x.FavSeasons > 0 || x.FavEpisodes > 0 || x.Rating is > 0);
        bool wanted = x is not null && (x.Requested > 0 || x.Watchlisted > 0);
        return !viewed && !liked && wanted ? "Because you're waiting for {0}" : "Because you liked {0}";
    }

    // sources whose own reason says little of the account (« On the theme “anime” », « From the TOKYO MX network »)
    private static readonly HashSet<string> Vague = new(StringComparer.Ordinal) { "keyword", "cross", "genre", "studio", "language", "top" };

    /// <summary>
    /// The liked title to name in the reason for an offer (« Because you liked … »), null if the source's own reason stays.
    /// A related title names the most liked title that cites it. One found by a broad search names the most liked title that
    /// cites it too and is in the same vein (<see cref="SharesGenre"/>, genres known on both sides): both are true, this one
    /// says more. A saga, an author or a gem keep their own.
    /// </summary>
    /// <param name="source">Source the title was kept from.</param>
    /// <param name="citing">Liked titles whose TMDb recommendations or similar titles hold it, the most liked first, with their TMDb genres (null: unknown).</param>
    /// <param name="genres">The title's TMDb genres.</param>
    /// <param name="type">The title's kind: « movie » or « tv ».</param>
    public static string? LikedTitleToName(string source, IEnumerable<(string Id, IReadOnlyList<int>? Genres)> citing, IReadOnlyList<int> genres, string type)
        => source == "related" ? citing.Select(c => c.Id).FirstOrDefault()
            : Vague.Contains(source) && genres.Count > 0 ? citing.Where(c => c.Genres is { Count: > 0 } g && SharesGenre(g, genres, type)).Select(c => c.Id).FirstOrDefault()
            : null;

    /// <summary>Names (translation keys, see <see cref="Texts"/>) of the original languages explored, by ISO 639-1 code.</summary>
    public static IReadOnlyDictionary<string, string> LanguageNames { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["ja"] = "Japanese", ["ko"] = "Korean", ["zh"] = "Chinese", ["cn"] = "Cantonese", ["fr"] = "French", ["en"] = "English",
        ["es"] = "Spanish", ["it"] = "Italian", ["de"] = "German", ["pt"] = "Portuguese", ["hi"] = "Hindi", ["ru"] = "Russian",
        ["sv"] = "Swedish", ["da"] = "Danish", ["no"] = "Norwegian", ["pl"] = "Polish", ["tr"] = "Turkish", ["th"] = "Thai",
    };

    /// <summary>Stable fingerprint of a string (64-bit FNV-1a; string.GetHashCode changes at each start).</summary>
    public static ulong Hash(string s)
    {
        ulong h = 14695981039346656037UL;
        foreach (var ch in s)
        {
            h ^= ch;
            h *= 1099511628211UL;
        }

        return Mix(h);
    }

    private static ulong Mix(ulong z)
    {
        z += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>Day (UTC) of an instant, for the seeds.</summary>
    public static string Day(DateTime utc) => utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Pages to read from a sorted list (by rating): page 1, then <paramref name="count"/> − 1 distinct pages drawn among
    /// 2…<paramref name="depth"/>, specific to the seed (account, day, list). Sorted.
    /// </summary>
    public static int[] DailyPages(string seed, int count, int depth)
    {
        count = Math.Max(1, count);
        depth = Math.Max(1, depth);
        if (count >= depth)
        {
            return Enumerable.Range(1, depth).ToArray();
        }

        var pool = Enumerable.Range(2, depth - 1).ToList();
        var picks = new List<int> { 1 };
        ulong state = Hash(seed);
        for (int i = 0; i < count - 1 && pool.Count > 0; i++)
        {
            state = Mix(state);
            int j = (int)(state % (ulong)pool.Count);
            picks.Add(pool[j]);
            pool.RemoveAt(j);
        }

        picks.Sort();
        return picks.ToArray();
    }

    /// <summary>Standard Gumbel draw, reproducible for a seed (−ln(−ln U)).</summary>
    public static double Gumbel(string seed)
    {
        double u = ((Hash(seed) >> 11) + 0.5) / 9007199254740992.0;   // ]0, 1[
        return -Math.Log(-Math.Log(u));
    }

    /// <summary>Standard Gaussian draw, reproducible for a seed (Box-Muller).</summary>
    public static double Gaussian(string seed)
    {
        ulong a = Hash(seed), b = Mix(a);
        double u1 = ((a >> 11) + 1.0) / 9007199254740993.0;   // ]0, 1]
        double u2 = (b >> 11) / 9007199254740992.0;           // [0, 1[
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    /// <summary>
    /// Minimum taste asked of a title outside the library: the common score of the account's library title at the wanted
    /// share of its ranking (0 = none, 0.5 = the median, 1 = the best), interpolated between two places. The share grows with
    /// what is known of the account (the inverse of <see cref="Recommender.ColdStart"/>): without history the library is not
    /// ranked by taste, the bar only emptied the row (1 or 2 upcoming titles for each new account).
    /// </summary>
    /// <param name="keys">Common scores of the library titles, ascending.</param>
    public static double TasteBar(double[] keys, double share, IReadOnlyDictionary<string, double>? signals)
    {
        double q = Math.Clamp(share, 0, 1) * (1.0 - (Recommender.ColdStart(signals) / Recommender.ColdStartWeight));
        if (q <= 0 || keys.Length == 0)
        {
            return double.NegativeInfinity;
        }

        double pos = q * (keys.Length - 1);
        int lo = (int)Math.Floor(pos);
        int hi = Math.Min(lo + 1, keys.Length - 1);
        return keys[lo] + ((pos - lo) * (keys[hi] - keys[lo]));
    }

    /// <summary>
    /// Adds Gaussian noise to the scores with standard deviation <paramref name="level"/> × (standard deviation of the
    /// scores), specific to each title and the seed (account, day). 0 = no noise. Close titles swap places, a much worse
    /// title does not pass a very good one.
    /// </summary>
    public static Dictionary<string, double> Noisy(IReadOnlyDictionary<string, double> scores, double level, string seed)
    {
        var res = new Dictionary<string, double>(scores, StringComparer.Ordinal);
        if (!(level > 0) || scores.Count < 2)
        {
            return res;
        }

        double mean = scores.Values.Average();
        double sd = Math.Sqrt(scores.Values.Sum(v => (v - mean) * (v - mean)) / scores.Count);
        if (!(sd > 0))
        {
            return res;
        }

        foreach (var k in scores.Keys)
        {
            res[k] = scores[k] + (level * sd * Gaussian(seed + "|" + k));
        }

        return res;
    }

    /// <summary>A source of candidates: its titles from most to least promising, and its weight in the merge.</summary>
    public sealed record Source(string Name, IReadOnlyList<string> Keys, int Weight);

    /// <summary>
    /// Balanced merge of the sources: each round, each source gives as many titles as its weight (in its order), without
    /// duplicates, up to <paramref name="budget"/> titles. No source can thus take every place.
    /// Also returns the source kept for each title (the first that brought it).
    /// </summary>
    public static List<(string Key, string Source)> Merge(IReadOnlyList<Source> sources, int budget)
    {
        var res = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pos = new int[sources.Count];
        bool progress = true;
        while (res.Count < budget && progress)
        {
            progress = false;
            for (int s = 0; s < sources.Count && res.Count < budget; s++)
            {
                var src = sources[s];
                int taken = 0;
                while (taken < Math.Max(1, src.Weight) && pos[s] < src.Keys.Count && res.Count < budget)
                {
                    var k = src.Keys[pos[s]++];
                    progress = true;
                    if (seen.Add(k))
                    {
                        res.Add((k, src.Name));
                        taken++;
                    }
                }
            }
        }

        return res;
    }

    /// <summary>
    /// Strongest leads: each element gets the weight of the liked titles that have it; those present in at least
    /// <paramref name="minTitles"/> works are kept, the <paramref name="max"/> heaviest (on a tie, the smallest
    /// identifier). A work is a title, or a whole saga (same <c>Work</c>): two parts of a saga are not two proofs of liking
    /// its director, its studio or its keywords (Harry Potter 1 and 2 do not make one like all of Chris Columbus's
    /// filmography); a saga weighs the weight of its most liked part.
    /// </summary>
    public static List<(T Item, double Weight)> Top<T>(IEnumerable<(IEnumerable<T> Items, double Weight, string Work)> liked, int minTitles, int max)
        where T : notnull
    {
        var w = new Dictionary<T, Dictionary<string, double>>();
        foreach (var (items, weight, work) in liked)
        {
            foreach (var it in items.Distinct())
            {
                if (!w.TryGetValue(it, out var works))
                {
                    w[it] = works = new Dictionary<string, double>(StringComparer.Ordinal);
                }

                works[work] = Math.Max(works.GetValueOrDefault(work, double.NegativeInfinity), weight);
            }
        }

        return w.Where(kv => kv.Value.Count >= Math.Max(1, minTitles))
            .Select(kv => (Item: kv.Key, W: kv.Value.Values.Sum()))
            .OrderByDescending(x => x.W).ThenBy(x => x.Item.ToString(), StringComparer.Ordinal)
            .Take(Math.Max(0, max)).Select(x => (x.Item, x.W)).ToList();
    }

    /// <summary>
    /// Reliable rating to compare titles against the TMDb rating: Bayesian mean, the rating pulled toward
    /// <paramref name="prior"/> as long as the title has few votes (weight of <paramref name="m"/> virtual votes). An 8.8 on
    /// 4 votes is worth ~7.0; an 8.5 on 20,000 votes stays ~8.5. Without a known number of votes: the prior mean.
    /// </summary>
    public static double ConfidentRating(double? rating, int? votes, double prior = 7.0, double m = 300)
    {
        if (rating is not double r || !(r > 0) || votes is not int v || v <= 0)
        {
            return prior;
        }

        return ((v * r) + (m * prior)) / (v + m);
    }

    /// <summary>
    /// Crossings of two leads (genre × theme, genre × language…): the <paramref name="max"/> pairs whose product of
    /// weights is strongest (on a tie, the lists' order). Explores what is at the heart of the tastes, more precise than a
    /// single lead.
    /// </summary>
    public static List<(TA A, TB B, double Weight)> Pairs<TA, TB>(IReadOnlyList<(TA Item, double Weight)> a, IReadOnlyList<(TB Item, double Weight)> b, int max)
    {
        var res = new List<(TA, TB, double, int)>();
        for (int i = 0; i < a.Count; i++)
        {
            for (int j = 0; j < b.Count; j++)
            {
                res.Add((a[i].Item, b[j].Item, a[i].Weight * b[j].Weight, (i * b.Count) + j));
            }
        }

        return res.Where(p => p.Item3 > 0).OrderByDescending(p => p.Item3).ThenBy(p => p.Item4)
            .Take(Math.Max(0, max)).Select(p => (p.Item1, p.Item2, p.Item3)).ToList();
    }

    /// <summary>
    /// Summary by source of an exploration: titles found (after excluding titles already there, requested or watched),
    /// detailed and allowed (within the budget of detail pages), offered (ranked among the account's titles outside the
    /// library) and placed in the row (free mix; null otherwise).
    /// </summary>
    public static Dictionary<string, SourceStat> Stats(
        IReadOnlyDictionary<string, int> found, IEnumerable<string> detailed, IEnumerable<string> proposed, IEnumerable<string>? placed)
    {
        var res = new Dictionary<string, SourceStat>(StringComparer.Ordinal);
        SourceStat Of(string s) => res.TryGetValue(s, out var x) ? x : res[s] = new SourceStat { Placed = placed is null ? null : 0 };
        foreach (var (s, n) in found)
        {
            Of(s).Found = n;
        }

        foreach (var s in detailed)
        {
            Of(s).Detailed++;
        }

        foreach (var s in proposed)
        {
            Of(s).Proposed++;
        }

        foreach (var s in placed ?? Enumerable.Empty<string>())
        {
            Of(s).Placed = (Of(s).Placed ?? 0) + 1;
        }

        return res;
    }

    // TMDb genres: different identifiers for films and series; matches between the two
    private static readonly Dictionary<int, int[]> TvToMovie = new()
    {
        [10759] = new[] { 28, 12 },     // Action & Adventure
        [10765] = new[] { 878, 14 },    // Science-Fiction & Fantastique
        [10768] = new[] { 10752 },      // War & Politics
        [10762] = new[] { 10751 },      // Kids → Familial
    };

    private static readonly Dictionary<int, int> MovieToTv = new()
    {
        [28] = 10759, [12] = 10759, [878] = 10765, [14] = 10765, [10752] = 10768,
    };

    private static readonly HashSet<int> MovieGenres = new() { 28, 12, 16, 35, 80, 99, 18, 10751, 14, 36, 27, 10402, 9648, 10749, 878, 53, 10752, 37 };

    private static readonly HashSet<int> TvGenres = new() { 10759, 16, 35, 80, 99, 18, 10751, 10762, 9648, 10765, 10768, 37 };

    // TMDb keywords that describe how a title was made, not its content: they do not make a theme to explore
    // (« based on novel or book » led a Harry Potter fan to the TV edit of The Godfather, « aftercreditsstinger » a Marvel
    // fan to any film with a scene after the credits). TMDb names (data, not texts).
    private static readonly HashSet<string> MetaKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "based on novel or book", "based on comic", "based on manga", "based on true story", "based on play or musical", // i18n:skip
        "based on short story", "based on video game", "based on young adult novel", "based on tv series", "based on movie", // i18n:skip
        "aftercreditsstinger", "duringcreditsstinger", "sequel", "prequel", "remake", "reboot", "spin off", "woman director", // i18n:skip
        "edited from film", "edited from tv series", "compilation film", "live action remake", // i18n:skip
    };

    // Re-edit of existing films or episodes (« The Godfather Trilogy: 1901-1980 », 9 h 43): not a discovery.
    private static readonly HashSet<string> ReEditKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "edited from film", "edited from tv series", "compilation film", // i18n:skip
    };

    /// <summary>
    /// Reads a TMDb key « movie:123 » or « tv:123 » (also with the « tmdb: » prefix). False for any other form: a malformed
    /// key is ignored, never an exception.
    /// </summary>
    public static bool TryTmdbKey(string? key, out string type, out int id)
    {
        type = string.Empty;
        id = 0;
        var k = key is not null && key.StartsWith("tmdb:", StringComparison.Ordinal) ? key[5..] : key;
        int c = k?.IndexOf(':') ?? -1;
        if (k is null || c <= 0 || !int.TryParse(k.AsSpan(c + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out id) || id <= 0)
        {
            id = 0;
            return false;
        }

        type = k[..c];
        if (type is not ("movie" or "tv"))
        {
            type = string.Empty;
            id = 0;
            return false;
        }

        return true;
    }

    /// <summary>Does the keyword describe the content (a theme to explore) rather than how the title was made?</summary>
    public static bool IsThemeKeyword(string name) => !MetaKeywords.Contains(name.Trim());

    /// <summary>Is the title a re-edit of existing films or episodes (never offered outside the library)?</summary>
    public static bool IsReEdit(IEnumerable<string> keywordNames) => keywordNames.Any(k => ReEditKeywords.Contains(k.Trim()));

    /// <summary>
    /// Is a work from a filmography in the vein of the liked titles that pointed to the person? It must share two genres
    /// with them (or all, if the work or those titles have fewer): a single broad genre such as « adventure » is not enough
    /// (Andrew Stanton, reached from Toy Story and Finding Nemo, leads to A Bug's Life, not to John Carter nor to Obi-Wan
    /// Kenobi). The work's genres unknown: kept (nothing set aside without proof).
    /// </summary>
    public static bool SharesGenre(IEnumerable<int> likedGenres, IReadOnlyList<int>? workGenres, string workType)
    {
        if (workGenres is not { Count: > 0 })
        {
            return true;
        }

        var mine = likedGenres.SelectMany(g => GenreFor(g, workType)).ToHashSet();
        int shared = workGenres.Distinct().Count(mine.Contains);
        return mine.Count > 0 && shared >= Math.Min(2, Math.Min(workGenres.Distinct().Count(), mine.Count));
    }

    /// <summary>
    /// TMDb genre identifiers to use for a kind (« movie » / « tv ») from a genre of a liked title (film or series). Empty
    /// if the genre has no equivalent (horror for series, news for films…).
    /// </summary>
    public static IEnumerable<int> GenreFor(int genreId, string mediaType)
    {
        if (mediaType == "tv")
        {
            if (TvGenres.Contains(genreId))
            {
                return new[] { genreId };
            }

            return MovieToTv.TryGetValue(genreId, out var t) ? new[] { t } : Array.Empty<int>();
        }

        if (MovieGenres.Contains(genreId))
        {
            return new[] { genreId };
        }

        return TvToMovie.TryGetValue(genreId, out var m) ? m : Array.Empty<int>();
    }
}

/// <summary>Summary of an exploration source for an account (configuration preview).</summary>
public sealed class SourceStat
{
    /// <summary>Titles found by the source (excluding titles already there, requested or watched).</summary>
    public int Found { get; set; }

    /// <summary>Titles kept within the budget of detail pages, detailed and allowed (parental control).</summary>
    public int Detailed { get; set; }

    /// <summary>Titles ranked among the titles outside the library offered to the account.</summary>
    public int Proposed { get; set; }

    /// <summary>Titles placed in the row (free mix); null: mix at a fixed interval.</summary>
    public int? Placed { get; set; }
}

/// <summary>
/// Parental control of a title outside the library, aligned with Jellyfin and Jellyfin Enhanced: rating of the chosen
/// country only (no fallback to another country), a title without a rating allowed unless the account blocks unrated
/// titles of that kind, and when the account has a sub-level limit, BOTH caps apply.
/// </summary>
public static class Parental
{
    /// <summary>Decision on the rating.</summary>
    /// <param name="score">The title's level (null: unrated or unknown rating).</param>
    /// <param name="subScore">The title's sub-level (null = 0).</param>
    /// <param name="blockUnrated">The account blocks unrated titles of that kind.</param>
    /// <param name="maxScore">The account's limit (null: none).</param>
    /// <param name="maxSubScore">The account's sub-level limit (null: none).</param>
    public static bool IsAllowed(int? score, int? subScore, bool blockUnrated, int? maxScore, int? maxSubScore)
    {
        if (score is null)
        {
            return !blockUnrated;
        }

        if (maxScore is null)
        {
            return true;
        }

        return maxSubScore is not null
            ? (subScore ?? 0) <= maxSubScore.Value && score.Value <= maxScore.Value
            : score.Value <= maxScore.Value;
    }

    /// <summary>
    /// The account's blocked / allowed tags (compared ignoring case): a blocked tag among the keywords or genres excludes
    /// the title; a non-empty list of allowed tags requires an allowed keyword.
    /// </summary>
    public static bool TagsAllowed(IEnumerable<string> keywords, IEnumerable<string> genres, IReadOnlyCollection<string> blocked, IReadOnlyCollection<string> allowed)
    {
        if (blocked.Count == 0 && allowed.Count == 0)
        {
            return true;
        }

        var b = new HashSet<string>(blocked.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()), StringComparer.OrdinalIgnoreCase);
        var a = new HashSet<string>(allowed.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()), StringComparer.OrdinalIgnoreCase);
        var kw = keywords.ToList();
        if (b.Count > 0 && (kw.Any(b.Contains) || genres.Any(b.Contains)))
        {
            return false;
        }

        return a.Count == 0 || kw.Any(a.Contains);
    }
}
