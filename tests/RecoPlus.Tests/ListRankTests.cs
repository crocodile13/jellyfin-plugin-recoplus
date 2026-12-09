using System.Linq;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// List rank (relative ranks of audience and rating, best share kept): neutral by default (TMDb's order), each title
/// compared with the other titles read rather than with a fixed threshold.
/// </summary>
public class ListRankTests
{
    private static double Raw(double rating, int votes) => rating;

    [Fact]
    public void ByDefaultAListKeepsTmdbOrder()
    {
        var s = new HomeSection().Sanitized();
        Assert.Equal(ListRanking.Tmdb, s.Ranking);
        Assert.Equal((0.4, 0.7), (s.QualityShare, s.KeepShare));
        Assert.All(HomeSection.Presets(), p => Assert.Equal(ListRanking.Tmdb, p.Ranking));
    }

    [Fact]
    public void PercentilesGiveTiesTheSameRank()
    {
        Assert.Equal(new[] { 0.25, 0.75, 0.75, 1.0 }, ListRank.Percentiles(new double[] { 1, 5, 5, 9 }));
        Assert.Equal(new[] { 1.0 }, ListRank.Percentiles(new double[] { double.NaN }));
    }

    [Fact]
    public void TheBestShareIsKeptAndTheRatingWeighsAgainstTheAudience()
    {
        // 0: much watched, badly rated; 1: little watched, very well rated; 2: average everywhere; 3: neither
        var items = new[] { new ListRank.Item(300, 5.0, 900), new ListRank.Item(20, 8.5, 900), new ListRank.Item(100, 7.0, 900), new ListRank.Item(10, 4.0, 900) };
        Assert.Equal(new[] { 0, 2 }, ListRank.Order(items, qualityShare: 0, keepShare: 0.5, Raw));   // public seul
        Assert.Equal(new[] { 1, 2 }, ListRank.Order(items, qualityShare: 1, keepShare: 0.5, Raw));   // note seule
        // rating share 40 %: audience 1 and rating 0.5 → 0.8; average everywhere → 0.75; little watched very well rated → 0.7;
        // neither audience nor rating → 0.25, dropped
        Assert.Equal(new[] { 0, 2, 1 }, ListRank.Order(items, 0.4, 0.75, Raw));
        Assert.Single(ListRank.Order(items, 0.4, 0.0, Raw));                                         // at least one title
        Assert.Empty(ListRank.Order(System.Array.Empty<ListRank.Item>(), 0.4, 0.7, Raw));
    }

    [Fact]
    public void AFewVotesDoNotMakeARatingTrusted()
    {
        // 9.5 on 2 votes does not beat 8.0 on 5,000 votes with the reliable rating of recent releases
        var items = new[] { new ListRank.Item(50, 9.5, 2), new ListRank.Item(50, 8.0, 5000) };
        Assert.Equal(1, ListRank.Order(items, qualityShare: 1, keepShare: 0.5, Releases.ConfidentRating).Single());
    }
}
