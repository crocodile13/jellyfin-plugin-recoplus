using System;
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

    /// <summary>Days a file set aside because it could not be read (<see cref="JsonFile"/>) is kept, for the administrator.</summary>
    public const double SetAsideDays = 30;

    /// <summary>The plugin's data folder (null while the plugin is not ready).</summary>
    internal Func<string?> Folder { get; init; } = () => Plugin.Instance?.DataFolderPath;

    // each erasable kind and its store, in the order of Kinds (tested)
    private readonly (string Kind, Func<int> ForgetAll, Func<IEnumerable<string>, int> ForgetUsers, Func<bool> Flush)[] _erasable =
    {
        ("activity", activity.ForgetAll, activity.ForgetUsers, activity.Flush),
        ("impressions", impressions.ForgetAll, impressions.ForgetUsers, impressions.Flush),
        ("ledger", ledger.ForgetAll, ledger.ForgetUsers, ledger.Flush),
        ("history", firstStarts.ForgetAll, firstStarts.ForgetUsers, firstStarts.Flush),
    };

    /// <summary>The kinds erased, in order (one per store).</summary>
    internal IEnumerable<string> ErasableKinds => _erasable.Select(e => e.Kind);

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
        if (Folder() is { } folder)
        {
            JsonFile.EraseSetAside(folder, SetAsideDays);
        }
    }

    /// <summary>Forgets an account deleted from Jellyfin, everywhere and on disk right away.</summary>
    public void Forget(string userKey)
    {
        Erase(Kinds.ToHashSet(StringComparer.Ordinal), new[] { userKey });
        prefs.ForgetUser(userKey);
    }

    /// <summary>
    /// Erases these kinds for these accounts (null: every account), on disk right away. Returns the data sets erased and
    /// whether the erasure is on disk (false: the data folder refused it; erased in memory, written at the next try).
    /// </summary>
    public (int Erased, bool Written) Erase(IReadOnlySet<string> kinds, IReadOnlyCollection<string>? users)
    {
        var chosen = _erasable.Where(e => kinds.Contains(e.Kind)).ToList();
        int n = chosen.Sum(e => users is null ? e.ForgetAll() : e.ForgetUsers(users));
        // the copies set aside hold the same data, and cannot be sorted by account: all of them, the secrets' aside (no account's)
        if (Folder() is { } folder)
        {
            JsonFile.EraseSetAside(folder, 0, SecretStore.FileName);
        }

        // each store wrote when it forgot; asking again tells whether it is on disk (every store asked, even after a refusal)
        var onDisk = chosen.Select(e => e.Flush()).ToList();
        return (n, onDisk.All(x => x));
    }
}
