using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;

namespace RecoPlus.Tests;

#pragma warning disable SA1402, SA1649
/// <summary>
/// Allocation of the 1.4.0 rows, kept as is as a reference: the 1.5.0 allocation by sections must give exactly the same
/// rows for the default sections (identity of the home screen after the update, <see cref="LegacyAllocationTests"/>).
/// The tests written with the options from before use it too (implicit conversion).
/// </summary>
public sealed class LegacyRowOptions
{
    /// <summary>Titles per row.</summary>
    public int Size { get; set; } = 20;

    /// <summary>« Films pour toi ».</summary>
    public bool Movies { get; set; }

    /// <summary>« Séries pour toi ».</summary>
    public bool Series { get; set; }

    /// <summary>« New for you » row of 1.4.0 (« Recently added for you » since 1.8.0).</summary>
    public bool New { get; set; }

    /// <summary>« New titles »: arrived in the last this many days.</summary>
    public int NewDays { get; set; } = 30;

    /// <summary>« Because you liked … » rows (0 to 3).</summary>
    public int Because { get; set; }

    /// <summary>Saga rule in each row (one part per saga, the first not yet watched).</summary>
    public bool Saga { get; set; } = true;

    /// <summary>Beyond this size, a collection is a thematic grouping (see EngineSettings.SagaMax).</summary>
    public int SagaMax { get; set; } = 12;

    /// <summary>
    /// Rows drawn from a TMDb list (« Tendances », « Populaires », « Sorties », « AVenir »): the list's library titles, in the
    /// row's order for this account (Trending.Order). Missing row = no row.
    /// </summary>
    public Dictionary<string, IReadOnlyList<string>> Lists { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Kinds of titles per row (« PourToi », « Tendances », « Populaires », « Sorties », « AVenir », « Nouveautes », « ParceQue »);
    /// missing = films and series together. KindFilter.Split: two rows, suffixes « Films » and « Series ».
    /// </summary>
    public Dictionary<string, KindFilter> Kinds { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Repeats between rows: a title already shown in a row may come back in another if it is within this share of that
    /// row's best titles, by its own question (likeness to the liked title, place in the list, taste…), never in the row
    /// right above. 0 = no title in two rows.
    /// </summary>
    public double RepeatShare { get; set; }

    /// <summary>Repeats between rows: most rows in which one title appears (1 = no repeat).</summary>
    public int RepeatMax { get; set; } = 1;

    /// <summary>Rows Home Screen Sections shows to the account (full identifiers); null = all.</summary>
    public HashSet<string>? Shown { get; set; }

    /// <summary>
    /// Priority order of the sections (base rows, preset and custom); null or incomplete: repaired by
    /// SectionOrder.Effective (by default, the one from before 1.4.0, custom sections before the rest).
    /// </summary>
    public List<string>? Order { get; set; }

    /// <summary>
    /// Titles watched very long ago that may come back in the lists of the moment (setting « watched long ago »): accepted
    /// in the list rows and the sections that read a list, although they are no longer candidates.
    /// </summary>
    public HashSet<string> Revivable { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Custom sections (set by Kinds like the others for their kinds).</summary>
    public List<SectionSpec> Custom { get; set; } = new();

    /// <summary>Kinds setting of a base row (« ParceQue2 » → that of « ParceQue »).</summary>
    public KindFilter KindSetting(string baseRow)
    {
        var b = baseRow.StartsWith(HomeRows.ParceQue, StringComparison.Ordinal) ? HomeRows.ParceQue : baseRow;
        return Kinds.TryGetValue(b, out var k) ? k : (b == HomeRows.Suite ? KindFilter.Split : KindFilter.Both);
    }

    /// <summary>Kinds of titles actually allowed in a row (« TendancesFilms »: films; « Films »: films).</summary>
    public KindFilter KindOf(string row)
    {
        var (b, sfx) = HomeRows.SplitOf(row);
        return sfx ?? (KindSetting(b) == KindFilter.Split ? KindFilter.Both : KindSetting(b));
    }

    /// <summary>Copy (lists and kinds are shared, to replace and not to modify).</summary>
    public LegacyRowOptions Clone() => (LegacyRowOptions)MemberwiseClone();

    /// <summary>Same rows with the 1.5.0 sections (default sections, in the repaired priority order).</summary>
    public RowOptions ToNew()
    {
        var specs = new List<SectionSpec>();
        SectionSpec Spec(string id, SectionSource src, KindFilter kind, IReadOnlyList<string>? list = null, bool pins = false, bool anchored = false,
            double top = 1, int min = 0) => new()
        {
            Id = id, Source = src, Kind = kind, List = list ?? Array.Empty<string>(), Pins = pins, Anchored = anchored, NewDays = NewDays,
            NewTopShare = top, MinTitles = min, RepeatShare = RepeatShare, Saga = Saga, Revivable = Revivable,
        };
        foreach (var b in SectionOrder.Effective(Order, SectionOrder.LegacyRows, Custom.Select(c => c.Id).ToList()))
        {
            switch (b)
            {
                case HomeRows.PourToi: specs.Add(Spec(b, SectionSource.Ranking, KindSetting(b), pins: true)); break;
                case HomeRows.Tendances or HomeRows.Populaires or HomeRows.Sorties or HomeRows.AVenir:
                    if (Lists.TryGetValue(b, out var l))
                    {
                        specs.Add(Spec(b, SectionSource.List, KindSetting(b), l));
                    }

                    break;
                case HomeRows.Nouveautes:
                    if (New)
                    {
                        specs.Add(Spec(b, SectionSource.New, KindSetting(b), top: HomeRows140.NewTopShare, min: 4));
                    }

                    break;
                case HomeRows.ParceQue:
                    for (int i = 1; i <= Math.Clamp(Because, 0, 3); i++)
                    {
                        specs.Add(Spec(HomeRows.ParceQue + i, SectionSource.Ranking, KindSetting(HomeRows.ParceQue), anchored: true, min: HomeRows.MinBecause));
                    }

                    break;
                case HomeRows.Suite:
                    if (Movies || Series)
                    {
                        specs.Add(Spec(b, SectionSource.Ranking, KindSetting(b)));
                    }

                    break;
                default:
                    var c = Custom.First(x => x.Id == b);
                    specs.Add(new SectionSpec
                    {
                        Id = c.Id, Source = c.Source, List = c.List, NewDays = c.NewDays, Accept = c.Accept, OrderBy = c.OrderBy, Size = c.Size, Seed = c.Seed,
                        Kind = Kinds.TryGetValue(c.Id, out var ck) ? ck : KindFilter.Both, RepeatShare = RepeatShare, Saga = Saga, Revivable = Revivable,
                    });
                    break;
            }
        }

        // a single half of the rest of the ranking asked: the other is not shown
        var shown = Shown;
        if ((Movies || Series) && !(Movies && Series))
        {
            shown = (shown ?? specs.SelectMany(s => HomeRows.Expand(s.Id, s.Kind)).ToHashSet(StringComparer.Ordinal))
                .Where(x => x != (Movies ? HomeRows.Series : HomeRows.Films)).ToHashSet(StringComparer.Ordinal);
        }

        // the saga rule, one for every row then, is now each section's
        // so is the « watched long ago » setting
        return new RowOptions { Size = Size, SagaMax = SagaMax, RepeatMax = RepeatMax, Shown = shown, Sections = specs };
    }

    /// <summary>The tests written with the options from before pass as they are.</summary>
    public static implicit operator RowOptions(LegacyRowOptions o) => o.ToNew();
}

/// <summary>1.4.0 allocation (reference copy).</summary>
public static class HomeRows140
{
    /// <summary>Share of the top of the ranking for the 1.4.0 new titles.</summary>
    public const double NewTopShare = 0.25;

    /// <summary>Shares the titles among the rows, one section after the other in priority order, without duplicates.</summary>
    /// <param name="ctx">Computation context.</param>
    /// <param name="vec">Content vectors.</param>
    /// <param name="user">Account.</param>
    /// <param name="pourToi">« For you » as it will be shown (requests first, then the presented list).</param>
    /// <param name="ordered">Presentation order of the library titles (presented list then the rest by score).</param>
    /// <param name="sc">Score of each candidate.</param>
    /// <param name="o">Rows asked.</param>
    /// <param name="fit">
    /// Titles outside the library: called for each row, even without a library title (identifier, liked title of the
    /// « Because … » rows, its library titles within its size), returns how many of these titles stay (the first ones);
    /// a negative value or one ≥ the number received changes nothing. The titles that leave become free again for the next
    /// rows; a few stay in reserve at the end of the row, without being held there (display fallback).
    /// </param>
    public static HomeRows.Result Allocate(Context ctx, IReadOnlyDictionary<string, SparseVector> vec, string user, IReadOnlyList<string> pourToi,
        IReadOnlyList<string> ordered, IReadOnlyDictionary<string, double> sc, LegacyRowOptions o, Func<string, string?, IReadOnlyList<string>, int>? fit = null)
    {
        var T = ctx.Ds.Titles;
        int size = Math.Clamp(o.Size, 5, 60);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var rows = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var anchors = new Dictionary<string, string>(StringComparer.Ordinal);
        var anchorIds = new Dictionary<string, string>(StringComparer.Ordinal);

        // repeats: rows where each title already appears; a title already taken comes back in a row if it is among its
        // `strong` first (in the row's own order, titles already taken included), never in the row right above
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        int maxRows = Math.Clamp(o.RepeatMax, 1, 10);
        int strong = maxRows > 1 ? (int)Math.Round(size * Math.Clamp(o.RepeatShare, 0.0, 1.0), MidpointRounding.AwayFromZero) : 0;
        IReadOnlyCollection<string> above = Array.Empty<string>();
        IReadOnlyCollection<string> forbid = Array.Empty<string>();   // never repeated in the current row

        List<string> Take(IEnumerable<string> src, int n, int visible, HashSet<string> repeats)
        {
            var l = new List<string>();
            int pos = 0;
            foreach (var id in src)
            {
                if (l.Count >= n)
                {
                    break;
                }

                if (used.Add(id))
                {
                    l.Add(id);
                }
                else if (pos < strong && l.Count < visible && seen.GetValueOrDefault(id) < maxRows && !above.Contains(id) && !forbid.Contains(id) && !l.Contains(id))
                {
                    l.Add(id);
                    repeats.Add(id);
                }

                pos++;
            }

            return l;
        }

        // a row: its titles (own size of a custom section, otherwise the rows' size)
        List<string> Row(string id, string? anchor, IEnumerable<string> src, int rowSize = 0)
        {
            int rs = rowSize > 0 ? Math.Clamp(rowSize, 5, 60) : size;
            var repeats = new HashSet<string>(StringComparer.Ordinal);
            var l = Take(src, rs + HomeRows.Spare, rs, repeats);
            // also a row without a library title: « Upcoming » lives almost only outside the library, so does a list of the
            // moment whose library titles the account already watched (without this call, they stayed empty)
            if (fit is not null)
            {
                var shown = l.Take(rs).ToList();
                int k = fit(id, anchor, shown);
                if (k >= 0 && k < shown.Count)
                {
                    foreach (var x in l.Skip(k).Where(x => !repeats.Contains(x)))
                    {
                        used.Remove(x);
                    }

                    l = l.Take(k).Concat(l.Skip(k).Where(x => !repeats.Contains(x)).Take(HomeRows.Spare)).ToList();
                }
            }

            if (repeats.Count > 0)
            {
                l = HomeRows.Interleave(l, repeats);
            }

            foreach (var x in l)
            {
                seen[x] = seen.GetValueOrDefault(x) + 1;
            }

            if (l.Count > 0)
            {
                above = l;
            }

            return l;
        }

        // saga rule of a row: a single part per saga, and never a part with an earlier one not yet watched — the first
        // unwatched part replaces it if it is free and goes in the row (substitute), otherwise the title is set aside; a sequel
        // whose beginning is missing from the library goes after the rest
        var candidates = new HashSet<string>(ordered, StringComparer.Ordinal);
        IEnumerable<string> Sagaed(IEnumerable<string> src, Func<string, bool>? substitute)
        {
            if (!o.Saga)
            {
                foreach (var id in src)
                {
                    yield return id;
                }

                yield break;
            }

            var sagas = new HashSet<string>(StringComparer.Ordinal);
            var later = new List<string>();
            foreach (var id in src)
            {
                if (Sagas.IsOrphanSequel(ctx.Ds, id))
                {
                    later.Add(id);
                    continue;
                }

                if (Recommender.Franchise(ctx.Ds, id) is { } f && Sagas.IsSaga(ctx.Ds, f, o.SagaMax))
                {
                    if (sagas.Contains(f.Id))
                    {
                        continue;
                    }

                    string? first = null;
                    foreach (var p in ctx.Ds.Collections[f.Id])
                    {
                        if (candidates.Contains(p) && (first is null || Sagas.Order(T[p], T[first]) < 0))
                        {
                            first = p;
                        }
                    }

                    if (first is not null && first != id)
                    {
                        // part further on: replaced by the first unwatched one if it can go here, set aside otherwise (the first one may
                        // still come lower in the row)
                        if (substitute is not null && !used.Contains(first) && substitute(first))
                        {
                            sagas.Add(f.Id);
                            yield return first;
                        }

                        continue;
                    }

                    sagas.Add(f.Id);
                }

                yield return id;
            }

            foreach (var id in later)
            {
                yield return id;
            }
        }

        bool Kind(KindFilter k, string id) => T.TryGetValue(id, out var t) && Trending.Allows(k, t.Kind);
        bool Visible(string id) => o.Shown is null || o.Shown.Contains(id);

        // a base row gives one row, or two (films, series) if it is split; src(kind) = its possible titles
        void Emit(string baseRow, string? anchor, Func<KindFilter, IEnumerable<string>> src, bool always = false, int rowSize = 0)
        {
            foreach (var id in HomeRows.Expand(baseRow, o.KindSetting(baseRow)))
            {
                if (always || Visible(id))
                {
                    rows[id] = Row(id, anchor, src(o.KindOf(id)), rowSize);
                }
            }
        }

        // « For you »: what HSS will show, reserves included (no row repeats them). Not shown to the account (HSS, row off):
        // nothing held, the rest of the ranking starts at its first title (before 1.4.0, its titles stayed held: hiding « For
        // you » made the account's best titles disappear from the home screen)
        void DoPourToi() => Emit(HomeRows.PourToi, null, k => pourToi.Where(id => Kind(k, id)));

        // rows of the TMDb lists (trending, popular, new releases, upcoming): by default right after « For you », to keep their
        // identity
        void DoList(string lr)
        {
            if (o.Lists.TryGetValue(lr, out var list))
            {
                Emit(lr, null, k => Sagaed(list.Where(id => (candidates.Contains(id) || o.Revivable.Contains(id)) && Kind(k, id)), id => Kind(k, id)));
            }
        }

        void DoNew()
        {
            if (!o.New)
            {
                return;
            }

            double cut = ctx.Now - (Math.Clamp(o.NewDays, 1, 365) * Core.Day);
            var desc = sc.Values.OrderByDescending(v => v).ToList();
            double bar = desc.Count > 0 ? desc[Math.Min(desc.Count - 1, (int)(NewTopShare * desc.Count))] : double.NegativeInfinity;
            foreach (var id in HomeRows.Expand(HomeRows.Nouveautes, o.KindSetting(HomeRows.Nouveautes)).Where(Visible))
            {
                var k = o.KindOf(id);
                var fresh = ordered.Where(x => Kind(k, x) && (T[x].Added ?? 0) >= cut && sc.GetValueOrDefault(x, double.NegativeInfinity) >= bar).ToList();
                var freshRow = Sagaed(fresh, null).ToList();
                rows[id] = freshRow.Count(x => !used.Contains(x)) >= 4 ? Row(id, null, freshRow) : new List<string>();
            }
        }

        void DoBecause()
        {
            int nb = Math.Clamp(o.Because, 0, 3);
            if (nb <= 0)
            {
                return;
            }

            double min = sc.Count > 0 ? sc.Values.Min() : 0, span = sc.Count > 0 ? sc.Values.Max() - min : 0;
            var sig = ctx.Sig.TryGetValue(user, out var su) ? su : new Dictionary<string, double>();
            var hist = ctx.Hist.TryGetValue(user, out var hu) ? hu : new Dictionary<string, Interaction>();
            var sagas = new HashSet<string>(StringComparer.Ordinal);
            var kb = o.KindSetting(HomeRows.ParceQue) == KindFilter.Split ? KindFilter.Both : o.KindSetting(HomeRows.ParceQue);
            int k = 0;
            // starting point: a title really watched (not only marked favorite, liked or requested)
            foreach (var (a, _) in sig.Where(e => e.Value > 0 && T.TryGetValue(e.Key, out var t) && !t.External && vec.ContainsKey(e.Key)
                                                   && hist.TryGetValue(e.Key, out var ax) && HomeRows.Watched(ax, t))
                         .OrderByDescending(e => e.Value).ThenBy(e => e.Key, StringComparer.Ordinal).Take(HomeRows.AnchorCandidates))
            {
                if (k >= nb)
                {
                    break;
                }

                var fr = Recommender.Franchise(ctx.Ds, a);
                if (fr is { } f && sagas.Contains(f.Id))
                {
                    continue; // a single starting title per saga
                }

                var av = vec[a];
                var free = ordered.Where(id => id != a && Kind(kb, id))     // never the liked title in its own row
                    .Select(id => (Id: id, Sim: av.Dot(vec[id]))).ToList();
                double best = free.Where(x => !used.Contains(x.Id)).Select(x => x.Sim).DefaultIfEmpty(0).Max();
                double floor = Math.Max(HomeRows.MinSimilarity, HomeRows.RelativeSimilarity * best);
                var near = Sagaed(free
                    .Where(x => x.Sim >= floor)
                    .OrderByDescending(x => (0.7 * x.Sim) + (0.3 * (span > 0 ? (sc[x.Id] - min) / span : 0)))
                    .ThenBy(x => x.Id, StringComparer.Ordinal)
                    .Select(x => x.Id), null).ToList();
                // titles the row would show: free, or repeated (among its first, not in the row above)
                if (near.Where((x, i) => !used.Contains(x) || (i < strong && seen.GetValueOrDefault(x) < maxRows && !above.Contains(x))).Count() < HomeRows.MinBecause)
                {
                    continue;
                }

                k++;
                if (fr is { } f2)
                {
                    sagas.Add(f2.Id); // the saga is taken only if the row exists: another part can serve otherwise
                }

                Emit(HomeRows.ParceQue + k, a, kk => near.Where(id => Kind(kk, id)), always: true);
                foreach (var id in HomeRows.Expand(HomeRows.ParceQue + k, o.KindSetting(HomeRows.ParceQue)))
                {
                    anchors[id] = T[a].Name;
                    anchorIds[id] = a;
                }
            }

            for (int i = k + 1; i <= nb; i++)
            {
                foreach (var id in HomeRows.Expand(HomeRows.ParceQue + i, o.KindSetting(HomeRows.ParceQue)))
                {
                    rows[id] = new List<string>();
                }
            }
        }

        // rest of the ranking: « HomeRows.Films » and « Series » (split), a single kind, or both joined. It is the continuation
        // of « For you »: its best titles are those of « For you », which it therefore never repeats
        void DoSuite()
        {
            forbid = HomeRows.Expand(HomeRows.PourToi, o.KindSetting(HomeRows.PourToi)).SelectMany(r => rows.GetValueOrDefault(r) ?? new List<string>()).ToHashSet(StringComparer.Ordinal);
            foreach (var id in HomeRows.Expand(HomeRows.Suite, o.KindSetting(HomeRows.Suite)).Where(Visible))
            {
                if (id == HomeRows.Films ? o.Movies : id == HomeRows.Series ? o.Series : o.Movies || o.Series)
                {
                    var k = o.KindOf(id);
                    rows[id] = Row(id, null, Sagaed(ordered.Where(x => Kind(k, x)), x => Kind(k, x)));
                }
            }

            forbid = Array.Empty<string>();
        }

        // custom section: its source, its filters, its order, its size; saga rule like the other rows
        void DoCustom(SectionSpec c)
        {
            if (!HomeRows.Expand(c.Id, o.KindSetting(c.Id)).Any(Visible))
            {
                return;   // none of its forms shown to this account: nothing to filter or sort
            }

            IEnumerable<string> pool = c.Source switch
            {
                SectionSource.List => c.List.Where(id => candidates.Contains(id) || o.Revivable.Contains(id)),
                SectionSource.New => ordered.Where(x => (T[x].Added ?? 0) >= ctx.Now - (Math.Clamp(c.NewDays, 1, 3650) * Core.Day)),
                _ => ordered,
            };
            if (c.Accept is { } accept)
            {
                pool = pool.Where(accept);
            }

            var list = pool.ToList();
            list = c.OrderBy switch
            {
                SectionOrderBy.Added => list.OrderByDescending(x => T[x].Added ?? double.MinValue).ThenBy(x => x, StringComparer.Ordinal).ToList(),
                SectionOrderBy.Released => list.OrderByDescending(x => T[x].Released ?? (T[x].Year is int y ? (y - 1970) * 365.25 * Core.Day : double.MinValue))
                    .ThenBy(x => x, StringComparer.Ordinal).ToList(),
                SectionOrderBy.Rating => list.OrderByDescending(x => T[x].Community ?? double.MinValue).ThenBy(x => x, StringComparer.Ordinal).ToList(),
                SectionOrderBy.Random => list.OrderByDescending(x => Exploration.Gumbel(c.Seed + "|" + c.Id + "|" + x)).ThenBy(x => x, StringComparer.Ordinal).ToList(),
                _ => list,
            };
            Emit(c.Id, null, k => Sagaed(list.Where(id => Kind(k, id)), c.Source == SectionSource.New ? null : id => Kind(k, id)), rowSize: c.Size);
        }

        // in priority order (by default: « For you », lists of the moment, new titles, « Because », custom sections, rest of
        // the ranking): each section takes its titles from those the previous ones left
        var customs = o.Custom.ToDictionary(c => c.Id, StringComparer.Ordinal);
        foreach (var b in SectionOrder.Effective(o.Order, SectionOrder.LegacyRows, o.Custom.Select(c => c.Id).ToList()))
        {
            switch (b)
            {
                case HomeRows.PourToi: DoPourToi(); break;
                case HomeRows.Tendances or HomeRows.Populaires or HomeRows.Sorties or HomeRows.AVenir: DoList(b); break;
                case HomeRows.Nouveautes: DoNew(); break;
                case HomeRows.ParceQue: DoBecause(); break;
                case HomeRows.Suite: DoSuite(); break;
                default:
                    if (customs.TryGetValue(b, out var c))
                    {
                        DoCustom(c);
                    }

                    break;
            }
        }

        return new HomeRows.Result(rows, anchors) { AnchorIds = anchorIds };
    }

}
#pragma warning restore SA1402, SA1649
