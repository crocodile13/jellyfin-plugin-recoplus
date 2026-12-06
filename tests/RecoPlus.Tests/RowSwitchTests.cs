using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Configuration;
using Jellyfin.Plugin.RecoPlus.Integration;
using Jellyfin.Plugin.RecoPlus.Service;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// Interrupteur de chaque section d'accueil (onglet Accueil) : une section coupée n'est ni déclarée ni calculée. Les
/// configurations sont réglées avec les anciens interrupteurs, repris par la conversion en sections au premier accès.
/// </summary>
public class RowSwitchTests
{
    private static PluginConfiguration Cfg(Action<PluginConfiguration>? set = null)
    {
        var c = new PluginConfiguration { SeerrEnabled = true };
        set?.Invoke(c);                 // anciens réglages d'abord : la conversion en sections les lit
        c.AddNewPresets(fresh: true);   // nouvelle installation : toutes les sections par défaut
        return c;
    }

    [Fact]
    public void EveryRowIsOnByDefaultAndForYouCannotBeSwitchedOff()
    {
        var c = Cfg();
        Assert.All(HomeRows.PresetIds, r => Assert.True(c.RowOn(r), r));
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
            var ids = o.Sections.Select(s => s.Id).ToList();
            Assert.DoesNotContain(HomeRows.Nouveautes, ids);
            Assert.DoesNotContain(HomeRows.Suite, ids);
            Assert.DoesNotContain(HomeRows.Sorties, ids);
            Assert.Contains(HomeRows.Tendances, ids);
            Assert.True(RecoService.RowShown(o, HomeRows.Tendances));
            // les trois sections « Parce que » restent actives ; HSS n'en montre qu'une
            Assert.Equal(3, ids.Count(i => i.StartsWith(HomeRows.ParceQue, StringComparison.Ordinal)));
            Assert.Equal(shown is null, RecoService.RowShown(o, "ParceQue2"));
        }

        // rien de coupé : sans HSS, toutes les sections (comme avant), dans l'ordre par défaut
        var all = RecoService.RowOptionsOf(Cfg(), null);
        Assert.Null(all.Shown);
        Assert.Equal(HomeRows.PresetIds, all.Sections.Select(s => s.Id));
    }
}
