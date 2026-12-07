using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Configuration;
using Jellyfin.Plugin.RecoPlus.Integration;
using Jellyfin.Plugin.RecoPlus.Service;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// Sans Home Screen Sections (ou sans ce dont il dépend) : avertissements en tête de la page, rangée à part coupée sur une
/// nouvelle installation et gardée par une mise à jour, et son contenu (titres des goûts, taille de la section principale).
/// </summary>
public class WithoutHssTests
{
    private static string[] Keys(PluginConfiguration c, bool hss, bool ft, bool pages) => Dependencies.For(c, hss, ft, pages).Select(w => w.Key).ToArray();

    [Fact]
    public void EachMissingPluginThatSomethingNeedsIsAWarning()
    {
        var c = new PluginConfiguration { Enabled = true, UserPageEnabled = true };
        Assert.Empty(Keys(c, true, true, true));
        Assert.Equal(new[] { "hss", "pages" }, Keys(c, false, false, false));          // File Transformation : seulement pour qui en a besoin
        Assert.Equal(new[] { "ft" }, Keys(c, true, false, true));
        Assert.Equal(new[] { "ft" }, Keys(c, false, false, true).Skip(1));              // Plugin Pages présent en a besoin aussi
        Assert.Equal(new[] { "pages" }, Keys(c, true, true, false));
        c.UserPageEnabled = false;                                                      // page coupée : Plugin Pages ne manque à rien
        Assert.Empty(Keys(c, true, true, false));
        Assert.Equal(new[] { "hss" }, Keys(c, false, false, true));
        c.Enabled = false;                                                              // Reco+ coupé : rien à dire
        Assert.Empty(Keys(c, false, false, false));
        // chaque avertissement nomme le dépôt où trouver le plugin ; celui de HSS dit que la rangée à part existe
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
        Assert.Null(upgraded.StandaloneRow);                                           // XML d'avant 1.7.0 : pas de valeur
        Assert.True(upgraded.MigrateStandaloneRow(fresh: false));
        Assert.True(upgraded.StandaloneRowOn);                                          // l'accueil ne change pas
        // une fois réglée, la migration n'y touche plus, et la valeur est écrite et relue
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
