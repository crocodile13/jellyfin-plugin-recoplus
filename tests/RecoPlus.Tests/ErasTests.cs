using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// Correction de l'époque des votes TMDb : chaque titre comparé aux titres de son époque, référence interpolée en continu,
/// force réglable (0 = votes bruts).
/// </summary>
public class ErasTests
{
    // références d'un relevé fictif : les années 2010 au plus haut, les années 1950 vingt fois moins votées
    private static readonly List<Eras.Reference> Refs = new()
    {
        new(1930, 1_000), new(1970, 4_000), new(1985, 8_000), new(1995, 12_000), new(2005, 16_000), new(2015, 20_000), new(2023, 6_000),
    };

    [Fact]
    public void ReferenceIsTheMedianOfTheMostVoted()
    {
        Assert.Equal(0, Eras.ReferenceOf(Array.Empty<int>()));
        Assert.Equal(5, Eras.ReferenceOf(new[] { 1, 5, 9 }));
        Assert.Equal(30.5, Eras.ReferenceOf(Enumerable.Range(1, 40)));   // les 20 plus votés (21 à 40) : entre 30 et 31
        Assert.Equal(2020.0 + ((Math.Min(2100, 2026) - 2020) / 2.0), Eras.MidYear((2020, 2100), 2026));
    }

    [Fact]
    public void FactorFollowsTheEraContinuouslyAndStrengthScalesIt()
    {
        Assert.Equal(1.0, Eras.Factor(Refs, 2015, 1), 9);                         // époque la plus votée
        Assert.Equal(1.0, Eras.Factor(Refs, 1954, 0), 9);                         // force nulle : votes bruts
        Assert.Equal(1.0, Eras.Factor(Refs, null, 1), 9);                         // sans année
        Assert.Equal(1.0, Eras.Factor(new List<Eras.Reference>(), 1954, 1), 9);   // sans référence
        Assert.Equal(0.05, Eras.Factor(Refs, 1920, 1), 9);                        // avant la première : la première
        Assert.Equal(Math.Sqrt(0.05), Eras.Factor(Refs, 1920, 0.5), 9);           // à mi-force : la racine
        // entre deux milieux d'époque, interpolée en logarithme : à mi-chemin de 8 000 et 12 000, la moyenne géométrique
        Assert.Equal(Math.Sqrt(8_000.0 * 12_000) / 20_000, Eras.Factor(Refs, 1990, 1), 9);
        // aucune marche : deux années voisines ont des facteurs voisins
        Assert.True(Math.Abs(Eras.Factor(Refs, 1989, 1) - Eras.Factor(Refs, 1990, 1)) < 0.02);
        // après l'époque la plus votée (2015 ici), aucune correction : une série de 2026 n'a pas encore fait ses preuves
        Assert.Equal(1.0, Eras.Factor(Refs, 2016, 1), 9);
        Assert.Equal(1.0, Eras.Factor(Refs, 2026, 1), 9);
    }

    [Fact]
    public void NoRatingGraceForANewTitleInAnAllTimeList()
    {
        // 7,6 sur 300 votes au bout de quinze jours : passe dans Tendances (note minimale 6 abaissée), jamais parmi les mieux
        // notés de tous les temps (note 8, sans indulgence)
        var best = HomeSection.Preset(HomeRows.Meilleurs).Sanitized();
        Assert.False(best.PassesTmdb(true, 5_000, 7.8, 15, Releases.ConfidentRating));
        var trend = HomeSection.Preset(HomeRows.Tendances).Sanitized();
        Assert.True(trend.PassesTmdb(true, 52, 5.8, 5, Releases.ConfidentRating));
    }

    [Fact]
    public void AClassicCatchesUpWithARecentFilmOfTheSameStandingButNotAnObscureOne()
    {
        // Les Sept Samouraïs (1954, 3 800 votes) contre un film de 2015 à 15 000 votes et un film obscur de 1954 (300 votes)
        double f54 = Eras.Factor(Refs, 1954, 0.5);
        // référence de 1954 interpolée entre 1930 et 1970 : 1 000 × 4^0,6 ≈ 2 300, soit 0,115 de la plus haute ; à mi-force,
        // les votes sont divisés par √0,115 ≈ 0,34 : multipliés par près de 3
        Assert.InRange(Eras.Adjusted(3_800, f54), 11_000, 11_500);
        Assert.True(Eras.Adjusted(3_800, Eras.Factor(Refs, 1954, 1)) > 15_000);   // à pleine force, devant le film de 2015
        Assert.True(Eras.Adjusted(300, f54) < 5_000);                             // l'obscur reste loin du minimum de 5 000
        Assert.Equal(15_000, Eras.Adjusted(15_000, Eras.Factor(Refs, 2015, 0.5)));
    }
}
