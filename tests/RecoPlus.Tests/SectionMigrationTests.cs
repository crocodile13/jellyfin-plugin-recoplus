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
/// Passage aux sections (1.5.0) : une configuration de 1.4.0 devient des sections sans rien perdre, avec les identifiants
/// d'avant ; l'accueil calculé est le même qu'avec la répartition de 1.4.0.
/// </summary>
public class SectionMigrationTests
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

    /// <summary>Configuration écrite par Reco+ 1.4.0 dans un vrai Jellyfin (test d'intégration « upgrade », réglages retouchés).</summary>
    private static string Xml140 => File.ReadAllText(Path.Join(AppContext.BaseDirectory, "config-1.4.0.xml"));

    [Fact]
    public void ARealConfigurationOf140BecomesTheDefaultSectionsWithItsValuesAndIds()
    {
        var c = Read(Xml140);
        Assert.Equal(0, c.SectionsVersion);
        Assert.True(c.MigrateSections());
        Assert.False(c.MigrateSections(), "une seule fois");
        Assert.Equal(HomeRows.PresetIds, c.Sections().Select(s => s.Id));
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
        Assert.All(new[] { "ParceQue1", "ParceQue2", "ParceQue3" }, id => Assert.True(c.Section(id)!.Anchored && c.Section(id)!.MinTitles == HomeRows.MinBecause && c.Section(id)!.SimilarityShare == 0.7));
        // usages et demandes arrivées
        Assert.Equal((HomeRows.PourToi, HomeRows.ParceQue), (c.SuggestionsFeed(), c.MovieRecsFeed()));
        Assert.True(c.HomeArrivedFirst && c.SuggestionsArrivedFirst && c.MovieRecsArrivedFirst);
        // les rangées déclarées avant comptent comme déjà proposées au tableau de Home Screen Sections : rien n'y est ajouté
        Assert.Equal(HomeRows.PresetIds.OrderBy(x => x, StringComparer.Ordinal), c.SectionsOffered.OrderBy(x => x, StringComparer.Ordinal));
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
    public void ANewInstallGetsTheDefaultSections()
    {
        var c = new PluginConfiguration();
        Assert.Equal(HomeRows.PresetIds, c.Sections().Select(s => s.Id));
        Assert.Equal(1, c.SectionsVersion);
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
