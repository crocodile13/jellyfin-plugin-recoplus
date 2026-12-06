using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Configuration;
using Jellyfin.Plugin.RecoPlus.Integration;
using Jellyfin.Plugin.RecoPlus.Service;
using RecoPlus.Engine;
using Xunit;
using static RecoPlus.Tests.ConfigXml;

namespace RecoPlus.Tests;

/// <summary>
/// Passage aux sections (1.5.0) : une configuration de 1.4.0 devient des sections sans rien perdre, avec les identifiants
/// d'avant ; l'accueil calculé est le même qu'avec la répartition de 1.4.0.
/// </summary>
public class SectionMigrationTests
{
    /// <summary>Configuration écrite par Reco+ 1.4.0 dans un vrai Jellyfin (test d'intégration « upgrade », réglages retouchés).</summary>
    private static string Xml140 => File.ReadAllText(Path.Join(AppContext.BaseDirectory, "config-1.4.0.xml"));

    [Fact]
    public void ARealConfigurationOf140BecomesTheDefaultSectionsWithItsValuesAndIds()
    {
        var c = Read(Xml140);
        Assert.Equal(0, c.SectionsVersion);
        Assert.True(c.MigrateSections());
        Assert.False(c.MigrateSections(), "une seule fois");
        Assert.Equal(HomeRows.PresetIds.Where(id => id != HomeRows.Meilleurs), c.Sections().Select(s => s.Id));
        // ce que l'administrateur avait réglé (titres, sortes, jours, taille des rangées) est dans les sections
        Assert.Equal("Rien que pour toi", c.Section(HomeRows.PourToi)!.Title);
        Assert.True(c.Section(HomeRows.PourToi)!.Pins);
        var news = c.Section(HomeRows.Nouveautes)!;
        Assert.Equal(("Arrivées récentes", KindFilter.Split, "Films arrivés", 45, 25, 4), (news.Title, news.Kind, news.TitleMovies, news.NewDays, news.NewTopPercent, news.MinTitles));
        Assert.Equal(14, c.RowSize);
        Assert.Equal(KindFilter.Split, c.KindOf(HomeRows.Suite));
        // listes du moment : leurs réglages, et les votes des séries désormais visibles (le quart d'avant)
        var t = c.Section(HomeRows.Tendances)!;
        Assert.Equal((40, 0.6, 0.3, 300, 75, 6.0, 0.3, false), (t.ListCount, t.TasteShare, t.Rotation, t.MinVotesMovies, t.MinVotesSeries, t.MinTmdbRating, t.TasteFloor, t.LibraryThresholds));
        var so = c.Section(HomeRows.Sorties)!;
        Assert.Equal((60, 100, 25, 10.0, true), (so.ReleasedDays, so.MinVotesMovies, so.MinVotesSeries, so.MinPopularity, so.LibraryThresholds));
        Assert.Equal(RowSource.Seerr, c.Section(HomeRows.AVenir)!.Content);
        // trois sections ancrées : « Parce que tu as aimé … » 1 à 3
        Assert.All(new[] { "ParceQue1", "ParceQue2", "ParceQue3" }, id => Assert.True(c.Section(id)!.Anchored && c.Section(id)!.MinTitles == HomeRows.MinBecause && Math.Abs(c.Section(id)!.SimilarityShare - 0.7) < 1e-12));
        // usages et demandes arrivées
        Assert.Equal((HomeRows.PourToi, HomeRows.ParceQue), (c.SuggestionsFeed(), c.MovieRecsFeed()));
        Assert.True(c.HomeArrivedFirst && c.SuggestionsArrivedFirst && c.MovieRecsArrivedFirst);
        // les rangées déclarées avant comptent comme déjà proposées au tableau de Home Screen Sections : rien n'y est ajouté
        Assert.Equal(HomeRows.PresetIds.OrderBy(x => x, StringComparer.Ordinal), c.SectionsOffered.OrderBy(x => x, StringComparer.Ordinal));
        // 1.7.0 : « Les mieux notés de tous les temps » ajoutée coupée après « Les plus populaires » (l'accueil ne change pas),
        // et pas comptée comme proposée à Home Screen Sections (allumée, elle y entre comme une section nouvelle) ; une fois
        Assert.True(c.AddNewPresets(fresh: false));
        Assert.False(c.AddNewPresets(fresh: false));
        Assert.Equal(HomeRows.PresetIds, c.Sections().Select(s => s.Id));
        Assert.False(c.Section(HomeRows.Meilleurs)!.Enabled);
        Assert.DoesNotContain(HomeRows.Meilleurs, c.SectionsOffered);
        // plus rien de l'ancienne forme n'est écrit ; relue, la configuration garde ses sections
        var xml = Write(c);
        foreach (var old in new[] { "<ShowPourToi", "<KindNouveautes", "<RowNewTitle", "<HssSectionTitle", "<TrendingMinVotes", "<CustomSections", "<SectionOrder", "<ExtendedMixMode", "<RequestArrivedWhere" })
        {
            Assert.DoesNotContain(old, xml, StringComparison.Ordinal);
        }

        var back = Read(xml);
        Assert.False(back.MigrateSections());
        Assert.Equal("Arrivées récentes", back.Section(HomeRows.Nouveautes)!.Title);
    }

    [Fact]
    public void CustomSectionsOrderAndSharedSettingsOf140AreKept()
    {
        // la même configuration, avec une section personnalisée telle que 1.4.0 l'écrit, placée en tête de l'ordre
        var xml = Xml140.Replace("<CustomSections />", "<CustomSections><CustomSection><Id>Perso4</Id><Enabled>true</Enabled><Title>Anime</Title><Source>List</Source>"
                + "<List>Populaires</List><NewDays>30</NewDays><Kind>Split</Kind><TitleMovies /><TitleSeries /><Content>Mix</Content><OrderBy>Taste</OrderBy><Size>12</Size>"
                + "<Genres><string>Animation</string></Genres><ExcludeGenres /><People /><Studios /><Tags /><Countries /><Languages /><Libraries /><YearMin>0</YearMin>"
                + "<YearMax>0</YearMax><MinRating>0</MinRating></CustomSection></CustomSections>", StringComparison.Ordinal)
            .Replace("<SectionOrder />", "<SectionOrder><string>Perso4</string><string>PourToi</string></SectionOrder>", StringComparison.Ordinal)
            .Replace("<CustomsOffered />", "<CustomsOffered><string>Perso4</string></CustomsOffered>", StringComparison.Ordinal)
            .Replace("<NextCustomId>1</NextCustomId>", "<NextCustomId>5</NextCustomId>", StringComparison.Ordinal)
            .Replace("<ExtendedMixEvery>3</ExtendedMixEvery>", "<ExtendedMixEvery>4</ExtendedMixEvery>", StringComparison.Ordinal)
            .Replace("<RowRepeatPercent>0</RowRepeatPercent>", "<RowRepeatPercent>25</RowRepeatPercent>", StringComparison.Ordinal)
            .Replace("<RequestArrivedWhere>Both</RequestArrivedWhere>", "<RequestArrivedWhere>Banner</RequestArrivedWhere>", StringComparison.Ordinal);
        var c = Read(xml);
        c.SeerrEnabled = true;
        Assert.True(c.RepairSections());
        Assert.Equal(new[] { "Perso4", "PourToi" }, c.Sections().Take(2).Select(s => s.Id));
        var p = c.Section("Perso4")!;
        Assert.Equal(("Anime", SectionSource.List, HomeRows.Populaires, KindFilter.Split, 12, "Animation"), (p.Title, p.Source, p.List, p.Kind, p.Size, p.Genres.Single()));
        // la liste qu'elle lisait, avec les réglages de cette liste ; le mélange et les reprises d'avant, communs à toutes
        Assert.Equal((1000, 250, 6.5, 0.6), (p.MinVotesMovies, p.MinVotesSeries, p.MinTmdbRating, p.Rotation));
        Assert.All(c.Sections(), s => Assert.Equal((4, 25), (s.MixEvery, s.RepeatPercent)));
        Assert.Equal(5, c.NextCustomId);
        Assert.Contains("Perso4", c.SectionsOffered);
        Assert.Equal((false, true), (c.HomeArrivedFirst, c.SuggestionsArrivedFirst));
        Assert.Equal(new[] { "Perso4Films", "Perso4Series" }, HomeScreenSectionsIntegration.Sections(c, "fr").Select(x => x.Row).Take(2));
    }

    [Fact]
    public void TopOfListCompositionOf140MovesIntoEveryRankingSection()
    {
        // la vraie configuration de 1.4.0, avec une composition du haut de liste (onglet Listes, commune avant 1.5.0)
        var xml = Xml140.Replace("<RandomPercent>0</RandomPercent>", "<RandomPercent>10</RandomPercent>", StringComparison.Ordinal)
            .Replace("<MinSeries>0</MinSeries>", "<MinSeries>4</MinSeries>", StringComparison.Ordinal);
        var c = Read(xml);
        var old = c.Lists.Sanitized(c.RowSize);
        Assert.Equal((14, 10.0, 4), (old.Window, old.RandomPercent, old.MinSeries));
        Assert.True(c.MigrateSections());
        // chaque section du classement la reçoit ; haut de liste automatique (la taille de la section, 14 comme avant)
        foreach (var s in c.Sections())
        {
            var want = s.Source == SectionSource.Ranking ? (0, 10.0, 0, 4) : (0, 0.0, 0, 0);
            Assert.Equal(want, (s.TopWindow, s.TopRandomPercent, s.TopMinMovies, s.TopMinSeries));
        }

        // la liste présentée a exactement la composition d'avant ; « Pour toi » la lit toujours telle quelle
        Assert.True(HomeSection.SameTop(old, c.MainTop()));
        Assert.True(c.ReadsRankedList(HomeRows.PourToi));
        Assert.All(c.Sections().Where(s => s.ComposesTop), s => Assert.True(HomeSection.SameTop(old, s.Top(c.RowSize))));
        // plus écrite à l'ancienne place ; relue, rien ne change (les filtres restent communs)
        var written = Write(c);
        Assert.DoesNotContain("<RandomPercent>", written, StringComparison.Ordinal);
        Assert.DoesNotContain("<MinSeries>", written, StringComparison.Ordinal);
        Assert.Contains("<TopRandomPercent>10</TopRandomPercent>", written, StringComparison.Ordinal);
        var back = Read(written);
        Assert.Equal((0.0, 0), (back.Lists.RandomPercent, back.Lists.MinSeries));
        Assert.True(HomeSection.SameTop(old, back.MainTop()));
    }

    [Fact]
    public void AnExplicitTopOfListOf140StaysExplicitWhereItDiffersFromTheSectionSize()
    {
        var xml = Xml140.Replace("<Window>0</Window>", "<Window>30</Window>", StringComparison.Ordinal)
            .Replace("<MinMovies>0</MinMovies>", "<MinMovies>5</MinMovies>", StringComparison.Ordinal);
        var c = Read(xml);
        var old = c.Lists.Sanitized(c.RowSize);
        Assert.True(c.MigrateSections());
        Assert.Equal((30, 5), (c.Section(HomeRows.PourToi)!.TopWindow, c.Section(HomeRows.Suite)!.TopMinMovies));
        Assert.True(HomeSection.SameTop(old, c.MainTop()));
    }

    [Fact]
    public void EachRankingSectionHasItsOwnTopOfList()
    {
        var c = new PluginConfiguration();
        var secs = c.Sections();
        // par défaut : aucune composition, la liste présentée est le classement
        Assert.All(secs.Where(s => s.ComposesTop), s => Assert.Equal((0.0, 0, 0), (s.Top(c.RowSize).RandomPercent, s.Top(c.RowSize).MinMovies, s.Top(c.RowSize).MinSeries)));
        // haut de liste automatique = la taille de la section
        var p = secs.First(s => s.Id == HomeRows.PourToi);
        p.Size = 12;
        Assert.Equal(12, p.Top(c.RowSize).Window);
        // une section du classement avec sa propre composition : l'usage qui la lit ne prend plus la liste présentée
        var mine = HomeSection.Preset(HomeRows.PourToi).Copy();
        (mine.Id, mine.TopRandomPercent) = ("Perso1", 20);
        c.HomeSections = secs.Append(mine).ToList();
        Assert.True(c.ReadsRankedList(HomeRows.PourToi));
        Assert.False(c.ReadsRankedList("Perso1"));
        // la composition principale suit la première section active qu'elle concerne
        c.HomeSections.First(s => s.Id == HomeRows.PourToi).Enabled = false;
        c.HomeSections.First(s => s.Id == HomeRows.Suite).Enabled = false;
        Assert.Equal(20.0, c.MainTop().RandomPercent);
        // ancrée ou rangée dans un autre ordre : la composition n'a pas d'effet
        Assert.False(c.Sections().First(s => s.Id == "ParceQue1").ComposesTop);
        mine.OrderBy = SectionOrderBy.Rating;
        Assert.False(mine.ComposesTop);
    }

    [Fact]
    public void ANewInstallGetsTheDefaultSections()
    {
        var c = new PluginConfiguration();
        Assert.Equal(HomeRows.PresetIds.Where(id => id != HomeRows.Meilleurs), c.Sections().Select(s => s.Id));
        Assert.Equal(1, c.SectionsVersion);
        // nouvelle installation : les sections par défaut ajoutées depuis 1.5.0 sont actives
        Assert.True(c.AddNewPresets(fresh: true));
        Assert.Equal(HomeRows.PresetIds, c.Sections().Select(s => s.Id));
        Assert.True(c.Section(HomeRows.Meilleurs)!.Enabled);
        // supprimée ensuite, elle ne revient pas
        c.HomeSections.RemoveAll(s => s.Id == HomeRows.Meilleurs);
        Assert.False(c.AddNewPresets(fresh: true));
        Assert.DoesNotContain(c.Sections(), s => s.Id == HomeRows.Meilleurs);
        c.HomeSections = HomeSection.Presets();   // chaque section par défaut a les valeurs de son modèle
        Assert.All(c.Sections(), s => Assert.Equal(System.Text.Json.JsonSerializer.Serialize(HomeSection.Preset(s.Id).Sanitized()), System.Text.Json.JsonSerializer.Serialize(s)));
    }

    /// <summary>Options de 1.4.0 qu'aurait calculées l'ancienne version pour cette configuration (sa fonction RowOptionsOf).</summary>
    private static LegacyRowOptions Legacy140(PluginConfiguration old, HashSet<string>? shown)
    {
        bool On(string b, KindFilter k) => shown is null || shown.Contains(b) || HomeRows.Expand(b, k).Any(shown.Contains);
        var kinds = new Dictionary<string, KindFilter>(StringComparer.Ordinal)
        {
            [HomeRows.PourToi] = old.KindPourToi ?? KindFilter.Both, [HomeRows.Tendances] = old.KindTendances ?? KindFilter.Both, [HomeRows.Populaires] = old.KindPopulaires ?? KindFilter.Both,
            [HomeRows.Sorties] = old.KindSorties ?? KindFilter.Both, [HomeRows.AVenir] = old.KindAVenir ?? KindFilter.Both, [HomeRows.Nouveautes] = old.KindNouveautes ?? KindFilter.Both,
            [HomeRows.ParceQue] = old.KindParceQue ?? KindFilter.Both, [HomeRows.Suite] = old.KindSuite ?? KindFilter.Split,
        };
        int because = Enumerable.Range(1, 3).Where(i => On(HomeRows.ParceQue + i, kinds[HomeRows.ParceQue])).DefaultIfEmpty(0).Max();
        return new LegacyRowOptions
        {
            Size = Math.Clamp(old.RowSize, 5, 60), Movies = On(HomeRows.Suite, kinds[HomeRows.Suite]), Series = On(HomeRows.Suite, kinds[HomeRows.Suite]),
            New = On(HomeRows.Nouveautes, kinds[HomeRows.Nouveautes]), NewDays = old.RowNewDays ?? 30, Because = because, Kinds = kinds, Shown = shown,
            RepeatShare = (old.RowRepeatPercent ?? 0) / 100.0, RepeatMax = old.RowRepeatMax,
        };
    }

    [Fact]
    public void TheMigratedSectionsMakeTheSameHomeAsTheRowsOf140()
    {
        var (ctx, vec, cands, sc) = HomeRowsTests.Setup();
        var ordered = cands.OrderByDescending(x => sc[x]).ThenBy(x => x, StringComparer.Ordinal).ToList();
        var pourToi = ordered.Take(30).ToList();
        foreach (var shown in new HashSet<string>?[] { null, new(StringComparer.Ordinal) { "PourToi", "NouveautesFilms", "ParceQue1", "Films" }, new(StringComparer.Ordinal) { "Series", "ParceQue1", "ParceQue2" } })
        {
            var old = Read(Xml140);
            var legacy = Legacy140(old, shown);
            var migrated = Read(Xml140);
            var o = RecoService.RowOptionsOf(migrated, shown);
            var before = HomeRows140.Allocate(ctx, vec, "u", pourToi, ordered, sc, legacy);
            var after = HomeRows.Allocate(ctx, vec, "u", pourToi, ordered, sc, o);
            Same(before, after);
        }
    }

    private static void Same(HomeRows.Result a, HomeRows.Result b)
    {
        // l'ancienne répartition crée aussi les rangées vides des formes non montrées d'une liste absente : seules comptent
        // les rangées avec des titres et les titres aimés
        static Dictionary<string, List<string>> Full(HomeRows.Result r) => r.Rows.Where(kv => kv.Value.Count > 0).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        Assert.Equal(Full(a).Keys.OrderBy(x => x, StringComparer.Ordinal), Full(b).Keys.OrderBy(x => x, StringComparer.Ordinal));
        foreach (var (k, v) in Full(a))
        {
            Assert.Equal(v, Full(b)[k]);
        }

        Assert.Equal(a.AnchorIds.OrderBy(x => x.Key, StringComparer.Ordinal), b.AnchorIds.OrderBy(x => x.Key, StringComparer.Ordinal));
    }

    [Fact]
    public void TheSectionAllocationEqualsThatOf140OnRandomHomes()
    {
        var (ctx, vec, cands, sc) = HomeRowsTests.Setup();
        var ordered = cands.OrderByDescending(x => sc[x]).ThenBy(x => x, StringComparer.Ordinal).ToList();
        var titles = ctx.Ds.Titles;
        var r = new Random(15);
        var kinds = new[] { KindFilter.Both, KindFilter.Movies, KindFilter.Series, KindFilter.Split };
        for (int round = 0; round < 300; round++)
        {
            var o = new LegacyRowOptions
            {
                Size = r.Next(5, 15), Movies = r.Next(4) > 0, Series = r.Next(4) > 0, New = r.Next(3) > 0, NewDays = r.Next(5, 200), Because = r.Next(0, 4),
                Saga = r.Next(4) > 0,
            };
            foreach (var b in SectionOrder.LegacyRows.Where(_ => r.Next(2) == 0))
            {
                o.Kinds[b] = kinds[r.Next(kinds.Length)];
            }

            foreach (var l in HomeRows.ListRows.Where(_ => r.Next(2) == 0))
            {
                o.Lists[l] = ordered.Where(_ => r.Next(4) == 0).Append("nope").OrderBy(_ => r.Next()).ToList();
            }

            // sections personnalisées sans filtre (un filtre change à dessein le remplaçant d'un volet de saga), sans reprise
            // de la suite du classement (une section du classement continue désormais « Pour toi »)
            bool repeats = r.Next(3) == 0;
            for (int i = 1; i <= r.Next(0, 3); i++)
            {
                var src = (SectionSource)r.Next(0, 3);
                if (repeats && src == SectionSource.Ranking)
                {
                    src = SectionSource.New;
                }

                o.Custom.Add(new SectionSpec
                {
                    Id = "Perso" + i, Source = src, NewDays = r.Next(5, 200), OrderBy = (SectionOrderBy)r.Next(0, 5), Seed = "graine" + round,
                    List = src == SectionSource.List ? ordered.Where(_ => r.Next(3) == 0).ToList() : Array.Empty<string>(), Size = repeats ? 0 : r.Next(0, 2) * r.Next(5, 12),
                });
                o.Kinds["Perso" + i] = kinds[r.Next(kinds.Length)];
            }

            if (repeats)
            {
                (o.RepeatShare, o.RepeatMax) = (r.NextDouble(), r.Next(1, 4));
            }

            o.Order = SectionOrder.LegacyRows.Concat(o.Custom.Select(c => c.Id)).OrderBy(_ => r.Next()).ToList();
            // ce que HSS montre : parfois tout, parfois une partie (une rangée « Parce que » masquée l'est avec les suivantes :
            // avant 1.5.0, une rangée masquée au-dessus d'une montrée prenait quand même son titre aimé)
            if (r.Next(3) > 0)
            {
                var all = o.ToNew().Sections.SelectMany(s => HomeRows.Expand(s.Id, s.Kind)).ToList();
                var shown = all.Where(_ => r.Next(3) > 0).ToHashSet(StringComparer.Ordinal);
                int firstHidden = Enumerable.Range(1, 3).FirstOrDefault(i => !HomeRows.Expand(HomeRows.ParceQue + i, o.KindSetting(HomeRows.ParceQue)).Any(shown.Contains));
                if (firstHidden > 0)
                {
                    shown.RemoveWhere(x => HomeRows.SectionOf(x).StartsWith(HomeRows.ParceQue, StringComparison.Ordinal) && int.Parse(HomeRows.SectionOf(x)[8..], System.Globalization.CultureInfo.InvariantCulture) > firstHidden);
                }

                o.Shown = shown;
                // avant 1.5.0, le nombre de rangées « Parce que » calculées suivait ce que HSS montrait (RowOptionsOf)
                o.Because = Enumerable.Range(1, o.Because).TakeWhile(i => HomeRows.Expand(HomeRows.ParceQue + i, o.KindSetting(HomeRows.ParceQue)).Any(shown.Contains)).Count();
            }

            var pourToi = ordered.Take(r.Next(5, 40)).ToList();
            Same(HomeRows140.Allocate(ctx, vec, "u", pourToi, ordered, sc, o), HomeRows.Allocate(ctx, vec, "u", pourToi, ordered, sc, o));
        }

        Assert.NotEmpty(titles);
    }
}
