using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Configuration;
using Jellyfin.Plugin.RecoPlus.Integration;
using Jellyfin.Plugin.RecoPlus.Service;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// Without Home Screen Sections (or without what it depends on): warnings at the top of the page, separate row off on a
/// new installation and kept by an update, and its content (titles from the tastes, the main section's size).
/// </summary>
public class WithoutHssTests
{
    private static string[] Keys(PluginConfiguration c, bool hss, bool ft, bool pages) => Dependencies.For(c, hss, ft, pages).Select(w => w.Key).ToArray();

    [Fact]
    public void EachMissingPluginThatSomethingNeedsIsAWarning()
    {
        var c = new PluginConfiguration { Enabled = true, UserPageEnabled = true };
        Assert.Empty(Keys(c, true, true, true));
        Assert.Equal(new[] { "hss", "pages" }, Keys(c, false, false, false));          // File Transformation: only for whoever needs it
        Assert.Equal(new[] { "ft" }, Keys(c, true, false, true));
        Assert.Equal(new[] { "ft" }, Keys(c, false, false, true).Skip(1));              // Plugin Pages present needs it too
        Assert.Equal(new[] { "pages" }, Keys(c, true, true, false));
        c.UserPageEnabled = false;                                                      // page off: Plugin Pages is missed by nothing
        Assert.Empty(Keys(c, true, true, false));
        Assert.Equal(new[] { "hss" }, Keys(c, false, false, true));
        c.Enabled = false;                                                              // Reco+ off: nothing to say
        Assert.Empty(Keys(c, false, false, false));
        // each warning names the repository where to find the plugin; HSS's says the separate row exists
        c.Enabled = true;
        c.UserPageEnabled = true;
        var all = Dependencies.For(c, false, false, false).Concat(Dependencies.For(c, true, false, true)).ToList();
        Assert.All(all, w => Assert.Contains(Dependencies.Repository, RecoPlus.Engine.Texts.Render(w.Message, "fr"), System.StringComparison.Ordinal));
        Assert.Contains("Rangée à part sans Home Screen Sections", RecoPlus.Engine.Texts.Render(all[0].Message, "fr"), System.StringComparison.Ordinal);
        Assert.Contains("Standalone row without Home Screen Sections", RecoPlus.Engine.Texts.Render(all[0].Message, "en"), System.StringComparison.Ordinal);
    }

    [Fact]
    public void StandaloneRowIsOffOnANewInstallAndKeptByAnUpgrade()
    {
        var fresh = new PluginConfiguration();
        Assert.True(fresh.MigrateStandaloneRow(fresh: true));
        Assert.False(fresh.StandaloneRowOn);
        var upgraded = ConfigXml.Read(ConfigXml.Write(new PluginConfiguration()));
        Assert.Null(upgraded.StandaloneRow);                                           // XML from before 1.7.0: no value
        Assert.True(upgraded.MigrateStandaloneRow(fresh: false));
        Assert.True(upgraded.StandaloneRowOn);                                          // the home screen does not change
        // once set, the migration no longer touches it, and the value is written and read back
        upgraded.StandaloneRow = false;
        Assert.False(upgraded.MigrateStandaloneRow(fresh: false));
        Assert.False(ConfigXml.Read(ConfigXml.Write(upgraded)).StandaloneRowOn);
    }

    [Fact]
    public void StandaloneRowHoldsTheTasteTitlesAtTheMainSectionSize()
    {
        static ExternalRec Rec(int id, string source) => new() { TmdbId = id, Source = source };
        var all = new List<ExternalRec> { Rec(1, "related"), Rec(2, ExternalRec.ListSource), Rec(3, "saga"), Rec(4, "people"), Rec(5, ExternalRec.ListSource), Rec(6, "top") };
        Assert.Equal(new[] { 1, 3, 4 }, ExternalRec.HomeRow(all, 3).Select(e => e.TmdbId));
        Assert.Equal(new[] { 1, 3, 4, 6 }, ExternalRec.HomeRow(all, 60).Select(e => e.TmdbId));
        Assert.Empty(ExternalRec.HomeRow(all, 0));
    }
}
