using System.Linq;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// Rang de liste (rangs relatifs du public et de la note, meilleure part gardée) : neutre par défaut (ordre de TMDb),
/// chaque titre comparé aux autres titres lus plutôt qu'à un seuil fixe.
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
        // 0 : très regardé, mal noté ; 1 : peu regardé, très bien noté ; 2 : moyen partout ; 3 : ni l'un ni l'autre
        var items = new[] { new ListRank.Item(300, 5.0, 900), new ListRank.Item(20, 8.5, 900), new ListRank.Item(100, 7.0, 900), new ListRank.Item(10, 4.0, 900) };
        Assert.Equal(new[] { 0, 2 }, ListRank.Order(items, qualityShare: 0, keepShare: 0.5, Raw));   // public seul
        Assert.Equal(new[] { 1, 2 }, ListRank.Order(items, qualityShare: 1, keepShare: 0.5, Raw));   // note seule
        // part de la note 40 % : public 1 et note 0,5 → 0,8 ; moyen partout → 0,75 ; peu regardé très bien noté → 0,7 ;
        // ni public ni note → 0,25, écarté
        Assert.Equal(new[] { 0, 2, 1 }, ListRank.Order(items, 0.4, 0.75, Raw));
        Assert.Single(ListRank.Order(items, 0.4, 0.0, Raw));                                         // au moins un titre
        Assert.Empty(ListRank.Order(System.Array.Empty<ListRank.Item>(), 0.4, 0.7, Raw));
    }

    [Fact]
    public void AFewVotesDoNotMakeARatingTrusted()
    {
        // 9,5 sur 2 votes ne bat pas 8,0 sur 5 000 votes avec la note fiable des sorties récentes
        var items = new[] { new ListRank.Item(50, 9.5, 2), new ListRank.Item(50, 8.0, 5000) };
        Assert.Equal(1, ListRank.Order(items, qualityShare: 1, keepShare: 0.5, Releases.ConfidentRating).Single());
    }
}
