using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>
/// Why a library title is offered to an account: a short sentence, shown discreetly (on hovering a card, on the title's
/// page). Packed messages (<see cref="Texts.Pack"/>), translated when shown. A reason is given only when it is true and
/// clear: without a clear link to a liked title, none.
/// </summary>
public static class Reasons
{
    /// <summary>
    /// Minimum likeness to a liked title to say « because you liked ». Measured on a real library (TMDb metadata, 136
    /// titles): related titles 0.15 to 0.33 (Ghibli films with each other ~0.18, Iron Man and Avengers 0.16), unrelated ~0;
    /// 95 % of the pairs under 0.05, 99 % under 0.15. 0.12 keeps the real links, never the noise.
    /// </summary>
    public const double ExplainSimilarity = 0.12;

    /// <summary>Liked titles examined as an explanation (the strongest).</summary>
    public const int Anchors = 30;

    /// <summary>
    /// Reason of each title of the rows (and of the titles in front), by priority: title in front (new episodes, next part
    /// of a saga), the row's reason (« Because … », lists of the moment, new titles), then the closest liked title if it is
    /// clearly alike.
    /// </summary>
    /// <param name="ctx">Computation context (titles, signals, history).</param>
    /// <param name="vec">Content vectors.</param>
    /// <param name="user">Account.</param>
    /// <param name="rows">Rows (identifier → titles), in allocation order.</param>
    /// <param name="anchorIds">Liked title of each anchored row (« Because … »).</param>
    /// <param name="pins">Titles placed in front: only its arrived requests « just arrived » (a series requested long ago is in
    /// front for its new episodes).</param>
    /// <param name="rowReason">A row's own reason from its section's source (list of the moment, new titles); null: none.</param>
    public static Dictionary<string, string> For(Context ctx, IReadOnlyDictionary<string, SparseVector> vec, string user,
        IReadOnlyDictionary<string, List<string>> rows, IReadOnlyDictionary<string, string> anchorIds, Pins.Selection pins,
        Func<string, string?> rowReason)
    {
        var T = ctx.Ds.Titles;
        var hist = ctx.Hist.TryGetValue(user, out var h) ? h : new Dictionary<string, Interaction>();
        var sig = ctx.Sig.TryGetValue(user, out var s) ? s : new Dictionary<string, double>();
        var res = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var id in pins.All)
        {
            if (!T.TryGetValue(id, out var t))
            {
                continue;
            }

            if (pins.Arrived.Contains(id))
            {
                res[id] = Texts.Pack("You requested it: it just arrived");
                continue;
            }

            if (t.Kind == TitleKind.Series)
            {
                res[id] = Texts.Pack("New episodes");
                continue;
            }

            // next part of a saga: the previous part the account watched or liked
            var prev = Recommender.Franchise(ctx.Ds, id) is { } f && ctx.Ds.Collections.TryGetValue(f.Id, out var parts)
                ? parts.Where(p => p != id && T.TryGetValue(p, out var pt) && Sagas.Order(pt, t) < 0 && sig.GetValueOrDefault(p) > 0).OrderBy(p => T[p], Comparer<Title>.Create(Sagas.Order)).LastOrDefault()
                : null;
            res[id] = prev is null ? Texts.Pack("Next part of a saga you follow") : Texts.Pack("Sequel to {0}", T[prev].Name);
        }

        // titles that can serve as an explanation: watched or liked (a title only requested explains another badly)
        static bool Known(Interaction? x) => x is not null && (x.Played || x.Episodes > 0 || x.Completion > 0 || x.Favorite || x.Rating is > 0);
        var liked = sig.Where(e => e.Value > 0 && vec.ContainsKey(e.Key) && T.TryGetValue(e.Key, out var lt) && !lt.External && Known(hist.GetValueOrDefault(e.Key)))
            .OrderByDescending(e => e.Value).ThenBy(e => e.Key, StringComparer.Ordinal).Take(Anchors).Select(e => e.Key).ToList();

        foreach (var (row, ids) in rows)
        {
            foreach (var id in ids)
            {
                if (res.ContainsKey(id) || !T.TryGetValue(id, out var t))
                {
                    continue;
                }

                // anchored section: « Because you liked X »; otherwise the row's own reason
                string? why = anchorIds.TryGetValue(row, out var a) && T.TryGetValue(a, out var at)
                    ? Texts.Pack(Exploration.BecauseTemplate(hist.GetValueOrDefault(a)), at.Name)
                    : rowReason(row);

                if (why is null && vec.TryGetValue(id, out var v))
                {
                    // the closest liked title, if it is clearly alike
                    string? best = null;
                    double bs = ExplainSimilarity;
                    foreach (var l in liked)
                    {
                        double d = v.Dot(vec[l]);
                        if (d > bs && ctx.Genres.Of(t, T[l]) > 0)
                        {
                            (best, bs) = (l, d);
                        }
                    }

                    if (best is not null)
                    {
                        why = Texts.Pack(Exploration.BecauseTemplate(hist.GetValueOrDefault(best)), T[best].Name);
                    }
                }

                if (why is not null)
                {
                    res[id] = why;
                }
            }
        }

        return res;
    }
}
