using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>Home rows requested for an account: its sections, in priority order.</summary>
public sealed class RowOptions
{
    /// <summary>Titles per row (default size of a section).</summary>
    public int Size { get; set; } = 20;

    /// <summary>Saga rule in each row (one part per saga, the first not yet watched).</summary>
    public bool Saga { get; set; } = true;

    /// <summary>Beyond this size, a collection is a thematic grouping (see EngineSettings.SagaMax).</summary>
    public int SagaMax { get; set; } = 12;

    /// <summary>Repeats between rows: most rows in which one title appears (1 = no repeat).</summary>
    public int RepeatMax { get; set; } = 1;

    /// <summary>Rows Home Screen Sections shows to the account (full identifiers); null = all.</summary>
    public HashSet<string>? Shown { get; set; }

    /// <summary>
    /// Titles watched very long ago that may come back in the lists of the moment (setting « watched long ago »): accepted
    /// in the sections that read a list, although they are no longer candidates.
    /// </summary>
    public HashSet<string> Revivable { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Active sections, in priority order: each takes its titles from those the previous ones left.</summary>
    public List<SectionSpec> Sections { get; set; } = new();

    /// <summary>
    /// Diversity applied in each section, after its filters (null = only that of the account's list, as before 1.7.0):
    /// (the section's free titles, relative strength, number to rank) → those titles ranked with diversity.
    /// </summary>
    public Func<IReadOnlyList<string>, double, int, List<string>>? Diversify { get; set; }

    /// <summary>Section of a base row, or null.</summary>
    public SectionSpec? Section(string baseRow) => Sections.FirstOrDefault(s => s.Id == baseRow);

    /// <summary>Kinds setting of a base row (unknown section: films and series).</summary>
    public KindFilter KindSetting(string baseRow) => Section(baseRow)?.Kind ?? KindFilter.Both;

    /// <summary>Kinds of titles actually allowed in a row (« TendancesFilms »: films; « Films »: films).</summary>
    public KindFilter KindOf(string row)
    {
        var (b, sfx) = HomeRows.SplitOf(row);
        return sfx ?? (KindSetting(b) == KindFilter.Split ? KindFilter.Both : KindSetting(b));
    }

    /// <summary>Copy (sections and lists are shared, to replace and not to modify).</summary>
    public RowOptions Clone() => (RowOptions)MemberwiseClone();
}

/// <summary>Content of a home row.</summary>
public enum RowSource
{
    /// <summary>Library titles only.</summary>
    Local,

    /// <summary>Titres hors bibliothèque (Seerr) seulement.</summary>
    Seerr,

    /// <summary>Both, mixed.</summary>
    Mix
}

/// <summary>How a row mixes the library and titles outside it.</summary>
public sealed class MixOptions
{
    /// <summary>Free (the engine's common ranking); otherwise at a fixed interval.</summary>
    public bool Free { get; set; }

    /// <summary>Fixed interval: one title outside the library every N cards.</summary>
    public int Every { get; set; } = 3;

    /// <summary>Free: minimum number of titles outside the library shown.</summary>
    public int MinFree { get; set; }

    /// <summary>Free: most titles outside the library placed on their own (0 = no limit).</summary>
    public int MaxFree { get; set; }

    /// <summary>Free: « discovery » places (the best rated that found no place).</summary>
    public int Discovery { get; set; }

    /// <summary>A section's way of mixing (bounded).</summary>
    public static MixOptions Of(HomeSection s) => new()
    {
        Free = s.MixMode == MixMode.Score,
        Every = Math.Clamp(s.MixEvery, 2, 20),
        MinFree = Math.Clamp(s.MinFree, 0, 20),
        MaxFree = Math.Clamp(s.MaxFree, 0, 60),
        Discovery = Math.Clamp(s.DiscoverySlots, 0, 10),
    };
}

/// <summary>
/// Shares an account's recommendations among its home sections, one after the other in priority order, without a title
/// appearing twice (unless a section allows a repeat). Each section has the same mechanics: its source (the account's
/// ranking, new titles, list of the moment), its filters, its order, its possible anchoring around a liked title, its
/// kinds (films, series, split). The other rows of the home screen (Jellyfin's or other plugins') are not
/// concerned.
/// </summary>
public static class HomeRows
{
    /// <summary>Identifiers of the preset sections (suffixes of the Home Screen Sections sections).</summary>
    public const string PourToi = "PourToi", Films = "Films", Series = "Series", Nouveautes = "Nouveautes", ParceQue = "ParceQue", Tendances = "Tendances",
        Populaires = "Populaires", Meilleurs = "Meilleurs", Sorties = "Sorties", AVenir = "AVenir";

    /// <summary>
    /// Rest of the ranking after the other rows. Split by default, its two halves keep their historical identifiers:
    /// « Films » and « Series »; joined, it is the « Suite » row (films and series).
    /// </summary>
    public const string Suite = "Suite";

    /// <summary>TMDb lists of the moment a section can read.</summary>
    public static readonly string[] ListRows = { Tendances, Populaires, Meilleurs, Sorties, AVenir };

    /// <summary>Sections created by default, in their priority order (historical identifiers, kept for Home Screen Sections).</summary>
    public static readonly string[] PresetIds = { PourToi, Tendances, Populaires, Meilleurs, Sorties, AVenir, Nouveautes, ParceQue + 1, ParceQue + 2, ParceQue + 3, Suite };

    /// <summary>Suffixes of the two rows of a split row (films, series).</summary>
    public const string MoviesSuffix = "Films", SeriesSuffix = "Series";

    /// <summary>
    /// Base row and kind imposed by the suffix: « TendancesFilms » → (« Tendances », films); « ParceQue2Series » →
    /// (« ParceQue2 », series); « Films » and « Series » stay themselves, of their kind; otherwise (row, null).
    /// </summary>
    public static (string Base, KindFilter? Kind) SplitOf(string row)
    {
        if (row == Films)
        {
            return (Suite, KindFilter.Movies);
        }

        if (row == Series)
        {
            return (Suite, KindFilter.Series);
        }

        if (row.Length > MoviesSuffix.Length && row.EndsWith(MoviesSuffix, StringComparison.Ordinal))
        {
            return (row[..^MoviesSuffix.Length], KindFilter.Movies);
        }

        if (row.Length > SeriesSuffix.Length && row.EndsWith(SeriesSuffix, StringComparison.Ordinal))
        {
            return (row[..^SeriesSuffix.Length], KindFilter.Series);
        }

        return (row, null);
    }

    /// <summary>Section of a row: « ParceQue2Films » → « ParceQue2 », « Films » → « Suite ».</summary>
    public static string SectionOf(string row) => SplitOf(row).Base;

    /// <summary>Row type, for summaries: « ParceQue2Films » → « ParceQue », « TendancesSeries » → « Tendances ».</summary>
    public static string KindOfRow(string row)
    {
        var b = SplitOf(row).Base;
        return b.StartsWith(ParceQue, StringComparison.Ordinal) ? ParceQue : b;
    }

    /// <summary>Identifiers of the rows a section produces according to its kinds setting.</summary>
    public static IEnumerable<string> Expand(string baseRow, KindFilter k) => baseRow == Suite
        ? k switch
        {
            KindFilter.Split => new[] { Films, Series },
            KindFilter.Movies => new[] { Films },
            KindFilter.Series => new[] { Series },
            _ => new[] { Suite },
        }
        : k == KindFilter.Split ? new[] { baseRow + MoviesSuffix, baseRow + SeriesSuffix } : new[] { baseRow };

    /// <summary>Every possible form of a section (joined, its halves), to recognize those of a home screen.</summary>
    public static IEnumerable<string> Forms(string baseRow)
        => Expand(baseRow, KindFilter.Split).Append(baseRow == Suite ? Suite : baseRow).Distinct(StringComparer.Ordinal);

    /// <summary>Reserve titles per row (access rights checked again on display).</summary>
    public const int Spare = 6;

    /// <summary>Absolute minimum likeness to the liked title of an anchored section (floor).</summary>
    public const double MinSimilarity = 0.05;

    /// <summary>
    /// Relative minimum likeness: share of the likeness of the closest neighbour still free. Likenesses depend on the
    /// library (number and detail of the metadata): a fixed threshold empties the rows of some and fills those of others
    /// with unrelated titles.
    /// </summary>
    public const double RelativeSimilarity = 0.4;

    /// <summary>Liked titles examined as starting points of the anchored sections (the strongest first).</summary>
    public const int AnchorCandidates = 40;

    /// <summary>Minimum titles of a preset « Because you liked … » section (otherwise, the next liked title).</summary>
    public const int MinBecause = 6;

    /// <summary>Result: titles per row, and liked title (name, identifier) of each anchored row.</summary>
    public sealed record Result(Dictionary<string, List<string>> Rows, Dictionary<string, string> Anchors)
    {
        /// <summary>Identifier of the liked title of each anchored row.</summary>
        public Dictionary<string, string> AnchorIds { get; init; } = new(StringComparer.Ordinal);
    }

    /// <summary>Weight of a blend rounded to the sliders' precision: 1 − 0.7 is exactly 0.3.</summary>
    public static double Complement(double share) => Math.Round(1.0 - Math.Clamp(share, 0, 1), 6);

    /// <summary>Shares the titles among the rows, one section after the other in priority order, without duplicates.</summary>
    /// <param name="ctx">Computation context.</param>
    /// <param name="vec">Content vectors.</param>
    /// <param name="user">Account.</param>
    /// <param name="pourToi">Presented list as it will be shown (pinned titles first, then the presented list).</param>
    /// <param name="ordered">Presentation order of the library titles (presented list then the rest by score).</param>
    /// <param name="sc">Score of each candidate.</param>
    /// <param name="o">The account's sections.</param>
    /// <param name="fit">
    /// Titles outside the library: called for each row, even without a library title (identifier, liked title of an
    /// anchored row, its library titles within its size), returns how many of these titles stay (the first ones); a
    /// negative value or one ≥ the number received changes nothing. The titles that leave become free again for the next
    /// rows; a few stay in reserve at the end of the row, without being held there.
    /// </param>
    public static Result Allocate(Context ctx, IReadOnlyDictionary<string, SparseVector> vec, string user, IReadOnlyList<string> pourToi,
        IReadOnlyList<string> ordered, IReadOnlyDictionary<string, double> sc, RowOptions o, Func<string, string?, IReadOnlyList<string>, int>? fit = null)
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
        IReadOnlyCollection<string> above = Array.Empty<string>();
        IReadOnlyCollection<string> forbid = Array.Empty<string>();   // never repeated in the current row

        int RowSize(SectionSpec s) => s.Size > 0 ? Math.Clamp(s.Size, 5, 60) : size;
        int Strong(SectionSpec s) => maxRows > 1 ? (int)Math.Round(RowSize(s) * Math.Clamp(s.RepeatShare, 0.0, 1.0), MidpointRounding.AwayFromZero) : 0;

        List<string> Take(IEnumerable<string> src, int n, int visible, int strong, HashSet<string> repeats)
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

        // a row: its titles, within the size of its section
        List<string> Row(string id, string? anchor, IEnumerable<string> src, SectionSpec s)
        {
            int rs = RowSize(s);
            var repeats = new HashSet<string>(StringComparer.Ordinal);
            var l = Take(src, rs + Spare, rs, Strong(s), repeats);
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

                    l = l.Take(k).Concat(l.Skip(k).Where(x => !repeats.Contains(x)).Take(Spare)).ToList();
                }
            }

            if (repeats.Count > 0)
            {
                l = Interleave(l, repeats);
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

        // saga rule of a row: a single part per saga, and never a part with an earlier one not yet watched — the first unwatched
        // part replaces it if it is free and goes in the row (substitute), otherwise the title is set aside; a sequel whose
        // beginning is missing from the library goes after the rest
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
                        // part further on: replaced by the first unwatched one if it can go here, set aside otherwise (the first one may still
                        // come lower in the row)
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
        bool Accepted(SectionSpec s, string id) => s.Accept is null || s.Accept(id);

        // possible titles of a section by its source, filtered, before ordering: the ranking (presented list then the rest),
        // recent arrivals (in the top of the ranking if asked), the list of the moment in the account's order
        IEnumerable<string> Pool(SectionSpec s)
        {
            IEnumerable<string> pool = s.Source switch
            {
                SectionSource.List => s.List.Where(id => candidates.Contains(id) || o.Revivable.Contains(id)),
                SectionSource.New => Arrivals(s),
                _ => s.Ordered ?? ordered,
            };
            return s.Accept is null ? pool : pool.Where(s.Accept);
        }

        IEnumerable<string> Arrivals(SectionSpec s)
        {
            double cut = ctx.Now - (Math.Clamp(s.NewDays, 1, 3650) * Core.Day);
            if (s.NewTopShare >= 1)
            {
                return ordered.Where(x => (T[x].Added ?? 0) >= cut);
            }

            // only those at the top of the taste ranking: otherwise everything that arrives fills the row, even with no link at all
            // to the account (few titles arrive in a month)
            var desc = sc.Values.OrderByDescending(v => v).ToList();
            double bar = desc.Count > 0 ? desc[Math.Min(desc.Count - 1, (int)(Math.Clamp(s.NewTopShare, 0, 1) * desc.Count))] : double.NegativeInfinity;
            return ordered.Where(x => (T[x].Added ?? 0) >= cut && sc.GetValueOrDefault(x, double.NegativeInfinity) >= bar);
        }

        List<string> Ordered(SectionSpec s, IEnumerable<string> pool) => s.OrderBy switch
        {
            SectionOrderBy.Added => pool.OrderByDescending(x => T[x].Added ?? double.MinValue).ThenBy(x => x, StringComparer.Ordinal).ToList(),
            SectionOrderBy.Released => pool.OrderByDescending(x => T[x].Released ?? (T[x].Year is int y ? (y - 1970) * 365.25 * Core.Day : double.MinValue))
                .ThenBy(x => x, StringComparer.Ordinal).ToList(),
            SectionOrderBy.Rating => pool.OrderByDescending(x => T[x].Community ?? double.MinValue).ThenBy(x => x, StringComparer.Ordinal).ToList(),
            SectionOrderBy.Random => pool.OrderByDescending(x => Exploration.Gumbel(s.Seed + "|" + s.Id + "|" + x)).ThenBy(x => x, StringComparer.Ordinal).ToList(),
            _ => pool.ToList(),
        };

        // diversity within the section (common setting): its titles still free, after its filters, ranked with diversity at
        // its strength; those already taken or forbidden follow in their order. Only where taste makes the order and the section
        // has no presented list of its own (composition of the top of the list): neither a list of the moment (trend × taste
        // order), nor an anchored section (likeness to the liked title is wanted). Memoized per kind: Emit reads twice.
        var diverse = new Dictionary<(string, KindFilter), List<string>>();
        IEnumerable<string> Diverse(SectionSpec s, KindFilter k, IEnumerable<string> src)
        {
            if (o.Diversify is null || s.OrderBy != SectionOrderBy.Taste || s.Anchored || s.Source == SectionSource.List || s.Ordered is not null)
            {
                return src;
            }

            if (!diverse.TryGetValue((s.Id, k), out var res))
            {
                var all = src.ToList();
                var free = all.Where(id => !used.Contains(id) && !forbid.Contains(id)).ToList();
                int n = Math.Clamp((s.Size > 0 ? s.Size : o.Size) * 2, 10, 120);
                var head = free.Count == 0 ? new List<string>() : o.Diversify(free, s.Diversity, Math.Min(n, free.Count));
                var inHead = new HashSet<string>(head, StringComparer.Ordinal);
                diverse[(s.Id, k)] = res = head.Concat(all.Where(id => !inHead.Contains(id))).ToList();
            }

            return res;
        }

        // a section gives one row, or two (films, series) if it is split; src(kind) = its possible titles; at least MinTitles
        // free titles, otherwise the row stays empty (hence hidden), holding nothing
        void Emit(SectionSpec s, string? anchor, Func<KindFilter, IEnumerable<string>> src, bool always = false)
        {
            foreach (var id in Expand(s.Id, s.Kind))
            {
                if (!always && !Visible(id))
                {
                    continue;
                }

                var k = o.KindOf(id);
                if (s.MinTitles > 0 && !s.Anchored && src(k).Where(x => !used.Contains(x)).Take(s.MinTitles).Count() < s.MinTitles)
                {
                    rows[id] = new List<string>();
                    continue;
                }

                rows[id] = Row(id, anchor, src(k), s);
            }
        }

        // rows of the ranking sections that carry the pinned titles: the rest of the ranking never takes their titles again
        var pinRows = new List<string>();

        // ranking section with the pinned titles (« For you »): the presented list as is, pinned titles first (already
        // ranked, diversified and under the saga rule); filtered, it continues with the rest of the ranking to fill up. Not
        // shown to the account (HSS, section off): nothing held (before 1.4.0, hiding « For you » made its titles disappear
        // from the home screen)
        void DoPins(SectionSpec s)
        {
            var presented = s.Presented ?? pourToi;
            var list = s.Accept is null ? presented : presented.Concat(s.Ordered ?? ordered).Distinct(StringComparer.Ordinal).Where(s.Accept);
            if (s.OrderBy != SectionOrderBy.Taste)
            {
                list = Ordered(s, list);
            }

            Emit(s, null, k => list.Where(id => Kind(k, id)));
            pinRows.AddRange(Expand(s.Id, s.Kind).Where(rows.ContainsKey));
        }

        // other section: its source, its filters, its order, the saga rule. A ranking section without a filter or another order
        // continues the sections with pinned titles: it never takes their titles again (they are its best)
        void DoPlain(SectionSpec s)
        {
            var list = Ordered(s, Pool(s));
            bool continuation = s.Source == SectionSource.Ranking && s.Accept is null && s.OrderBy == SectionOrderBy.Taste;
            if (continuation)
            {
                forbid = pinRows.SelectMany(r => rows.GetValueOrDefault(r) ?? new List<string>()).ToHashSet(StringComparer.Ordinal);
            }

            // new titles: a part that arrived recently is not replaced by an older one (that is not new)
            Func<KindFilter, Func<string, bool>?> substitute = k => s.Source == SectionSource.New ? null : id => Kind(k, id) && Accepted(s, id);
            Emit(s, null, k => Sagaed(Diverse(s, k, list.Where(id => Kind(k, id))), substitute(k)));
            forbid = Array.Empty<string>();
        }

        // anchored sections: each around the next liked title (the most liked first, never two from the same saga), with the
        // titles of its source most like it; a liked title without enough of them skips its turn
        double scMin = sc.Count > 0 ? sc.Values.Min() : 0, scSpan = sc.Count > 0 ? sc.Values.Max() - scMin : 0;
        List<string>? anchorList = null;
        int anchorAt = 0;
        var anchorSagas = new HashSet<string>(StringComparer.Ordinal);
        List<string> AnchorList()
        {
            var sig = ctx.Sig.TryGetValue(user, out var su) ? su : new Dictionary<string, double>();
            var hist = ctx.Hist.TryGetValue(user, out var hu) ? hu : new Dictionary<string, Interaction>();
            // starting point: a title really watched (not only marked favorite, liked or requested)
            return sig.Where(e => e.Value > 0 && T.TryGetValue(e.Key, out var t) && !t.External && vec.ContainsKey(e.Key)
                                  && hist.TryGetValue(e.Key, out var ax) && Watched(ax, t))
                .OrderByDescending(e => e.Value).ThenBy(e => e.Key, StringComparer.Ordinal).Take(AnchorCandidates).Select(e => e.Key).ToList();
        }

        void DoAnchored(SectionSpec s)
        {
            anchorList ??= AnchorList();
            var kb = s.Kind == KindFilter.Split ? KindFilter.Both : s.Kind;
            double ws = Math.Clamp(s.SimilarityShare, 0, 1), wt = Complement(ws);
            int strong = Strong(s);
            var pool = Pool(s).ToList();
            while (anchorAt < anchorList.Count)
            {
                var a = anchorList[anchorAt++];
                var fr = Recommender.Franchise(ctx.Ds, a);
                if (fr is { } f && anchorSagas.Contains(f.Id))
                {
                    continue; // a single starting title per saga
                }

                var av = vec[a];
                var free = pool.Where(id => id != a && Kind(kb, id))     // never the liked title in its own row
                    .Select(id => (Id: id, Sim: vec.TryGetValue(id, out var iv) ? av.Dot(iv) : 0)).ToList();
                double best = free.Where(x => !used.Contains(x.Id)).Select(x => x.Sim).DefaultIfEmpty(0).Max();
                double floor = Math.Max(MinSimilarity, RelativeSimilarity * best);
                var near = Sagaed(free
                    .Where(x => x.Sim >= floor)
                    .OrderByDescending(x => (ws * x.Sim) + (wt * (scSpan > 0 ? (sc.GetValueOrDefault(x.Id, scMin) - scMin) / scSpan : 0)))
                    .ThenBy(x => x.Id, StringComparer.Ordinal)
                    .Select(x => x.Id), null).ToList();
                // titles the row would show: free, or repeated (among its first, not in the row above)
                if (near.Where((x, i) => !used.Contains(x) || (i < strong && seen.GetValueOrDefault(x) < maxRows && !above.Contains(x))).Count() < s.MinTitles)
                {
                    continue;
                }

                if (fr is { } f2)
                {
                    anchorSagas.Add(f2.Id); // the saga is taken only if the row exists: another part can serve otherwise
                }

                Emit(s, a, kk => near.Where(id => Kind(kk, id)), always: true);
                foreach (var id in Expand(s.Id, s.Kind))
                {
                    anchors[id] = T[a].Name;
                    anchorIds[id] = a;
                }

                return;
            }

            foreach (var id in Expand(s.Id, s.Kind))
            {
                rows[id] = new List<string>();   // no liked title fits any more
            }
        }

        // in priority order: each section takes its titles from those the previous ones left; a section with no form shown to
        // the account is neither computed nor holds a title
        foreach (var s in o.Sections)
        {
            if (!Expand(s.Id, s.Kind).Any(Visible))
            {
                continue;
            }

            if (s.Anchored)
            {
                DoAnchored(s);
            }
            else if (s.Pins && s.Source == SectionSource.Ranking)
            {
                DoPins(s);
            }
            else
            {
                DoPlain(s);
            }
        }

        return new Result(rows, anchors) { AnchorIds = anchorIds };
    }


    /// <summary>Alternated lists (one of each in turn), without duplicates: the halves of a split row, the « Because » rows.</summary>
    public static List<string> RoundRobin(IReadOnlyList<IReadOnlyList<string>> lists)
    {
        var res = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int longest = lists.Count == 0 ? 0 : lists.Max(l => l.Count);
        for (int i = 0; i < longest; i++)
        {
            foreach (var l in lists)
            {
                if (i < l.Count && seen.Add(l[i]))
                {
                    res.Add(l[i]);
                }
            }
        }

        return res;
    }

    /// <summary>
    /// Repeats interleaved: never as the first card nor two in a row (otherwise the row's best titles, often repeats, open
    /// the row with what a previous row just showed); the order is kept otherwise.
    /// A repeat without a new title after it stays at the end of the row.
    /// </summary>
    public static List<string> Interleave(IReadOnlyList<string> row, IReadOnlySet<string> repeats)
    {
        var res = new List<string>(row.Count);
        var wait = new Queue<string>();
        foreach (var id in row)
        {
            if (!repeats.Contains(id))
            {
                res.Add(id);
                if (wait.Count > 0)
                {
                    res.Add(wait.Dequeue());
                }
            }
            else if (res.Count > 0 && !repeats.Contains(res[^1]) && wait.Count == 0)
            {
                res.Add(id);
            }
            else
            {
                wait.Enqueue(id);
            }
        }

        res.AddRange(wait);
        return res;
    }

    /// <summary>
    /// Watched for real, enough to say « you liked »: film watched or at least half watched, series with at least one
    /// episode watched.
    /// </summary>
    public static bool Watched(Interaction x, Title t)
        => t.Kind == TitleKind.Movie ? x.Played || x.Completion >= 0.5 : x.Episodes > 0 || x.Played || x.Completion > 0;

    /// <summary>
    /// Free mix: place of each title outside the library in the « For you » row = number of library titles rated better than
    /// it (a place equal to the number of titles shown = behind the whole row, not shown).
    /// If fewer than <paramref name="minShown"/> titles outside the library find a place, the best ranked of those without
    /// one are added anyway, spread evenly in the row (never further than their own place).
    /// </summary>
    /// <param name="lib">Common score of each library title shown, in the row's order.</param>
    /// <param name="ext">Common score of each title outside the library, from best to least ranked.</param>
    /// <param name="minShown">Minimum number of titles outside the library shown (0 = ranking only).</param>
    public static int[] FreePlaces(IReadOnlyList<double> lib, IReadOnlyList<double> ext, int minShown)
    {
        int n = lib.Count;
        var after = ext.Select(e => lib.Count(x => x > e)).ToArray();
        if (n == 0)
        {
            return after;
        }

        int missing = Math.Min(Math.Max(0, minShown), ext.Count) - after.Count(a => a < n);
        if (missing <= 0)
        {
            return after;
        }

        return ForcePlaces(after, n, Enumerable.Range(0, ext.Count), missing);
    }

    /// <summary>
    /// Final row of a free mix, which keeps its size (<paramref name="libCount"/> cards): each title outside the library
    /// placed (place &lt; libCount) goes in after its first <c>after</c> library titles, then the row is cut to its size.
    /// Titles outside the library cut off go back to « not placed » (libCount); also returns the number of library titles
    /// that stay (the first, in order).
    /// </summary>
    public static (int[] After, int KeptLibrary) FitRow(int[] after, int libCount) => FitRow(after, libCount, libCount);

    /// <summary>Like <see cref="FitRow(int[], int)"/>, for a row of <paramref name="size"/> cards.</summary>
    public static (int[] After, int KeptLibrary) FitRow(int[] after, int libCount, int size)
    {
        var res = (int[])after.Clone();
        var order = Enumerable.Range(0, after.Length).Where(i => after[i] >= 0 && after[i] < libCount)
            .OrderBy(i => after[i]).ThenBy(i => i).ToList();
        var kept = new HashSet<int>();
        int total = 0, lib = 0, k = 0;
        for (int l = 0; l <= libCount && total < size; l++)
        {
            while (k < order.Count && after[order[k]] == l && total < size)
            {
                kept.Add(order[k++]);
                total++;
            }

            if (l < libCount && total < size)
            {
                lib++;
                total++;
            }
        }

        for (int i = 0; i < res.Length; i++)
        {
            if (res[i] >= libCount || (res[i] >= 0 && !kept.Contains(i)))
            {
                res[i] = libCount;
            }
        }

        return (res, lib);
    }

    /// <summary>
    /// Places a row's titles outside the library. Returns, for each, the number of library titles before it (≥
    /// <c>lib.Count</c> = not in the row), and the number of library titles that stay (the first); the row keeps its size
    /// (<paramref name="size"/> cards at most).
    /// Seerr: the titles outside the library alone, in order. Fixed-interval mix: one every N cards. Free mix: each after
    /// the library titles ranked better than it (<see cref="FreePlaces"/>), minimum, maximum and discovery places
    /// included.
    /// </summary>
    /// <param name="lib">Ranking key of each library title of the row, in order.</param>
    /// <param name="ext">Ranking key of each title outside the library, from best to least ranked.</param>
    /// <param name="source">Content of the row (Local: nothing is placed).</param>
    /// <param name="o">Way of mixing.</param>
    /// <param name="discovery">Free mix: order of preference for the discovery places (indices of <paramref name="ext"/>).</param>
    /// <param name="size">Cards in the row.</param>
    public static (int[] After, int KeptLibrary) PlaceRow(IReadOnlyList<double> lib, IReadOnlyList<double> ext, RowSource source,
        MixOptions o, IEnumerable<int>? discovery, int size)
    {
        int n = lib.Count;
        size = Math.Max(0, size);
        if (source == RowSource.Local || ext.Count == 0 || size == 0)
        {
            return (Enumerable.Repeat(n, ext.Count).ToArray(), Math.Min(n, size));
        }

        if (source == RowSource.Seerr)
        {
            // the titles outside the library alone (no library title before them)
            return (Enumerable.Range(0, ext.Count).Select(i => i < size ? 0 : n).ToArray(), 0);
        }

        int[] after;
        if (o.Free)
        {
            after = FreePlaces(lib, ext, Math.Clamp(o.MinFree, 0, 60));
            if (o.MaxFree > 0)
            {
                after = CapPlaces(after, n, Math.Min(o.MaxFree, 60));
            }

            after = ForcePlaces(after, n, discovery ?? Enumerable.Empty<int>(), Math.Clamp(o.Discovery, 0, 10));
        }
        else
        {
            // fixed interval: card p (1, 2, …) is outside the library if p is a multiple of N
            int every = Math.Clamp(o.Every, 2, 20), libSeen = 0, e = 0;
            after = Enumerable.Repeat(n, ext.Count).ToArray();
            for (int p = 1; p <= size && libSeen < n; p++)
            {
                if (p % every == 0 && e < ext.Count)
                {
                    after[e++] = libSeen;
                }
                else
                {
                    libSeen++;
                }
            }
        }

        return FitRow(after, n, size);
    }

    /// <summary>
    /// Mixed row too short (few library titles, like a list of the moment): the titles outside the library not placed
    /// complete it, after it, in their ranking order, up to its size. Nothing if the library was cut (the row is already
    /// full).
    /// </summary>
    /// <param name="after">Places from <see cref="PlaceRow"/> (≥ <paramref name="libCount"/> = not placed).</param>
    /// <param name="libCount">Library titles of the row.</param>
    /// <param name="kept">Library titles kept.</param>
    /// <param name="size">Cards in the row.</param>
    /// <returns>Indices of the titles to add at the end of the row, in order.</returns>
    public static List<int> FillTail(IReadOnlyList<int> after, int libCount, int kept, int size)
    {
        int placed = after.Count(a => a >= 0 && a < libCount);
        int room = size - kept - placed;
        if (kept < libCount || room <= 0)
        {
            return new List<int>();
        }

        return Enumerable.Range(0, after.Count).Where(i => after[i] >= libCount).Take(room).ToList();
    }

    /// <summary>
    /// At most <paramref name="max"/> titles outside the library in the row: the best ranked (order of the indices) keep
    /// their place, the others go behind the row. Keeps the library present even when the exploration finds many titles
    /// ranked better.
    /// </summary>
    public static int[] CapPlaces(int[] after, int libCount, int max)
    {
        int kept = 0;
        for (int i = 0; i < after.Length; i++)
        {
            if (after[i] >= 0 && after[i] < libCount && kept++ >= Math.Max(0, max))
            {
                after[i] = libCount;
            }
        }

        return after;
    }

    /// <summary>
    /// Forces in up to <paramref name="count"/> titles outside the library that have no place (place ≥
    /// <paramref name="libCount"/>), taken in the order <paramref name="order"/>, spread evenly in the row.
    /// </summary>
    public static int[] ForcePlaces(int[] after, int libCount, IEnumerable<int> order, int count)
    {
        if (libCount <= 0 || count <= 0)
        {
            return after;
        }

        var forced = order.Where(i => i >= 0 && i < after.Length && after[i] >= libCount).Distinct().Take(count).ToList();
        for (int j = 0; j < forced.Count; j++)
        {
            after[forced[j]] = Math.Clamp((int)Math.Round((j + 1.0) * libCount / (forced.Count + 1), MidpointRounding.AwayFromZero), 0, libCount - 1);
        }

        return after;
    }
}
