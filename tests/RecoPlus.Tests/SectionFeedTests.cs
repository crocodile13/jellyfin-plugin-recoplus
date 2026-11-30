using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using Jellyfin.Plugin.RecoPlus.Configuration;
using Jellyfin.Plugin.RecoPlus.Integration;
using Jellyfin.Plugin.RecoPlus.Service;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// Usages (suggestions, recommandations de films) : chacun lit la section choisie ; anciens interrupteurs migrés sans
/// perte ; « Pour toi » masquée ou coupée ne réserve plus ses titres.
/// </summary>
public class SectionFeedTests
{
    private static PluginConfiguration Read(string xml)
    {
        using var r = new StringReader(xml);
        return (PluginConfiguration)new XmlSerializer(typeof(PluginConfiguration)).Deserialize(r)!;
    }

    private static string Write(PluginConfiguration c)
    {
        using var w = new StringWriter();
        new XmlSerializer(typeof(PluginConfiguration)).Serialize(w, c);
        return w.ToString();
    }

    [Fact]
    public void AnOldConfigurationKeepsWhatItDidAfterTheUpdate()
    {
        // configuration enregistrée par 1.3.0 : suggestions coupées, recommandations de films actives
        var c = Read("<?xml version=\"1.0\"?><PluginConfiguration xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">"
            + "<Enabled>true</Enabled><OverrideMovieRecommendations>true</OverrideMovieRecommendations><OverrideSuggestions>false</OverrideSuggestions>"
            + "<RowNewTitle>Mes nouveautés</RowNewTitle><KindTendances>Split</KindTendances></PluginConfiguration>");
        Assert.True(c.MigrateFeeds());
        Assert.Equal(PluginConfiguration.JellyfinAnswers, c.SuggestionsFeed());
        Assert.Equal(HomeRows.ParceQue, c.MovieRecsFeed());
        Assert.Null(c.OverrideSuggestions);
        Assert.False(c.MigrateFeeds(), "une seule fois");
        // le reste de la configuration est intact, et les anciens interrupteurs ne sont plus écrits
        Assert.Equal("Mes nouveautés", c.RowNewTitle);
        Assert.Equal(KindFilter.Split, c.KindTendances);
        var xml = Write(c);
        Assert.DoesNotContain("OverrideSuggestions", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("OverrideMovieRecommendations", xml, StringComparison.Ordinal);
        var again = Read(xml);
        Assert.Equal(PluginConfiguration.JellyfinAnswers, again.SuggestionsFeed());
        Assert.Equal("Mes nouveautés", again.RowNewTitle);
    }

    [Fact]
    public void ANewInstallAndAnOldConfigurationWithBothSwitchesOnKeepTheBehaviourOfBefore()
    {
        var fresh = new PluginConfiguration();
        Assert.False(fresh.MigrateFeeds());
        Assert.Equal((HomeRows.PourToi, HomeRows.ParceQue), (fresh.SuggestionsFeed(), fresh.MovieRecsFeed()));
        var old = Read("<?xml version=\"1.0\"?><PluginConfiguration><OverrideMovieRecommendations>true</OverrideMovieRecommendations><OverrideSuggestions>true</OverrideSuggestions></PluginConfiguration>");
        Assert.True(old.MigrateFeeds());
        Assert.Equal((HomeRows.PourToi, HomeRows.ParceQue), (old.SuggestionsFeed(), old.MovieRecsFeed()));
        Assert.Empty(RecoService.FeedSections(old));   // rien à calculer de plus qu'avant
    }

    [Fact]
    public void AnUnknownOrEmptySectionFallsBackToItsDefaultAndJellyfinIsRecognisedWhateverTheCase()
    {
        Assert.Equal(HomeRows.PourToi, PluginConfiguration.FeedOf("", HomeRows.PourToi));
        Assert.Equal(HomeRows.PourToi, PluginConfiguration.FeedOf("Disparue", HomeRows.PourToi));
        Assert.Equal(HomeRows.PourToi, PluginConfiguration.FeedOf(null, HomeRows.PourToi));
        Assert.Equal(PluginConfiguration.JellyfinAnswers, PluginConfiguration.FeedOf(" jellyfin ", HomeRows.PourToi));
        Assert.Equal(HomeRows.Tendances, PluginConfiguration.FeedOf("Tendances", HomeRows.PourToi));
    }

    [Fact]
    public void AUsageReadsItsSectionAloneEvenWhenTheRowIsOffOrHidden()
    {
        var c = new PluginConfiguration { SuggestionsSection = HomeRows.Populaires, MovieRecsSection = HomeRows.Suite, ShowPopulaires = false, KindSuite = KindFilter.Split };
        Assert.Equal(new[] { HomeRows.Populaires, HomeRows.Suite }, RecoService.FeedSections(c));
        var o = RecoService.FeedOptions(c, HomeRows.Populaires);
        Assert.True(RecoService.RowShown(o, HomeRows.Populaires), "même coupée sur l'accueil");
        Assert.False(RecoService.RowShown(o, HomeRows.PourToi));
        Assert.False(o.Movies || o.New || o.Because > 0);
        Assert.Equal(60, o.Size);
        var suite = RecoService.FeedOptions(c, HomeRows.Suite);
        Assert.True(suite.Movies && suite.Series);
        Assert.Equal(new[] { HomeRows.Films, HomeRows.Series }, RecoService.FeedForms(c, HomeRows.Suite));
        Assert.Equal(3, RecoService.FeedOptions(c, HomeRows.ParceQue).Because);
        // les mêmes sections pour les deux usages : un seul calcul ; « Parce que » des recommandations de films : ses catégories
        Assert.Single(RecoService.FeedSections(new PluginConfiguration { SuggestionsSection = "Nouveautes", MovieRecsSection = "Nouveautes" }));
        Assert.Empty(RecoService.FeedSections(new PluginConfiguration { SuggestionsSection = "Jellyfin", MovieRecsSection = "ParceQue" }));
    }

    [Fact]
    public void ASectionFeedComesFromTheComputedSectionAndJellyfinOrAMissingFeedLetsJellyfinAnswer()
    {
        var r = new UserRecs { Ranked = new List<string> { "a", "b" }, Feeds = new Dictionary<string, List<string>> { [HomeRows.Tendances] = new() { "t" } } };
        Assert.Equal(new[] { "a", "b" }, SuggestionsFilter.Feed(r, HomeRows.PourToi));
        Assert.Equal(new[] { "t" }, SuggestionsFilter.Feed(r, HomeRows.Tendances));
        Assert.Null(SuggestionsFilter.Feed(r, HomeRows.Nouveautes));                 // pas encore calculée : Jellyfin
        Assert.Null(SuggestionsFilter.Feed(r, PluginConfiguration.JellyfinAnswers));
        // tranche horaire : ses propres sections
        var slot = r.WithSlot(new SlotRecs { Feeds = new Dictionary<string, List<string>> { [HomeRows.Tendances] = new() { "s" } } });
        Assert.Equal(new[] { "s" }, SuggestionsFilter.Feed(slot, HomeRows.Tendances));
    }

    [Fact]
    public void ForYouSwitchedOffIsNeitherDeclaredNorReservingTitles()
    {
        var c = new PluginConfiguration { ShowPourToi = false };
        Assert.DoesNotContain(HomeScreenSectionsIntegration.Sections(c, "en"), x => x.Row == HomeRows.PourToi);
        var o = RecoService.RowOptionsOf(c, null);
        Assert.False(RecoService.RowShown(o, HomeRows.PourToi));
        Assert.True(o.Movies && o.Series);
        // l'usage qui la lit la garde : c'est la liste classée elle-même
        Assert.Equal(HomeRows.PourToi, c.SuggestionsFeed());
    }

    [Fact]
    public void AnotherSectionOnlyKeepsArrivedRequestsOnTopNotNewEpisodesOrTheNextSagaPart()
    {
        // épinglés : un nouvel épisode, le volet suivant d'une saga, une demande arrivée
        var r = new UserRecs { Pinned = new List<string> { "episode", "suite", "demande" }, PinnedArrived = new List<string> { "demande" } };
        Assert.Equal(new[] { "episode", "suite", "demande" }, SuggestionsFilter.PinsFor(r, HomeRows.PourToi));
        Assert.Equal(new[] { "episode", "suite", "demande" }, SuggestionsFilter.PinsFor(r, HomeRows.ParceQue));
        Assert.Equal(new[] { "demande" }, SuggestionsFilter.PinsFor(r, HomeRows.Nouveautes));
        Assert.Equal(new[] { "demande" }, SuggestionsFilter.PinsFor(r, "Perso1"));
        // cache d'avant 1.4.0 : aucune demande arrivée retenue à part, rien en tête d'une autre section
        Assert.Empty(SuggestionsFilter.PinsFor(new UserRecs { Pinned = new List<string> { "episode" } }, "Perso1"));
    }

    [Fact]
    public void RoundRobinAlternatesAndDropsRepeats()
    {
        Assert.Equal(new[] { "a", "x", "b", "c", "y" }, HomeRows.RoundRobin(new IReadOnlyList<string>[] { new[] { "a", "b", "c" }, new[] { "x", "b", "y" } }));
        Assert.Empty(HomeRows.RoundRobin(Array.Empty<IReadOnlyList<string>>()));
    }
}
