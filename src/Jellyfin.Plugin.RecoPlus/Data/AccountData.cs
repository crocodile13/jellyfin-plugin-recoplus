using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Everything Reco+ keeps per account, listed in one place: forgotten together for a deleted account, erased on the
/// administrator's request, on disk right away. A new per-account store is added here, or it would outlive its account.
/// </summary>
public sealed class AccountData(ActivityStore activity, ImpressionStore impressions, RecoLedger ledger, HistoryStore firstStarts, UserPrefsStore prefs)
{
    /// <summary>The kinds the administrator can erase (the account's preferences go with the account only).</summary>
    public static readonly string[] Kinds = { "activity", "impressions", "ledger", "history" };

    /// <summary>Forgets the accounts that no longer exist (only those of <paramref name="existing"/> stay), on disk right away.</summary>
    public void Retain(IReadOnlySet<string> existing)
    {
        if (ledger.Retain(existing) > 0)
        {
            ledger.Flush();
        }

        if (impressions.Retain(existing) > 0)
        {
            impressions.Flush();
        }

        if (activity.Retain(existing) > 0)
        {
            activity.Flush();
        }

        prefs.Retain(existing);
        firstStarts.Retain(existing);
    }

    /// <summary>
    /// Erases these kinds for these accounts (null: every account), on disk right away. Returns the data sets erased and
    /// whether the erasure is on disk (false: the data folder refused it; erased in memory, written at the next try).
    /// </summary>
    public (int Erased, bool Written) Erase(IReadOnlySet<string> kinds, IReadOnlyCollection<string>? users)
    {
        int n = 0;
        n += kinds.Contains("activity") ? (users is null ? activity.ForgetAll() : activity.ForgetUsers(users)) : 0;
        n += kinds.Contains("impressions") ? (users is null ? impressions.ForgetAll() : impressions.ForgetUsers(users)) : 0;
        n += kinds.Contains("ledger") ? (users is null ? ledger.ForgetAll() : ledger.ForgetUsers(users)) : 0;
        n += kinds.Contains("history") ? (users is null ? firstStarts.ForgetAll() : firstStarts.ForgetUsers(users)) : 0;
        // each store wrote when it forgot; asking again tells whether it is on disk (nothing pending) or still refused
        bool written = (!kinds.Contains("activity") || activity.Flush()) & (!kinds.Contains("impressions") || impressions.Flush())
                       & (!kinds.Contains("ledger") || ledger.Flush()) & (!kinds.Contains("history") || firstStarts.Flush());
        return (n, written);
    }
}
