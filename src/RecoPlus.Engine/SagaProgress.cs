using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>
/// Where an account stands in its sagas: the parts it has watched (in any copy of the title), and those it still has to
/// watch but that no row offers, which later parts must wait for.
/// </summary>
/// <param name="titles">Every title of the computation.</param>
/// <param name="history">The account's history.</param>
/// <param name="copies">Copies of a title in the library (HD and 4K…), itself included.</param>
public sealed class SagaProgress(IReadOnlyDictionary<string, Title> titles, IReadOnlyDictionary<string, Interaction> history, IReadOnlyDictionary<string, string[]> copies)
{
    /// <summary>
    /// Watched here, or marked as known from elsewhere (rated, favourite): the next part can be offered. A title only
    /// requested or on the watchlist is still to watch, whatever the taste it shows.
    /// </summary>
    public bool Seen(string id) => SeenAlone(id) || (copies.TryGetValue(id, out var all) && all.Any(SeenAlone));

    /// <summary>
    /// Parts still to watch that the account could watch but that are not among the titles offered (held back after a
    /// request, stopped halfway): no later part is offered before them. One the account hid is not waited for: often known from
    /// elsewhere, it would end the saga for good, without a word.
    /// </summary>
    /// <param name="ds">Dataset (sagas).</param>
    /// <param name="offered">Titles that can be offered.</param>
    /// <param name="reachable">The account can watch this title, and the lists are allowed to hold it.</param>
    /// <param name="sagaMax">Largest size of a saga.</param>
    public HashSet<string> Waiting(Dataset ds, IReadOnlySet<string> offered, Func<string, bool> reachable, int sagaMax)
        => ds.Collections.Where(c => c.Value.Count >= 2 && Sagas.IsSaga(ds, (c.Value.Count, c.Key), sagaMax)).SelectMany(c => c.Value)
            .Where(id => titles.TryGetValue(id, out var t) && !t.External && !offered.Contains(id) && reachable(id) && !Seen(id) && !(history.TryGetValue(id, out var x) && x.Hidden)
                && !(copies.TryGetValue(id, out var all) && all.Any(offered.Contains)))
            .ToHashSet(StringComparer.Ordinal);

    private bool SeenAlone(string id)
        => history.TryGetValue(id, out var x) && titles.TryGetValue(id, out var t)
            && (HomeRows.Watched(x, t) || x.Rating is not null || x.Favorite || x.FavSeasons > 0 || x.FavEpisodes > 0);
}
