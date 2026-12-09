using System;
using System.Collections.Generic;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>What an account's history rules out, and dates as Unix seconds.</summary>
public class HistoryRulesTests
{
    private static Dictionary<string, Interaction> H(Interaction x) => new(StringComparer.Ordinal) { [x.Title] = x };

    [Fact]
    public void WatchedOrDismissedIsSeenAWantedTitleIsNot()
    {
        Assert.True(HistoryRules.Seen(H(new Interaction { Title = "a", Completion = 0.1 }), "a"));
        Assert.True(HistoryRules.Seen(H(new Interaction { Title = "a", Hidden = true }), "a"));
        Assert.True(HistoryRules.Seen(H(new Interaction { Title = "a", Rating = -1 }), "a"));
        Assert.True(HistoryRules.Seen(H(new Interaction { Title = "a", Last = 1_700_000_000 }), "a"), "a play date alone");
        Assert.False(HistoryRules.Seen(H(new Interaction { Title = "a", Watchlisted = 1, Favorite = true }), "a"), "only wanted: still offerable");
        Assert.False(HistoryRules.Seen(H(new Interaction { Title = "a", Played = true }), "b"), "another title");
    }

    [Fact]
    public void MarkedIsKnownUnlessTheConfigurationOffersItAndARequestMayStay()
    {
        var fav = H(new Interaction { Title = "a", Favorite = true });
        Assert.True(HistoryRules.Known(fav, "a", proposeMarked: false));
        Assert.False(HistoryRules.Known(fav, "a", proposeMarked: true));
        var asked = H(new Interaction { Title = "a", Requested = 100 });
        Assert.True(HistoryRules.Known(asked, "a", proposeMarked: false));
        Assert.False(HistoryRules.Known(asked, "a", proposeMarked: false, intentAllowed: true), "a request stays a library candidate");
        Assert.True(HistoryRules.Known(H(new Interaction { Title = "a", Played = true }), "a", proposeMarked: true), "watched: always known");
    }

    [Fact]
    public void ADateOfUnspecifiedKindIsReadAsUtc()
    {
        Assert.Equal(0, Core.Unix(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Unspecified)));
        Assert.Equal(86400.5, Core.Unix(new DateTime(1970, 1, 2, 0, 0, 0, 500, DateTimeKind.Utc)));
    }
}
