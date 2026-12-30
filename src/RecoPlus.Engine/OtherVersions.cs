using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace RecoPlus.Engine;

/// <summary>
/// Another version of a title already watched (remake, reboot, new adaptation: a series of 2008 made again in 2024): the
/// same title, normalized, another year, not of the same saga (a sequel is the saga rule's), and a sign that it is the
/// same work: a writer or a creator in common, or the TMDb keyword « remake » or « reboot ». That keyword also accepts a
/// title that only begins with the other one (« Spice and Wolf: merchant meets the wise wolf ») and another original
/// language (an American remake of a Korean film). Two films that only share a name (« Crash », 1996 and 2004) are not one.
/// </summary>
public static class OtherVersions
{
    // longest title prefix looked up, in words (a title is a handful of words: bounded work per title)
    private const int MaxWords = 8;

    /// <summary>
    /// Each candidate that is another version of a watched title, with that title (the first by identifier on a tie).
    /// </summary>
    /// <param name="titles">Titles by identifier.</param>
    /// <param name="watched">Titles the account watched.</param>
    /// <param name="candidates">Titles that may be offered.</param>
    public static Dictionary<string, string> Of(IReadOnlyDictionary<string, Title> titles, IEnumerable<string> watched, IEnumerable<string> candidates)
    {
        // watched titles by their normalized title and by each shorter prefix of it (in words)
        var full = new Dictionary<string, List<Title>>(StringComparer.Ordinal);
        var prefixes = new Dictionary<string, List<Title>>(StringComparer.Ordinal);
        foreach (var id in watched.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
        {
            if (!titles.TryGetValue(id, out var w) || Normalize(w.Name) is not { Length: > 0 } n)
            {
                continue;
            }

            Add(full, n, w);
            foreach (var p in Prefixes(n))
            {
                Add(prefixes, p, w);
            }
        }

        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in candidates.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
        {
            if (!titles.TryGetValue(id, out var c) || Normalize(c.Name) is not { Length: > 0 } n)
            {
                continue;
            }

            bool remake = Remake(c);
            var near = full.GetValueOrDefault(n) ?? new List<Title>();
            if (remake)
            {
                // the title only begins with the other one, either way
                near = near.Concat(prefixes.GetValueOrDefault(n) ?? new List<Title>())
                    .Concat(Prefixes(n).SelectMany(p => full.GetValueOrDefault(p) ?? new List<Title>())).ToList();
            }

            if (near.Where(w => Same(c, w, remake)).OrderBy(w => w.Id, StringComparer.Ordinal).FirstOrDefault() is { } match)
            {
                found[id] = match.Id;
            }
        }

        return found;
    }

    /// <summary>A title compared: lowercase, without accents nor punctuation, « × » as x, without a year in the end (« Dune (2021) »).</summary>
    public static string Normalize(string? name)
    {
        var sb = new StringBuilder();
        foreach (var ch in (name ?? string.Empty).Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            // « × » stands for an x in titles (« Hunter × Hunter »)
            sb.Append(ch == '×' ? 'x' : char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ');
        }

        var words = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count > 1 && words[^1].Length == 4 && words[^1].All(char.IsAsciiDigit))
        {
            words.RemoveAt(words.Count - 1);
        }

        return string.Join(' ', words);
    }

    // same work: another year, not of the same saga, a writer or creator in common or the keyword; another original
    // language only with the keyword
    private static bool Same(Title c, Title w, bool remake)
        => c.Id != w.Id && c.Year is int cy && w.Year is int wy && cy != wy && !c.Collections.Intersect(w.Collections, StringComparer.Ordinal).Any()
           && (remake || (string.Equals(c.Language, w.Language, StringComparison.OrdinalIgnoreCase) && Authors(c).Overlaps(Authors(w))));

    // the TMDb keyword « remake » or « reboot » (also « anime remake », « tv reboot »)
    private static bool Remake(Title t) => t.Tags.Any(RemakeTag);

    /// <summary>The tag says the title is a remake or a reboot.</summary>
    public static bool RemakeTag(string tag) => Normalize(tag).Split(' ') is var w && w.Length > 0 && w[^1] is "remake" or "reboot";

    private static HashSet<string> Authors(Title t)
        => new[] { "Writer", "Creator" }.SelectMany(r => t.People.GetValueOrDefault(r) ?? Array.Empty<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // the shorter prefixes of a normalized title, in words: at least two (a single word, « It », would catch « It Follows »),
    // at most MaxWords
    private static IEnumerable<string> Prefixes(string n)
    {
        var words = n.Split(' ');
        for (int k = 2; k < Math.Min(words.Length, MaxWords + 1); k++)
        {
            yield return string.Join(' ', words, 0, k);
        }
    }

    private static void Add(Dictionary<string, List<Title>> index, string key, Title t)
    {
        if (!index.TryGetValue(key, out var l))
        {
            index[key] = l = new List<Title>();
        }

        l.Add(t);
    }
}
