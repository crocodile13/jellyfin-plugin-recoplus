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
/// Switch of each home section (Home tab): a section turned off is neither declared nor computed. The configurations are
/// set with the old switches, taken over by the conversion into sections on first access.
/// </summary>
public class RowSwitchTests
{
    private static PluginConfiguration Cfg(Action<PluginConfiguration>? set = null)
    {
        var c = new PluginConfiguration { SeerrEnabled = true };
        set?.Invoke(c);                 // old settings first: the conversion into sections reads them
        c.AddNewPresets(fresh: true);   // new installation: every default section
        return c;
    }

    [Fact]
    public void EveryRowIsOnByDefaultAndForYouCannotBeSwitchedOff()
    {
        var c = Cfg();
        Assert.All(AnchorRowsTests.NewInstall, r => Assert.True(c.RowOn(r), r));
        Assert.True(Cfg(x => { x.ShowSuite = false; x.ShowParceQue = false; }).RowOn(HomeRows.PourToi));
    }

    [Fact]
    public void ASwitchCoversEveryFormOfItsRow()
    {
        var c = Cfg(x => { x.ShowParceQue = false; x.ShowSuite = false; x.ShowTendances = false; });
        foreach (var r in new[] { "ParceQue1", "ParceQue1_3Films", HomeRows.Films, HomeRows.Series, HomeRows.Suite, "TendancesSeries", HomeRows.Tendances })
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
        Assert.Contains("ParceQue1_2", all);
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
            // the three « Because » rows stay on; HSS shows only one
            Assert.Equal(3, ids.Count(i => i.StartsWith(HomeRows.ParceQue, StringComparison.Ordinal)));
            Assert.Equal(shown is null, RecoService.RowShown(o, "ParceQue1_2"));
        }

        // nothing off: without HSS, every section (as before), in default order
        var all = RecoService.RowOptionsOf(Cfg(), null);
        Assert.Null(all.Shown);
        Assert.Equal(AnchorRowsTests.NewInstall, all.Sections.Select(s => s.Id));
    }
}
