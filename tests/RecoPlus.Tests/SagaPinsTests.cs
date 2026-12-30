using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Configuration;
using Jellyfin.Plugin.RecoPlus.Service;
using RecoPlus.Engine;
using Xunit;
using static RecoPlus.Tests.SagaProgressTests;

namespace RecoPlus.Tests;

/// <summary>What is put in front of « For you » and the sagas: the same rule for the pins as for the rows.</summary>
public class SagaPinsTests
{
    private const double Now = 1_790_000_000;

    // the first part watched a month ago, the third one just added; the second one as given
    private static UserRecs WithSecond(Interaction? second, double added = 300, Action<PluginConfiguration>? settings = null) => Compute((ds, h) =>
    {
        ds.Titles["s1"] = Film("s1", "Saga 1", 2001);
        ds.Titles["s2"] = Film("s2", "Saga 2", 2004, added: added);
        ds.Titles["s3"] = Film("s3", "Saga 3", 2008, added: 2);
        ds.Collections["saga"] = new List<string> { "s1", "s2", "s3" };
        h["s1"] = Watched("s1", 30);
        if (second is not null)
        {
            h["s2"] = second;
        }
    }, settings);

    private static List<string> Rows(UserRecs r) => r.Rows.Values.SelectMany(x => x).ToList();

    [Fact]
    public void APartIsNotPutInFrontOfTheOneToWatchFirst()
    {
        Assert.DoesNotContain("s3", WithSecond(null).Pinned);
        Assert.DoesNotContain("s3", WithSecond(new Interaction { Title = "s2", Completion = 0.2, Start = Now - (5 * Core.Day), Last = Now - (5 * Core.Day) }).Pinned);
        Assert.DoesNotContain("s3", WithSecond(new Interaction { Title = "s2", Watchlisted = Now - (2 * Core.Day) }).Pinned);
        Assert.DoesNotContain("s3", WithSecond(new Interaction { Title = "s2", Requested = Now - (20 * Core.Day) }, added: 10).Pinned);
        Assert.Contains("s3", WithSecond(Watched("s2", 20)).Pinned);                          // watched here
        Assert.Contains("s3", WithSecond(new Interaction { Title = "s2", Rating = 1 }).Pinned);   // or known from elsewhere
    }

    [Fact]
    public void AnArrivedRequestKeptOutOfTheHomeStillComesBeforeTheNextPart()
    {
        var arrived = new Interaction { Title = "s2", Requested = Now - (5 * Core.Day) };
        var r = WithSecond(arrived, added: 1, settings: c => c.HomeArrivedFirst = false);
        Assert.Contains("s2", r.Pinned);            // in the banner
        Assert.DoesNotContain("s3", Rows(r));
    }

    [Fact]
    public void AnArrivedSequelStaysInFrontOfAFilteredForYou()
    {
        // its first part is not in the library: the saga rule would put it after everything else
        var r = Compute((ds, h) =>
        {
            ds.Titles["q"] = Film("q", "Quux Two", 2020, added: 1, tags: "sequel");
            h["q"] = new Interaction { Title = "q", Requested = Now - (5 * Core.Day) };
        }, c => c.HomeSections.First(x => x.Id == HomeRows.PourToi).ExcludeGenres = new() { "Western" });
        Assert.Equal("q", r.Rows[HomeRows.PourToi][0]);
    }

    [Fact]
    public void ANewCopyOfAPartAlreadyThereIsNotNews()
    {
        var pair = new[] { "s2", "s2uhd" };
        List<string> ForYou(double added) => Compute((ds, h) =>
        {
            ds.Titles["s1"] = Film("s1", "Saga 1", 2001);
            ds.Titles["s2"] = Film("s2", "Saga 2", 2004, added: added);
            ds.Titles["s2uhd"] = Film("s2uhd", "Saga 2", 2004, added: 2);
            ds.Collections["saga"] = new List<string> { "s1", "s2", "s2uhd" };
            h["s1"] = Watched("s1", 30);
        }, copies: new() { ["s2"] = pair, ["s2uhd"] = pair }).Rows.Values.SelectMany(x => x).Where(pair.Contains).ToList();
        Assert.True(ForYou(300).Count <= 1);
        Assert.Equal(new[] { "s2" }, ForYou(2));   // both new: one of them
    }

    [Fact]
    public void ASectionThatOffersTheMarkedTitlesChangesNothingInTheOthers()
    {
        List<string> Films(bool offered) => Compute((ds, h) =>
        {
            ds.Titles["s1"] = Film("s1", "Saga 1", 2001);
            ds.Titles["s2"] = Film("s2", "Saga 2", 2004);
            ds.Collections["saga"] = new List<string> { "s1", "s2" };
            h["s1"] = new Interaction { Title = "s1", Rating = 1 };
        }, c => c.HomeSections.First(x => x.Id == HomeRows.Tendances).ProposeMarked = offered).Rows.Where(r => r.Key != HomeRows.Tendances).SelectMany(r => r.Value).ToList();
        Assert.Contains("s2", Films(false));
        Assert.Contains("s2", Films(true));
    }
}
