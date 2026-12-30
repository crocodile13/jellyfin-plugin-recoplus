using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

public static partial class HomeRows
{
    /// <summary>
    /// One allocation of an account's titles to its rows (<see cref="Allocate"/>): in priority order, each section takes its
    /// titles from those the previous ones left; the titles taken, the rows, the repeats and the anchors are its state.
    /// </summary>
    private sealed class Allocation
    {
        private readonly Context _ctx;
        private readonly IReadOnlyDictionary<string, SparseVector> _vec;
        private readonly string _user;
        private readonly IReadOnlyList<string> _pourToi;
        private readonly IReadOnlyList<string> _ordered;
        private readonly IReadOnlyDictionary<string, double> _scores;
        private readonly RowOptions _options;
        private readonly Func<string, string?, IReadOnlyList<string>, int>? _fit;
        private readonly Dictionary<string, Title> _titles;
        private readonly int _size;
        private readonly HashSet<string> _used = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _rows = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _anchors = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _anchorIds = new(StringComparer.Ordinal);

        // repeats: rows where each title already appears; a title already taken comes back in a row if it is among its
        // `strong` first (in the row's own order, titles already taken included), never in the row right above
        private readonly Dictionary<string, int> _seen = new(StringComparer.Ordinal);
        private readonly int _maxRows;
        private IReadOnlyCollection<string> _above = Array.Empty<string>();
        private IReadOnlyCollection<string> _forbid = Array.Empty<string>();   // never repeated in the current row
        private readonly HashSet<string> _candidates;
        private readonly HashSet<string> _pinned;    // put in front by the plugin, not by the ranking
        private readonly HashSet<string> _waiting;   // parts of a saga to watch before the next ones, that no row can take here
        private readonly Dictionary<(string, KindFilter), List<string>> _diverse = new();

        // rows of the ranking sections that carry the pinned titles: the rest of the ranking never takes their titles again
        private readonly List<string> _pinRows = new();

        // anchored sections: each around the next liked title (the most liked first, never two from the same saga), with the
        // titles of its source most like it; a liked title without enough of them skips its turn
        private readonly double _scMin, _scSpan;
        private List<string>? _anchorList;
        private readonly HashSet<string> _anchorsUsed = new(StringComparer.Ordinal);
        private readonly HashSet<string> _anchorSagas = new(StringComparer.Ordinal);

        public Allocation(Context ctx, IReadOnlyDictionary<string, SparseVector> vec, string user, IReadOnlyList<string> pourToi,
            IReadOnlyList<string> ordered, IReadOnlyDictionary<string, double> sc, RowOptions o, Func<string, string?, IReadOnlyList<string>, int>? fit)
        {
            (_ctx, _vec, _user, _pourToi, _ordered, _scores, _options, _fit) = (ctx, vec, user, pourToi, ordered, sc, o, fit);
            _titles = ctx.Ds.Titles;
            _size = HomeSection.BoundRowSize(o.Size);
            _maxRows = Math.Clamp(o.RepeatMax, 1, 10);
            _candidates = new HashSet<string>(ordered, StringComparer.Ordinal);
            _pinned = pourToi.Where(id => !_candidates.Contains(id)).ToHashSet(StringComparer.Ordinal);
            var hist = ctx.Hist.GetValueOrDefault(user);
            _waiting = ctx.Waiting.Concat(_pinned.Where(id => !(hist is not null && hist.TryGetValue(id, out var x) && Watched(x, _titles[id])))).Where(id => !_candidates.Contains(id))
                .ToHashSet(StringComparer.Ordinal);
            _scMin = sc.Count > 0 ? sc.Values.Min() : 0;
            _scSpan = sc.Count > 0 ? sc.Values.Max() - _scMin : 0;
        }

        // in priority order: each section takes its titles from those the previous ones left; a section with no form shown to
        // the account is neither computed nor holds a title
        public Result Run()
        {
            foreach (var s in _options.Sections)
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

            return new Result(_rows, _anchors) { AnchorIds = _anchorIds };
        }

        private int RowSize(SectionSpec s) => s.RowSize(_size);

        private int Strong(SectionSpec s) => _maxRows > 1 ? (int)Math.Round(RowSize(s) * Math.Clamp(s.RepeatShare, 0.0, 1.0), MidpointRounding.AwayFromZero) : 0;

        private List<string> Take(IEnumerable<string> src, int n, int visible, int strong, HashSet<string> repeats)
        {
            var l = new List<string>();
            int pos = 0;
            foreach (var id in src)
            {
                if (l.Count >= n)
                {
                    break;
                }

                if (_used.Add(id))
                {
                    l.Add(id);
                }
                else if (pos < strong && l.Count < visible && _seen.GetValueOrDefault(id) < _maxRows && !_above.Contains(id) && !_forbid.Contains(id) && !l.Contains(id))
                {
                    l.Add(id);
                    repeats.Add(id);
                }

                pos++;
            }

            return l;
        }

        // a row: its titles, within the size of its section
        private List<string> Row(string id, string? anchor, IEnumerable<string> src, SectionSpec s)
        {
            int rs = RowSize(s);
            var repeats = new HashSet<string>(StringComparer.Ordinal);
            var l = Take(src, rs + Spare, rs, Strong(s), repeats);
            // also a row without a library title: « Upcoming » lives almost only outside the library, so does a list of the
            // moment whose library titles the account already watched (without this call, they stayed empty)
            if (_fit is not null)
            {
                var shown = l.Take(rs).ToList();
                int k = _fit(id, anchor, shown);
                if (k >= 0 && k < shown.Count)
                {
                    foreach (var x in l.Skip(k).Where(x => !repeats.Contains(x)))
                    {
                        _used.Remove(x);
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
                _seen[x] = _seen.GetValueOrDefault(x) + 1;
            }

            if (l.Count > 0)
            {
                _above = l;
            }

            return l;
        }

        // saga rule of a row (the section's setting): a single part per saga, and never a part with an earlier one not yet
        // watched — the first unwatched part replaces it if it is free and goes in the row (substitute), otherwise the title is
        // set aside; a sequel whose beginning is missing from the library goes after the rest. A pinned title, or one watched
        // long ago that comes back, keeps its place: the rule chooses among the parts to watch
        private IEnumerable<string> Sagaed(SectionSpec s, IEnumerable<string> src, Func<string, bool>? substitute)
        {
            if (!s.Saga)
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
                bool pinned = _pinned.Contains(id);
                if (!pinned && Sagas.IsOrphanSequel(_ctx.Ds, id))
                {
                    later.Add(id);
                    continue;
                }

                if (Recommender.Franchise(_ctx.Ds, id) is { } f && Sagas.IsSaga(_ctx.Ds, f, _options.SagaMax))
                {
                    if (pinned || (!_candidates.Contains(id) && !sagas.Contains(f.Id)))
                    {
                        sagas.Add(f.Id);
                        yield return id;
                        continue;
                    }

                    if (sagas.Contains(f.Id))
                    {
                        continue;
                    }

                    // the saga's first part to watch in the saga's order (the earlier one on a tie); a marked one is not to watch
                    // where the section does not offer the marked titles
                    var first = Sagas.First(_titles, _ctx.Ds.Collections[f.Id].Where(p => (_candidates.Contains(p) && !s.Excluded.Contains(p)) || _waiting.Contains(p)));
                    if (first is not null && first != id)
                    {
                        // part further on: replaced by the first unwatched one if it can go here, set aside otherwise (the first one may still
                        // come lower in the row)
                        if (substitute is not null && _candidates.Contains(first) && !_used.Contains(first) && substitute(first))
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

        private bool Kind(KindFilter k, string id) => _titles.TryGetValue(id, out var t) && Trending.Allows(k, t.Kind);

        private bool Visible(string id) => _options.Shown is null || _options.Shown.Contains(id);

        // the section may show the title: its filters, and not one it excludes (already marked)
        private static bool Accepted(SectionSpec s, string id) => (s.Accept is null || s.Accept(id)) && !s.Excluded.Contains(id);

        // possible titles of a section by its source, filtered, before ordering: the ranking (presented list then the rest),
        // recent arrivals (in the top of the ranking if asked), the list of the moment in the account's order
        private IEnumerable<string> Pool(SectionSpec s)
        {
            IEnumerable<string> pool = s.Source switch
            {
                SectionSource.List => s.List.Where(id => _candidates.Contains(id) || s.Revivable.Contains(id)),
                SectionSource.New => Arrivals(s, s.Ordered ?? _ordered),
                _ => s.Ordered ?? _ordered,
            };
            return s.Accept is null && s.Excluded.Count == 0 ? pool : pool.Where(id => Accepted(s, id));
        }

        private IEnumerable<string> Arrivals(SectionSpec s, IReadOnlyList<string> ordered)
        {
            double cut = _ctx.Now - (Math.Clamp(s.NewDays, 1, 3650) * Core.Day);
            if (s.NewTopShare >= 1)
            {
                return ordered.Where(x => (_titles[x].Added ?? 0) >= cut);
            }

            // only those at the top of the taste ranking: otherwise everything that arrives fills the row, even with no link at all
            // to the account (few titles arrive in a month)
            var desc = _scores.Values.OrderByDescending(v => v).ToList();
            double bar = desc.Count > 0 ? desc[Math.Min(desc.Count - 1, (int)(Math.Clamp(s.NewTopShare, 0, 1) * desc.Count))] : double.NegativeInfinity;
            return ordered.Where(x => (_titles[x].Added ?? 0) >= cut && _scores.GetValueOrDefault(x, double.NegativeInfinity) >= bar);
        }

        private List<string> Ordered(SectionSpec s, IEnumerable<string> pool) => s.OrderBy switch
        {
            SectionOrderBy.Added => pool.OrderByDescending(x => _titles[x].Added ?? double.MinValue).ThenBy(x => x, StringComparer.Ordinal).ToList(),
            SectionOrderBy.Released => pool.OrderByDescending(x => _titles[x].Released ?? (_titles[x].Year is int y ? (y - 1970) * 365.25 * Core.Day : double.MinValue))
                .ThenBy(x => x, StringComparer.Ordinal).ToList(),
            SectionOrderBy.Rating => pool.OrderByDescending(x => _titles[x].Community ?? double.MinValue).ThenBy(x => x, StringComparer.Ordinal).ToList(),
            SectionOrderBy.Random => pool.OrderByDescending(x => Exploration.Gumbel(s.Seed + "|" + s.Id + "|" + x)).ThenBy(x => x, StringComparer.Ordinal).ToList(),
            _ => pool.ToList(),
        };

        // diversity within the section (common setting): its titles still free, after its filters, ranked with diversity at
        // its strength and with its saga rule; those already taken or forbidden follow in their order. Only where taste makes
        // the order and the section does not compose its top of the list otherwise: neither a list of the moment (trend × taste
        // order), nor an anchored section (likeness to the liked title is wanted). Memoized per kind: Emit reads twice.
        private IEnumerable<string> Diverse(SectionSpec s, KindFilter k, IEnumerable<string> src)
        {
            if (_options.Diversify is null || s.OrderBy != SectionOrderBy.Taste || s.Anchored || s.Source == SectionSource.List || s.OwnTop)
            {
                return src;
            }

            if (!_diverse.TryGetValue((s.Id, k), out var res))
            {
                var all = src.ToList();
                var free = all.Where(id => !_used.Contains(id) && !_forbid.Contains(id)).ToList();
                int n = 2 * s.RowSize(_options.Size);
                var head = free.Count == 0 ? new List<string>() : _options.Diversify(free, s.Diversity, Math.Min(n, free.Count), s.Saga);
                var inHead = new HashSet<string>(head, StringComparer.Ordinal);
                _diverse[(s.Id, k)] = res = head.Concat(all.Where(id => !inHead.Contains(id))).ToList();
            }

            return res;
        }

        // a section gives one row, or two (films, series) if it is split; src(kind) = its possible titles; at least MinTitles
        // free titles, otherwise the row stays empty (hence hidden), holding nothing
        private void Emit(SectionSpec s, string? anchor, Func<KindFilter, IEnumerable<string>> src, bool always = false)
        {
            foreach (var id in Expand(s.Id, s.Kind))
            {
                if (!always && !Visible(id))
                {
                    continue;
                }

                var k = _options.KindOf(id);
                if (s.MinTitles > 0 && !s.Anchored && src(k).Where(x => !_used.Contains(x)).Take(s.MinTitles).Count() < s.MinTitles)
                {
                    _rows[id] = new List<string>();
                    continue;
                }

                _rows[id] = Row(id, anchor, src(k), s);
            }
        }

        // ranking section with the pinned titles (« For you »): the presented list as is, pinned titles first (already
        // ranked, diversified and under the saga rule); filtered, it continues with the rest of the ranking to fill up, under
        // the saga rule again (the ranking had left the other parts out). Not
        // shown to the account (HSS, section off): nothing held (before 1.4.0, hiding « For you » made its titles disappear
        // from the home screen)
        private void DoPins(SectionSpec s)
        {
            var presented = s.Presented ?? _pourToi;
            var list = s.Accept is null ? presented
                : presented.Concat(s.Ordered ?? _ordered).Distinct(StringComparer.Ordinal).Where(id => Accepted(s, id));
            if (s.OrderBy != SectionOrderBy.Taste)
            {
                list = Ordered(s, list);
            }

            Emit(s, null, k => Versioned(s, list.Where(id => Kind(k, id))) is var own && s.Accept is null ? own : Sagaed(s, own, id => Kind(k, id) && Accepted(s, id)));
            _pinRows.AddRange(Expand(s.Id, s.Kind).Where(_rows.ContainsKey));
        }

        // another version of a watched title (the section's setting), after its order and diversity: pushed back by its share of
        // the row's size (a continuous shift: 50 % of a row of 20, ten places further), set aside at 100 %; unless better rated
        // or more popular than the version watched, if the section says so
        private IEnumerable<string> Versioned(SectionSpec s, IEnumerable<string> src)
        {
            if (s.OtherVersionShare <= 0 || s.OtherVersions.Count == 0)
            {
                return src;
            }

            bool Pushed(string id) => s.OtherVersions.TryGetValue(id, out var w) && !(s.OtherVersionUnlessBetter && Better(id, w));
            var list = src.ToList();
            if (s.OtherVersionShare >= 1)
            {
                return list.Where(id => !Pushed(id)).ToList();
            }

            double shift = s.OtherVersionShare * s.RowSize(_options.Size);
            return list.Select((id, i) => (Id: id, Key: i + (Pushed(id) ? shift : 0))).OrderBy(x => x.Key).Select(x => x.Id).ToList();
        }

        // better rated or more popular than the version watched
        private bool Better(string id, string watched)
            => _titles.TryGetValue(id, out var c) && _titles.TryGetValue(watched, out var w)
               && ((c.Community ?? 0) > (w.Community ?? 0) || (c.Votes ?? 0) > (w.Votes ?? 0));

        // other section: its source, its filters, its order, the saga rule. A ranking section without a filter or another order
        // continues the sections with pinned titles: it never takes their titles again (they are its best)
        private void DoPlain(SectionSpec s)
        {
            var list = Ordered(s, Pool(s));
            bool continuation = s.Source == SectionSource.Ranking && s.Accept is null && s.OrderBy == SectionOrderBy.Taste;
            if (continuation)
            {
                _forbid = _pinRows.SelectMany(r => _rows.GetValueOrDefault(r) ?? new List<string>()).ToHashSet(StringComparer.Ordinal);
            }

            // new titles: a part that arrived recently is not replaced by an older one (that is not new)
            Func<KindFilter, Func<string, bool>?> substitute = k => s.Source == SectionSource.New ? null : id => Kind(k, id) && Accepted(s, id);
            Emit(s, null, k => Sagaed(s, Versioned(s, Diverse(s, k, list.Where(id => Kind(k, id)))), substitute(k)));
            _forbid = Array.Empty<string>();
        }

        private List<string> AnchorList()
        {
            var sig = _ctx.Sig.TryGetValue(_user, out var su) ? su : new Dictionary<string, double>();
            var hist = _ctx.Hist.TryGetValue(_user, out var hu) ? hu : new Dictionary<string, Interaction>();
            // starting point: a title really watched (not only marked favorite, liked or requested)
            return sig.Where(e => e.Value > 0 && _titles.TryGetValue(e.Key, out var t) && !t.External && _vec.ContainsKey(e.Key)
                                  && hist.TryGetValue(e.Key, out var ax) && Watched(ax, t))
                .OrderByDescending(e => e.Value).ThenBy(e => e.Key, StringComparer.Ordinal).Take(AnchorCandidates).Select(e => e.Key).ToList();
        }

        private void DoAnchored(SectionSpec s)
        {
            _anchorList ??= AnchorList();
            var kb = s.Kind == KindFilter.Split ? KindFilter.Both : s.Kind;
            double ws = Math.Clamp(s.SimilarityShare, 0, 1), wt = Complement(ws);
            int strong = Strong(s);
            var pool = Pool(s).ToList();
            // from the most liked again for each section: a title without enough close ones here may have some for another kind or filter
            foreach (var a in _anchorList)
            {
                var fr = Recommender.Franchise(_ctx.Ds, a);
                if (_anchorsUsed.Contains(a) || (fr is { } f && _anchorSagas.Contains(f.Id)))
                {
                    continue; // a single row per liked title, a single starting title per saga
                }

                var av = _vec[a];
                // never the liked title in its own row, nor a title without a genre in common with it
                var free = pool.Where(id => id != a && Kind(kb, id))
                    .Select(id => (Id: id, Sim: _vec.TryGetValue(id, out var iv) ? av.Dot(iv) : 0)).Where(x => x.Sim >= MinSimilarity)
                    .Select(x => (x.Id, x.Sim, Genres: _ctx.Genres.Of(_titles[a], _titles[x.Id]))).Where(x => x.Genres > 0).ToList();
                // the other parts of its saga are far closer than anything else: they do not set the bar for the rest
                double best = free.Where(x => !_used.Contains(x.Id) && (fr is not { } own || Recommender.Franchise(_ctx.Ds, x.Id)?.Id != own.Id))
                    .Select(x => x.Sim).DefaultIfEmpty(0).Max();
                double floor = Math.Max(MinSimilarity, RelativeSimilarity * best);
                var near = Sagaed(s, Versioned(s, free
                    .Where(x => x.Sim >= floor)
                    .OrderByDescending(x => (ws * GenreAgreement.Weigh(x.Sim, x.Genres)) + (wt * (_scSpan > 0 ? (_scores.GetValueOrDefault(x.Id, _scMin) - _scMin) / _scSpan : 0)))
                    .ThenBy(x => x.Id, StringComparer.Ordinal)
                    .Select(x => x.Id)), null).ToList();
                // titles the row would show: free, or repeated (among its first, not in the row above)
                if (near.Where((x, i) => !_used.Contains(x) || (i < strong && _seen.GetValueOrDefault(x) < _maxRows && !_above.Contains(x))).Count() < s.MinTitles)
                {
                    continue;
                }

                _anchorsUsed.Add(a);
                if (fr is { } f2)
                {
                    _anchorSagas.Add(f2.Id); // the saga is taken only if the row exists: another part can serve otherwise
                }

                Emit(s, a, kk => near.Where(id => Kind(kk, id)), always: true);
                foreach (var id in Expand(s.Id, s.Kind))
                {
                    _anchors[id] = _titles[a].Name;
                    _anchorIds[id] = a;
                }

                return;
            }

            foreach (var id in Expand(s.Id, s.Kind))
            {
                _rows[id] = new List<string>();   // no liked title fits any more
            }
        }
    }
}
