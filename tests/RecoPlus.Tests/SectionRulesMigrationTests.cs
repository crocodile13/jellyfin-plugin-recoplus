using System;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Configuration;
using RecoPlus.Engine;
using Xunit;
using static RecoPlus.Tests.ConfigXml;

namespace RecoPlus.Tests;

/// <summary>
/// Common settings that become each section's (1.8.0): a 1.7.1 configuration keeps what it had set, in every section,
/// and the home screen computed from it follows the same rule.
/// </summary>
public class SectionRulesMigrationTests
{
    /// <summary>Configuration written by Reco+ 1.7.1 in a real Jellyfin (« upgrade » integration test).</summary>
    private static string Xml171 => File.ReadAllText(Path.Join(AppContext.BaseDirectory, "config-1.7.1.xml"));

    [Fact]
    public void TheSagaRuleOf171GoesIntoEverySectionOnce()
    {
        const string On = "<Saga>true</Saga>";
        Assert.Single(Xml171.Split(On)[1..]);   // the common rule, written once by 1.7.1 (in Engine)
        foreach (bool before in new[] { true, false })
        {
            var c = Read(Xml171.Replace(On, "<Saga>" + (before ? "true" : "false") + "</Saga>", StringComparison.Ordinal));
            Assert.Equal(0, c.SectionRulesVersion);
            Assert.Equal(11, c.HomeSections.Count);
            Assert.True(c.MigrateSectionRules());
            Assert.False(c.MigrateSectionRules(), "once only");
            Assert.All(c.HomeSections, s => Assert.Equal(before, s.Saga));
            // the ranking (presented list, followed new items, calibration) keeps the rule from before
            Assert.Equal(before, c.ComputationEngine().Saga);
            // written and read back, as at the next start: kept, not migrated again
            var again = Read(Write(c));
            Assert.All(again.HomeSections, s => Assert.Equal(before, s.Saga));
            Assert.False(again.MigrateSectionRules());
        }
    }

    [Fact]
    public void TheLongAgoWatchedSettingOf171GoesIntoEverySectionAndIsNoLongerWritten()
    {
        const string Off = "<ListsLongAgoWatched>false</ListsLongAgoWatched>", Years = "<ListsLongAgoYears>3</ListsLongAgoYears>";
        Assert.Contains(Off, Xml171, StringComparison.Ordinal);
        Assert.Contains(Years, Xml171, StringComparison.Ordinal);
        foreach (var (on, years) in new[] { (false, 3), (true, 7) })
        {
            var c = Read(Xml171.Replace(Off, $"<ListsLongAgoWatched>{(on ? "true" : "false")}</ListsLongAgoWatched>", StringComparison.Ordinal)
                .Replace(Years, $"<ListsLongAgoYears>{years}</ListsLongAgoYears>", StringComparison.Ordinal));
            Assert.True(c.MigrateSectionRules());
            Assert.All(c.HomeSections, s => Assert.Equal((on, years), (s.LongAgoWatched, s.LongAgoYears)));
            // no longer a common setting: not written any more, and read back the sections keep it
            var xml = Write(c);
            Assert.DoesNotContain("<ListsLongAgo", xml, StringComparison.Ordinal);
            Assert.All(Read(xml).HomeSections, s => Assert.Equal((on, years), (s.LongAgoWatched, s.LongAgoYears)));
        }
    }

    [Fact]
    public void TheMarkedTitlesSettingOf171GoesIntoEverySectionAndIsNoLongerWritten()
    {
        const string Off = "<ProposeMarked>false</ProposeMarked>";
        Assert.Contains(Off, Xml171, StringComparison.Ordinal);
        foreach (bool on in new[] { false, true })
        {
            var c = Read(Xml171.Replace(Off, $"<ProposeMarked>{(on ? "true" : "false")}</ProposeMarked>", StringComparison.Ordinal));
            Assert.True(c.MigrateSectionRules());
            Assert.All(c.HomeSections, s => Assert.Equal(on, s.ProposeMarked));
            Assert.Equal(on, c.PresentedOffersMarked());
            var xml = Write(c);
            Assert.Equal(c.HomeSections.Count, xml.Split("<ProposeMarked>").Length - 1);   // written only in the sections
            Assert.All(Read(xml).HomeSections, s => Assert.Equal(on, s.ProposeMarked));
        }
    }

    [Fact]
    public void ANewInstallationHasTheRuleOnEverywhere()
    {
        var c = new PluginConfiguration();
        c.RepairSections();
        c.AddNewPresets(fresh: true);
        Assert.True(c.MigrateSectionRules());
        Assert.Equal(3, c.SectionRulesVersion);
        Assert.All(c.HomeSections, s => Assert.Equal((true, false, 3, false), (s.Saga, s.LongAgoWatched, s.LongAgoYears, s.ProposeMarked)));
        Assert.True(c.ComputationEngine().Saga);
    }

    [Fact]
    public void TheRankingFollowsTheRuleOfTheSectionComposingThePresentedList()
    {
        var c = new PluginConfiguration();
        c.RepairSections();
        c.MigrateSectionRules();
        var main = c.HomeSections.First(s => s.Enabled && s.ComposesTop);
        Assert.Equal(HomeRows.PourToi, main.Id);
        // another section's rule changes the row of that section only
        c.HomeSections.First(s => s.Id == HomeRows.Sorties).Saga = false;
        Assert.True(c.ComputationEngine().Saga);
        main.Saga = false;
        Assert.False(c.ComputationEngine().Saga);
        // the common value stored before is no longer read
        c.Engine.Saga = true;
        Assert.False(c.ComputationEngine().Saga);
    }
}
