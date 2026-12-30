using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Configuration;

// Measure of home activity: what is recorded, for whom, how long.
public partial class PluginConfiguration
{
    /// <summary>
    /// Measure of home activity (cards seen, opened, requested, by section, with the settings of the moment), to rework
    /// the settings; off by default. Turning it off erases nothing (separate erase button).
    /// </summary>
    public bool TrackActivity { get; set; }

    /// <summary>Activity: record the cards seen.</summary>
    public bool ActivityShown { get; set; } = true;

    /// <summary>Activity: record the cards opened.</summary>
    public bool ActivityOpens { get; set; } = true;

    /// <summary>Activity: record the requests made through Reco+'s button.</summary>
    public bool ActivityRequests { get; set; } = true;

    /// <summary>Activity: keep each event's account and title (otherwise totals only, without matched plays).</summary>
    public bool ActivityPerAccount { get; set; } = true;

    /// <summary>Activity: days kept.</summary>
    public int ActivityDays { get; set; } = 90;

    /// <summary>Activity: most events kept per account.</summary>
    public int ActivityMaxEvents { get; set; } = 20000;

    /// <summary>Activity: an opening counts as « started » if the play follows within this many days.</summary>
    public int ActivityStartDays { get; set; } = 7;

    /// <summary>Activity: … and « finished » if the title is watched in full within this many days.</summary>
    public int ActivityFinishDays { get; set; } = 30;

    /// <summary>Activity: only these accounts (identifiers; empty = all those not ignored).</summary>
    public List<string> ActivityAccounts { get; set; } = new();

    /// <summary>Activity: only these sections (identifiers; empty = all).</summary>
    public List<string> ActivitySections { get; set; } = new();

    /// <summary>Users page: the user can refuse that their activity is measured.</summary>
    public bool UserCanSetActivity { get; set; } = true;

    /// <summary>Kinds of events recorded (empty: measure off).</summary>
    public HashSet<string> ActivityKinds() => !TrackActivity ? new HashSet<string>()
        : new[] { (ActivityShown, HomeActivity.Shown), (ActivityOpens, HomeActivity.Open), (ActivityRequests, HomeActivity.Request) }.Where(x => x.Item1).Select(x => x.Item2).ToHashSet(StringComparer.Ordinal);

    /// <summary>Days kept, bounded.</summary>
    public int ActivityKeepDays() => Math.Clamp(ActivityDays, 7, 730);

    /// <summary>Events per account, bounded.</summary>
    public int ActivityMaxPerAccount() => Math.Clamp(ActivityMaxEvents, 1000, 200000);

    /// <summary>
    /// The account (« N » key) is in a list of identifiers of the configuration (with or without dashes); a missing or
    /// malformed list or entry does not count (the configuration may arrive as JSON through the API).
    /// </summary>
    public static bool ListsAccount(IEnumerable<string?>? ids, string userKey)
        => ids is not null && ids.Any(e => Guid.TryParse(e, out var g) && g.ToString("N") == userKey);

    /// <summary>The account is measured: measure on, account neither ignored nor outside the chosen list, and it did not refuse.</summary>
    public bool ActivityFor(string userKey, bool refused)
        => TrackActivity && !ListsAccount(ExcludedUsers, userKey)
           && ((ActivityAccounts?.Count ?? 0) == 0 || ListsAccount(ActivityAccounts, userKey))
           && !(UserCanSetActivity && refused);

    /// <summary>
    /// Count the cards this account sees without opening them (<see cref="TrackImpressions"/>). While its page offers the
    /// choice, a refusal covers them too: the page says « nothing is recorded for your account ».
    /// </summary>
    public bool ImpressionsFor(bool refused) => Enabled && TrackImpressions && !(TrackActivity && UserCanSetActivity && refused);

    /// <summary>Section measured, with every one of its rows (empty: all).</summary>
    public bool ActivitySection(string sectionId) => (ActivitySections?.Count ?? 0) == 0 || ActivitySections!.Contains(HomeRows.StoredSectionOf(sectionId), StringComparer.Ordinal);
}
