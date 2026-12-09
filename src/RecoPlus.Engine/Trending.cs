using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>Kinds of titles of a home row.</summary>
public enum KindFilter
{
    /// <summary>Films et séries.</summary>
    Both,

    /// <summary>Films seulement.</summary>
    Movies,

    /// <summary>Séries seulement.</summary>
    Series,

    /// <summary>Films et séries, en deux rangées séparées.</summary>
    Split
}

/// <summary>
/// TMDb trending of the moment (TMDb « trending » lists, read through Seerr): intensity of each title, and order of an
/// account's « Trending » row. Pure functions.
/// </summary>
public static class Trending
{
    /// <summary>The title fits the requested kind.</summary>
    public static bool Allows(KindFilter k, TitleKind kind) => k switch
    {
        KindFilter.Movies => kind == TitleKind.Movie,
        KindFilter.Series => kind == TitleKind.Series,
        _ => true,
    };

    /// <summary>
    /// Intensity of each title of the trending lists (each list in TMDb's order): 1 / √(1 + place), the place counted in its
    /// list (films and series each have their first). A title present in two lists keeps the strongest. Continuous decay:
    /// the 1st is worth 1, the 4th 0.5, the 25th 0.2.
    /// </summary>
    public static Dictionary<string, double> Scores(params IReadOnlyList<string>[] lists)
    {
        var res = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var l in lists)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int place = 0;
            foreach (var id in l)
            {
                if (!seen.Add(id))
                {
                    continue;
                }

                double v = 1.0 / Math.Sqrt(1.0 + place++);
                if (!res.TryGetValue(id, out var cur) || v > cur)
                {
                    res[id] = v;
                }
            }
        }

        return res;
    }

    /// <summary>
    /// Daily renewal of a list of the moment: a title's order key (TMDb place blended with taste, ≥ 0) goes to logarithm and
    /// gets a Gumbel draw specific to the title and the seed (account, day, row), multiplied by
    /// <paramref name="rotation"/>. Amounts to drawing the list each day title by title with a probability proportional to
    /// key^(1/rotation): the first stay the most frequent, those at the back come through now and then; same day, same
    /// list. 0 = the key as is (fixed order).
    /// </summary>
    public static double Daily(double key, double rotation, string seed)
        => rotation > 0 && double.IsFinite(rotation) ? Math.Log(Math.Max(key, 1e-6)) + (Math.Min(rotation, 1.0) * Exploration.Gumbel(seed)) : key;

    /// <summary>
    /// Order of the « Trending » row for an account: a blend of trend and the account's taste, both brought to 0..1 among
    /// the row's titles. <paramref name="tasteShare"/> = 0: TMDb's order; 1: taste only (among the trending titles). On a
    /// tie, the strongest trend, then the identifier (stable order).
    /// </summary>
    /// <param name="ids">Trending titles that can be offered to the account.</param>
    /// <param name="trend">Intensity of each title (<see cref="Scores"/>).</param>
    /// <param name="taste">The account's score for each title (missing = the lowest).</param>
    /// <param name="tasteShare">Share of taste, 0..1.</param>
    /// <param name="rotation">Daily renewal (<see cref="Daily"/>); 0 = fixed order.</param>
    /// <param name="seed">Seed of the draw (account, day, row).</param>
    public static List<string> Order(IEnumerable<string> ids, IReadOnlyDictionary<string, double> trend,
        IReadOnlyDictionary<string, double> taste, double tasteShare, double rotation = 0, string seed = "")
    {
        var l = ids.Distinct(StringComparer.Ordinal).ToList();
        double a = double.IsFinite(tasteShare) ? Math.Clamp(tasteShare, 0.0, 1.0) : 0.0;
        var tv = l.Select(id => taste.TryGetValue(id, out var v) && double.IsFinite(v) ? v : double.NaN).ToList();
        var known = tv.Where(double.IsFinite).ToList();
        double lo = known.Count > 0 ? known.Min() : 0, span = known.Count > 0 ? known.Max() - lo : 0;
        double Norm(double v) => double.IsNaN(v) ? 0.0 : span > 0 ? (v - lo) / span : 1.0;
        return l.Select((id, i) => (Id: id, Tr: trend.GetValueOrDefault(id), Key: Daily(((1.0 - a) * trend.GetValueOrDefault(id)) + (a * Norm(tv[i])), rotation, seed + "|" + id)))
            .OrderByDescending(x => x.Key).ThenByDescending(x => x.Tr).ThenBy(x => x.Id, StringComparer.Ordinal)
            .Select(x => x.Id).ToList();
    }
}

/// <summary>
/// An account's home (ordered list of Home Screen Sections sections) when a row is split in two (films, series) or
/// joined: the new form takes the old one's place. Pure function.
/// </summary>
public static class SplitLayout
{
    /// <summary>
    /// Brings <paramref name="sections"/> in line with the setting of <paramref name="baseRow"/>:
    /// <list type="bullet">
    /// <item>the account shows no form of the row: nothing changes (it did not want it);</item>
    /// <item>it shows only current forms (for example a single half): nothing changes (the account's choice);</item>
    /// <item>it shows an outdated form alone: replaced, at its place, by the current form (one row or its two
    /// halves);</item>
    /// <item>it shows both: the outdated forms are removed.</item>
    /// </list>
    /// </summary>
    /// <returns>The list changed.</returns>
    public static bool Apply(List<string> sections, string prefix, string baseRow, KindFilter kind)
    {
        var all = HomeRows.Forms(baseRow).Select(x => prefix + x).ToHashSet(StringComparer.Ordinal);
        var want = HomeRows.Expand(baseRow, kind).Select(x => prefix + x).ToList();
        bool Stale(string s) => all.Contains(s) && !want.Contains(s, StringComparer.Ordinal);
        if (!sections.Any(Stale))
        {
            return false;
        }

        if (sections.Any(s => want.Contains(s, StringComparer.Ordinal)))
        {
            sections.RemoveAll(Stale);
            return true;
        }

        int at = sections.FindIndex(Stale);
        sections.RemoveAll(Stale);
        sections.InsertRange(at, want);
        return true;
    }

    /// <summary>
    /// Same alignment for a table of settings per section (the administrator's in Home Screen Sections): outdated forms are
    /// removed; each wanted form that is missing is created on the model of the first outdated form (order, display,
    /// rights), at its place. Nothing to do if no outdated form is there.
    /// </summary>
    /// <param name="ids">Identifiers of the settings, in table order.</param>
    /// <returns>Identifiers to remove; identifiers to create, with the one to copy the settings from.</returns>
    public static (List<string> Remove, List<(string Id, string From)> Add) Replace(IReadOnlyList<string> ids, string prefix, string baseRow, KindFilter kind)
    {
        var all = HomeRows.Forms(baseRow).Select(x => prefix + x).ToHashSet(StringComparer.Ordinal);
        var want = HomeRows.Expand(baseRow, kind).Select(x => prefix + x).ToList();
        var stale = ids.Where(s => all.Contains(s) && !want.Contains(s, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
        if (stale.Count == 0)
        {
            return (new List<string>(), new List<(string, string)>());
        }

        return (stale, want.Where(w => !ids.Contains(w, StringComparer.Ordinal)).Select(w => (w, stale[0])).ToList());
    }
}

/// <summary>
/// Reco+ rows added to the Home Screen Sections table after an account saved its own choice of sections: HSS never
/// offered them to it, they are not checked for it, it never sees them (issue #80).
/// Reco+ remembers, per account, the rows already offered (base rows: the halves of a split row count as it); an active
/// row of the table never offered to that account is checked for it, once. Unchecked afterwards, it stays so.
/// Pure function.
/// </summary>
public static class OfferedRows
{
    /// <summary>
    /// Places (OrderIndex) of the Home Screen Sections table after entries are removed: a place no entry occupies any more
    /// is closed (the following ones move back one step), the table's other gaps stay as they are. Home Screen Sections 3.0
    /// serves no section any more when a gap follows place 0 (checked in its sources: only a gap after a place above 0 is
    /// recognized), and removing a section placed right after the first created one.
    /// </summary>
    /// <param name="remaining">Places of the kept entries, in table order.</param>
    /// <param name="removed">Places of the removed entries.</param>
    /// <returns>New places of the kept entries, in the same order.</returns>
    public static int[] CloseGaps(IReadOnlyList<int> remaining, IEnumerable<int> removed)
    {
        var res = remaining.ToArray();
        foreach (var k in removed.Distinct().OrderByDescending(x => x))
        {
            if (res.Contains(k))
            {
                continue;   // place still taken by another entry: nothing to close
            }

            for (int i = 0; i < res.Length; i++)
            {
                if (res[i] > k)
                {
                    res[i]--;
                }
            }
        }

        return res;
    }

    /// <summary>A row of the administrator's table: HSS identifier, active, editable by each account.</summary>
    public sealed record AdminRow(string Id, bool Enabled, bool AllowUserOverride);

    /// <summary>
    /// Sections to check for this account (in table order) and base rows now offered.
    /// </summary>
    /// <param name="enabled">Sections checked by the account (HSS identifiers).</param>
    /// <param name="table">The administrator's table.</param>
    /// <param name="offered">Base rows already offered to this account; null = nothing remembered (first time).</param>
    /// <param name="prefix">Prefix of the Reco+ sections (« RecoPlus »).</param>
    /// <param name="alive">Sections that exist: a deleted section is forgotten (created again, it counts as new); null = all.</param>
    public static (List<string> Add, HashSet<string> Offered) Apply(IReadOnlyCollection<string> enabled, IEnumerable<AdminRow> table,
        IReadOnlySet<string>? offered, string prefix, IReadOnlySet<string>? alive = null)
    {
        var before = (offered ?? new HashSet<string>()).Where(b => alive is null || alive.Contains(b)).ToHashSet(StringComparer.Ordinal);
        var now = new HashSet<string>(before, StringComparer.Ordinal);
        var add = new List<string>();
        var on = new HashSet<string>(enabled, StringComparer.Ordinal);
        foreach (var r in table)
        {
            if (!r.Id.StartsWith(prefix, StringComparison.Ordinal) || r.Id.Length == prefix.Length)
            {
                continue;
            }

            var b = HomeRows.SectionOf(r.Id[prefix.Length..]);
            // inactive in the table: not offered; imposed (no choice for the accounts): HSS decides by itself
            if (r.Enabled && r.AllowUserOverride && !on.Contains(r.Id) && !before.Contains(b))
            {
                add.Add(r.Id);
            }

            if (r.Enabled)
            {
                now.Add(b);
            }
        }

        return (add, now);
    }
}
