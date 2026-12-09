using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Data;
using Microsoft.Extensions.Logging.Abstractions;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>Home rows without duplicates, and showings recorded.</summary>
public class HomeRowsTests
{
    private const double Now = 1_790_000_000;

    internal static (Context Ctx, Dictionary<string, SparseVector> Vec, List<string> Cands, Dictionary<string, double> Sc) Setup()
    {
        var titles = new Dictionary<string, Title>(StringComparer.Ordinal);
        string[] genres = { "Horreur", "Comédie", "Animation" };
        for (int g = 0; g < genres.Length; g++)
        {
            for (int i = 0; i < 40; i++)
            {
                var id = $"{g}{i:00}";
                titles[id] = new Title
                {
                    Id = id,
                    Kind = i % 3 == 0 ? TitleKind.Series : TitleKind.Movie,
                    Name = $"T{id}",
                    Genres = new[] { genres[g] },
                    Tags = new[] { $"k{g}", $"t{g}{i % 4}" },
                    Added = Now - ((i < 5 ? 3 : 300) * Core.Day),
                };
            }
        }

        Interaction L(string id, double d) => new() { Title = id, Played = true, Completion = 1, Start = Now - ((d + 1) * Core.Day), Last = Now - (d * Core.Day) };
        var h = new[] { L("001", 1), L("002", 2), L("101", 3), L("102", 4), L("201", 5) }.ToDictionary(x => x.Title, x => x, StringComparer.Ordinal);
        var users = new Dictionary<string, Dictionary<string, Interaction>>(StringComparer.Ordinal) { ["u"] = h };
        var ds = new Dataset { Titles = titles, Users = users, Now = Now };
        ds.Collections["saga"] = new List<string> { "001", "002", "010" };
        ds.LinkCollections();
        var s = new EngineSettings();
        var ctx = new Context(ds, Now, users, s);
        var vec = Core.BuildVectors(titles, s);
        var cands = titles.Keys.Where(k => !h.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        return (ctx, vec, cands, Recommender.Score(ctx, vec, "u", cands, s));
    }

    [Fact]
    public void ForYouHiddenReservesNothingAndTheContinuationStartsAtTheTop()
    {
        var (ctx, vec, cands, sc) = Setup();
        var ordered = cands.OrderByDescending(c => sc[c]).ThenBy(c => c, StringComparer.Ordinal).ToList();
        var shown = new LegacyRowOptions { Size = 10, Movies = true, Series = true, Kinds = { [HomeRows.Suite] = KindFilter.Both } };
        var withRow = HomeRows.Allocate(ctx, vec, "u", ordered.Take(30).ToList(), ordered, sc, shown);
        Assert.Equal(ordered.Take(16), withRow.Rows[HomeRows.PourToi]);
        Assert.DoesNotContain(withRow.Rows[HomeRows.Suite], withRow.Rows[HomeRows.PourToi].Contains);

        // « For you » neither shown by HSS nor on: the rest starts at the account's first title (before 1.4.0, the first 16
        // stayed held and disappeared from the home screen)
        var hidden = new LegacyRowOptions { Size = 10, Movies = true, Series = true, Kinds = { [HomeRows.Suite] = KindFilter.Both }, Shown = new HashSet<string> { HomeRows.Suite } };
        var without = HomeRows.Allocate(ctx, vec, "u", ordered.Take(30).ToList(), ordered, sc, hidden);
        Assert.False(without.Rows.ContainsKey(HomeRows.PourToi));
        Assert.Equal(ordered.First(), without.Rows[HomeRows.Suite].First());
    }

    [Fact]
    public void RowsNeverRepeatATitleAndBecauseRowsUseDifferentAnchors()
    {
        var (ctx, vec, cands, sc) = Setup();
        var ordered = cands.OrderByDescending(c => sc[c]).ThenBy(c => c, StringComparer.Ordinal).ToList();
        var o = new LegacyRowOptions { Size = 10, Movies = true, Series = true, New = true, NewDays = 30, Because = 3 };
        var r = HomeRows.Allocate(ctx, vec, "u", ordered.Take(30).ToList(), ordered, sc, o);

        var all = r.Rows.Values.SelectMany(x => x).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());                       // no title in two rows
        Assert.Equal(ordered.Take(16), r.Rows[HomeRows.PourToi]);              // « For you » intact, reserves included
        Assert.All(r.Rows.Values, l => Assert.True(l.Count <= 16));
        Assert.All(r.Rows[HomeRows.Films], id => Assert.Equal(TitleKind.Movie, ctx.Ds.Titles[id].Kind));
        Assert.All(r.Rows[HomeRows.Series], id => Assert.Equal(TitleKind.Series, ctx.Ds.Titles[id].Kind));
        Assert.All(r.Rows[HomeRows.Nouveautes], id => Assert.True(ctx.Ds.Titles[id].Added >= Now - (30 * Core.Day)));
        // new titles: only among the first quarter of the taste ranking
        var bar = sc.Values.OrderByDescending(v => v).ElementAt((int)(HomeRows140.NewTopShare * sc.Count));
        Assert.All(r.Rows[HomeRows.Nouveautes], id => Assert.True(sc[id] >= bar));

        // three different liked titles, never two from the same saga (001 and 002 are in the same one)
        Assert.Equal(3, r.Anchors.Count);
        Assert.Equal(r.Anchors.Count, r.Anchors.Values.Distinct().Count());
        Assert.False(r.Anchors.ContainsValue("T001") && r.Anchors.ContainsValue("T002"));
        foreach (var (row, name) in r.Anchors)
        {
            var anchor = ctx.Ds.Titles.Values.Single(t => t.Name == name).Id;
            Assert.All(r.Rows[row], id => Assert.True(vec[anchor].Dot(vec[id]) >= HomeRows.MinSimilarity));
        }
    }

    [Fact]
    public void ATitleComesBackOnlyAmongTheBestOfAnotherRowNeverInTheRowAboveAndWithinTheLimit()
    {
        var (ctx, vec, cands, sc) = Setup();
        var ordered = cands.OrderByDescending(c => sc[c]).ThenBy(c => c, StringComparer.Ordinal).ToList();
        var o = new LegacyRowOptions { Size = 8, Movies = true, Series = true, New = true, NewDays = 30, Because = 3, RepeatShare = 0.25, RepeatMax = 2 };
        var r = HomeRows.Allocate(ctx, vec, "u", ordered.Take(14).ToList(), ordered, sc, o);

        var order = r.Rows.Where(e => e.Value.Count > 0).ToList();
        var count = order.SelectMany(e => e.Value).GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        Assert.Contains(count.Values, c => c > 1);                            // some repeats
        Assert.All(count.Values, c => Assert.True(c <= o.RepeatMax));          // at most RepeatMax rows per title
        int strong = (int)Math.Round(o.Size * o.RepeatShare, MidpointRounding.AwayFromZero);
        var before = new HashSet<string>();
        for (int i = 0; i < order.Count; i++)
        {
            var l = order[i].Value;
            Assert.Equal(l.Count, l.Distinct().Count());
            var rep = l.Where(before.Contains).ToList();
            Assert.True(rep.Count <= strong);                                  // only among the row's best
            Assert.All(rep, x => Assert.True(l.IndexOf(x) < o.Size));          // never in the reserves
            if (l.Count > rep.Count)
            {
                Assert.DoesNotContain(l[0], rep);                              // never as the first card
            }
            if (i > 0)
            {
                Assert.All(rep, x => Assert.DoesNotContain(x, order[i - 1].Value)); // never the row right above
            }

            before.UnionWith(l);
        }

        // the rest of the ranking never repeats « For you » (it is its continuation)
        Assert.All(new[] { HomeRows.Films, HomeRows.Series }, row => Assert.All(r.Rows[row], x => Assert.DoesNotContain(x, r.Rows[HomeRows.PourToi])));

        // without repeats: no title in two rows
        var strict = HomeRows.Allocate(ctx, vec, "u", ordered.Take(14).ToList(), ordered, sc, new LegacyRowOptions { Size = 8, Movies = true, Series = true, New = true, NewDays = 30, Because = 3, RepeatShare = 0.25, RepeatMax = 1 });
        var all = strict.Rows.Values.SelectMany(x => x).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
    }

    [Fact]
    public void RepeatsNeverOpenARowNorFollowEachOther()
    {
        var rep = new HashSet<string> { "a", "b", "c", "e" };
        Assert.Equal(new[] { "x", "a", "y", "b", "z", "c", "e" }, HomeRows.Interleave(new[] { "a", "b", "c", "x", "y", "e", "z" }, rep));
        Assert.Equal(new[] { "x", "a", "y" }, HomeRows.Interleave(new[] { "x", "a", "y" }, rep));       // already well placed
        Assert.Equal(new[] { "x", "y" }, HomeRows.Interleave(new[] { "x", "y" }, rep));
    }

    [Fact]
    public void ABecauseRowNeverContainsItsOwnAnchor()
    {
        var (ctx, vec, cands, sc) = Setup();
        // liked titles still offerable (rated without playing, option « offer what is marked »): they must never open the
        // « Because you liked » row whose starting title they are
        var withAnchors = cands.Concat(new[] { "001", "101", "201" }).ToList();
        var full = new Dictionary<string, double>(sc) { ["001"] = 9, ["101"] = 9, ["201"] = 9 };
        var ordered = withAnchors.OrderByDescending(c => full[c]).ThenBy(c => c, StringComparer.Ordinal).ToList();
        var pourToi = ordered.Where(c => !c.EndsWith("01", StringComparison.Ordinal)).Take(5).ToList();
        var r = HomeRows.Allocate(ctx, vec, "u", pourToi, ordered, full, new LegacyRowOptions { Size = 10, Because = 3 });
        Assert.NotEmpty(r.Anchors);
        foreach (var (row, name) in r.Anchors)
        {
            var anchor = ctx.Ds.Titles.Values.Single(t => t.Name == name).Id;
            Assert.DoesNotContain(anchor, r.Rows[row]);
        }
    }

    [Fact]
    public void FitRowKeepsTheRowSizeAndDropsWhatFallsOff()
    {
        // 5 library titles; outside the library after 0, 2, 2, 4 and not placed (5)
        var (after, kept) = HomeRows.FitRow(new[] { 0, 2, 2, 4, 5 }, 5);
        // row: E0 L0 L1 E1 E2 | L2 L3 E3 L4 cut → 3 outside the library, 2 library titles kept
        Assert.Equal(new[] { 0, 2, 2, 5, 5 }, after);
        Assert.Equal(2, kept);

        // nothing placed: the whole library
        var (a1, k1) = HomeRows.FitRow(new[] { 7, -1 }, 4);
        Assert.Equal(new[] { 4, -1 }, a1);
        Assert.Equal(4, k1);
        // all behind the first 2: 2 from the library, then the titles outside the library up to the size
        var (a2, k2) = HomeRows.FitRow(new[] { 2, 2, 2, 2 }, 4);
        Assert.Equal(new[] { 2, 2, 4, 4 }, a2);
        Assert.Equal(2, k2);
    }

    [Fact]
    public void PlaceRowSeerrOnlyFillsTheRowWithOutsideTitles()
    {
        var (after, kept) = HomeRows.PlaceRow(new double[] { 5, 4, 3 }, new double[] { 1, 1, 1, 1 }, RowSource.Seerr, new MixOptions(), null, 3);
        Assert.Equal(new[] { 0, 0, 0, 3 }, after);
        Assert.Equal(0, kept);
    }

    [Fact]
    public void PlaceRowLocalPlacesNothing()
    {
        var (after, kept) = HomeRows.PlaceRow(new double[] { 5, 4, 3 }, new double[] { 9 }, RowSource.Local, new MixOptions { Free = true }, null, 3);
        Assert.Equal(new[] { 3 }, after);
        Assert.Equal(3, kept);
    }

    [Fact]
    public void PlaceRowInterleaveKeepsTheRowSize()
    {
        // 6 cards, one in three outside the library: L L E L L E
        var (after, kept) = HomeRows.PlaceRow(new double[] { 9, 8, 7, 6, 5, 4 }, new double[] { 1, 1, 1 }, RowSource.Mix, new MixOptions { Every = 3 }, null, 6);
        Assert.Equal(new[] { 2, 4, 6 }, after);
        Assert.Equal(4, kept);
    }

    [Fact]
    public void PlaceRowFreeMixRanksTogetherAndKeepsTheSize()
    {
        // 9.5 ahead of everything; 6.5 after 3 titles; 1 behind the whole row → not shown
        var (after, kept) = HomeRows.PlaceRow(new double[] { 9, 8, 7, 6, 5 }, new double[] { 9.5, 6.5, 1 }, RowSource.Mix, new MixOptions { Free = true }, null, 5);
        Assert.Equal(new[] { 0, 3, 5 }, after);
        Assert.Equal(3, kept);
        // discovery places: the third is forced in
        var (a2, k2) = HomeRows.PlaceRow(new double[] { 9, 8, 7, 6, 5, 4, 3, 2 }, new double[] { 9.5, 6.5, 1 }, RowSource.Mix, new MixOptions { Free = true, Discovery = 1 }, new[] { 2 }, 8);
        Assert.Equal(new[] { 0, 3, 4 }, a2);
        Assert.Equal(5, k2);
    }

    [Fact]
    public void AllocateFreesTheTitlesPushedOutOfARow()
    {
        var (ctx, vec, cands, sc) = Setup();
        var ordered = cands.OrderByDescending(c => sc[c]).ThenBy(c => c, StringComparer.Ordinal).ToList();
        var o = new LegacyRowOptions { Size = 5, Movies = true, Series = true };
        var plain = HomeRows.Allocate(ctx, vec, "u", ordered.Take(5).ToList(), ordered, sc, o);
        // « For you » keeps only its first 2 titles: the next 3 become free again for the following rows
        var res = HomeRows.Allocate(ctx, vec, "u", ordered.Take(5).ToList(), ordered, sc, o, (row, anchor, shown) => row == HomeRows.PourToi ? 2 : -1);
        Assert.Equal(ordered.Take(2), res.Rows[HomeRows.PourToi].Take(2));
        Assert.True(res.Rows[HomeRows.PourToi].Count <= 2 + HomeRows.Spare);
        var shownElsewhere = res.Rows[HomeRows.Films].Take(5).Concat(res.Rows[HomeRows.Series].Take(5)).ToList();
        var plainElsewhere = plain.Rows[HomeRows.Films].Take(5).Concat(plain.Rows[HomeRows.Series].Take(5)).ToList();
        Assert.All(ordered.Skip(2).Take(3), id => Assert.Contains(id, shownElsewhere));
        Assert.All(ordered.Skip(2).Take(3), id => Assert.DoesNotContain(id, plainElsewhere));
        // the liked title is passed on for the « Because … » rows
        string? seen = null;
        HomeRows.Allocate(ctx, vec, "u", ordered.Take(5).ToList(), ordered, sc, new LegacyRowOptions { Size = 5, Because = 1 },
            (row, anchor, shown) => { if (row == HomeRows.ParceQue + 1) { seen = anchor; } return -1; });
        Assert.NotNull(seen);
    }

    [Fact]
    public void ForkedContextsGiveTheSameListsInParallel()
    {
        var (ctx, vec, cands, _) = Setup();
        var s = new EngineSettings();
        List<string> One(Context c, int? slot, SimilarityIndex? idx)
        {
            c.Slot = slot;
            var sc = Recommender.Score(c, vec, "u", cands, s);
            return Recommender.Rank(c, vec, cands, sc, 20, s, "u", idx);
        }

        var expected = new int?[] { null, 0, 1, 2, 3 }.Select(sl => One(ctx.Fork(), sl, null)).ToList();
        var idx = new SimilarityIndex(vec, 1_000_000);
        var got = new List<string>[40];
        System.Threading.Tasks.Parallel.For(0, got.Length, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 8 },
            i => got[i] = One(ctx.Fork(), i % 5 == 0 ? null : (i % 5) - 1, idx));
        for (int i = 0; i < got.Length; i++)
        {
            Assert.Equal(expected[i % 5], got[i]);
        }

        Assert.Null(ctx.Slot);                       // the original context is not touched
        Cpu.Threads = 3;
        Assert.Equal(Math.Min(3, Environment.ProcessorCount), Cpu.Degree);
        Cpu.Threads = 0;
        Assert.Equal(Math.Max(1, Environment.ProcessorCount / 2), Cpu.Degree);
    }

    [Fact]
    public void CapPlacesKeepsTheBestRankedOutsideTitles()
    {
        Assert.Equal(new[] { 0, 3, 10, 10, 10, 10 }, HomeRows.CapPlaces(new[] { 0, 3, 5, 10, 2, 7 }, 10, 2));   // first 2 placed kept
        Assert.Equal(new[] { 10, 10 }, HomeRows.CapPlaces(new[] { 1, 4 }, 10, 0));
        Assert.Equal(new[] { 1, -1, 4 }, HomeRows.CapPlaces(new[] { 1, -1, 4 }, 10, 5));                     // -1 (not computed) intact
    }

    [Fact]
    public void OnlyRequestedRowsAndEmptyBecauseRowsWhenNothingFits()
    {
        var (ctx, vec, cands, sc) = Setup();
        var ordered = cands.OrderByDescending(c => sc[c]).ToList();
        var r = HomeRows.Allocate(ctx, vec, "u", ordered, ordered, sc, new LegacyRowOptions());
        Assert.Equal(new[] { HomeRows.PourToi }, r.Rows.Keys.ToArray());

        var none = HomeRows.Allocate(ctx, vec, "nobody", ordered, ordered, sc, new LegacyRowOptions { Because = 2 });
        Assert.Empty(none.Anchors);
        Assert.Empty(none.Rows[HomeRows.ParceQue + 1]);
        Assert.Empty(none.Rows[HomeRows.ParceQue + 2]);
    }

    [Fact]
    public void ImpressionsCountDistinctDaysAndOpeningResets()
    {
        var dir = Path.Join(Path.GetTempPath(), "recoplus-imp-" + Guid.NewGuid().ToString("N"));
        var file = Path.Join(dir, "affichages.json");
        try
        {
            const string A = "0123456789abcdef0123456789abcdef";
            using (var st = new ImpressionStore(() => file, NullLogger<ImpressionStore>.Instance))
            {
                Assert.Equal(2, st.Record("u", new[] { A, "tmdb:movie:42", "../etc/passwd", "<script>", null }, null, Now));
                st.Record("u", new[] { A }, null, Now + 3600);                     // same day: not one more day
                st.Record("u", new[] { A.ToUpperInvariant() }, null, Now + 86400); // next day (case ignored)
                var e = st.For("u", Now + 86400);
                Assert.Equal(2, e[A].Days);
                Assert.Equal(Now + 86400, e[A].Last);
                Assert.Equal(1, e["tmdb:movie:42"].Days);
                Assert.Equal(2, e.Count);
                Assert.Empty(st.For("autre", Now));                               // per account

                st.Record("u", new[] { "tmdb:movie:42" }, new[] { "tmdb:movie:42" }, Now + 86400 * 2); // opened the same day
                st.Record("u", null, new[] { A }, Now + 86400 * 2);
                Assert.Empty(st.For("u", Now + 86400 * 2));
                st.Record("u", new[] { A }, null, Now + 86400 * 3);
            }

            using var again = new ImpressionStore(() => file, NullLogger<ImpressionStore>.Instance);
            Assert.Equal(1, again.For("u", Now + 86400 * 3)[A].Days);              // read back from disk
            Assert.Empty(again.For("u", Now + (86400 * 400)));                     // forgotten after a year
            Assert.Equal(ImpressionStore.MaxPerCall, again.Record("v", Enumerable.Range(0, 500).Select(i => $"tmdb:tv:{i}"), null, Now));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Fact]
    public void BrokenImpressionFileIsIgnored()
    {
        var dir = Path.Join(Path.GetTempPath(), "recoplus-imp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Join(dir, "affichages.json");
        try
        {
            File.WriteAllText(file, "{ pas du json");
            using var st = new ImpressionStore(() => file, NullLogger<ImpressionStore>.Instance);
            Assert.Empty(st.For("u", Now));
            File.WriteAllText(file, "{\"u\":{\"../x\":{\"Days\":3,\"LastDay\":1,\"Last\":1}}}");
            using var st2 = new ImpressionStore(() => file, NullLogger<ImpressionStore>.Instance);
            Assert.Empty(st2.For("u", 1));                                         // identifier refused when read back
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void FreePlacesFollowJointScore()
    {
        var lib = new[] { 0.9, 0.8, 0.7, 0.6, 0.5 };
        Assert.Equal(new[] { 0, 2, 5, 5 }, HomeRows.FreePlaces(lib, new[] { 0.95, 0.75, 0.1, 0.0 }, 0));
        Assert.Equal(new[] { 0, 2, 5, 5 }, HomeRows.FreePlaces(lib, new[] { 0.95, 0.75, 0.1, 0.0 }, 2));   // minimum already reached
        Assert.Equal(new[] { 0, 0 }, HomeRows.FreePlaces(Array.Empty<double>(), new[] { 0.3, 0.2 }, 3));    // empty row: nothing to do
    }

    [Fact]
    public void FreePlacesGuaranteeMinimumSpreadOverTheRow()
    {
        var lib = Enumerable.Range(0, 17).Select(i => 1.0 - (i * 0.01)).ToArray();
        var ext = Enumerable.Range(0, 20).Select(i => 0.5 - (i * 0.01)).ToArray();   // all behind the row
        var a = HomeRows.FreePlaces(lib, ext, 3);
        Assert.Equal(new[] { 4, 9, 13 }, a.Take(3));                                  // the 3 best ranked, spread out
        Assert.All(a.Skip(3), x => Assert.Equal(17, x));                               // the others stay behind
        Assert.Equal(new[] { 9, 17 }, HomeRows.FreePlaces(lib, new[] { 0.5, 0.4 }, 1));

        // a title already placed counts toward the minimum; the rest comes from the next ones, in ranking order
        var mixed = HomeRows.FreePlaces(lib, new[] { 0.995, 0.5, 0.4, 0.3 }, 3);
        Assert.Equal(new[] { 1, 6, 11, 17 }, mixed);
        Assert.Equal(new[] { 8, 16 }, HomeRows.FreePlaces(lib.Take(16).ToArray(), new[] { 0.5, 0.4 }, 1));
        Assert.Equal(new[] { 0 }, HomeRows.FreePlaces(new[] { 1.0 }, new[] { 0.5 }, 5));   // never beyond the row
    }

    [Fact]
    public void ForcePlacesTakesUnplacedTitlesInTheGivenOrder()
    {
        var after = new[] { 3, 17, 17, 17, 17 };
        // discovery: the best rated first (order 4, 2, …), only those without a place
        var a = HomeRows.ForcePlaces((int[])after.Clone(), 17, new[] { 0, 4, 2, 1 }, 2);
        Assert.Equal(new[] { 3, 17, 11, 17, 6 }, a);
        Assert.Equal(after, HomeRows.ForcePlaces((int[])after.Clone(), 17, new[] { 4 }, 0));
        Assert.Equal(after, HomeRows.ForcePlaces((int[])after.Clone(), 0, new[] { 4 }, 2));
    }

    [Fact]
    public void ShortMixedRowsAreCompletedWithOutsideTitles()
    {
        // 3 library titles, 10 outside the library all ranked lower: before, the row stayed at 3 cards
        var lib = new[] { 0.9, 0.8, 0.7 };
        var ext = Enumerable.Range(0, 10).Select(i => 0.5 - (i * 0.01)).ToList();
        var (after, kept) = HomeRows.PlaceRow(lib, ext, RowSource.Mix, new MixOptions { Free = true }, null, 8);
        Assert.Equal(3, kept);
        Assert.All(after, a => Assert.Equal(3, a));                                  // none placed on their own
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, HomeRows.FillTail(after, lib.Length, kept, 8));   // completed to 8, in order

        // a title ranked better than the library already counts in the row
        var (a2, k2) = HomeRows.PlaceRow(lib, new[] { 0.95, 0.4, 0.3 }, RowSource.Mix, new MixOptions { Free = true }, null, 5);
        Assert.Equal(new[] { 1 }, HomeRows.FillTail(a2, lib.Length, k2, 5));

        // full row (library cut): nothing
        var big = Enumerable.Range(0, 20).Select(i => 1.0 - (i * 0.01)).ToArray();
        var (a3, k3) = HomeRows.PlaceRow(big, new[] { 0.5 }, RowSource.Mix, new MixOptions { Free = true }, null, 20);
        Assert.Empty(HomeRows.FillTail(a3, big.Length, k3, 20));
    }
}
