using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>Settings of the titles placed at the front of the list.</summary>
/// <param name="Max">Most titles placed in front (0 = none).</param>
/// <param name="MaxDays">Window (days): arrived in the library since, and for a title liked without being watched here, released since.</param>
/// <param name="SagaMax">Beyond this number of titles, a collection is not a saga but a grouping.</param>
/// <param name="Filters">List filters (excluded genres, minimum rating and year): a filtered title is never placed in front.</param>
/// <param name="ArrivedDays">Title requested by the account (Seerr) that arrived in the library: in front for this many days
/// after its arrival, ahead of the other new titles (0 = never).</param>
public sealed record PinOptions(int Max, double MaxDays, int SagaMax, ListOptions? Filters = null, double ArrivedDays = 0)
{
    /// <summary>Copies of a title in the library (HD and 4K…), itself included: watched in one, watched in all.</summary>
    public IReadOnlyDictionary<string, string[]> Copies { get; init; } = new Dictionary<string, string[]>();
}

/// <summary>
/// Titles placed in front: only what is new in what the account already follows. Something new it does not know yet but
/// that continues what it watched or liked: new episodes or a new season of a series, the next part of a saga; and, for
/// a few days, a title it requested that just arrived (the news it was waiting for). Never a title only put aside, nor a
/// requested title that has not arrived yet.
/// <list type="bullet">
/// <item>Title watched on this server (even without liking it, as long as its weight is positive: neither abandoned nor
/// hidden): the new item arrived after its last play; for a series, the account had watched almost all of the last season
/// that existed then (a series left halfway is not « followed », one started at its second season is).</item>
/// <item>Title liked without being watched here (watched elsewhere): how far it was watched is unknown, so the new item
/// must have been released recently (episode air date, film release), not only added.</item>
/// </list>
/// Most recently arrived first.
/// </summary>
public static class Pins
{
    /// <summary>The titles placed in front, in order, and among them the arrived requests (the others: something new in what it follows).</summary>
    public sealed record Selection(List<string> All, List<string> Arrived);

    /// <summary>One episode of the library.</summary>
    /// <param name="Added">Date added.</param>
    /// <param name="Aired">First air date, 0 if unknown.</param>
    /// <param name="Season">Season number, 0 for the specials.</param>
    /// <param name="Seen">The account watched it.</param>
    public readonly record struct Episode(double Added, double Aired, int Season, bool Seen);

    /// <summary>Gap tolerated between the last play and an episode's addition (same import, clocks).</summary>
    private const double Slack = 3600;

    /// <summary>Titles placed in front.</summary>
    /// <param name="ds">Dataset (titles, collections).</param>
    /// <param name="h">The account's history.</param>
    /// <param name="sig">The account's signals.</param>
    /// <param name="allowed">The account may see this title (libraries, parental control).</param>
    /// <param name="episodes">Series → its episodes, watched or not, or null.</param>
    /// <param name="now">Time of the computation.</param>
    /// <param name="o">Settings.</param>
    public static Selection Select(Dataset ds, IReadOnlyDictionary<string, Interaction> h, IReadOnlyDictionary<string, double> sig,
        Func<string, bool> allowed, Func<string, IReadOnlyList<Episode>?> episodes, double now, PinOptions o)
    {
        if (o.Max <= 0)
        {
            return new Selection(new List<string>(), new List<string>());
        }

        var look = new Look(ds, h, sig, allowed, now, o);
        var first = look.Arrivals().OrderByDescending(a => a.At).ThenBy(a => a.Id, StringComparer.Ordinal).Select(a => a.Id).ToList();
        var others = look.NewEpisodes(episodes).Concat(look.NextParts()).Where(a => !first.Contains(a.Id))
            .OrderByDescending(a => a.At).ThenBy(a => a.Id, StringComparer.Ordinal).Take(o.Max).Select(a => a.Id);
        return new Selection(first.Concat(others).ToList(), first);
    }

    /// <summary>The library as an account sees it, and the three kinds of news found there: titles, each with its arrival date.</summary>
    private sealed class Look(Dataset ds, IReadOnlyDictionary<string, Interaction> h, IReadOnlyDictionary<string, double> sig,
        Func<string, bool> allowed, double now, PinOptions o)
    {
        private readonly double _cut = now - (Math.Max(1.0, o.MaxDays) * Core.Day);

        // what the account did with a title: with the copy it watched if there is one, otherwise with this one
        private Interaction? Of(string id) => o.Copies.TryGetValue(id, out var all) && all.FirstOrDefault(c => h.TryGetValue(c, out var y) && SeenHere(y)) is { } seen ? h[seen] : h.GetValueOrDefault(id);

        private bool Shown(Title t) => o.Filters is null || ListPolicy.Allows(t, o.Filters);

        /// <summary>Requests that arrived.</summary>
        public IEnumerable<(string Id, double At)> Arrivals()
        {
            if (o.ArrivedDays <= 0)
            {
                yield break;
            }

            foreach (var (id, x) in h)
            {
                if (x.Requested > 0 && !x.Hidden && !SeenHere(Of(id)!) && ds.Titles.TryGetValue(id, out var t) && !t.External && allowed(id) && Shown(t)
                    && Arrived(x, t) && now - (t.Added ?? 0) <= o.ArrivedDays * Core.Day)
                {
                    yield return (id, t.Added ?? 0);
                }
            }
        }

        /// <summary>Series followed with new episodes or a new season.</summary>
        public IEnumerable<(string Id, double At)> NewEpisodes(Func<string, IReadOnlyList<Episode>?> episodes)
        {
            foreach (var (id, x) in h)
            {
                if (x.Hidden || sig.GetValueOrDefault(id) <= 0 || !ds.Titles.TryGetValue(id, out var t) || t.External || t.Kind != TitleKind.Series || !allowed(id) || !Shown(t)
                    || episodes(id) is not { Count: > 0 } eps)
                {
                    continue;
                }

                List<Episode> fresh;
                if (x.Episodes > 0)
                {
                    if (x.Last <= 0)
                    {
                        continue; // unknown date: no way to know what is new for it
                    }

                    fresh = Since(eps, x.Last).Where(e => e.Added >= _cut).ToList();
                }
                else
                {
                    fresh = eps.Where(e => !e.Seen && e.Added >= _cut && e.Aired >= _cut).ToList();
                }

                if (fresh.Count > 0)
                {
                    yield return (id, fresh.Max(e => e.Added));
                }
            }
        }

        /// <summary>Films that are the next part of a saga started.</summary>
        public IEnumerable<(string Id, double At)> NextParts()
        {
            var progress = new SagaProgress(ds.Titles, h, o.Copies);
            foreach (var m in ds.Titles.Values)
            {
                if (m.External || m.Kind != TitleKind.Movie || (m.Added ?? 0) < _cut || !allowed(m.Id) || !Shown(m)
                    || (Of(m.Id) is { } mx && (SeenHere(mx) || mx.Hidden || mx.Requested > 0 || mx.Watchlisted > 0 || mx.Favorite || mx.Rating is not null))
                    || Recommender.Franchise(ds, m.Id) is not { } fr || !Sagas.IsSaga(ds, fr, o.SagaMax) || !ds.Collections.TryGetValue(fr.Id, out var parts))
                {
                    continue;
                }

                // another copy of the same film: the one the lists offer (the first), and not a film already there before
                if (o.Copies.TryGetValue(m.Id, out var copies) && (copies.TakeWhile(c => c != m.Id).Any(allowed)
                    || copies.Any(c => c != m.Id && allowed(c) && ds.Titles.TryGetValue(c, out var ct) && (ct.Added ?? 0) < _cut)))
                {
                    continue;
                }

                var others = parts.Where(p => p != m.Id && ds.Titles.TryGetValue(p, out var pt) && !pt.External).Select(p => ds.Titles[p]).ToList();
                // the next part only: each part released before it was watched, here or elsewhere (rated, favourite), as the rows ask:
                // one only requested, on the watchlist or stopped halfway is still to watch first
                // (films as series: a film that continues a series assumes the series watched)
                if (others.Any(p => Sagas.Key(p) < Sagas.Key(m)
                    && (Of(p.Id) is not { Hidden: false } || !progress.Seen(p.Id))))
                {
                    continue;
                }

                bool follows = others.Any(p => Of(p.Id) is { Hidden: false } px && sig.GetValueOrDefault(px.Title) > 0
                    && (SeenHere(px) ? px.Last <= 0 || px.Last < (m.Added ?? 0) : (m.Released ?? 0) >= _cut));
                if (follows)
                {
                    yield return (m.Id, m.Added ?? 0);
                }
            }
        }
    }

    /// <summary>
    /// What arrived since the last play in a series the account was following; nothing if it was not. Following: it had watched
    /// almost all (tolerance of about 10 %, at least one episode) of the last season that existed then, the specials apart.
    /// A watched episode dated after the last play had its file replaced: the dates of its season say nothing, all of it is
    /// taken as already there. Without any episode older than the last play (library rebuilt on another server), nothing is known.
    /// </summary>
    private static List<Episode> Since(IReadOnlyList<Episode> eps, double last)
    {
        bool After(Episode e) => e.Added > last + Slack;
        var replaced = eps.Where(e => e.Seen && After(e)).Select(e => e.Season).ToHashSet();
        var then = eps.Where(e => !After(e) || replaced.Contains(e.Season)).ToList();
        if (!eps.Any(e => !After(e)))
        {
            return new List<Episode>();
        }

        int season = then.Max(e => e.Season);
        int all = then.Count(e => e.Season == season), seen = then.Count(e => e.Season == season && e.Seen);
        return seen > 0 && seen >= all - Math.Max(1, (int)Math.Round(0.1 * all))
            ? eps.Where(e => After(e) && !replaced.Contains(e.Season)).ToList()
            : new List<Episode>();
    }

    private static bool SeenHere(Interaction x) => x.Played || x.Episodes > 0 || x.Completion > 0;

    /// <summary>Requested title that arrived in the library after the request (within the clock gap).</summary>
    public static bool Arrived(Interaction x, Title t) => x.Requested > 0 && !t.External && t.Added is double added && added + Slack >= x.Requested;
}
