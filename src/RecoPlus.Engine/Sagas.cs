using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace RecoPlus.Engine;

/// <summary>
/// The engine's sagas, rebuilt from three clues, because Jellyfin's collections alone are not enough:
/// <list type="bullet">
/// <item>each film's TMDb collection (reliable, up to date even when Jellyfin has not filed the new part);</item>
/// <item>Jellyfin's collections, except those mixing several TMDb collections (a director's filmography, « Marvel »):
/// those stay thematic groupings;</item>
/// <item>the name: a title whose name starts with that of another title of the same original language, more recent, with
/// a studio or an author in common (« Overlord » → « Overlord: The Sacred Kingdom », the series then the film).</item>
/// </list>
/// Pure functions: the plugin applies them to the library before each computation, the engine only sees the result.
/// </summary>
public static class Sagas
{
    /// <summary>Minimum length (characters, after normalization) of a starting name for the name rule.</summary>
    public const int MinStemLength = 4;

    /// <summary>Result: sagas (identifier → titles in release order) and thematic groupings.</summary>
    public sealed record Result(Dictionary<string, List<string>> Collections, HashSet<string> Thematic);

    /// <summary>
    /// Rebuilds the engine's collections.
    /// </summary>
    /// <param name="titles">Known titles (library and outside the library).</param>
    /// <param name="boxsets">Original collections: Jellyfin's, and « tmdbc:N » for titles outside the library.</param>
    /// <param name="tmdbCollection">TMDb collection of each title that has one (title → numeric identifier).</param>
    /// <param name="sagaMax">Beyond it, an original collection is a thematic grouping (EngineSettings.SagaMax).</param>
    public static Result Refine(IReadOnlyDictionary<string, Title> titles, IReadOnlyDictionary<string, List<string>> boxsets,
        IReadOnlyDictionary<string, int> tmdbCollection, int sagaMax = 12)
    {
        // each title's TMDb collection: direct data, or deduced from an original « tmdbc:N »
        var tc = new Dictionary<string, int>(tmdbCollection, StringComparer.Ordinal);
        foreach (var (cid, items) in boxsets)
        {
            if (cid.StartsWith("tmdbc:", StringComparison.Ordinal) && int.TryParse(cid.AsSpan(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            {
                foreach (var id in items)
                {
                    tc.TryAdd(id, n);
                }
            }
        }

        var uf = new UnionFind();
        var label = new Dictionary<string, string>(StringComparer.Ordinal); // title → identifier proposed for its saga

        void Label(string id, string cid)
        {
            if (!label.TryGetValue(id, out var cur) || Prefer(cid, cur))
            {
                label[id] = cid;
            }
        }

        // 1) collections TMDb
        foreach (var g in tc.Where(kv => titles.ContainsKey(kv.Key)).GroupBy(kv => kv.Value))
        {
            var ids = g.Select(kv => kv.Key).OrderBy(x => x, StringComparer.Ordinal).ToList();
            foreach (var id in ids)
            {
                uf.Union(ids[0], id);
                Label(id, "tmdbc:" + g.Key.ToString(CultureInfo.InvariantCulture));
            }
        }

        // 2) name rule (before Jellyfin's collections: it serves to judge their consistency)
        var stems = titles.Values.Select(t => (T: t, S: Normalize(t.Name))).Where(x => x.S.Length >= MinStemLength)
            .OrderBy(x => x.S, StringComparer.Ordinal).ThenBy(x => x.T.Id, StringComparer.Ordinal).ToList();
        var nameLinks = new List<(string Base, string Next)>();
        for (int i = 0; i < stems.Count; i++)
        {
            var (b, bs) = stems[i];
            // the names that start with « bs » follow right after in alphabetical order
            for (int j = i + 1; j < stems.Count && stems[j].S.StartsWith(bs, StringComparison.Ordinal); j++)
            {
                var (c, cs) = stems[j];
                if (cs.Length > bs.Length && cs[bs.Length] == ' ' && Continues(b, c, tc))
                {
                    nameLinks.Add((b.Id, c.Id));
                }
            }
        }

        foreach (var (b, c) in nameLinks)
        {
            uf.Union(b, c);
            Label(b, "name:" + b);
            Label(c, "name:" + b);
        }

        // 3) original collections: consistent → saga; mixed → thematic grouping
        var thematic = new HashSet<string>(StringComparer.Ordinal);
        var kept = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (cid, items) in boxsets.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var ids = items.Where(titles.ContainsKey).Distinct(StringComparer.Ordinal).ToList();
            if (ids.Count < 2 || cid.StartsWith("tmdbc:", StringComparison.Ordinal))
            {
                continue; // already counted by the TMDb collection
            }

            // too large or mixed: thematic grouping, never merged with a saga
            if (ids.Count <= sagaMax && Coherent(ids, tc))
            {
                foreach (var id in ids)
                {
                    uf.Union(ids[0], id);
                    Label(id, cid);
                }
            }
            else
            {
                thematic.Add(cid);
                kept[cid] = ids;
            }
        }

        // components: one saga per group of at least two titles, in release order
        var colls = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var g in label.Keys.GroupBy(uf.Find, StringComparer.Ordinal))
        {
            var ids = g.ToList();
            if (ids.Count < 2)
            {
                continue;
            }

            string cid = ids.Select(id => label[id]).Aggregate((a, b) => Prefer(b, a) ? b : a);
            ids.Sort((a, b) => Order(titles[a], titles[b]));
            colls[cid] = ids;
        }

        foreach (var (cid, ids) in kept)
        {
            if (!colls.ContainsKey(cid))
            {
                colls[cid] = ids;
            }
        }

        return new Result(colls, thematic);
    }

    /// <summary>
    /// Sequel whose beginning is not in the library: TMDb keyword « sequel » and no known saga. To show after the rest (the
    /// account may not know the beginning).
    /// </summary>
    public static bool IsOrphanSequel(Dataset ds, string id)
        => ds.Titles.TryGetValue(id, out var t) && t.Tags.Any(SequelTag)
           && !(Recommender.Franchise(ds, id) is { } f && !ds.Thematic.Contains(f.Id));

    /// <summary>The tag says the title is a sequel (TMDb keyword).</summary>
    public static bool SequelTag(string tag) => string.Equals(tag, "sequel", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A title's next part in its saga (collections of <see cref="Refine"/>, in release order): the first title after it
    /// that fits (<paramref name="ok"/>), in the smallest saga that contains it. Thematic groupings and collections larger
    /// than <paramref name="sagaMax"/> do not count. Null if there is none.
    /// </summary>
    public static string? Next(IReadOnlyDictionary<string, List<string>> collections, IReadOnlySet<string> thematic, int sagaMax, string id, Func<string, bool> ok)
    {
        foreach (var (_, items) in collections.Where(kv => !thematic.Contains(kv.Key) && kv.Value.Count >= 2 && kv.Value.Count <= sagaMax)
                     .OrderBy(kv => kv.Value.Count).ThenBy(kv => kv.Key, StringComparer.Ordinal))
        {
            int i = items.IndexOf(id);
            if (i >= 0)
            {
                return items.Skip(i + 1).FirstOrDefault(ok);
            }
        }

        return null;
    }

    /// <summary>
    /// A part that can be offered according to its saga: outside a saga (or a thematic grouping), or no part released
    /// before it is still to watch. Holds for titles outside the library: « Harry Potter 5 » is not offered to someone at
    /// part 2, even if parts 3 and 4 are in the library (those are the ones to watch first).
    /// </summary>
    /// <param name="seen">The account watched (or liked) this title.</param>
    public static bool IsNextToWatch(Dataset ds, string id, Func<string, bool> seen, int sagaMax)
    {
        if (!ds.Titles.TryGetValue(id, out var t) || Recommender.Franchise(ds, id) is not { } f || !IsSaga(ds, f, sagaMax)
            || !ds.Collections.TryGetValue(f.Id, out var parts))
        {
            return true;
        }

        return !parts.Any(p => p != id && ds.Titles.TryGetValue(p, out var pt) && Order(pt, t) < 0 && !seen(p));
    }

    /// <summary>Saga (and not a thematic grouping): size at most <paramref name="sagaMax"/>, collection not mixed.</summary>
    public static bool IsSaga(Dataset ds, (int Size, string Id) f, int sagaMax) => f.Size <= sagaMax && !ds.Thematic.Contains(f.Id);

    /// <summary>Release order: release date, otherwise year, then name and identifier (stable).</summary>
    public static int Order(Title a, Title b)
    {
        int c = Key(a).CompareTo(Key(b));
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(a.Name, b.Name);
        return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
    }

    /// <summary>The first of these parts in the saga's order; null without any.</summary>
    public static string? First(IReadOnlyDictionary<string, Title> titles, IEnumerable<string> parts)
        => parts.Aggregate((string?)null, (a, b) => a is null || Order(titles[b], titles[a]) < 0 ? b : a);

    /// <summary>Release time that orders the parts: the date, otherwise the middle of the year; the end of time if unknown (or a year no calendar has: typing error).</summary>
    public static double Key(Title t)
        => t.Released ?? (t.Year is >= 1 and <= 9999 and var y ? new DateTimeOffset(y, 7, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() : double.MaxValue);

    /// <summary>Lowercase without accents, punctuation replaced by single spaces (« HAIKYÛ !! » → « haikyu »).</summary>
    public static string Normalize(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool space = true;
        foreach (var ch in s.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                space = false;
            }
            else if (!space)
            {
                sb.Append(' ');
                space = true;
            }
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// « c » continues « b »: same original language, not older, a studio or an author in common, and TMDb does not say
    /// otherwise (two films of which at least one has a TMDb collection are linked only if they share it: « Dune » from
    /// 1984 does not precede « Dune: Part Two »). A series has no TMDb collection: series → film stays allowed.
    /// </summary>
    internal static bool Continues(Title b, Title c, IReadOnlyDictionary<string, int> tc)
    {
        if (b.Id == c.Id || (b.Language is { } lb && c.Language is { } lc && !string.Equals(lb, lc, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (b.Kind == TitleKind.Movie && c.Kind == TitleKind.Movie)
        {
            bool hb = tc.TryGetValue(b.Id, out var cb), hc = tc.TryGetValue(c.Id, out var cc);
            if ((hb || hc) && !(hb && hc && cb == cc))
            {
                return false;
            }
        }

        if (b.Year is int yb && c.Year is int yc && yc < yb)
        {
            return false;
        }

        static IEnumerable<string> Authors(Title t) => new[] { "Director", "Creator", "Writer" }
            .SelectMany(r => t.People.TryGetValue(r, out var l) ? l : Array.Empty<string>());
        var sb = new HashSet<string>(b.Studios, StringComparer.OrdinalIgnoreCase);
        var ab = new HashSet<string>(Authors(b), StringComparer.OrdinalIgnoreCase);
        return c.Studios.Any(sb.Contains) || Authors(c).Any(ab.Contains);
    }

    // an original collection is set apart from sagas only on proof of a mix: its titles belong to several TMDb collections
    // (« Marvel », a director's filmography). Without that proof it stays a saga: taking it wrongly for a saga costs
    // little (only one of its titles at a time), the reverse brings sequels back before their beginning.
    private static bool Coherent(List<string> ids, Dictionary<string, int> tc)
        => ids.Where(tc.ContainsKey).Select(id => tc[id]).Distinct().Count() <= 1;

    // preferred saga identifier: TMDb collection, then Jellyfin collection, then name; on a tie, alphabetical order
    private static bool Prefer(string a, string b)
    {
        static int Rank(string x) => x.StartsWith("tmdbc:", StringComparison.Ordinal) ? 0 : x.StartsWith("name:", StringComparison.Ordinal) ? 2 : 1;
        int ra = Rank(a), rb = Rank(b);
        return ra != rb ? ra < rb : string.CompareOrdinal(a, b) < 0;
    }

    private sealed class UnionFind
    {
        private readonly Dictionary<string, string> _p = new(StringComparer.Ordinal);

        public string Find(string x)
        {
            if (!_p.TryGetValue(x, out var p))
            {
                _p[x] = x;
                return x;
            }

            if (p == x)
            {
                return x;
            }

            var r = Find(p);
            _p[x] = r;
            return r;
        }

        public void Union(string a, string b)
        {
            string ra = Find(a), rb = Find(b);
            if (ra != rb)
            {
                if (string.CompareOrdinal(ra, rb) < 0)
                {
                    _p[rb] = ra;
                }
                else
                {
                    _p[ra] = rb;
                }
            }
        }
    }
}
