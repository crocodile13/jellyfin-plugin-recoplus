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
/// Fixes from the code and security audits before 1.4.0: bounded section identifiers, repair at startup without losing
/// a value, titles watched long ago in the lists, log masking without costly backtracking, robust packed messages,
/// comparison of the secrets' addresses.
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
        // stored as is: a value another version knows is never lost
        Assert.Equal(longTitle, kept.Title);
        Assert.Equal("UneListeFuture", kept.List);
        Assert.Equal(new[] { "Drame", "drame" }, kept.Genres);
        Assert.Equal(3, c.NextCustomId);
        // bounded only when read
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
        // « 101 » is watched (the account's history): no longer a candidate; the list of the moment puts it first
        var list = new List<string> { "101" }.Concat(ordered.Take(6)).ToList();
        LegacyRowOptions Opts() => new() { Size = 5, Shown = new HashSet<string> { HomeRows.Tendances }, Lists = { [HomeRows.Tendances] = list } };
        var without = HomeRows.Allocate(ctx, vec, "u", new List<string>(), ordered, sc, Opts());
        Assert.DoesNotContain("101", without.Rows[HomeRows.Tendances]);
        var o = Opts();
        o.Revivable = new HashSet<string> { "101" };
        var with = HomeRows.Allocate(ctx, vec, "u", new List<string>(), ordered, sc, o);
        Assert.Equal("101", with.Rows[HomeRows.Tendances][0]);
        // each section its own: the same list read by two sections, only the one that allows it shows the title again
        var both = HomeRows.Allocate(ctx, vec, "u", new List<string>(), ordered, sc, new RowOptions
        {
            Size = 5, RepeatMax = 2,
            Sections =
            {
                new SectionSpec { Id = HomeRows.Tendances, Source = SectionSource.List, List = list },
                new SectionSpec { Id = HomeRows.Populaires, Source = SectionSource.List, List = list, Revivable = new HashSet<string> { "101" } },
            },
        });
        Assert.DoesNotContain("101", both.Rows[HomeRows.Tendances]);
        Assert.Equal("101", both.Rows[HomeRows.Populaires][0]);
    }

    [Fact]
    public void LogRedactionMasksSecretsAndStaysFastOnACraftedLine()
    {
        Assert.Equal("token=***", LogTail.Redact("token=abc123"));
        Assert.Equal("X-Api-Key: ***", LogTail.Redact("X-Api-Key: s3cr3t"));
        Assert.Equal("Authorization: Bearer ***", LogTail.Redact("Authorization: Bearer abc"));
        // « token » followed by a very long run of spaces without a value: linear, no quadratic backtracking
        var crafted = "token" + new string(' ', 200_000) + "x";
        var sw = Stopwatch.StartNew();
        LogTail.Redact(crafted);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"{sw.ElapsedMilliseconds} ms");
        // and a secret behind many spaces stays masked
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
        // a title from the metadata that starts like a packed message, without being one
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
