using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// Expériences sur les réglages : tirage déterministe des variantes (témoins compris), gain corrigé de la place, probabilité
/// d'être la meilleure, temps nécessaire pour conclure.
/// </summary>
public class ExperimentsTests
{
    private const double Now = 1_800_000_000;

    private static string Account(int i) => i.ToString("x32");

    [Fact]
    public void AnAccountKeepsItsVariantAndTheHoldoutShareIsRespected()
    {
        var e = new Experiments.Spec("exp1", 3, 0.1, Experiments.Unit.Account, 7);
        var a = Enumerable.Range(0, 4000).Select(i => Experiments.Assign(e, Account(i), Now)).ToList();
        Assert.Equal(a, Enumerable.Range(0, 4000).Select(i => Experiments.Assign(e, Account(i), Now + (40 * Core.Day))).ToList());   // stable
        double control = a.Count(v => v == Experiments.Control) / 4000.0;
        Assert.InRange(control, 0.08, 0.12);
        foreach (var v in new[] { 0, 1, 2 })
        {
            Assert.InRange(a.Count(x => x == v) / 4000.0, 0.27, 0.33);
        }

        // une autre expérience tire autrement
        var other = new Experiments.Spec("exp2", 3, 0.1, Experiments.Unit.Account, 7);
        Assert.NotEqual(a, Enumerable.Range(0, 4000).Select(i => Experiments.Assign(other, Account(i), Now)).ToList());
    }

    [Fact]
    public void ByPeriodAnAccountComparesTheVariantsItself()
    {
        var e = new Experiments.Spec("exp3", 2, 0, Experiments.Unit.Period, 7);
        var seen = Enumerable.Range(0, 20).Select(w => Experiments.Assign(e, Account(1), Now + (w * 7 * Core.Day))).ToHashSet();
        Assert.Equal(new HashSet<int> { 0, 1 }, seen);
        // la même semaine : la même variante
        Assert.Equal(Experiments.Assign(e, Account(1), Now), Experiments.Assign(e, Account(1), Now + Core.Day * 0.1));
    }

    [Fact]
    public void GainIsPerCardSeenWeightedByPlaceAndATitleIsCreditedOnce()
    {
        Assert.Equal(1.0, Experiments.Exposure(1));
        Assert.True(Experiments.Exposure(10) < 0.35);
        var events = new List<HomeActivity.Event>
        {
            new() { Kind = HomeActivity.Shown, Item = "a", Row = "PourToi", Pos = 1, T = 1 },
            new() { Kind = HomeActivity.Shown, Item = "b", Row = "PourToi", Pos = 3, T = 2 },
            new() { Kind = HomeActivity.Open, Item = "a", Row = "PourToi", Pos = 1, T = 3 },
            new() { Kind = HomeActivity.Open, Item = "a", Row = "PourToi", Pos = 1, T = 4 },
            new() { Kind = HomeActivity.Request, Item = "b", Row = "PourToi", Pos = 3, T = 5 },
        };
        var (exp, gain) = Experiments.Score(events, e => (Started: true, Finished: false));
        Assert.Equal(1 + Experiments.Exposure(3), exp, 9);
        // deux ouvertures (1 + 1), une demande (2), un titre commencé une seule fois (3)
        Assert.Equal(1 + 1 + 2 + 3, gain);
    }

    [Fact]
    public void AClearlyBetterVariantComesOutBestAndTiedOnesStayUncertain()
    {
        var accounts = new List<Experiments.Account>();
        for (int i = 0; i < 60; i++)
        {
            accounts.Add(new Experiments.Account(0, 100, 5 + (i % 3)));    // taux ≈ 0,06
            accounts.Add(new Experiments.Account(1, 100, 9 + (i % 3)));    // taux ≈ 0,10
        }

        var r = Experiments.Compare(accounts, "exp");
        Assert.True(r.Single(x => x.Variant == 1).ProbBest > 0.99);
        Assert.Equal(r, Experiments.Compare(accounts, "exp"));            // reproductible
        var tied = accounts.Select(a => a with { Gain = 7 }).ToList();
        Assert.All(Experiments.Compare(tied, "exp"), x => Assert.InRange(x.ProbBest, 0.3, 0.7));
        // un seul compte par variante : jamais de certitude
        var one = new List<Experiments.Account> { new(0, 50, 2), new(1, 50, 4) };
        Assert.All(Experiments.Compare(one, "exp"), x => Assert.True(x.ProbBest < 0.95));
    }

    [Fact]
    public void ASmallServerNeedsMonthsAndALargeOneWeeks()
    {
        // 4 comptes actifs : quelques centaines de cartes vues par semaine ; 200 comptes : des dizaines de milliers
        Assert.True(Experiments.WeeksNeeded(300, 0.05, 2) > 20);
        Assert.True(Experiments.WeeksNeeded(30_000, 0.05, 2) < 1);
        Assert.Equal(double.PositiveInfinity, Experiments.WeeksNeeded(0, 0.05, 2));
        Assert.True(Experiments.WeeksNeeded(1000, 0.05, 4) > Experiments.WeeksNeeded(1000, 0.05, 2));
    }
}
