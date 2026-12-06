using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>Listes TMDb du moment (tendances, populaires, à venir), rangées séparées films / séries.</summary>
public class TrendingTests
{
    private const double Now = 1_790_000_000;

    [Fact]
    public void ScoresDecreaseContinuouslyAndKeepTheStrongestPlace()
    {
        var s = Trending.Scores(new[] { "a", "b", "c", "d" }, new[] { "x", "c" });
        Assert.Equal(1.0, s["a"], 9);
        Assert.Equal(1.0, s["x"], 9);                       // chaque liste a son premier
        Assert.Equal(0.5, s["d"], 9);                       // 4e : 1/√4
        Assert.Equal(1 / Math.Sqrt(2), s["c"], 9);          // 3e d'une liste, 2e de l'autre : la plus forte place
        Assert.True(s["a"] > s["b"] && s["b"] > s["d"]);
    }

    [Fact]
    public void ScoresIgnoreRepeatsInAList()
    {
        var s = Trending.Scores(new[] { "a", "a", "b" });
        Assert.Equal(1 / Math.Sqrt(2), s["b"], 9);          // le doublon ne prend pas de place
    }

    [Fact]
    public void OrderGoesFromTmdbOrderToTasteContinuously()
    {
        var ids = new[] { "a", "b", "c" };
        var trend = Trending.Scores(ids);
        var taste = new Dictionary<string, double> { ["a"] = 0.1, ["b"] = 0.5, ["c"] = 0.9 };
        Assert.Equal(ids, Trending.Order(ids, trend, taste, 0));
        Assert.Equal(new[] { "c", "b", "a" }, Trending.Order(ids, trend, taste, 1));
        // goût absent = le plus bas ; part hors bornes ramenée à 0..1 ; NaN = ordre de TMDb
        Assert.Equal(new[] { "c", "a", "b" }, Trending.Order(ids, trend, new Dictionary<string, double> { ["b"] = 1, ["c"] = 2 }, 1));   // à égalité, la tendance
        Assert.Equal(new[] { "c", "b", "a" }, Trending.Order(ids, trend, taste, 7));
        Assert.Equal(ids, Trending.Order(ids, trend, taste, double.NaN));
    }

    [Fact]
    public void AllowsFollowsTheKind()
    {
        Assert.True(Trending.Allows(KindFilter.Both, TitleKind.Movie));
        Assert.True(Trending.Allows(KindFilter.Split, TitleKind.Series));
        Assert.False(Trending.Allows(KindFilter.Movies, TitleKind.Series));
        Assert.True(Trending.Allows(KindFilter.Series, TitleKind.Series));
    }

    [Fact]
    public void RowIdsSplitIntoBaseAndKind()
    {
        Assert.Equal(("Tendances", (KindFilter?)KindFilter.Movies), HomeRows.SplitOf("TendancesFilms"));
        Assert.Equal(("ParceQue2", (KindFilter?)KindFilter.Series), HomeRows.SplitOf("ParceQue2Series"));
        Assert.Equal(("Suite", (KindFilter?)KindFilter.Movies), HomeRows.SplitOf("Films"));        // moitiés de la suite du classement
        Assert.Equal(("Suite", (KindFilter?)KindFilter.Series), HomeRows.SplitOf("Series"));
        Assert.Equal(new[] { "Films", "Series" }, HomeRows.Expand("Suite", KindFilter.Split));        // identifiants historiques
        Assert.Equal(new[] { "Suite" }, HomeRows.Expand("Suite", KindFilter.Both));
        Assert.Equal(new[] { "Series" }, HomeRows.Expand("Suite", KindFilter.Series));
        Assert.Equal(KindFilter.Split, new LegacyRowOptions().KindSetting("Suite"));                       // séparée par défaut
        Assert.Equal(KindFilter.Both, new LegacyRowOptions().KindSetting("Tendances"));
        Assert.Equal<(string, KindFilter?)>(("PourToi", null), HomeRows.SplitOf("PourToi"));
        Assert.Equal("ParceQue", HomeRows.KindOfRow("ParceQue3Films"));
        Assert.Equal("AVenir", HomeRows.KindOfRow("AVenirSeries"));
        Assert.Equal(new[] { "NouveautesFilms", "NouveautesSeries" }, HomeRows.Expand("Nouveautes", KindFilter.Split));
        Assert.Equal(new[] { "Nouveautes" }, HomeRows.Expand("Nouveautes", KindFilter.Movies));

        var o = new LegacyRowOptions { Kinds = new() { ["ParceQue"] = KindFilter.Split, ["PourToi"] = KindFilter.Series } };
        Assert.Equal(KindFilter.Movies, o.KindOf("ParceQue1Films"));
        Assert.Equal(KindFilter.Both, o.KindOf("ParceQue1"));        // rangée réunie d'un ancien réglage : tout
        Assert.Equal(KindFilter.Series, o.KindOf("PourToi"));
        Assert.Equal(KindFilter.Both, o.KindOf("Tendances"));
    }

    [Fact]
    public void DefaultSectionsFollowTheAllocationOrderOfBeforeAndListSectionsNeedSeerr()
    {
        Assert.Equal(new[] { "PourToi", "Tendances", "Populaires", "Meilleurs", "Sorties", "AVenir", "Nouveautes", "ParceQue1", "ParceQue2", "ParceQue3", "Suite" }, HomeRows.PresetIds);
        var c = new Jellyfin.Plugin.RecoPlus.Configuration.PluginConfiguration();
        Assert.Equal(new[] { "PourToi", "Nouveautes", "ParceQue1", "ParceQue2", "ParceQue3", "Films", "Series" },
            Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.Sections(c, "fr").Select(x => x.Row));
        c.SeerrEnabled = true;
        Assert.Equal(11, Jellyfin.Plugin.RecoPlus.Integration.HomeScreenSectionsIntegration.Sections(c, "fr").Count);
    }

    [Fact]
    public void SplitLayoutReplacesInPlaceAndRespectsChoices()
    {
        const string P = "RecoPlus";
        var l = new List<string> { "A", P + "PourToi", "B" };
        Assert.True(SplitLayout.Apply(l, P, "PourToi", KindFilter.Split));
        Assert.Equal(new[] { "A", P + "PourToiFilms", P + "PourToiSeries", "B" }, l);

        // réunie : les deux moitiés laissent place à la rangée, à la place de la première
        Assert.True(SplitLayout.Apply(l, P, "PourToi", KindFilter.Both));
        Assert.Equal(new[] { "A", P + "PourToi", "B" }, l);

        // une seule moitié gardée par le compte : son choix
        var half = new List<string> { P + "TendancesSeries" };
        Assert.False(SplitLayout.Apply(half, P, "Tendances", KindFilter.Split));
        Assert.Equal(new[] { P + "TendancesSeries" }, half);

        // rangée absente : rien n'est ajouté
        var none = new List<string> { "A" };
        Assert.False(SplitLayout.Apply(none, P, "Tendances", KindFilter.Split));
        Assert.Equal(new[] { "A" }, none);

        // forme à jour et forme périmée ensemble : la périmée part
        var both = new List<string> { P + "Nouveautes", P + "NouveautesFilms" };
        Assert.True(SplitLayout.Apply(both, P, "Nouveautes", KindFilter.Split));
        Assert.Equal(new[] { P + "NouveautesFilms" }, both);

        // suite du classement : « Films » et « Series » réunies en « Suite » à la place de la première, et inversement
        var suite = new List<string> { "A", P + "Films", "B", P + "Series" };
        Assert.True(SplitLayout.Apply(suite, P, "Suite", KindFilter.Both));
        Assert.Equal(new[] { "A", P + "Suite", "B" }, suite);
        Assert.True(SplitLayout.Apply(suite, P, "Suite", KindFilter.Split));
        Assert.Equal(new[] { "A", P + "Films", P + "Series", "B" }, suite);
        Assert.False(SplitLayout.Apply(suite, P, "Suite", KindFilter.Split));

        // une autre rangée au nom proche n'est pas touchée
        var other = new List<string> { P + "ParceQue1", P + "ParceQue2" };
        Assert.True(SplitLayout.Apply(other, P, "ParceQue1", KindFilter.Split));
        Assert.Equal(new[] { P + "ParceQue1Films", P + "ParceQue1Series", P + "ParceQue2" }, other);
    }

    private static (Context Ctx, Dictionary<string, SparseVector> Vec, List<string> Ordered, Dictionary<string, double> Sc) Setup()
    {
        var titles = new Dictionary<string, Title>(StringComparer.Ordinal);
        for (int i = 0; i < 60; i++)
        {
            var id = $"t{i:00}";
            titles[id] = new Title
            {
                Id = id, Name = id, Kind = i % 2 == 0 ? TitleKind.Movie : TitleKind.Series,
                Genres = new[] { i < 30 ? "Drame" : "Comédie" }, Tags = new[] { $"k{i % 5}" }, Added = Now - (300 * Core.Day),
            };
        }

        Interaction L(string id) => new() { Title = id, Played = true, Completion = 1, Start = Now - (2 * Core.Day), Last = Now - Core.Day };
        var users = new Dictionary<string, Dictionary<string, Interaction>>(StringComparer.Ordinal)
        {
            ["u"] = new[] { L("t00"), L("t01") }.ToDictionary(x => x.Title, x => x, StringComparer.Ordinal),
        };
        var ds = new Dataset { Titles = titles, Users = users, Now = Now };
        var s = new EngineSettings();
        var ctx = new Context(ds, Now, users, s);
        var vec = Core.BuildVectors(titles, s);
        var cands = titles.Keys.Where(k => !users["u"].ContainsKey(k)).ToList();
        var sc = Recommender.Score(ctx, vec, "u", cands, s);
        return (ctx, vec, cands.OrderByDescending(c => sc[c]).ThenBy(c => c, StringComparer.Ordinal).ToList(), sc);
    }

    [Fact]
    public void ListRowsComeRightAfterTheMainRowAndSplitRowsKeepTheirKind()
    {
        var (ctx, vec, ordered, sc) = Setup();
        var trending = new[] { "t59", "t58", "t57", "t56", "t55", "t54", "t53", "t52", "t02", "t03" };
        var o = new LegacyRowOptions
        {
            Size = 5, Movies = true, Series = true,
            Lists = new() { ["Tendances"] = trending },
            Kinds = new() { ["Tendances"] = KindFilter.Split, ["PourToi"] = KindFilter.Movies },
        };
        var r = HomeRows.Allocate(ctx, vec, "u", ordered.Take(11).ToList(), ordered, sc, o);

        Assert.All(r.Rows["PourToi"], id => Assert.Equal(TitleKind.Movie, ctx.Ds.Titles[id].Kind));
        Assert.False(r.Rows.ContainsKey("Tendances"));
        Assert.All(r.Rows["TendancesFilms"], id => Assert.Equal(TitleKind.Movie, ctx.Ds.Titles[id].Kind));
        Assert.All(r.Rows["TendancesSeries"], id => Assert.Equal(TitleKind.Series, ctx.Ds.Titles[id].Kind));
        // ordre de la liste gardé, sans ce que « Pour toi » montre déjà
        var films = trending.Where(id => ctx.Ds.Titles[id].Kind == TitleKind.Movie && !r.Rows["PourToi"].Contains(id)).ToList();
        Assert.Equal(films, r.Rows["TendancesFilms"]);
        var all = r.Rows.Values.SelectMany(x => x).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
    }

    [Fact]
    public void AListRowWithoutLibraryTitlesStillGetsItsOutsideTitles()
    {
        // « À venir » : presque jamais dans la bibliothèque ; une tendance dont le compte a déjà vu les titres de la
        // bibliothèque : plus rien à lui montrer ; la rangée doit quand même recevoir ses titres hors bibliothèque
        var (ctx, vec, ordered, sc) = Setup();
        var asked = new List<(string Row, int Lib)>();
        var o = new LegacyRowOptions { Size = 5, Lists = new() { ["AVenir"] = new[] { "tmdb:movie:1", "tmdb:movie:2" }, ["Tendances"] = Array.Empty<string>() } };
        var r = HomeRows.Allocate(ctx, vec, "u", ordered.Take(5).ToList(), ordered, sc, o, (row, _, shown) =>
        {
            asked.Add((row, shown.Count));
            return -1;
        });
        Assert.Contains(("AVenir", 0), asked);
        Assert.Contains(("Tendances", 0), asked);
        Assert.Empty(r.Rows["AVenir"]);
    }

    [Fact]
    public void HiddenSplitHalvesAreNotFilledAndListTitlesOutsideCandidatesAreDropped()
    {
        var (ctx, vec, ordered, sc) = Setup();
        var o = new LegacyRowOptions
        {
            Size = 5,
            Lists = new() { ["Populaires"] = new[] { "t00", "t40", "t41", "t42", "tmdb:movie:9" } },
            Kinds = new() { ["Populaires"] = KindFilter.Split },
            Shown = new HashSet<string> { "PourToi", "PopulairesSeries" },
        };
        var r = HomeRows.Allocate(ctx, vec, "u", ordered.Take(5).ToList(), ordered, sc, o);
        Assert.False(r.Rows.ContainsKey("PopulairesFilms"));
        Assert.DoesNotContain("t00", r.Rows["PopulairesSeries"]);           // déjà vu : pas candidat
        Assert.DoesNotContain("tmdb:movie:9", r.Rows["PopulairesSeries"]);
    }

    [Fact]
    public void AdminTableReplacementCopiesTheStaleEntryAndOnlyWhenNeeded()
    {
        const string P = "RecoPlus";
        var (rm, add) = SplitLayout.Replace(new[] { "NextUp", P + "Tendances", P + "Films" }, P, "Tendances", KindFilter.Split);
        Assert.Equal(new[] { P + "Tendances" }, rm);
        Assert.Equal(new[] { (P + "TendancesFilms", P + "Tendances"), (P + "TendancesSeries", P + "Tendances") }, add);

        // déjà à jour, ou rangée absente du tableau : rien
        Assert.Empty(SplitLayout.Replace(new[] { P + "TendancesFilms", P + "TendancesSeries" }, P, "Tendances", KindFilter.Split).Remove);
        Assert.Empty(SplitLayout.Replace(new[] { "NextUp" }, P, "Tendances", KindFilter.Split).Remove);

        // une moitié déjà là : seule l'autre est créée, sur le modèle de la forme périmée
        var (rm2, add2) = SplitLayout.Replace(new[] { P + "Films", P + "Suite" }, P, "Suite", KindFilter.Split);
        Assert.Equal(new[] { P + "Suite" }, rm2);
        Assert.Equal(new[] { (P + "Series", P + "Suite") }, add2);

        // réunie : les deux moitiés laissent la place à une seule, copiée sur la première
        var (rm3, add3) = SplitLayout.Replace(new[] { P + "Films", P + "Series" }, P, "Suite", KindFilter.Both);
        Assert.Equal(new[] { P + "Films", P + "Series" }, rm3);
        Assert.Equal(new[] { (P + "Suite", P + "Films") }, add3);
    }

    [Fact]
    public void TheRestOfTheRankingIsSplitByDefaultMergedOrSingleKindOnRequest()
    {
        var (ctx, vec, ordered, sc) = Setup();
        LegacyRowOptions O(KindFilter? k) => new() { Size = 5, Movies = true, Series = true, Kinds = k is { } kk ? new() { ["Suite"] = kk } : new() };
        Dictionary<string, List<string>> Rows(KindFilter? k) => HomeRows.Allocate(ctx, vec, "u", ordered.Take(5).ToList(), ordered, sc, O(k)).Rows;

        var split = Rows(null);
        Assert.Equal(new[] { "Films", "Series" }, split.Keys.Where(k => k is "Films" or "Series" or "Suite").OrderBy(k => k, StringComparer.Ordinal));
        Assert.All(split["Films"], id => Assert.Equal(TitleKind.Movie, ctx.Ds.Titles[id].Kind));
        Assert.All(split["Series"], id => Assert.Equal(TitleKind.Series, ctx.Ds.Titles[id].Kind));

        var merged = Rows(KindFilter.Both);
        Assert.False(merged.ContainsKey("Films") || merged.ContainsKey("Series"));
        Assert.Contains(merged["Suite"], id => ctx.Ds.Titles[id].Kind == TitleKind.Movie);
        Assert.Contains(merged["Suite"], id => ctx.Ds.Titles[id].Kind == TitleKind.Series);

        var movies = Rows(KindFilter.Movies);
        Assert.True(movies.ContainsKey("Films") && !movies.ContainsKey("Series") && !movies.ContainsKey("Suite"));
    }

    [Fact]
    public void TrendingRaisesPopularityOnlyWhenPresent()
    {
        var (ctx, vec, ordered, _) = Setup();
        var s = new EngineSettings { WPopularity = 1, GateTop = 500 };
        var cands = ordered.ToList();
        var baseSc = Recommender.Score(ctx, vec, "u", cands, s);
        var ds2 = new Dataset
        {
            Titles = ctx.Ds.Titles, Users = ctx.Ds.Users, Now = Now,
            Trending = new Dictionary<string, double>(StringComparer.Ordinal) { ["t40"] = 1.0 },
        };
        var ctx2 = new Context(ds2, Now, ds2.Users, s);
        var trendSc = Recommender.Score(ctx2, vec, "u", cands, s);
        Assert.True(trendSc["t40"] > baseSc["t40"], "titre en tendance remonté");
        foreach (var id in cands.Where(id => id != "t40"))
        {
            Assert.Equal(baseSc[id], trendSc[id], 9);                       // les autres : exactement comme avant
        }

        var off = new EngineSettings { WPopularity = 1, GateTop = 500, TrendingShare = 0 };
        var ctx3 = new Context(ds2, Now, ds2.Users, off);
        Assert.Equal(Recommender.Score(ctx, vec, "u", cands, off)["t40"], Recommender.Score(ctx3, vec, "u", cands, off)["t40"], 9);
    }

    [Fact]
    public void ADeletedSectionLeavesNoEmptyPlaceInTheHomeScreenSectionsTable()
    {
        // « Nouveautés » (place 1) supprimée : les suivantes reculent, plus aucun écart après la place 0 (HSS 3.0 ne servait
        // alors plus aucune section)
        Assert.Equal(new[] { 0, 1, 2, 3 }, OfferedRows.CloseGaps(new[] { 0, 2, 3, 4 }, new[] { 1 }));
        // une place encore occupée (sections de même place, mélangées par HSS) : rien ne bouge
        Assert.Equal(new[] { 0, 1, 1, 2 }, OfferedRows.CloseGaps(new[] { 0, 1, 1, 2 }, new[] { 1 }));
        // plusieurs retraits ; les écarts voulus par l'administrateur ailleurs restent
        Assert.Equal(new[] { 0, 1, 4 }, OfferedRows.CloseGaps(new[] { 0, 3, 7 }, new[] { 1, 2, 5 }));
        Assert.Empty(OfferedRows.CloseGaps(Array.Empty<int>(), new[] { 0 }));
    }

    [Fact]
    public void RowsNeverOfferedToAnAccountWithItsOwnChoiceAreTickedOnceThenItsChoiceStays()
    {
        static OfferedRows.AdminRow R(string id, bool on = true, bool user = true) => new(id, on, user);
        var table = new[] { R("RecoPlusPourToi"), R("RecoPlusTendances"), R("RecoPlusPopulaires"), R("RecoPlusAVenir", on: false), R("RecoPlusFilms", user: false), R("ContinueWatching") };

        // première fois (rien de retenu) : les rangées Reco+ actives absentes de son choix sont cochées ; pas une rangée
        // inactive, ni une rangée imposée à tous (HSS décide), ni une section d'un autre plugin
        var (add, offered) = OfferedRows.Apply(new[] { "RecoPlusPourToi", "ContinueWatching" }, table, null, "RecoPlus");
        Assert.Equal(new[] { "RecoPlusTendances", "RecoPlusPopulaires" }, add);
        // proposées : les rangées actives du tableau (« Films », moitié de la suite du classement, compte pour « Suite »)
        Assert.Equal(new[] { "Populaires", "PourToi", "Suite", "Tendances" }, offered.OrderBy(x => x, StringComparer.Ordinal));

        // le compte décoche ensuite Populaires : elle n'est plus recochée
        (add, offered) = OfferedRows.Apply(new[] { "RecoPlusPourToi", "RecoPlusTendances" }, table, offered, "RecoPlus");
        Assert.Empty(add);

        // une rangée activée plus tard (À venir) est nouvelle pour lui : cochée, ses deux moitiés si elle est séparée
        var later = new[] { R("RecoPlusPourToi"), R("RecoPlusTendances"), R("RecoPlusPopulaires"), R("RecoPlusAVenirFilms"), R("RecoPlusAVenirSeries") };
        (add, _) = OfferedRows.Apply(new[] { "RecoPlusPourToi" }, later, offered, "RecoPlus");
        Assert.Equal(new[] { "RecoPlusAVenirFilms", "RecoPlusAVenirSeries" }, add);

        // une rangée déjà proposée qui devient séparée : ses moitiés ne sont pas cochées pour autant (c'est le rôle de la
        // mise à jour des rangées séparées, qui suit ce que le compte affichait)
        var split = new[] { R("RecoPlusPourToi"), R("RecoPlusPopulairesFilms"), R("RecoPlusPopulairesSeries") };
        (add, _) = OfferedRows.Apply(new[] { "RecoPlusPourToi" }, split, offered, "RecoPlus");
        Assert.Empty(add);
    }
}

public class DailyRotationTests
{
    private static readonly List<string> Ids = Enumerable.Range(0, 60).Select(i => "t" + i.ToString("D2", System.Globalization.CultureInfo.InvariantCulture)).ToList();

    private static List<string> Day(double rotation, string day)
        => Trending.Order(Ids, Trending.Scores(Ids), new Dictionary<string, double>(), 0, rotation, "u|" + day + "|Populaires");

    [Fact]
    public void ZeroKeepsTheFixedOrderAndTheSameDayGivesTheSameList()
    {
        Assert.Equal(Ids, Day(0, "2026-11-27"));
        Assert.Equal(Day(0.6, "2026-11-27"), Day(0.6, "2026-11-27"));
    }

    [Fact]
    public void TheListChangesFromDayToDayWhileTheTopStaysMoreFrequent()
    {
        int changed = 0, topShown = 0, bottomShown = 0;
        var prev = Day(0.6, "2026-01-00").Take(20).ToList();
        for (int d = 1; d <= 60; d++)
        {
            var top = Day(0.6, "2026-01-" + d.ToString("D2", System.Globalization.CultureInfo.InvariantCulture)).Take(20).ToList();
            changed += top.Except(prev).Count();
            topShown += top.Count(id => string.CompareOrdinal(id, "t10") < 0);
            bottomShown += top.Count(id => string.CompareOrdinal(id, "t50") >= 0);
            prev = top;
        }

        Assert.True(changed / 60.0 >= 4, "titres nouveaux par jour : " + (changed / 60.0));
        Assert.True(topShown > 2 * bottomShown && bottomShown > 0, $"haut {topShown}, fond {bottomShown}");
        // un renouvellement plus fort change plus
        int Changes(double r) => Enumerable.Range(1, 30).Sum(d => Day(r, "d" + d).Take(20).Except(Day(r, "d" + (d - 1)).Take(20)).Count());
        Assert.True(Changes(0.9) > Changes(0.2));
    }
}
