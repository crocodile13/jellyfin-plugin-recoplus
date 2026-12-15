using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>Sections: priority order, filters, order of the titles, size, kinds.</summary>
public class CustomSectionTests
{
    [Fact]
    public void TheSavedOrderIsRepairedNeverRejected()
    {
        var presets = SectionOrder.LegacyRows;
        Assert.Equal(presets, SectionOrder.Effective(null, presets, Array.Empty<string>()));
        // custom sections missing from the order: before the rest of the ranking
        Assert.Equal(presets.Take(7).Append("Perso1").Append("Perso2").Append(HomeRows.Suite), SectionOrder.Effective(Array.Empty<string>(), presets, new[] { "Perso1", "Perso2" }));
        // unknown identifier (deleted section), duplicate: ignored; missing preset row: after the one before it
        var saved = new[] { "Perso2", HomeRows.PourToi, "Perso9", HomeRows.Suite, HomeRows.Tendances, HomeRows.PourToi };
        var e = SectionOrder.Effective(saved, presets, new[] { "Perso2", "Perso1" });
        Assert.Equal(presets.Length + 2, e.Count);
        Assert.Equal(new[] { "Perso2", HomeRows.PourToi }, e.Take(2));
        Assert.DoesNotContain("Perso9", e);
        Assert.Equal(e.IndexOf(HomeRows.Tendances) + 1, e.IndexOf(HomeRows.Populaires));
        Assert.Equal(e.IndexOf(HomeRows.Suite) - 1, e.IndexOf("Perso1"));
    }

    [Fact]
    public void ValuesAreBoundedAndIdsChecked()
    {
        var c = new HomeSection { Source = (SectionSource)42, List = "Nope", NewDays = -4, Size = 900, YearMin = 3, MinRating = 99, Genres = new() { " Drame ", "drame", "" } }.Sanitized();
        Assert.Equal((SectionSource.Ranking, HomeRows.Tendances, 1, 60, 0, 10.0), (c.Source, c.List, c.NewDays, c.Size, c.YearMin, c.MinRating));
        Assert.Equal(new[] { "Drame" }, c.Genres);
        Assert.True(HomeSection.IsId("Perso12"));
        Assert.False(HomeSection.IsId("Perso0") || HomeSection.IsId("Perso") || HomeSection.IsId("PersoX") || HomeSection.IsCustomId("Tendances") || HomeSection.IsId(null) || HomeSection.IsId("Nouveautes2"));
    }

    [Fact]
    public void AYearBoundSetsAsideATitleWhoseYearIsUnknown()
    {
        var known = new Title { Id = "k", Kind = TitleKind.Movie, Year = 2001 };
        var unknown = new Title { Id = "u", Kind = TitleKind.Movie };
        bool Ok(HomeSection c, Title t) => c.Sanitized().Accepts(t, null);
        Assert.True(Ok(new HomeSection(), unknown));                                             // no bound: kept
        Assert.False(Ok(new HomeSection { YearMin = 1990 }, unknown));                         // a bound: set aside
        Assert.False(Ok(new HomeSection { YearMax = 2020 }, unknown));
        Assert.True(Ok(new HomeSection { YearMin = 1990, YearMax = 2020 }, known));
        Assert.False(Ok(new HomeSection { YearMin = 2002 }, known) || Ok(new HomeSection { YearMax = 2000 }, known));
    }

    [Fact]
    public void FiltersKeepOnlyWhatTheyAskFor()
    {
        var t = new Title
        {
            Id = "x", Kind = TitleKind.Movie, Year = 2001, Community = 7.5, Genres = new[] { "Animation", "Fantasy" }, Language = "ja",
            Countries = new[] { "Japan" }, Studios = new[] { "Studio Ghibli" }, Tags = new[] { "witch" },
            People = new Dictionary<string, IReadOnlyList<string>> { ["Director"] = new[] { "Hayao Miyazaki" } },
        };
        var libs = new[] { "lib-anime" };
        bool Ok(HomeSection c, IReadOnlyCollection<string>? l = null) => c.Sanitized().Accepts(t, l ?? libs);
        Assert.True(Ok(new HomeSection()));
        Assert.True(Ok(new HomeSection { Genres = new() { "animation" }, People = new() { "hayao miyazaki" }, Languages = new() { "JA" }, Countries = new() { "Japan" } }));
        Assert.False(Ok(new HomeSection { Genres = new() { "Horror" } }));
        Assert.False(Ok(new HomeSection { ExcludeGenres = new() { "fantasy" } }));
        Assert.True(Ok(new HomeSection { YearMin = 1990, YearMax = 2001, MinRating = 7.5 }));
        Assert.False(Ok(new HomeSection { YearMin = 2002 }));
        Assert.False(Ok(new HomeSection { MinRating = 8 }));
        Assert.True(Ok(new HomeSection { Libraries = new() { "lib-anime" } }));
        Assert.False(Ok(new HomeSection { Libraries = new() { "lib-films" } }));
        Assert.False(new HomeSection { Libraries = new() { "lib-anime" } }.Sanitized().Accepts(t, null), "outside the library: never in a library");
        Assert.False(Ok(new HomeSection { Studios = new() { "Pixar" } }));
        Assert.True(Ok(new HomeSection { Tags = new() { "Witch" } }));
        // each list filter also has its exclusions (empty: nothing excluded), added to what it includes
        Assert.False(Ok(new HomeSection { ExcludeTags = new() { "WITCH" } }));
        Assert.False(Ok(new HomeSection { ExcludePeople = new() { "hayao miyazaki" } }));
        Assert.False(Ok(new HomeSection { ExcludeStudios = new() { "Studio Ghibli" } }));
        Assert.False(Ok(new HomeSection { ExcludeCountries = new() { "japan" } }));
        Assert.False(Ok(new HomeSection { ExcludeLanguages = new() { "ja" } }));
        Assert.False(Ok(new HomeSection { ExcludeLibraries = new() { "lib-anime" } }));
        Assert.True(Ok(new HomeSection { ExcludeTags = new() { "robot" }, ExcludeLibraries = new() { "lib-films" }, ExcludeLanguages = new() { "fr" } }));
        Assert.False(Ok(new HomeSection { Genres = new() { "Animation" }, ExcludeTags = new() { "witch" } }), "inclure et exclure se cumulent");
        Assert.True(new HomeSection { ExcludeLibraries = new() { "lib-anime" } }.Sanitized().Accepts(t, null), "outside the library: in none, so not excluded");
        Assert.True(new HomeSection { ExcludeTags = new() { "x" } }.Sanitized().Filtered);
        Assert.Empty(new HomeSection { ExcludeLibraries = new() { "lib-anime" } }.WithoutLibraries().ExcludeLibraries);
        // unknown value: does not pass a filter that asks for it
        var bare = new Title { Id = "y", Kind = TitleKind.Movie };
        Assert.False(new HomeSection { YearMin = 1990 }.Sanitized().Accepts(bare, libs));
        Assert.False(new HomeSection { Languages = new() { "fr" } }.Sanitized().Accepts(bare, libs));
    }

    /// <summary>Home screen of the test set (taste ranking), shared with the tests of the diversity per section.</summary>
    internal static (HomeRows.Result R, List<string> Ordered, Context Ctx) Run(RowOptions o)
    {
        var (ctx, vec, cands, sc) = HomeRowsTests.Setup();
        var ordered = cands.OrderByDescending(c => sc[c]).ThenBy(c => c, StringComparer.Ordinal).ToList();
        return (HomeRows.Allocate(ctx, vec, "u", ordered.Take(30).ToList(), ordered, sc, o), ordered, ctx);
    }

    [Fact]
    public void AHomeSectionTakesItsTitlesBeforeTheContinuationAndNeverRepeatsOne()
    {
        var titles = HomeRowsTests.Setup().Ctx.Ds.Titles;
        var spec = new SectionSpec { Id = "Perso1", Accept = id => titles[id].Genres.Contains("Animation") };
        var o = new LegacyRowOptions { Size = 10, Movies = true, Series = true, Kinds = { [HomeRows.Suite] = KindFilter.Both }, Custom = { spec } };
        var (r, ordered, ctx) = Run(o);
        var mine = r.Rows["Perso1"];
        Assert.NotEmpty(mine);
        Assert.All(mine, id => Assert.Contains("Animation", ctx.Ds.Titles[id].Genres));
        Assert.Empty(mine.Intersect(r.Rows[HomeRows.PourToi]));
        Assert.Empty(mine.Intersect(r.Rows[HomeRows.Suite]));
        // in taste order, among what « For you » left
        Assert.Equal(ordered.Where(id => ctx.Ds.Titles[id].Genres.Contains("Animation") && !r.Rows[HomeRows.PourToi].Contains(id)).Take(mine.Count), mine);
    }

    [Fact]
    public void TheOrderOfPriorityDecidesWhoTakesATitleFirst()
    {
        var spec = new SectionSpec { Id = "Perso1" };
        var o = new LegacyRowOptions { Size = 10, Custom = { spec }, Order = new List<string> { "Perso1", HomeRows.PourToi } };
        var (r, ordered, _) = Run(o);
        Assert.Equal(ordered.First(), r.Rows["Perso1"].First());     // first: the top of the ranking
        Assert.DoesNotContain(r.Rows["Perso1"].First(), r.Rows[HomeRows.PourToi]);
    }

    [Fact]
    public void SourcesOrdersSizeAndSplitWork()
    {
        var (ctx0, _, _, _) = HomeRowsTests.Setup();
        var t = ctx0.Ds.Titles;
        // new titles: arrived in the last 30 days, most recent first; own size
        var news = new SectionSpec { Id = "Perso1", Source = SectionSource.New, NewDays = 30, OrderBy = SectionOrderBy.Added, Size = 6 };
        // split into films and series
        var split = new SectionSpec { Id = "Perso2", OrderBy = SectionOrderBy.Random, Seed = "u|jour" };
        var o = new LegacyRowOptions { Size = 10, Custom = { news, split }, Kinds = { ["Perso2"] = KindFilter.Split } };
        var (r, _, ctx) = Run(o);
        Assert.InRange(r.Rows["Perso1"].Count, 1, 6 + HomeRows.Spare);
        Assert.All(r.Rows["Perso1"], id => Assert.True(t[id].Added >= ctx.Now - (30 * Core.Day)));
        Assert.All(r.Rows["Perso2Films"], id => Assert.Equal(TitleKind.Movie, t[id].Kind));
        Assert.All(r.Rows["Perso2Series"], id => Assert.Equal(TitleKind.Series, t[id].Kind));
        Assert.False(r.Rows.ContainsKey("Perso2"));
        // chance of the day: the same for the same seed, another on another day
        Assert.Equal(r.Rows["Perso2Films"], Run(o).R.Rows["Perso2Films"]);
        var other = new LegacyRowOptions { Size = 10, Custom = { news, new SectionSpec { Id = "Perso2", OrderBy = SectionOrderBy.Random, Seed = "u|demain" } }, Kinds = { ["Perso2"] = KindFilter.Split } };
        Assert.NotEqual(r.Rows["Perso2Films"], Run(other).R.Rows["Perso2Films"]);
        // list: its titles only, in its order
        var list = new SectionSpec { Id = "Perso3", Source = SectionSource.List, List = new[] { "205", "110", "nope", "039" } };
        var lr = Run(new LegacyRowOptions { Size = 10, Custom = { list }, Shown = new HashSet<string> { "Perso3" } }).R;
        Assert.Equal(new[] { "205", "110", "039" }, lr.Rows["Perso3"]);
        // not shown to the account (HSS): not computed
        Assert.False(Run(new LegacyRowOptions { Size = 10, Custom = { list }, Shown = new HashSet<string> { HomeRows.PourToi } }).R.Rows.ContainsKey("Perso3"));
    }
}

/// <summary>Sections on the plugin side: stored configuration, declaration to HSS, rows, uses.</summary>
public class CustomSectionConfigTests
{
    private static Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration Cfg()
    {
        var c = new Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration { SeerrEnabled = true };
        c.HomeSections = HomeSection.Presets();
        c.HomeSections.Add(new HomeSection { Id = "Perso1", Title = "Anime", Genres = new() { "Animation" }, Kind = KindFilter.Split, Size = 12 });
        c.HomeSections.Add(new HomeSection { Id = "Perso2", Title = "Tendances anime", Source = SectionSource.List, List = HomeRows.Tendances, Enabled = false });
        (c.SectionsVersion, c.NextCustomId) = (1, 3);
        return c;
    }

    [Fact]
    public void SectionsSurviveTheSavedConfigurationAndBrokenEntriesAreRepaired()
    {
        var c = Cfg();
        c.HomeSections.Add(new HomeSection { Id = "Perso1", Title = "doublon" });
        c.HomeSections.Add(new HomeSection { Id = "Inconnue", Title = "identifiant inconnu" });
        c.HomeSections.Add(new HomeSection { Id = "Perso9", Title = "plus grand" });
        c.NextCustomId = 2;
        Assert.True(c.RepairSections());
        Assert.Equal(HomeSection.Presets().Select(x => x.Id).Concat(new[] { "Perso1", "Perso2", "Perso9" }), c.HomeSections.Select(x => x.Id));
        Assert.Equal("Anime", c.Section("Perso1")!.Title);
        Assert.Equal(10, c.NextCustomId);   // never reused
        Assert.False(c.RepairSections());
        // configuration stored (XML) then read back: identical, and nothing of the old form is written
        var xs = new System.Xml.Serialization.XmlSerializer(typeof(Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration));
        using var w = new System.IO.StringWriter();
        xs.Serialize(w, c);
        Assert.DoesNotContain("<CustomSections", w.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("<ShowPourToi", w.ToString(), StringComparison.Ordinal);
        using var r = new System.IO.StringReader(w.ToString());
        var back = (Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration)xs.Deserialize(r)!;
        Assert.Equal(c.HomeSections.Select(x => x.Id), back.HomeSections.Select(x => x.Id));
        Assert.Equal(c.Sections().Select(x => x.Id), back.Sections().Select(x => x.Id));   // the number of rows of an anchored section too
        Assert.Equal(new[] { "Animation" }, back.Section("Perso1")!.Genres);
        Assert.Equal(KindFilter.Split, back.KindOf("Perso1"));
        Assert.Equal(10, back.NextCustomId);
        Assert.False(back.MigrateSections(), "converted once only");
    }

    [Fact]
    public void AHomeSectionIsARowLikeTheOthers()
    {
        var c = Cfg();
        Assert.Equal(new[] { "Perso1Films", "Perso1Series" }, Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.Sections(c, "fr").Select(x => x.Row).Where(x => x.StartsWith("Perso", StringComparison.Ordinal)));
        Assert.Equal("Anime : films", Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.DisplayTitle(c, "Perso1Films", null, "fr"));
        var bare = new Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration { SectionsVersion = 1, HomeSections = { new HomeSection { Id = "Perso4" }, new HomeSection { Id = "Perso5", Source = SectionSource.List, List = HomeRows.Sorties }, new HomeSection { Id = "Perso6", Source = SectionSource.New } } };
        Assert.Equal("My selection", Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.DisplayTitle(bare, "Perso4", null, "en"));
        Assert.Equal("New releases", Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.DisplayTitle(bare, "Perso5", null, "en"));
        // titles arrived in the library lately: « Recently added for you » since 1.8.0 (« New for you » read like new releases)
        Assert.Equal("Recently added for you", Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.DisplayTitle(bare, "Perso6", null, "en"));
        Assert.Equal("Récemment ajoutés pour toi", Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.DisplayTitle(bare, "Perso6", null, "fr"));
        Assert.True(c.RowOn("Perso1Series"));
        Assert.False(c.RowOn("Perso2"));
        Assert.Equal(12, c.RowSizeOf("Perso1Films"));
        Assert.Equal(c.RowSize, c.RowSizeOf("Perso2"));
        Assert.Equal(RowSource.Local, c.SourceOf("Perso1"));
        // without Seerr, a section drawn from a list of the moment is not declared
        c.HomeSections.First(x => x.Id == "Perso2").Enabled = true;
        Assert.Contains("Perso2", Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.Sections(c, "fr").Select(x => x.Row));
        c.SeerrEnabled = false;
        Assert.DoesNotContain("Perso2", Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.Sections(c, "fr").Select(x => x.Row));
    }

    [Fact]
    public void CardOrderIsThePriorityOrderAndUsagesCanReadAnySection()
    {
        var c = Cfg();
        var perso1 = c.HomeSections.First(x => x.Id == "Perso1");
        c.HomeSections.Remove(perso1);
        c.HomeSections.Insert(0, perso1);
        var o = Jellyfin.Plugin.RecoPlus.Service.RecoService.RowOptionsOf(c, null);
        Assert.Equal("Perso1", o.Sections[0].Id);
        Assert.Equal(KindFilter.Split, o.KindSetting("Perso1"));
        Assert.DoesNotContain(o.Sections, s => s.Id == "Perso2");   // off
        // use: a section (even off on the home screen); deleted: Jellyfin answers, and the page says so
        c.SuggestionsSection = "Perso2";
        Assert.Equal("Perso2", c.SuggestionsFeed());
        Assert.Contains("Perso2", Jellyfin.Plugin.RecoPlus.Service.RecoService.FeedSections(c));
        Assert.True(Jellyfin.Plugin.RecoPlus.Service.RecoService.RowShown(Jellyfin.Plugin.RecoPlus.Service.RecoService.FeedOptions(c, "Perso2"), "Perso2"));
        Assert.Single(Jellyfin.Plugin.RecoPlus.Service.RecoService.FeedOptions(c, "Perso2").Sections);
        c.SuggestionsSection = "Perso7";
        Assert.Equal(Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration.JellyfinAnswers, c.SuggestionsFeed());
        Assert.True(c.FeedMissing(c.SuggestionsSection));
        c.HomeSections.RemoveAll(x => x.Id == HomeRows.PourToi);
        c.SuggestionsSection = HomeRows.PourToi;
        Assert.Equal(Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration.JellyfinAnswers, c.SuggestionsFeed());
        Assert.False(c.FeedMissing("Jellyfin") || c.FeedMissing("ParceQue") || c.FeedMissing("") || c.FeedMissing("Perso1"));
    }

    [Fact]
    public void DeletedPresetsComeBackFromTheirTemplateAndADuplicateIsAnOrdinarySection()
    {
        var c = Cfg();
        c.HomeSections.RemoveAll(x => x.Id == HomeRows.Tendances);
        Assert.False(c.RowOn(HomeRows.Tendances));
        Assert.DoesNotContain(Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.Sections(c, "fr"), x => x.Row == HomeRows.Tendances);
        // created again from its template: same settings as by default, a new identifier
        var again = HomeSection.Preset(HomeRows.Tendances);
        again.Id = "Perso" + c.NextCustomId++;
        c.HomeSections.Add(again);
        Assert.Equal("Tendances", Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.DisplayTitle(c, again.Id, null, "fr"));
        Assert.Equal((SectionSource.List, HomeRows.Tendances, 25.0, 0), (c.Section(again.Id)!.Source, c.Section(again.Id)!.List, c.Section(again.Id)!.MinPopularity, c.Section(again.Id)!.MinVotesMovies));
        // a duplicated « Because » section: one more anchored section, with its own liked title
        var dup = c.Section("ParceQue1")!.Copy();
        dup.Id = "Perso" + c.NextCustomId++;
        c.HomeSections.Add(dup);
        Assert.True(c.Section(dup.Id)!.Anchored);
        Assert.Equal(6, Jellyfin.Plugin.RecoPlus.Service.RecoService.FeedTargets(c, "ParceQue").Count);   // the default one and its duplicate, three rows each
        // default sections: the rows from before, in their order, one « Because » section of three rows since 1.8.0
        Assert.Equal(new[] { "PourToi", "Tendances", "Populaires", "Meilleurs", "Sorties", "AVenir", "Nouveautes", "ParceQue1", "Suite" }, HomeSection.Presets().Select(x => x.Id));
        Assert.Equal(3, HomeSection.Presets().Single(x => x.Anchored).AnchorRows);
 
    }

    [Fact]
    public void OldTrendingAndUpcomingDefaultsMoveToTheMeasuredOnesButHandSetValuesStay()
    {
        var c = new Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration { SectionsVersion = 1, ListThresholdsVersion = 1, HomeSections = HomeSection.Presets() };
        var trend = c.HomeSections.Single(x => x.Id == HomeRows.Tendances);
        (trend.MinVotesMovies, trend.MinVotesSeries, trend.MinPopularity) = (300, 75, 0);   // default values from before 1.5.1
        c.HomeSections.Single(x => x.Id == HomeRows.AVenir).MinPopularity = 10;
        var custom = HomeSection.Preset(HomeRows.Tendances);
        (custom.Id, custom.MinVotesMovies, custom.MinVotesSeries, custom.MinPopularity) = ("Perso1", 500, 75, 0);   // set by hand
        c.HomeSections.Add(custom);
        Assert.True(c.MigrateListThresholds());
        Assert.Equal((0, 0, 25.0), (trend.MinVotesMovies, trend.MinVotesSeries, trend.MinPopularity));
        Assert.Equal(5.0, c.HomeSections.Single(x => x.Id == HomeRows.AVenir).MinPopularity);
        Assert.Equal((500, 0.0), (custom.MinVotesMovies, custom.MinPopularity));
        Assert.False(c.MigrateListThresholds(), "once only");
    }

    [Fact]
    public void CurrentListsOf160GetActiveSeriesAndADeeperPopularReadOnce()
    {
        // 1.7.0: sections of 1.6.0 (version 2); Trending and Popular at the defaults from before, a copy set by hand
        var c = new Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration { SectionsVersion = 1, ListThresholdsVersion = 2, HomeSections = HomeSection.Presets() };
        var trend = c.HomeSections.Single(x => x.Id == HomeRows.Tendances);
        var pop = c.HomeSections.Single(x => x.Id == HomeRows.Populaires);
        (trend.SeriesSeasonDays, pop.ListCount, pop.EraCorrection) = (0, 40, 0);
        var mine = HomeSection.Preset(HomeRows.Populaires);
        (mine.Id, mine.ListCount) = ("Perso1", 25);
        c.HomeSections.Add(mine);
        Assert.True(c.MigrateListThresholds());
        Assert.Equal((60, 80, 25), (trend.SeriesSeasonDays, pop.ListCount, mine.ListCount));
        Assert.Equal(0.5, pop.EraCorrection);   // era correction of the votes, like a new installation
        Assert.Equal(6.0, trend.MinTmdbRating);   // the 1.5.1 thresholds are not applied again
        Assert.False(c.MigrateListThresholds(), "once only");
        // new installation: the same values right away
        Assert.Equal((60, 80, 0), (HomeSection.Preset(HomeRows.Tendances).SeriesSeasonDays, HomeSection.Preset(HomeRows.Populaires).ListCount, HomeSection.Preset(HomeRows.Sorties).SeriesSeasonDays));
    }

    [Fact]
    public void ASeriesWithoutARecentSeasonMovesDownButStaysInTheList()
    {
        double now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        Assert.True(Releases.SeasonFresh("2026-11-20", now, 60));     // nouvelle saison
        Assert.True(Releases.SeasonFresh("2026-10-10", now, 60));     // released all at once eight weeks ago
        Assert.False(Releases.SeasonFresh("2026-09-28", now, 60));    // 38th season started at the end of September, aired every week
        Assert.False(Releases.SeasonFresh("2026-12-20", now, 60));    // not started yet
        Assert.False(Releases.SeasonFresh(null, now, 60));
        Assert.False(Releases.SeasonFresh("pas une date", now, 60));
        // the place of a title that moves back counts double: it stays in the list, behind those that closely followed it
        var order = Releases.Demote(new[] { "ancienne", "a", "b", "c", "d" }, x => x == "ancienne");
        Assert.Equal(new[] { "a", "ancienne", "b", "c", "d" }, order);
        var two = Releases.Demote(new[] { "a", "b", "vieille", "c", "d", "e", "f" }, x => x == "vieille");
        Assert.Equal(new[] { "a", "b", "c", "d", "e", "vieille", "f" }, two);   // 3ᵉ place → 6ᵉ
        Assert.Equal(7, two.Count);
    }

    [Fact]
    public void ANewTitleGetsUpToHalfAPointOfRatingGraceFadingOverThirtyDays()
    {
        Assert.Equal(5.5, Releases.MinRatingFor(6, 0), 9);
        Assert.Equal(5.75, Releases.MinRatingFor(6, 15), 9);
        Assert.Equal(6.0, Releases.MinRatingFor(6, 30), 9);
        Assert.Equal(6.0, Releases.MinRatingFor(6, 400), 9);
        Assert.Equal(6.0, Releases.MinRatingFor(6, null), 9);   // without a date: the full rating
        Assert.Equal(0.0, Releases.MinRatingFor(0, 0), 9);      // aucun minimum
        // Trinity (survey of 6 December 2026): 5.8 on 52 votes on the fifth day, reliable rating ≈ 5.96: dropped before, kept
        // now; at 40 days, the same title would not pass
        var trend = HomeSection.Preset(HomeRows.Tendances).Sanitized();
        Assert.True(trend.PassesTmdb(true, 52, 5.8, 5, Releases.ConfidentRating));
        Assert.False(trend.PassesTmdb(true, 52, 5.8, 40, Releases.ConfidentRating));
    }

    [Fact]
    public void ATitleNotYetReleasedOnlyEntersAnUpcomingSection()
    {
        // a 2027 release without votes or rating passed the Trending thresholds (neutral rating, votes waived): 1.5.1
        static double Neutral(double rating, int votes) => Releases.ConfidentRating(rating, votes);
        foreach (var id in new[] { HomeRows.Tendances, HomeRows.Populaires, HomeRows.Sorties, HomeRows.PourToi })
        {
            Assert.False(HomeSection.Preset(id).PassesTmdb(false, 0, null, -150, Neutral), id);
        }

        Assert.True(HomeSection.Preset(HomeRows.AVenir).PassesTmdb(false, 0, null, -150, Neutral));
        // released recently: the votes asked follow the age, as before
        Assert.True(HomeSection.Preset(HomeRows.Tendances).PassesTmdb(false, 40, 7.5, 3, Neutral));
    }

    [Fact]
    public void TheBlankTemplateIsThePlainRankingWithEveryDefault()
    {
        // blank template of « Add a section »: the account's ranking, without pinned titles, anchoring or filter
        var b = HomeSection.Blank();
        Assert.Equal((SectionSource.Ranking, false, false, KindFilter.Both), (b.Source, b.Pins, b.Anchored, b.Kind));
        Assert.Empty(b.Genres);
        Assert.Empty(b.ExcludeGenres);
        Assert.Equal((0, 0, 0d, 0), (b.Size, b.MinTitles, b.MinTmdbRating, b.RepeatPercent));
        // no default section is blank: each changes at least one setting
        var blank = System.Text.Json.JsonSerializer.Serialize(b);
        Assert.All(HomeSection.Presets(), p => Assert.NotEqual(blank, System.Text.Json.JsonSerializer.Serialize(Strip(p))));
    }

    private static HomeSection Strip(HomeSection p)
    {
        var c = p.Copy();
        c.Id = string.Empty;
        return c;
    }
}

public class CustomSectionExternalTests
{
    [Fact]
    public void AMixedSectionMakesExternalTitlesPlaced()
    {
        var c = new Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration { SectionsVersion = 1, HomeSections = HomeSection.Presets() };
        c.HomeSections.ForEach(x => x.Content = RowSource.Local);
        Assert.False(c.AnyExternalRow());
        c.HomeSections.Add(new HomeSection { Id = "Perso1", Content = RowSource.Mix });
        Assert.True(c.AnyExternalRow());
        c.HomeSections[^1].Enabled = false;
        Assert.False(c.AnyExternalRow());
    }
}
