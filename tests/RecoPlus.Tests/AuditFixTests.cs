using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Configuration;
using Jellyfin.Plugin.RecoPlus.Data;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// Corrections des audits de code et de sécurité avant 1.4.0 : identifiants de section bornés, réparation au démarrage
/// sans perte de valeur, titres vus il y a longtemps dans les listes, masquage du journal sans retour arrière coûteux,
/// messages emballés robustes, comparaison d'adresses des secrets.
/// </summary>
public class AuditFixTests
{
    [Fact]
    public void ASectionIdHasAtMostNineDigitsSoItAlwaysFitsAnInt()
    {
        Assert.True(HomeSection.IsId("Perso123456789"));
        Assert.False(HomeSection.IsId("Perso1234567890"));
        Assert.False(HomeSection.IsId("Perso99999999999"));
        Assert.False(HomeSection.IsId("Perso0"));
    }

    [Fact]
    public void RepairingSectionsAtStartupKeepsEveryValueAsSavedAndNeverThrows()
    {
        var longTitle = new string('x', 300);
        var c = new PluginConfiguration
        {
            SectionsVersion = 1,
            HomeSections = new List<HomeSection>
            {
                new() { Id = "Perso2", Title = longTitle, List = "UneListeFuture", Genres = new List<string> { "Drame", "drame" } },
                new() { Id = "Perso2", Title = "doublon" },
                new() { Id = "Perso99999999999", Title = "identifiant trop long" },
            },
            NextCustomId = 1,
        };
        c.RepairSections();
        var kept = Assert.Single(c.HomeSections);
        // enregistrée telle quelle : une valeur qu'une autre version connaît n'est jamais perdue
        Assert.Equal(longTitle, kept.Title);
        Assert.Equal("UneListeFuture", kept.List);
        Assert.Equal(new[] { "Drame", "drame" }, kept.Genres);
        Assert.Equal(3, c.NextCustomId);
        // bornée à la lecture seulement
        var read = Assert.Single(c.Sections());
        Assert.Equal(200, read.Title.Length);
        Assert.Equal(HomeRows.Tendances, read.List);
        Assert.Single(read.Genres);
    }

    [Fact]
    public void ReadingTheSectionsFollowsAConfigurationChange()
    {
        var c = new PluginConfiguration { SectionsVersion = 1, HomeSections = new List<HomeSection> { new() { Id = "Perso1", Title = "A" } } };
        Assert.Equal("A", c.Section("Perso1")!.Title);
        c.HomeSections = new List<HomeSection> { new() { Id = "Perso1", Title = "B" } };
        Assert.Equal("B", c.Section("Perso1")!.Title);
        c.HomeSections.Add(new HomeSection { Id = "Perso2", Title = "C" });
        Assert.Equal(2, c.Sections().Count);
    }

    [Fact]
    public void ATitleWatchedLongAgoComesBackInACurrentListOnlyWhenAllowed()
    {
        var (ctx, vec, cands, sc) = HomeRowsTests.Setup();
        var ordered = cands.OrderByDescending(x => sc[x]).ThenBy(x => x, StringComparer.Ordinal).ToList();
        // « 101 » est vu (historique du compte) : plus candidat ; la liste du moment le met en tête
        var list = new List<string> { "101" }.Concat(ordered.Take(6)).ToList();
        LegacyRowOptions Opts() => new() { Size = 5, Shown = new HashSet<string> { HomeRows.Tendances }, Lists = { [HomeRows.Tendances] = list } };
        var without = HomeRows.Allocate(ctx, vec, "u", new List<string>(), ordered, sc, Opts());
        Assert.DoesNotContain("101", without.Rows[HomeRows.Tendances]);
        var o = Opts();
        o.Revivable = new HashSet<string> { "101" };
        var with = HomeRows.Allocate(ctx, vec, "u", new List<string>(), ordered, sc, o);
        Assert.Equal("101", with.Rows[HomeRows.Tendances][0]);
    }

    [Fact]
    public void LogRedactionMasksSecretsAndStaysFastOnACraftedLine()
    {
        Assert.Equal("token=***", LogTail.Redact("token=abc123"));
        Assert.Equal("X-Api-Key: ***", LogTail.Redact("X-Api-Key: s3cr3t"));
        Assert.Equal("Authorization: Bearer ***", LogTail.Redact("Authorization: Bearer abc"));
        // « token » suivi d'une très longue suite d'espaces sans valeur : linéaire, pas de retour arrière quadratique
        var crafted = "token" + new string(' ', 200_000) + "x";
        var sw = Stopwatch.StartNew();
        LogTail.Redact(crafted);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"{sw.ElapsedMilliseconds} ms");
        // et un secret derrière beaucoup d'espaces reste masqué
        Assert.Equal("token" + new string(' ', 40) + "=" + new string(' ', 40) + "***", LogTail.Redact("token" + new string(' ', 40) + "=" + new string(' ', 40) + "s3cr3t"));
    }

    [Fact]
    public void TheFirstLineOfALogEntryIsCappedLikeTheOthers()
    {
        var line = "[2026-11-30 10:00:00.000 +00:00] [INF] [12] Jellyfin.Plugin.RecoPlus.X: " + new string('a', 50_000);
        var e = Assert.Single(LogTail.Parse(new[] { line }, all: true));
        Assert.True(e.Message.Length <= 8000, e.Message.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ADataStringThatOnlyLooksLikeAPackedMessageIsKeptAsText()
    {
        // un titre venu des métadonnées qui commence comme un message emballé, sans en être un
        var weird = "\u0001[pas du JSON";
        var packed = Texts.Pack("Parce que tu as aimé {0}", weird);
        Assert.Contains("pas du JSON", Texts.Render(packed, "fr"), StringComparison.Ordinal);
    }

    [Fact]
    public void SecretAddressesCompareHostCaseAndTrailingSlashButNotPathOrHost()
    {
        Assert.True(SecretStore.SameUrl("http://Seerr:5055/", "http://seerr:5055"));
        Assert.True(SecretStore.SameUrl("https://hook.example/api?x=1", "https://hook.example/api"));
        Assert.False(SecretStore.SameUrl("http://seerr:5055", "http://evil:5055"));
        Assert.False(SecretStore.SameUrl("https://hook.example/a", "https://hook.example/b"));
        Assert.False(SecretStore.SameUrl(null, "http://seerr:5055"));
        Assert.False(SecretStore.SameUrl("pas une adresse", "pas une adresse"));
    }
}
