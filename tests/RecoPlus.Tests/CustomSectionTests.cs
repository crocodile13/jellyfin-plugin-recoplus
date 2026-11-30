using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>Sections personnalisées : ordre de priorité, filtres, ordre des titres, taille, sortes.</summary>
public class CustomSectionTests
{
    [Fact]
    public void TheSavedOrderIsRepairedNeverRejected()
    {
        var presets = HomeRows.KindRows;
        Assert.Equal(presets, SectionOrder.Effective(null, presets, Array.Empty<string>()));
        // sections personnalisées absentes de l'ordre : avant la suite du classement
        Assert.Equal(presets.Take(7).Append("Perso1").Append("Perso2").Append(HomeRows.Suite), SectionOrder.Effective(Array.Empty<string>(), presets, new[] { "Perso1", "Perso2" }));
        // identifiant inconnu (section supprimée), doublon : ignorés ; rangée préréglée absente : après celle qui la précède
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
        var c = new CustomSection { Source = (SectionSource)42, List = "Nope", NewDays = -4, Size = 900, YearMin = 3, MinRating = 99, Genres = new() { " Drame ", "drame", "" } }.Sanitized();
        Assert.Equal((SectionSource.Ranking, HomeRows.Tendances, 1, 60, 0, 10.0), (c.Source, c.List, c.NewDays, c.Size, c.YearMin, c.MinRating));
        Assert.Equal(new[] { "Drame" }, c.Genres);
        Assert.True(CustomSection.IsId("Perso12"));
        Assert.False(CustomSection.IsId("Perso0") || CustomSection.IsId("Perso") || CustomSection.IsId("PersoX") || CustomSection.IsId("Tendances") || CustomSection.IsId(null));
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
        bool Ok(CustomSection c, IReadOnlyCollection<string>? l = null) => c.Sanitized().Accepts(t, l ?? libs);
        Assert.True(Ok(new CustomSection()));
        Assert.True(Ok(new CustomSection { Genres = new() { "animation" }, People = new() { "hayao miyazaki" }, Languages = new() { "JA" }, Countries = new() { "Japan" } }));
        Assert.False(Ok(new CustomSection { Genres = new() { "Horror" } }));
        Assert.False(Ok(new CustomSection { ExcludeGenres = new() { "fantasy" } }));
        Assert.True(Ok(new CustomSection { YearMin = 1990, YearMax = 2001, MinRating = 7.5 }));
        Assert.False(Ok(new CustomSection { YearMin = 2002 }));
        Assert.False(Ok(new CustomSection { MinRating = 8 }));
        Assert.True(Ok(new CustomSection { Libraries = new() { "lib-anime" } }));
        Assert.False(Ok(new CustomSection { Libraries = new() { "lib-films" } }));
        Assert.False(new CustomSection { Libraries = new() { "lib-anime" } }.Sanitized().Accepts(t, null), "hors bibliothèque : jamais dans une bibliothèque");
        Assert.False(Ok(new CustomSection { Studios = new() { "Pixar" } }));
        Assert.True(Ok(new CustomSection { Tags = new() { "Witch" } }));
        // valeur inconnue : ne passe pas un filtre qui la demande
        var bare = new Title { Id = "y", Kind = TitleKind.Movie };
        Assert.False(new CustomSection { YearMin = 1990 }.Sanitized().Accepts(bare, libs));
        Assert.False(new CustomSection { Languages = new() { "fr" } }.Sanitized().Accepts(bare, libs));
    }

    private static (HomeRows.Result R, List<string> Ordered, Context Ctx) Run(RowOptions o)
    {
        var (ctx, vec, cands, sc) = HomeRowsTests.Setup();
        var ordered = cands.OrderByDescending(c => sc[c]).ThenBy(c => c, StringComparer.Ordinal).ToList();
        return (HomeRows.Allocate(ctx, vec, "u", ordered.Take(30).ToList(), ordered, sc, o), ordered, ctx);
    }

    [Fact]
    public void ACustomSectionTakesItsTitlesBeforeTheContinuationAndNeverRepeatsOne()
    {
        var titles = HomeRowsTests.Setup().Ctx.Ds.Titles;
        var spec = new SectionSpec { Id = "Perso1", Accept = id => titles[id].Genres.Contains("Animation") };
        var o = new RowOptions { Size = 10, Movies = true, Series = true, Kinds = { [HomeRows.Suite] = KindFilter.Both }, Custom = { spec } };
        var (r, ordered, ctx) = Run(o);
        var mine = r.Rows["Perso1"];
        Assert.NotEmpty(mine);
        Assert.All(mine, id => Assert.Contains("Animation", ctx.Ds.Titles[id].Genres));
        Assert.Empty(mine.Intersect(r.Rows[HomeRows.PourToi]));
        Assert.Empty(mine.Intersect(r.Rows[HomeRows.Suite]));
        // dans l'ordre du goût, parmi ce que « Pour toi » a laissé
        Assert.Equal(ordered.Where(id => ctx.Ds.Titles[id].Genres.Contains("Animation") && !r.Rows[HomeRows.PourToi].Contains(id)).Take(mine.Count), mine);
    }

    [Fact]
    public void TheOrderOfPriorityDecidesWhoTakesATitleFirst()
    {
        var titles = HomeRowsTests.Setup().Ctx.Ds.Titles;
        var spec = new SectionSpec { Id = "Perso1" };
        var o = new RowOptions { Size = 10, Custom = { spec }, Order = new List<string> { "Perso1", HomeRows.PourToi } };
        var (r, ordered, _) = Run(o);
        Assert.Equal(ordered.First(), r.Rows["Perso1"].First());     // en premier : la tête du classement
        Assert.DoesNotContain(r.Rows["Perso1"].First(), r.Rows[HomeRows.PourToi]);
    }

    [Fact]
    public void SourcesOrdersSizeAndSplitWork()
    {
        var (ctx0, _, _, _) = HomeRowsTests.Setup();
        var t = ctx0.Ds.Titles;
        // nouveautés : arrivés depuis 30 jours, les plus récents d'abord ; taille propre
        var news = new SectionSpec { Id = "Perso1", Source = SectionSource.New, NewDays = 30, OrderBy = SectionOrderBy.Added, Size = 6 };
        // séparée en films et séries
        var split = new SectionSpec { Id = "Perso2", OrderBy = SectionOrderBy.Random, Seed = "u|jour" };
        var o = new RowOptions { Size = 10, Custom = { news, split }, Kinds = { ["Perso2"] = KindFilter.Split } };
        var (r, _, ctx) = Run(o);
        Assert.InRange(r.Rows["Perso1"].Count, 1, 6 + HomeRows.Spare);
        Assert.All(r.Rows["Perso1"], id => Assert.True(t[id].Added >= ctx.Now - (30 * Core.Day)));
        Assert.All(r.Rows["Perso2Films"], id => Assert.Equal(TitleKind.Movie, t[id].Kind));
        Assert.All(r.Rows["Perso2Series"], id => Assert.Equal(TitleKind.Series, t[id].Kind));
        Assert.False(r.Rows.ContainsKey("Perso2"));
        // hasard du jour : le même pour la même graine, un autre un autre jour
        Assert.Equal(r.Rows["Perso2Films"], Run(o).R.Rows["Perso2Films"]);
        var other = new RowOptions { Size = 10, Custom = { news, new SectionSpec { Id = "Perso2", OrderBy = SectionOrderBy.Random, Seed = "u|demain" } }, Kinds = { ["Perso2"] = KindFilter.Split } };
        Assert.NotEqual(r.Rows["Perso2Films"], Run(other).R.Rows["Perso2Films"]);
        // liste : ses titres seulement, dans son ordre
        var list = new SectionSpec { Id = "Perso3", Source = SectionSource.List, List = new[] { "205", "110", "nope", "039" } };
        var lr = Run(new RowOptions { Size = 10, Custom = { list }, Shown = new HashSet<string> { "Perso3" } }).R;
        Assert.Equal(new[] { "205", "110", "039" }, lr.Rows["Perso3"]);
        // pas montrée au compte (HSS) : pas calculée
        Assert.False(Run(new RowOptions { Size = 10, Custom = { list }, Shown = new HashSet<string> { HomeRows.PourToi } }).R.Rows.ContainsKey("Perso3"));
    }
}

/// <summary>Sections personnalisées côté plugin : configuration enregistrée, déclaration à HSS, rangées, usages.</summary>
public class CustomSectionConfigTests
{
    private static Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration Cfg() => new()
    {
        SeerrEnabled = true,
        CustomSections = new()
        {
            new CustomSection { Id = "Perso1", Title = "Anime", Genres = new() { "Animation" }, Kind = KindFilter.Split, Size = 12 },
            new CustomSection { Id = "Perso2", Title = "Tendances anime", Source = SectionSource.List, List = HomeRows.Tendances, Enabled = false },
        },
        NextCustomId = 3,
    };

    [Fact]
    public void CustomSectionsSurviveTheSavedConfigurationAndBrokenEntriesAreRepaired()
    {
        var c = Cfg();
        c.CustomSections.Add(new CustomSection { Id = "Perso1", Title = "doublon" });
        c.CustomSections.Add(new CustomSection { Id = "Tendances", Title = "usurpe une rangée préréglée" });
        c.CustomSections.Add(new CustomSection { Id = "Perso9", Title = "plus grand" });
        c.NextCustomId = 2;
        Assert.True(c.RepairCustoms());
        Assert.Equal(new[] { "Perso1", "Perso2", "Perso9" }, c.CustomSections.Select(x => x.Id));
        Assert.Equal("Anime", c.Custom("Perso1")!.Title);
        Assert.Equal(10, c.NextCustomId);   // jamais réutilisé
        Assert.False(c.RepairCustoms());
        // configuration enregistrée (XML) puis relue : identique
        var xs = new System.Xml.Serialization.XmlSerializer(typeof(Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration));
        using var w = new System.IO.StringWriter();
        xs.Serialize(w, c);
        using var r = new System.IO.StringReader(w.ToString());
        var back = (Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration)xs.Deserialize(r)!;
        Assert.Equal(new[] { "Perso1", "Perso2", "Perso9" }, back.CustomSections.Select(x => x.Id));
        Assert.Equal(new[] { "Animation" }, back.Custom("Perso1")!.Genres);
        Assert.Equal(KindFilter.Split, back.KindOf("Perso1"));
        Assert.Equal(10, back.NextCustomId);
        // une configuration d'avant 1.4.0 n'a ni sections ni ordre : l'ordre d'avant
        var old = new Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration();
        Assert.Empty(old.Customs());
        Assert.Equal(HomeRows.KindRows, old.Order());
        Assert.False(old.RepairCustoms());
    }

    [Fact]
    public void ACustomSectionIsARowLikeTheOthers()
    {
        var c = Cfg();
        Assert.Equal(new[] { "Perso1Films", "Perso1Series" }, Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.Sections(c, "fr").Select(x => x.Row).Where(x => x.StartsWith("Perso", StringComparison.Ordinal)));
        Assert.Equal("Anime : films", Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.DisplayTitle(c, "Perso1Films", null, "fr"));
        Assert.Equal("My selection", Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.DisplayTitle(new Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration { CustomSections = { new CustomSection { Id = "Perso4" } } }, "Perso4", null, "en"));
        Assert.True(c.RowOn("Perso1Series"));
        Assert.False(c.RowOn("Perso2"));
        Assert.Equal(12, c.RowSizeOf("Perso1Films"));
        Assert.Equal(c.RowSize, c.RowSizeOf("Perso2"));
        Assert.Equal(RowSource.Local, c.SourceOf("Perso1"));
        // sans Seerr, une section tirée d'une liste du moment n'est pas déclarée
        c.CustomSections[1].Enabled = true;
        Assert.Contains("Perso2", Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.Sections(c, "fr").Select(x => x.Row));
        c.SeerrEnabled = false;
        Assert.DoesNotContain("Perso2", Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.Sections(c, "fr").Select(x => x.Row));
    }

    [Fact]
    public void RowOptionsCarryTheOrderAndTheSortsOfCustomSectionsAndUsagesCanReadThem()
    {
        var c = Cfg();
        c.SectionOrder = new() { "Perso1", HomeRows.PourToi };
        var o = Jellyfin.Plugin.RecoPlus.Service.RecoService.RowOptionsOf(c, null);
        Assert.Equal("Perso1", o.Order![0]);
        Assert.Equal(KindFilter.Split, o.KindSetting("Perso1"));
        Assert.True(Jellyfin.Plugin.RecoPlus.Service.RecoService.RowShown(o, "Perso1"));
        Assert.False(Jellyfin.Plugin.RecoPlus.Service.RecoService.RowShown(o, "Perso2"), "coupée");
        // usage : une section personnalisée (même coupée sur l'accueil) ; supprimée : le défaut
        c.SuggestionsSection = "Perso2";
        Assert.Equal("Perso2", c.SuggestionsFeed());
        Assert.Contains("Perso2", Jellyfin.Plugin.RecoPlus.Service.RecoService.FeedSections(c));
        Assert.True(Jellyfin.Plugin.RecoPlus.Service.RecoService.RowShown(Jellyfin.Plugin.RecoPlus.Service.RecoService.FeedOptions(c, "Perso2"), "Perso2"));
        c.SuggestionsSection = "Perso7";
        Assert.Equal(HomeRows.PourToi, c.SuggestionsFeed());
    }
}

public class CustomSectionExternalTests
{
    [Fact]
    public void AMixedCustomSectionMakesExternalTitlesPlaced()
    {
        var c = new Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration
        {
            SourcePourToi = RowSource.Local, SourceTendances = RowSource.Local, SourcePopulaires = RowSource.Local, SourceSorties = RowSource.Local,
            SourceAVenir = RowSource.Local, SourceNouveautes = RowSource.Local, SourceParceQue = RowSource.Local, SourceFilms = RowSource.Local,
        };
        Assert.False(c.AnyExternalRow());
        c.CustomSections.Add(new CustomSection { Id = "Perso1", Content = RowSource.Mix });
        Assert.True(c.AnyExternalRow());
        c.CustomSections[0].Enabled = false;
        Assert.False(c.AnyExternalRow());
    }
}
