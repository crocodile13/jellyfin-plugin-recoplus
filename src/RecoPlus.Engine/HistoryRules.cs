using System.Collections.Generic;

namespace RecoPlus.Engine;

/// <summary>What an account's history rules out: a title already watched or dismissed, or already marked.</summary>
public static class HistoryRules
{
    /// <summary>
    /// Already watched or dismissed: watched (even a little), hidden or rated low. A title only wanted (watchlist, old
    /// request, favourite without viewing) stays offerable — it is even the best candidate.
    /// </summary>
    public static bool Seen(IReadOnlyDictionary<string, Interaction> h, string id)
    {
        if (!h.TryGetValue(id, out var x))
        {
            return false;
        }

        bool watched = x.Played || x.Last > 0 || x.Episodes > 0 || x.Completion > 0;   // a play date, 0 = none
        bool dismissed = x.Hidden || x.Rating is < 0;
        return watched || dismissed;
    }

    /// <summary>
    /// Already known to the account, hence not to recommend: watched or dismissed (<see cref="Seen"/>), and — unless the
    /// configuration asks for it — what it already marked: rated (a review or a thumb means a watched title), favourite
    /// (title, season or episode), and outside the library, on the watchlist or requested. These marks stay taste signals
    /// for everything else.
    /// </summary>
    /// <param name="h">History of the account.</param>
    /// <param name="id">Title.</param>
    /// <param name="proposeMarked">Offer the marked titles too.</param>
    /// <param name="intentAllowed">
    /// A requested or set-aside title stays a candidate (library titles): ranked without its own signals and dismissed at
    /// first, it comes back little by little if it is still not watched (<see cref="Recommender.ScoreAll"/>).
    /// </param>
    public static bool Known(IReadOnlyDictionary<string, Interaction> h, string id, bool proposeMarked, bool intentAllowed = false)
    {
        if (Seen(h, id))
        {
            return true;
        }

        if (proposeMarked || !h.TryGetValue(id, out var x))
        {
            return false;
        }

        bool marked = x.Rating is not null || x.Favorite || x.FavSeasons > 0 || x.FavEpisodes > 0;
        bool wanted = x.Watchlisted > 0 || x.Requested > 0;
        return marked || (!intentAllowed && wanted);
    }
}
