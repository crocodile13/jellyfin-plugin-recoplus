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
    public void AnEmptyUsageTakesItsDefaultADeletedSectionLetsJellyfinAnswerAndJellyfinIsRecognisedWhateverTheCase()
    {
        string Sugg(string? v) => new PluginConfiguration { SuggestionsSection = v! }.SuggestionsFeed();
        Assert.Equal(HomeRows.PourToi, Sugg(""));
        Assert.Equal(HomeRows.PourToi, Sugg(null));
        Assert.Equal(PluginConfiguration.JellyfinAnswers, Sugg("Disparue"));
        Assert.True(new PluginConfiguration { SuggestionsSection = "Disparue" }.FeedMissing("Disparue"));
        Assert.Equal(PluginConfiguration.JellyfinAnswers, Sugg(" jellyfin "));
        Assert.Equal(HomeRows.Tendances, Sugg("Tendances"));
        Assert.Equal(HomeRows.ParceQue, Sugg("ParceQue"));
        Assert.Equal(PluginConfiguration.AnchoredFeed, new PluginConfiguration { MovieRecsSection = "Ancrees" }.MovieRecsFeed());
        Assert.Equal(PluginConfiguration.JellyfinAnswers, Sugg("Ancrees"));   // pas une valeur des suggestions
    }

    [Fact]
    public void AUsageReadsItsSectionAloneEvenWhenTheRowIsOffOrHidden()
    {
        var c = new PluginConfiguration { SuggestionsSection = HomeRows.Populaires, MovieRecsSection = HomeRows.Suite, ShowPopulaires = false, KindSuite = KindFilter.Split };
        Assert.Equal(new[] { HomeRows.Populaires, HomeRows.Suite }, RecoService.FeedSections(c));
        var o = RecoService.FeedOptions(c, HomeRows.Populaires);
        Assert.True(RecoService.RowShown(o, HomeRows.Populaires), "même coupée sur l'accueil");
        Assert.False(RecoService.RowShown(o, HomeRows.PourToi));
        Assert.Equal(new[] { HomeRows.Populaires }, o.Sections.Select(s => s.Id));
        Assert.Equal(60, o.Size);
        var suite = RecoService.FeedOptions(c, HomeRows.Suite);
        Assert.True(RecoService.RowShown(suite, HomeRows.Films) && RecoService.RowShown(suite, HomeRows.Series));
        Assert.Equal(new[] { HomeRows.Films, HomeRows.Series }, RecoService.FeedForms(c, HomeRows.Suite));
        Assert.Equal(new[] { "ParceQue1", "ParceQue2", "ParceQue3" }, RecoService.FeedOptions(c, HomeRows.ParceQue).Sections.Select(s => s.Id));
        // les mêmes sections pour les deux usages : un seul calcul ; « Parce que » des recommandations de films : ses catégories
        Assert.Single(RecoService.FeedSections(new PluginConfiguration { SuggestionsSection = "Nouveautes", MovieRecsSection = "Nouveautes" }));
        Assert.Empty(RecoService.FeedSections(new PluginConfiguration { SuggestionsSection = "Jellyfin", MovieRecsSection = "ParceQue" }));
    }

    [Fact]
    public void ASectionFeedComesFromTheComputedSectionAndJellyfinOrAMissingFeedLetsJellyfinAnswer()
    {
        var r = new UserRecs { Ranked = new List<string> { "a", "b" }, Feeds = new Dictionary<string, List<string>> { [HomeRows.Tendances] = new() { "t" } } };
        Assert.Equal(new[] { "a", "b" }, SuggestionsFilter.Feed(r, HomeRows.PourToi, true));
        Assert.Equal(new[] { "t" }, SuggestionsFilter.Feed(r, HomeRows.Tendances, false));
        Assert.Null(SuggestionsFilter.Feed(r, HomeRows.Nouveautes, false));                 // pas encore calculée : Jellyfin
        Assert.Null(SuggestionsFilter.Feed(r, PluginConfiguration.JellyfinAnswers, false));
        // « Pour toi » lue telle quelle seulement sans filtre ni autre ordre ; films seuls : calculée à part
        var c = new PluginConfiguration();
        Assert.True(c.ReadsRankedList(HomeRows.PourToi));
        Assert.False(c.ReadsRankedList(HomeRows.Suite));
        c.HomeSections.First(x => x.Id == HomeRows.PourToi).Kind = KindFilter.Movies;
        Assert.False(c.ReadsRankedList(HomeRows.PourToi));
        Assert.Contains(HomeRows.PourToi, RecoService.FeedSections(c));
        // tranche horaire : ses propres sections
        var slot = r.WithSlot(new SlotRecs { Feeds = new Dictionary<string, List<string>> { [HomeRows.Tendances] = new() { "s" } } });
        Assert.Equal(new[] { "s" }, SuggestionsFilter.Feed(slot, HomeRows.Tendances, false));
    }

    [Fact]
    public void ForYouSwitchedOffIsNeitherDeclaredNorReservingTitles()
    {
        var c = new PluginConfiguration { ShowPourToi = false };
        Assert.DoesNotContain(HomeScreenSectionsIntegration.Sections(c, "en"), x => x.Row == HomeRows.PourToi);
        var o = RecoService.RowOptionsOf(c, null);
        Assert.DoesNotContain(o.Sections, s => s.Id == HomeRows.PourToi);
        Assert.Contains(o.Sections, s => s.Id == HomeRows.Suite);
        // l'usage qui la lit la garde : c'est la liste classée elle-même
        Assert.Equal(HomeRows.PourToi, c.SuggestionsFeed());
    }

    [Fact]
    public void AnotherSectionOnlyKeepsArrivedRequestsOnTopNotNewEpisodesOrTheNextSagaPart()
    {
        // épinglés : un nouvel épisode, le volet suivant d'une saga, une demande arrivée
        var r = new UserRecs { Pinned = new List<string> { "episode", "suite", "demande" }, PinnedArrived = new List<string> { "demande" } };
        var c = new PluginConfiguration();
        IReadOnlyList<string> Pins(string section, bool arrived = true) => SuggestionsFilter.PinsFor(r, c.PinsWholeList(section), arrived);
        Assert.Equal(new[] { "episode", "suite", "demande" }, Pins(HomeRows.PourToi));
        Assert.Equal(new[] { "episode", "suite", "demande" }, Pins(HomeRows.ParceQue));
        Assert.Equal(new[] { "episode", "suite", "demande" }, Pins(PluginConfiguration.AnchoredFeed));
        Assert.Equal(new[] { "demande" }, Pins(HomeRows.Nouveautes));
        Assert.Equal(new[] { "demande" }, Pins("Perso1"));
        // demande arrivée coupée pour cet usage : jamais en tête
        Assert.Equal(new[] { "episode", "suite" }, Pins(HomeRows.PourToi, false));
        Assert.Empty(Pins(HomeRows.Nouveautes, false));
        // cache d'avant 1.4.0 : aucune demande arrivée retenue à part, rien en tête d'une autre section
        Assert.Empty(SuggestionsFilter.PinsFor(new UserRecs { Pinned = new List<string> { "episode" } }, c.PinsWholeList("Perso1"), true));
    }

    [Fact]
    public void RoundRobinAlternatesAndDropsRepeats()
    {
        Assert.Equal(new[] { "a", "x", "b", "c", "y" }, HomeRows.RoundRobin(new IReadOnlyList<string>[] { new[] { "a", "b", "c" }, new[] { "x", "b", "y" } }));
        Assert.Empty(HomeRows.RoundRobin(Array.Empty<IReadOnlyList<string>>()));
    }
}
