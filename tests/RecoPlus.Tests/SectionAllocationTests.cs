using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>Répartition par sections (1.5.0) : ce que chaque section peut régler, quelle que soit sa source.</summary>
public class SectionAllocationTests
{
    private static (HomeRows.Result R, List<string> Ordered, Context Ctx) Run(params SectionSpec[] specs) => Run(new RowOptions { Size = 8, Sections = specs.ToList() });

    private static (HomeRows.Result R, List<string> Ordered, Context Ctx) Run(RowOptions o)
    {
        var (ctx, vec, cands, sc) = HomeRowsTests.Setup();
        var ordered = cands.OrderByDescending(c => sc[c]).ThenBy(c => c, StringComparer.Ordinal).ToList();
        return (HomeRows.Allocate(ctx, vec, "u", ordered.Take(20).ToList(), ordered, sc, o), ordered, ctx);
    }

    [Fact]
    public void AnchoredSectionsTakeDifferentLikedTitlesInPriorityOrderWhateverTheirSource()
    {
        var (_, ordered, _) = Run();
        // une section ancrée sur une liste du moment : les titres de la liste qui ressemblent au titre aimé ; puis une
        // section ancrée sur le classement, qui prend le titre aimé suivant
        var list = new SectionSpec { Id = "Perso1", Source = SectionSource.List, List = ordered.Take(25).ToList(), Anchored = true };
        var rank = new SectionSpec { Id = "ParceQue1", Anchored = true, MinTitles = HomeRows.MinBecause };
        var (r, _, _) = Run(list, rank);
        Assert.True(r.AnchorIds.TryGetValue("Perso1", out var anchorList));
        Assert.True(r.AnchorIds.TryGetValue("ParceQue1", out var anchorRank));
        Assert.NotEqual(anchorList, anchorRank);
        Assert.All(r.Rows["Perso1"], id => Assert.Contains(id, ordered.Take(25)));
        Assert.DoesNotContain(r.AnchorIds["Perso1"], r.Rows["Perso1"]);
        // inversées dans l'ordre de priorité : le premier titre aimé va à la section du classement
        var (r2, _, _) = Run(rank, list);
        Assert.Equal(r.AnchorIds["Perso1"], r2.AnchorIds["ParceQue1"]);
        // pas assez de titres proches du titre aimé (minimum trop haut) : titre aimé suivant, puis rangée vide
        var (r3, _, _) = Run(new SectionSpec { Id = "Perso2", Anchored = true, MinTitles = 60 });
        Assert.Empty(r3.Rows["Perso2"]);
        Assert.False(r3.AnchorIds.ContainsKey("Perso2"));
    }

    [Fact]
    public void TheSimilarityShareMovesAnAnchoredSectionBetweenLikenessAndTaste()
    {
        var a = Run(new SectionSpec { Id = "P", Anchored = true, SimilarityShare = 1 }).R.Rows["P"];
        var b = Run(new SectionSpec { Id = "P", Anchored = true, SimilarityShare = 0 }).R.Rows["P"];
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void AMinimumOfTitlesHidesAnySectionThatHasTooFewAndReservesNothing()
    {
        var (ctx0, _, _, _) = HomeRowsTests.Setup();
        // arrivées des 60 derniers jours : peu de titres ; avec un minimum de 50, rangée vide et rien de réservé
        var few = new SectionSpec { Id = "Perso1", Source = SectionSource.New, NewDays = 60, MinTitles = 50 };
        var after = new SectionSpec { Id = "Suite" };
        var (r, _, _) = Run(few, after);
        Assert.Empty(r.Rows["Perso1"]);
        var (free, _, _) = Run(new SectionSpec { Id = "Perso1", Source = SectionSource.New, NewDays = 60 }, after);
        Assert.NotEmpty(free.Rows["Perso1"]);
        // la suite du classement est exactement celle qu'elle serait sans la section vide
        var (alone, _, _) = Run(after);
        Assert.Equal(alone.Rows["Suite"], r.Rows["Suite"]);
        Assert.NotNull(ctx0);
    }

    [Fact]
    public void ARankingSectionWithItsOwnTopOfListUsesItsOwnPresentedList()
    {
        var (_, ordered, _) = Run();
        // sa propre liste présentée (une autre composition du haut de liste) : à la place de celle du compte
        var own = ordered.Skip(5).Take(20).Concat(ordered.Take(5)).ToList();
        var ownOrdered = own.Concat(ordered.Skip(25)).ToList();
        var (r, _, _) = Run(new SectionSpec { Id = "PourToi", Pins = true, Presented = own, Ordered = ownOrdered });
        Assert.Equal(own.Take(8), r.Rows["PourToi"].Take(8));
        var (shared, _, _) = Run(new SectionSpec { Id = "PourToi", Pins = true });
        Assert.Equal(ordered.Take(8), shared.Rows["PourToi"].Take(8));
        // une section du classement qui n'en porte pas : son ordre propre
        var (plain, _, _) = Run(new SectionSpec { Id = "Perso1", Ordered = ownOrdered });
        Assert.Equal(ownOrdered.Take(8), plain.Rows["Perso1"].Take(8));
    }

    [Fact]
    public void NewArrivalsCanBeLimitedToTheTopOfTheRanking()
    {
        var (all, _, _) = Run(new SectionSpec { Id = "N", Source = SectionSource.New, NewDays = 400 });
        var (top, _, _) = Run(new SectionSpec { Id = "N", Source = SectionSource.New, NewDays = 400, NewTopShare = 0.1 });
        Assert.True(top.Rows["N"].Count < all.Rows["N"].Count);
        Assert.All(top.Rows["N"], id => Assert.Contains(id, all.Rows["N"]));
    }

    [Fact]
    public void RepeatsArePerSectionWithinTheGlobalLimit()
    {
        // une rangée ne reprend jamais la rangée juste au-dessus : une section entre les deux
        var first = new SectionSpec { Id = "A" };
        var between = new SectionSpec { Id = "C", Source = SectionSource.New, NewDays = 400, OrderBy = SectionOrderBy.Added };
        SectionSpec Second(double share) => new() { Id = "B", OrderBy = SectionOrderBy.Rating, RepeatShare = share };
        HomeRows.Result R(double share, int max) => Run(new RowOptions { Size = 8, RepeatMax = max, Sections = new() { first, between, Second(share) } }).R;
        Assert.Empty(R(0, 3).Rows["B"].Intersect(R(0, 3).Rows["A"]));          // jamais (par défaut)
        Assert.NotEmpty(R(1, 3).Rows["B"].Intersect(R(1, 3).Rows["A"]));       // parmi tous ses meilleurs
        Assert.Empty(R(1, 1).Rows["B"].Intersect(R(1, 1).Rows["A"]));          // une rangée au plus par titre : aucune reprise
    }

    [Fact]
    public void AFilteredPinsSectionKeepsItsFilterAndFillsFromTheRestOfTheRanking()
    {
        var (ctx, _, _, _) = HomeRowsTests.Setup();
        var t = ctx.Ds.Titles;
        var (r, _, _) = Run(new SectionSpec { Id = "PourToi", Pins = true, Accept = id => t[id].Kind == TitleKind.Series });
        Assert.NotEmpty(r.Rows["PourToi"]);
        Assert.All(r.Rows["PourToi"], id => Assert.Equal(TitleKind.Series, t[id].Kind));
    }
}
