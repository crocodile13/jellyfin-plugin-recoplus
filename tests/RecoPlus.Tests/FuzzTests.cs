using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Jellyfin.Plugin.RecoPlus.Data;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// Entrées hostiles sur les lecteurs de texte du moteur et du plugin : chaînes aléatoires (graine fixe, donc
/// reproductibles), caractères de contrôle, faux messages emballés, très longues chaînes. Aucun ne lève d'exception, chacun
/// garde ses invariants (bornes, ordre réparé complet, rien d'interprété).
/// </summary>
public class FuzzTests
{
    private const int Rounds = 3000;

    private static readonly string[] Pieces =
    {
        "", " ", "\u0001", "\u0001[", "\u0001[\"x\",", "[", "]", "{", "}", "\"", "'", "\\", ",", ";", ":", "=", "*", "?", "%",
        "<script>", "<img src=x onerror=1>", "javascript:", "../", "/", "\n", "\r", "\t", "\0", "‮", "🎬",
        "movie:", "tv:", "tmdb:", "movie:12", "tv:-1", "movie:99999999999", "FR", "fr", "BE,CH", "**", "Perso", "Perso1",
        "Perso0", "Perso99999999999", "PourToi", "Suite", "token=", "api_key: ", new string(' ', 300), new string('9', 40),
        "NaN", "Infinity", "-0", "1e999", "{0}", "{1}", "{99}", "Parce que tu as aimé {0}",
    };

    private static string Random(Random r)
    {
        var sb = new StringBuilder();
        int n = r.Next(0, 8);
        for (int i = 0; i < n; i++)
        {
            sb.Append(r.Next(4) == 0 ? (char)r.Next(0, 0x3000) : Pieces[r.Next(Pieces.Length)]);
        }

        return sb.ToString();
    }

    [Fact]
    public void CountrySpecsNeverThrowAndStayBounded()
    {
        var r = new Random(1);
        for (int i = 0; i < Rounds; i++)
        {
            var s = Random(r);
            var p = Regions.ParseSpec(s);
            if (p is { } v)
            {
                Assert.True(v.Countries.Count <= 12, s);
                Assert.All(v.Countries, c => Assert.Matches("^[A-Z]{2}$", c));
            }

            Regions.NormalizeSpec(s);
        }
    }

    [Fact]
    public void TmdbKeysAreReadStrictlyOrIgnored()
    {
        var r = new Random(2);
        for (int i = 0; i < Rounds; i++)
        {
            var s = Random(r);
            if (Exploration.TryTmdbKey(s, out var type, out var id))
            {
                Assert.True(type is "movie" or "tv", s);
                Assert.True(id > 0, s);
            }
        }
    }

    [Fact]
    public void TextsRenderAnythingWithoutThrowing()
    {
        var r = new Random(3);
        foreach (var lang in new[] { "fr", "en", "de", "es", "xx", "" })
        {
            for (int i = 0; i < Rounds / 3; i++)
            {
                var s = Random(r);
                Texts.Render(s, lang);
                Texts.Render(Texts.Pack("Parce que tu as aimé {0}", s), lang);
                Texts.Render(Texts.Pack(s, s, Random(r)), lang);
            }
        }
    }

    [Fact]
    public void SectionsAreBoundedWhateverIsSaved()
    {
        var r = new Random(4);
        for (int i = 0; i < Rounds / 3; i++)
        {
            var c = new HomeSection
            {
                Id = Random(r),
                Title = Random(r) + new string('t', r.Next(0, 400)),
                Source = (SectionSource)r.Next(-5, 10),
                List = Random(r),
                NewDays = r.Next(int.MinValue, int.MaxValue),
                Kind = (KindFilter)r.Next(-5, 10),
                Content = (RowSource)r.Next(-5, 10),
                OrderBy = (SectionOrderBy)r.Next(-5, 10),
                Size = r.Next(int.MinValue, int.MaxValue),
                Genres = Enumerable.Range(0, r.Next(0, 300)).Select(_ => Random(r)).ToList(),
                YearMin = r.Next(int.MinValue, int.MaxValue),
                MinRating = r.Next(3) switch { 0 => double.NaN, 1 => double.PositiveInfinity, _ => r.NextDouble() * 1e6 - 5e5 },
            };
            var s = c.Sanitized();
            Assert.True(s.Title.Length <= 200);
            Assert.InRange(s.NewDays, 1, 3650);
            Assert.InRange(s.Size, 0, 60);
            Assert.True(s.Genres.Count <= 100);
            Assert.All(s.Genres, g => Assert.InRange(g.Length, 1, 200));
            Assert.InRange(s.MinRating, 0, 10);
            Assert.InRange(s.MinTitles, 0, 60);
            Assert.InRange(s.TasteShare, 0, 1);
            Assert.InRange(s.MixEvery, 2, 20);
            Assert.True(Enum.IsDefined(s.Source) && Enum.IsDefined(s.Kind) && Enum.IsDefined(s.Content) && Enum.IsDefined(s.OrderBy));
            Assert.Contains(s.List, HomeRows.ListRows);
            s.Accepts(new Title { Id = "x", Kind = TitleKind.Movie, Name = Random(r), Genres = new[] { Random(r) } }, r.Next(2) == 0 ? null : new[] { Random(r) });
        }
    }

    [Fact]
    public void ThePriorityOrderIsAlwaysRepairedIntoACompleteOrder()
    {
        var r = new Random(5);
        var presets = SectionOrder.LegacyRows;
        for (int i = 0; i < Rounds; i++)
        {
            var customs = Enumerable.Range(1, r.Next(0, 5)).Select(k => "Perso" + k).ToList();
            var known = presets.Concat(customs).ToList();
            var saved = Enumerable.Range(0, r.Next(0, 25)).Select(_ => r.Next(3) == 0 ? Random(r) : known[r.Next(known.Count)]).ToList();
            var eff = SectionOrder.Effective(r.Next(10) == 0 ? null : saved, presets, customs);
            Assert.Equal(known.OrderBy(x => x, StringComparer.Ordinal), eff.OrderBy(x => x, StringComparer.Ordinal));
        }
    }

    [Fact]
    public void LogLinesOfAnyShapeAreParsedBoundedAndRedacted()
    {
        var r = new Random(6);
        for (int i = 0; i < Rounds / 6; i++)
        {
            var lines = Enumerable.Range(0, r.Next(0, 20)).Select(_ => r.Next(3) == 0
                ? $"[2026-11-30 10:00:00.000 +00:00] [{(r.Next(2) == 0 ? "INF" : "ERR")}] [1] Jellyfin.Plugin.RecoPlus.X: token={Random(r)} {Random(r)}"
                : Random(r) + new string(' ', r.Next(0, 3000))).ToList();
            foreach (var e in LogTail.Parse(lines, all: r.Next(2) == 0))
            {
                Assert.True(e.Message.Length <= 8000 + 8000, e.Message.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
                // après « token= », soit le masque, soit un séparateur (rien à masquer)
                Assert.DoesNotMatch("token=[^*\\s\"'&,;}]", e.Message);
            }
        }
    }
}
