using System;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Configuration;
using Jellyfin.Plugin.RecoPlus.Integration;
using Jellyfin.Plugin.RecoPlus.Service;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>An anchored section of several rows (1.8.0): one row per liked title, in place of duplicated sections.</summary>
public class AnchorRowsTests
{
    /// <summary>Sections of a new installation, as <see cref="HomeSection.Presets"/> gives them, each with its copies.</summary>
    internal static readonly string[] NewInstall = HomeSection.Presets().SelectMany(p => p.Sanitized().Expanded()).Select(p => p.Id).ToArray();

    [Fact]
    public void OnlyAnAnchoredSectionGivesCopiesRightAfterIt()
    {
        var anchored = new HomeSection { Id = "Perso4", Anchored = true, AnchorRows = 3, Genres = { "Animation" } };
        Assert.Equal(new[] { "Perso4", "Perso4_2", "Perso4_3" }, anchored.Expanded().Select(s => s.Id));
        Assert.All(anchored.Expanded().Skip(1), c => Assert.Equal(1, c.AnchorRows));
        Assert.All(anchored.Expanded(), c => Assert.True(c.Anchored));
        // a copy is an independent section: changing it leaves its section as it is
        anchored.Expanded().Last().Genres.Add("Horreur");
        Assert.Equal(new[] { "Animation" }, anchored.Genres);
        // without anchoring the setting has no effect
        Assert.Equal(new[] { "Perso5" }, new HomeSection { Id = "Perso5", AnchorRows = 3 }.Expanded().Select(s => s.Id));
    }

    [Fact]
    public void TheNumberOfRowsIsBoundedWhenRead()
    {
        Assert.Equal(1, new HomeSection { AnchorRows = 0 }.Sanitized().AnchorRows);
        Assert.Equal(HomeSection.MaxAnchorRows, new HomeSection { AnchorRows = 99 }.Sanitized().AnchorRows);
        Assert.Equal(1, new HomeSection().AnchorRows);   // a section stored before 1.8.0 (no value): a single row, as before
    }

    [Fact]
    public void ANewInstallHasOneBecauseSectionOfThreeRowsAnUpdateKeepsItsThree()
    {
        var fresh = new PluginConfiguration();
        Assert.True(fresh.AddNewPresets(fresh: true));
        Assert.Equal(NewInstall, fresh.Sections().Select(s => s.Id));
        Assert.Equal(3, fresh.HomeSections.Single(s => s.Id == HomeRows.ParceQue + 1).AnchorRows);
        Assert.DoesNotContain(fresh.HomeSections, s => s.Id == HomeRows.ParceQue + 2 || s.Id == HomeRows.ParceQue + 3);
        // the copies take the place of the two sections in what was offered to Home Screen Sections
        Assert.Contains("ParceQue1_2", fresh.SectionsOffered);
        Assert.Contains("ParceQue1_3", fresh.SectionsOffered);
        Assert.DoesNotContain("ParceQue2", fresh.SectionsOffered);

        // an update (sections of 1.7, presets version 1): nothing moves, its three sections stay
        var update = new PluginConfiguration();
        update.AddNewPresets(fresh: false);
        update.PresetsVersion = 1;
        var before = update.Sections().Select(s => s.Id).ToList();
        Assert.True(update.AddNewPresets(fresh: false));
        Assert.Equal(2, update.PresetsVersion);
        Assert.Equal(before, update.Sections().Select(s => s.Id));
        Assert.Contains(update.Sections(), s => s.Id == HomeRows.ParceQue + 3);
    }

    [Fact]
    public void EveryRowDeclaredIsAcceptedWhereverItsIdentifierIsRead()
    {
        // 1.8.0 and 1.8.1: « ParceQue1_2 » was declared to Home Screen Sections, then refused by the method that serves it
        // (letters and digits only): the second and third « Because » rows stayed empty, hence hidden
        var c = new PluginConfiguration();
        c.AddNewPresets(fresh: true);
        c.HomeSections.Single(s => s.Id == "ParceQue1").Kind = KindFilter.Split;
        c.ActivitySections = c.HomeSections.Select(s => s.Id).ToList();
        var rows = HomeScreenSectionsIntegration.Sections(c, "en").Select(x => x.Row).ToList();
        Assert.Contains("ParceQue1_3Films", rows);
        var script = System.IO.File.ReadAllText(System.IO.Path.Join(TextsTests.Root(), "src/Jellyfin.Plugin.RecoPlus/Web/client.js"));
        var inScript = new System.Text.RegularExpressions.Regex(System.Text.RegularExpressions.Regex.Match(script, "var ROW = /(.+)/;").Groups[1].Value);
        foreach (var row in rows.Append("ParceQue1_2"))
        {
            Assert.True(HomeRows.IsRowId(row), row);
            Assert.Matches(inScript, HomeScreenSectionsIntegration.Prefix + row);
            Assert.True(HomeActivity.Valid(new HomeActivity.Event { Kind = HomeActivity.Shown, Row = row, Pos = 1, T = 1 }), row);
            Assert.True(c.ActivitySection(HomeRows.SectionOf(row)), row);
            Assert.Contains(HomeRows.StoredSectionOf(row), c.HomeSections.Select(s => s.Id));
            // found again in Home Screen Sections' table: a row less in the setting leaves it
            Assert.Equal(HomeRows.SectionOf(row), HomeScreenSectionsIntegration.SectionBaseOf(HomeScreenSectionsIntegration.Prefix + row));
        }

        foreach (var bad in new[] { null, "", "a b", "_2", "ParceQue1_", "ParceQue1_123", "ParceQue1_2_3", "ParceQue1_2Autre", "é", "x\n", new string('a', 41) })
        {
            Assert.False(HomeRows.IsRowId(bad), bad);
            Assert.Null(HomeScreenSectionsIntegration.SectionBaseOf(HomeScreenSectionsIntegration.Prefix + bad));
        }

        Assert.Null(HomeScreenSectionsIntegration.SectionBaseOf("RecoPlusInconnue_2"));
    }

    [Fact]
    public void EachCopyIsARowOfItsOwnWithItsOwnLikedTitleAndTitle()
    {
        var c = new PluginConfiguration { SectionsVersion = 1, HomeSections = { HomeSection.Preset(HomeRows.PourToi), HomeSection.Preset(HomeRows.ParceQue + 1) } };
        c.HomeSections[1].AnchorRows = 3;
        c.HomeSections[1].Kind = KindFilter.Split;
        // rows of Home Screen Sections: each copy, in each of its halves
        var rows = HomeScreenSectionsIntegration.Sections(c, "en").Select(x => x.Row).ToList();
        Assert.Equal(new[] { "ParceQue1Films", "ParceQue1Series", "ParceQue1_2Films", "ParceQue1_2Series", "ParceQue1_3Films", "ParceQue1_3Series" },
            rows.Where(r => r.StartsWith(HomeRows.ParceQue, StringComparison.Ordinal)));
        Assert.True(c.Section("ParceQue1_3Series")!.Anchored);
        // each row takes the next liked title: three different ones, never two from the same saga
        c.HomeSections[1].Kind = KindFilter.Both;
        var (ctx, vec, cands, sc) = HomeRowsTests.Setup();
        var ordered = cands.OrderByDescending(x => sc[x]).ThenBy(x => x, StringComparer.Ordinal).ToList();
        var r = HomeRows.Allocate(ctx, vec, "u", ordered.Take(30).ToList(), ordered, sc, RecoService.RowOptionsOf(c, null));
        Assert.Equal(new[] { "ParceQue1", "ParceQue1_2", "ParceQue1_3" }, r.Anchors.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(3, r.Anchors.Values.Distinct().Count());
        Assert.False(r.Anchors.ContainsValue("T001") && r.Anchors.ContainsValue("T002"));
        var all = r.Rows.Values.SelectMany(x => x).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
        // the displayed title follows each row's liked title
        var titles = r.Anchors.Keys.Select(k => HomeScreenSectionsIntegration.DisplayTitle(c, k, r.Anchors[k], "en")).ToList();
        Assert.Equal(3, titles.Distinct().Count());
    }
}
