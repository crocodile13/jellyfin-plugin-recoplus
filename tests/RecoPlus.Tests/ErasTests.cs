using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// Era correction of TMDb votes: each title compared with the titles of its era, reference interpolated continuously,
/// adjustable strength (0 = raw votes).
/// </summary>
public class ErasTests
{
    // references of a fictional survey: the 2010s at the top, the 1950s voted twenty times less
    private static readonly List<Eras.Reference> Refs = new()
    {
        new(1930, 1_000), new(1970, 4_000), new(1985, 8_000), new(1995, 12_000), new(2005, 16_000), new(2015, 20_000), new(2023, 6_000),
    };

    [Fact]
    public void ReferenceIsTheMedianOfTheMostVoted()
    {
        Assert.Equal(0, Eras.ReferenceOf(Array.Empty<int>()));
        Assert.Equal(5, Eras.ReferenceOf(new[] { 1, 5, 9 }));
        Assert.Equal(30.5, Eras.ReferenceOf(Enumerable.Range(1, 40)));   // the 20 most voted (21 to 40): between 30 and 31
        Assert.Equal(2020.0 + ((Math.Min(2100, 2026) - 2020) / 2.0), Eras.MidYear((2020, 2100), 2026));
    }

    [Fact]
    public void FactorFollowsTheEraContinuouslyAndStrengthScalesIt()
    {
        Assert.Equal(1.0, Eras.Factor(Refs, 2015, 1), 9);                         // most voted era
        Assert.Equal(1.0, Eras.Factor(Refs, 1954, 0), 9);                         // force nulle : votes bruts
        Assert.Equal(1.0, Eras.Factor(Refs, null, 1), 9);                         // without a year
        Assert.Equal(1.0, Eras.Factor(new List<Eras.Reference>(), 1954, 1), 9);   // without a reference
        Assert.Equal(0.05, Eras.Factor(Refs, 1920, 1), 9);                        // before the first: the first
        Assert.Equal(Math.Sqrt(0.05), Eras.Factor(Refs, 1920, 0.5), 9);           // at half strength: the square root
        // between two era middles, interpolated in logarithm: halfway between 8,000 and 12,000, the geometric mean
        Assert.Equal(Math.Sqrt(8_000.0 * 12_000) / 20_000, Eras.Factor(Refs, 1990, 1), 9);
        // no step: two neighbouring years have neighbouring factors
        Assert.True(Math.Abs(Eras.Factor(Refs, 1989, 1) - Eras.Factor(Refs, 1990, 1)) < 0.02);
        // after the most voted era (2015 here), no correction: a 2026 series has not proven itself yet
        Assert.Equal(1.0, Eras.Factor(Refs, 2016, 1), 9);
        Assert.Equal(1.0, Eras.Factor(Refs, 2026, 1), 9);
    }

    [Fact]
    public void NoRatingGraceForANewTitleInAnAllTimeList()
    {
        // 7.6 on 300 votes after two weeks: passes into Trending (minimum rating 6 lowered), never among the best rated of
        // all time (rating 8, no leniency)
        var best = HomeSection.Preset(HomeRows.Meilleurs).Sanitized();
        Assert.False(best.PassesTmdb(true, 5_000, 7.8, 15, Releases.ConfidentRating));
        var trend = HomeSection.Preset(HomeRows.Tendances).Sanitized();
        Assert.True(trend.PassesTmdb(true, 52, 5.8, 5, Releases.ConfidentRating));
    }

    [Fact]
    public void AClassicCatchesUpWithARecentFilmOfTheSameStandingButNotAnObscureOne()
    {
        // Seven Samurai (1954, 3,800 votes) against a 2015 film with 15,000 votes and an obscure 1954 film (300 votes)
        double f54 = Eras.Factor(Refs, 1954, 0.5);
        // 1954 reference interpolated between 1930 and 1970: 1,000 × 4^0.6 ≈ 2,300, i.e. 0.115 of the highest; at half
        // strength, the votes are divided by √0.115 ≈ 0.34: multiplied by nearly 3
        Assert.InRange(Eras.Adjusted(3_800, f54), 11_000, 11_500);
        Assert.True(Eras.Adjusted(3_800, Eras.Factor(Refs, 1954, 1)) > 15_000);   // at full strength, ahead of the 2015 film
        Assert.True(Eras.Adjusted(300, f54) < 5_000);                             // the obscure one stays far from the minimum of 5,000
        Assert.Equal(15_000, Eras.Adjusted(15_000, Eras.Factor(Refs, 2015, 0.5)));
    }
}
