using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Configuration;
using Jellyfin.Plugin.RecoPlus.Service;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>Sagas in an account's whole computation: which part is offered, where the account stands, copies of a title.</summary>
public class SagaProgressTests
{
    private const double Now = 1_790_000_000;

    internal static Title Film(string id, string name, int year, string genre = "Horror", double added = 300, double? released = null, params string[] tags)
        => new() { Id = id, Name = name, Year = year, Kind = TitleKind.Movie, Genres = new[] { genre }, Tags = new[] { "k0", "own" + id }.Concat(tags).ToArray(), Added = Now - (added * Core.Day), Released = released };

    internal static Interaction Watched(string id, double days)
        => new() { Title = id, Played = true, Completion = 1, Start = Now - ((days + 1) * Core.Day), Last = Now - (days * Core.Day) };

    internal static UserRecs Compute(Action<Dataset, Dictionary<string, Interaction>> change, Action<PluginConfiguration>? settings = null, Dictionary<string, string[]>? copies = null)
    {
        var (run, job, _) = AccountComputationTests.Snapshot(settings: settings, change: change, copies: copies);
        return RecoService.AccountRecs(run, job);
    }

    private static void ThreeParts(Dataset ds, double addedLast = 300)
    {
        ds.Titles["s1"] = Film("s1", "Saga 1", 2001);
        ds.Titles["s2"] = Film("s2", "Saga 2", 2004, added: addedLast);
        ds.Titles["s3"] = Film("s3", "Saga 3", 2008, added: addedLast);
        ds.Collections["saga"] = new List<string> { "s1", "s2", "s3" };
    }

    private static List<string> Shown(UserRecs r) => r.Rows.Values.SelectMany(x => x).Concat(r.Ranked).Distinct().ToList();

    [Fact]
    public void APartWaitsForTheOnePinnedInFront()
    {
        var r = Compute((ds, h) =>
        {
            ThreeParts(ds, addedLast: 2);
            h["s1"] = Watched("s1", 30);
        });
        Assert.Contains("s2", r.Pinned);
        Assert.DoesNotContain("s3", Shown(r));
    }

    [Fact]
    public void APartWaitsForTheOneOnTheWatchlist()
    {
        var r = Compute((ds, h) =>
        {
            ThreeParts(ds);
            h["s1"] = new Interaction { Title = "s1", Watchlisted = Now - (2 * Core.Day) };
        });
        Assert.DoesNotContain("s2", Shown(r));
        Assert.DoesNotContain("s3", Shown(r));
    }

    [Fact]
    public void APartDoesNotWaitForOneTheAccountHid()
    {
        var r = Compute((ds, h) =>
        {
            ThreeParts(ds);
            h["s1"] = Watched("s1", 30);
            h["s2"] = new Interaction { Title = "s2", Hidden = true };
        });
        Assert.DoesNotContain("s2", Shown(r));
        Assert.Contains("s3", Shown(r));
    }

    [Fact]
    public void APartWaitsForTheOneStoppedHalfway()
    {
        var r = Compute((ds, h) =>
        {
            ThreeParts(ds);
            h["s1"] = new Interaction { Title = "s1", Completion = 0.4, Start = Now - Core.Day, Last = Now - Core.Day };
        });
        Assert.DoesNotContain("s2", Shown(r));
    }

    [Fact]
    public void APartDoesNotWaitForOneTheAccountCannotOpenOrWatchedInAnotherCopy()
    {
        // the first part watched in 4K, its other copy never opened: the second one is next
        var pair = new[] { "s1", "s1uhd" };
        var r = Compute((ds, h) =>
        {
            ThreeParts(ds);
            ds.Titles["s1uhd"] = Film("s1uhd", "Saga 1", 2001);
            ds.Collections["saga"].Add("s1uhd");
            h["s1uhd"] = Watched("s1uhd", 30);
        }, copies: new() { ["s1"] = pair, ["s1uhd"] = pair });
        Assert.Contains("s2", Shown(r));
        Assert.DoesNotContain("s1", Shown(r));

        // the first part in a library closed to the account: never offered, so never waited for
        var (run, job, _) = AccountComputationTests.Snapshot(change: (ds, _) => ThreeParts(ds));
        job.Accessible.Remove("s1");
        Assert.Contains("s2", Shown(RecoService.AccountRecs(run, job)));
    }

    [Fact]
    public void ARequestWatchedInItsOtherCopyIsNotPutInFrontAndOneCopyOnlyIsOffered()
    {
        var pair = new[] { "hd", "uhd" };
        void Two(Dataset ds)
        {
            foreach (var id in pair)
            {
                ds.Titles[id] = Film(id, "Film", 2020, "Comedy", added: 2);
            }
        }

        var copies = new Dictionary<string, string[]> { ["hd"] = pair, ["uhd"] = pair };
        var r = Compute((ds, h) =>
        {
            Two(ds);
            h["hd"] = new Interaction { Title = "hd", Requested = Now - (5 * Core.Day) };
            h["uhd"] = Watched("uhd", 1);
        }, copies: copies);
        Assert.DoesNotContain("hd", r.Pinned);
        Assert.DoesNotContain("hd", Shown(r));
        Assert.DoesNotContain("uhd", Shown(r));

        // still arrived for the account that watched neither, and a single copy of a film nobody asked for
        Assert.Contains("hd", Compute((ds, h) =>
        {
            Two(ds);
            h["hd"] = new Interaction { Title = "hd", Requested = Now - (5 * Core.Day) };
        }, copies: copies).Pinned);
        Assert.Single(Shown(Compute((ds, _) => Two(ds), copies: copies)), pair.Contains);
    }

    [Fact]
    public void ForYouWithAFilterKeepsOneTitlePerSaga()
    {
        var r = Compute((ds, _) =>
        {
            for (int i = 0; i < 5; i++)
            {
                ds.Titles["s" + i] = Film("s" + i, "Saga " + i, 1999 + i, "Western");
            }

            ds.Titles["w"] = Film("w", "West", 1970, "Western");
            ds.Collections["saga"] = Enumerable.Range(0, 5).Select(i => "s" + i).ToList();
        }, c => c.HomeSections.First(x => x.Id == HomeRows.PourToi).Genres = new() { "Western" });
        Assert.Equal(new[] { "s0", "w" }, r.Rows[HomeRows.PourToi].OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void TwoPartsOfTheSameYearComeInTheOrderOfTheirDates()
    {
        var r = Compute((ds, _) =>
        {
            ds.Titles["p1"] = Film("p1", "Zeta, the beginning", 2008, released: 1_224_633_600);
            ds.Titles["p2"] = Film("p2", "Alpha, the end", 2008, released: 1_227_052_800);
            ds.Collections["saga"] = new List<string> { "p1", "p2" };
        });
        Assert.Contains("p1", r.Ranked);
        Assert.DoesNotContain("p2", Shown(r));
    }

    [Fact]
    public void AYearNoCalendarHasIsAnUnknownDate()
    {
        foreach (var year in new[] { 0, -3, 20015 })
        {
            var titles = new Dictionary<string, Title> { ["a"] = Film("a", "Aaaa", year), ["b"] = Film("b", "Bbbb", 2000) };
            var r = Sagas.Refine(titles, new Dictionary<string, List<string>> { ["box"] = new() { "a", "b" } }, new Dictionary<string, int>());
            Assert.Equal(new[] { "b", "a" }, r.Collections.Values.Single());
        }
    }

    [Fact]
    public void ALikedTitleWithoutCloseOnesInOneSectionStillServesTheNext()
    {
        var (ctx, vec, cands, sc) = HomeRowsTests.Setup();
        // three series left for the first section, every film for the second
        var kept = cands.Where(x => ctx.Ds.Titles[x].Kind == TitleKind.Movie).Concat(cands.Where(x => ctx.Ds.Titles[x].Kind == TitleKind.Series).Take(3)).ToHashSet(StringComparer.Ordinal);
        var ordered = kept.OrderByDescending(x => sc[x]).ThenBy(x => x, StringComparer.Ordinal).ToList();
        var o = new RowOptions { Size = 10 };
        o.Sections.Add(new SectionSpec { Id = "ParceQue1", Anchored = true, Kind = KindFilter.Series, MinTitles = 4 });
        o.Sections.Add(new SectionSpec { Id = "ParceQue2", Anchored = true, Kind = KindFilter.Movies, MinTitles = 4 });
        var r = HomeRows.Allocate(ctx, vec, "u", new List<string>(), ordered, sc, o);
        Assert.Empty(r.Rows["ParceQue1"]);
        Assert.NotEmpty(r.Rows["ParceQue2"]);
    }

    [Fact]
    public void ATitleWatchedLongAgoIsNotReplacedByAnotherPart()
    {
        var (ctx, vec, cands, sc) = HomeRowsTests.Setup();
        ctx.Ds.Collections["saga"] = new List<string> { "001", "010" };
        ctx.Ds.LinkCollections();
        var ordered = cands.OrderByDescending(x => sc[x]).ThenBy(x => x, StringComparer.Ordinal).ToList();
        Assert.Contains("010", ordered);
        Assert.DoesNotContain("001", ordered);
        var o = new RowOptions { Size = 3 };
        o.Sections.Add(new SectionSpec { Id = HomeRows.Tendances, Source = SectionSource.List, Kind = KindFilter.Both, List = new[] { "001", "105", "106" }, Revivable = new HashSet<string> { "001" } });
        Assert.Equal("001", HomeRows.Allocate(ctx, vec, "u", new List<string>(), ordered, sc, o).Rows[HomeRows.Tendances][0]);
    }

    [Fact]
    public void TitlesMarkedInBulkAreNotTheCurrentTaste()
    {
        double[] Taste(bool bulk)
        {
            var ds = HomeRowsTests.Setup().Item1.Ds;
            var h = ds.Users["u"];
            h.Clear();
            for (int i = 1; i <= 5; i++)
            {
                h[$"2{i:00}"] = Watched($"2{i:00}", i + 1);
            }

            for (int i = 1; bulk && i <= 10; i++)
            {
                h[$"0{i:00}"] = new Interaction { Title = $"0{i:00}", Played = true, Completion = 1, Start = Now - 3600 + i, Last = Now - 3600 + i };
            }

            Core.MarkBackfill(h.Values);
            var s = new EngineSettings { WShortTerm = 1 };
            return Recommender.Compute(new Context(ds, Now, ds.Users, s), Core.BuildVectors(ds.Titles, s), "u", new[] { "230", "030" }, s).St;
        }

        Assert.True(Taste(false)[0] > 0.1);
        Assert.Equal(Taste(false)[0], Taste(true)[0], 2);
        Assert.Equal(0, Taste(true)[1], 2);
    }
}
