using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Configuration;
using Jellyfin.Plugin.RecoPlus.Integration;
using Jellyfin.Plugin.RecoPlus.Service;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>Interrupteur de chaque rangée d'accueil (onglet Accueil) : une rangée coupée n'est ni déclarée ni calculée.</summary>
public class RowSwitchTests
{
    private static PluginConfiguration Cfg(Action<PluginConfiguration>? set = null)
    {
        var c = new PluginConfiguration { SeerrEnabled = true };
        set?.Invoke(c);
        return c;
    }

    [Fact]
    public void EveryRowIsOnByDefaultAndForYouCannotBeSwitchedOff()
    {
        var c = Cfg();
        Assert.All(HomeRows.KindRows, r => Assert.True(c.RowOn(r), r));
        Assert.True(Cfg(x => { x.ShowSuite = false; x.ShowParceQue = false; }).RowOn(HomeRows.PourToi));
    }

    [Fact]
    public void ASwitchCoversEveryFormOfItsRow()
    {
        var c = Cfg(x => { x.ShowParceQue = false; x.ShowSuite = false; x.ShowTendances = false; });
        foreach (var r in new[] { "ParceQue1", "ParceQue3Films", HomeRows.Films, HomeRows.Series, HomeRows.Suite, "TendancesSeries", HomeRows.Tendances })
        {
            Assert.False(c.RowOn(r), r);
        }

        Assert.True(c.RowOn(HomeRows.Populaires));
        Assert.True(c.RowOn("NouveautesFilms"));
    }

    [Fact]
    public void ARowSwitchedOffIsNotDeclaredToHomeScreenSections()
    {
        var all = HomeScreenSectionsIntegration.Sections(Cfg(), "en").Select(x => x.Row).ToList();
        Assert.Contains(HomeRows.Tendances, all);
        Assert.Contains("ParceQue2", all);
        var some = HomeScreenSectionsIntegration.Sections(Cfg(x => { x.ShowTendances = false; x.ShowParceQue = false; }), "en").Select(x => x.Row).ToList();
        Assert.DoesNotContain(HomeRows.Tendances, some);
        Assert.DoesNotContain(some, r => r.StartsWith(HomeRows.ParceQue, StringComparison.Ordinal));
        Assert.Equal(all.Count - 4, some.Count);
        Assert.Contains(HomeRows.PourToi, some);
    }

    [Fact]
    public void ARowSwitchedOffIsNeitherComputedNorReservesTitlesWithOrWithoutHomeScreenSections()
    {
        var c = Cfg(x => { x.ShowNouveautes = false; x.ShowSuite = false; x.ShowSorties = false; });
        foreach (var shown in new HashSet<string>?[] { null, new(StringComparer.Ordinal) { HomeRows.PourToi, HomeRows.Nouveautes, HomeRows.Films, HomeRows.Series, HomeRows.Sorties, HomeRows.Tendances, "ParceQue1" } })
        {
            var o = RecoService.RowOptionsOf(c, shown);
            Assert.False(o.New);
            Assert.False(o.Movies);
            Assert.False(o.Series);
            Assert.False(RecoService.RowShown(o, HomeRows.Sorties));
            Assert.True(RecoService.RowShown(o, HomeRows.Tendances));
            Assert.Equal(shown is null ? 3 : 1, o.Because);   // sans HSS : les trois « Parce que », restées actives
        }

        // rien de coupé : sans HSS, toutes les rangées (comme avant)
        var all = RecoService.RowOptionsOf(Cfg(), null);
        Assert.Null(all.Shown);
        Assert.True(all.New && all.Movies && all.Because == 3);
    }
}
