using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// Diversity in each section: applied after the section's filters, on its free titles only, at its strength; off
/// (common setting), the section keeps the order of the account's list, as before.
/// </summary>
public class SectionDiversityTests
{
    private static (HomeRows.Result R, List<string> Ordered, Context Ctx) Run(RowOptions o) => CustomSectionTests.Run(o);

    private static SectionSpec Animation(Context ctx, SectionOrderBy order = SectionOrderBy.Taste, bool anchored = false, double diversity = 1)
    {
        var titles = ctx.Ds.Titles;
        return new SectionSpec { Id = "Perso1", Size = 6, OrderBy = order, Anchored = anchored, Diversity = diversity, Accept = id => titles[id].Genres.Contains("Animation") };
    }

    [Fact]
    public void OffTheSectionKeepsTheAccountOrder()
    {
        var ctx = HomeRowsTests.Setup().Ctx;
        var (r, ordered, _) = Run(new RowOptions { Size = 6, Sections = { Animation(ctx) } });
        Assert.Equal(ordered.Where(id => ctx.Ds.Titles[id].Genres.Contains("Animation")).Take(r.Rows["Perso1"].Count), r.Rows["Perso1"]);
    }

    [Fact]
    public void OnTheSectionIsRankedOnItsOwnFreeTitlesAtItsStrength()
    {
        var ctx = HomeRowsTests.Setup().Ctx;
        var calls = new List<(List<string> Ids, double Factor, int N, bool Saga)>();
        var o = new RowOptions
        {
            Size = 6,
            Sections = { new SectionSpec { Id = HomeRows.PourToi, Pins = true, Size = 6 }, Animation(ctx, diversity: 0.5) },
            // test ranking: the reverse order, to see that it is followed
            Diversify = (ids, f, n, saga) => { calls.Add((ids.ToList(), f, n, saga)); return ids.Reverse().Take(n).ToList(); },
        };
        var (r, _, _) = Run(o);
        var call = Assert.Single(calls);
        Assert.Equal(0.5, call.Factor);
        Assert.True(call.Saga);                                                             // the section's saga rule
        Assert.All(call.Ids, id => Assert.Contains("Animation", ctx.Ds.Titles[id].Genres));
        Assert.Empty(call.Ids.Intersect(r.Rows[HomeRows.PourToi]));                         // only its free titles
        Assert.Equal(call.Ids.AsEnumerable().Reverse().Take(r.Rows["Perso1"].Count), r.Rows["Perso1"]);
    }

    [Fact]
    public void NotWhereTasteDoesNotMakeTheOrder()
    {
        var ctx = HomeRowsTests.Setup().Ctx;
        int calls = 0;
        List<string> Count(IReadOnlyList<string> ids, double f, int n, bool saga) { calls++; return ids.Take(n).ToList(); }
        foreach (var spec in new[] { Animation(ctx, SectionOrderBy.Added), Animation(ctx, anchored: true) })
        {
            Run(new RowOptions { Size = 6, Sections = { spec }, Diversify = Count });
        }

        Assert.Equal(0, calls);
    }

    [Fact]
    public void ZeroStrengthIsThePureTasteOrderAndStrongerSpreadsTheRow()
    {
        var (ctx, vec, cands, sc) = HomeRowsTests.Setup();
        var s = new EngineSettings { Mmr = 0.6, Diversity = DiversityMode.Fixed, Saga = false };
        Assert.Equal(0, s.WithDiversity(0).Mmr);
        Assert.Equal(1.2, s.WithDiversity(2).Mmr, 9);
        Assert.Equal(1.0, new EngineSettings { CalibrationStrength = 0.8 }.WithDiversity(3).CalibrationStrength);
        var pure = Recommender.Rank(ctx, vec, cands, sc, 10, s.WithDiversity(0), "u");
        Assert.Equal(cands.OrderByDescending(c => sc[c]).ThenBy(c => c, StringComparer.Ordinal).Take(10), pure);
        Assert.NotEqual(pure, Recommender.Rank(ctx, vec, cands, sc, 10, s.WithDiversity(3), "u"));
    }
}
