using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// Detection of another version of a title already watched, measured on real cases (metadata as TMDb gives it): every
/// remake, reboot or new adaptation found, none of the traps (a shared name only, a sequel of the same saga, a word).
/// </summary>
public class OtherVersionsTests
{
    private static Title T(string id, string name, int year, string lang, TitleKind kind = TitleKind.Movie, string[]? writers = null,
        string[]? creators = null, string[]? tags = null, string? collection = null)
    {
        var people = new Dictionary<string, IReadOnlyList<string>>();
        if (writers is not null)
        {
            people["Writer"] = writers;
        }

        if (creators is not null)
        {
            people["Creator"] = creators;
        }

        var t = new Title { Id = id, Kind = kind, Name = name, Year = year, Language = lang, People = people, Tags = tags ?? Array.Empty<string>() };
        if (collection is not null)
        {
            t.Collections.Add(collection);
        }

        return t;
    }

    // watched → the candidates: what the account saw, what may be offered
    private static readonly Title[] Watched =
    {
        T("dune84", "Dune", 1984, "en", writers: new[] { "Frank Herbert", "David Lynch" }),
        T("hxh99", "Hunter × Hunter", 1999, "ja", TitleKind.Series, creators: new[] { "Yoshihiro Togashi" }),
        T("saw08", "Spice and Wolf", 2008, "ja", TitleKind.Series, writers: new[] { "Isuna Hasekura" }),
        T("oldboy03", "Oldboy", 2003, "ko", writers: new[] { "Park Chan-wook" }),
        T("crash96", "Crash", 1996, "en", writers: new[] { "David Cronenberg" }),
        T("hal78", "Halloween", 1978, "en", writers: new[] { "John Carpenter" }, collection: "halloween"),
        T("follows", "It Follows", 2014, "en", writers: new[] { "David Robert Mitchell" }),
        T("akira", "Akira", 1988, "ja", writers: new[] { "Katsuhiro Otomo" }),
    };

    private static readonly Title[] Candidates =
    {
        T("dune21", "Dune (2021)", 2021, "en", writers: new[] { "Frank Herbert", "Jon Spaihts" }, collection: "dune"),
        T("hxh11", "Hunter x Hunter", 2011, "ja", TitleKind.Series, creators: new[] { "Yoshihiro Togashi" }),
        T("saw24", "Spice and Wolf: Merchant Meets the Wise Wolf", 2024, "ja", TitleKind.Series, tags: new[] { "based on light novel", "remake" }),
        T("oldboy13", "Oldboy", 2013, "en", writers: new[] { "Mark Protosevich" }, tags: new[] { "remake" }),
        // traps: a shared name only; a sequel of the same saga with the same name; a remake whose one word begins another
        // title; the watched title itself
        T("crash04", "Crash", 2004, "en", writers: new[] { "Paul Haggis" }),
        T("hal18", "Halloween", 2018, "en", writers: new[] { "John Carpenter", "Jeff Fradley" }, collection: "halloween"),
        T("it17", "It", 2017, "en", writers: new[] { "Stephen King" }, tags: new[] { "remake" }),
        T("akira", "Akira", 1988, "ja", writers: new[] { "Katsuhiro Otomo" }),
    };

    private static Dictionary<string, string> Found()
    {
        var titles = Watched.Concat(Candidates).GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return OtherVersions.Of(titles, Watched.Select(t => t.Id), Candidates.Select(t => t.Id));
    }

    [Fact]
    public void EveryRemakeRebootOrNewAdaptationIsFoundAndNoTrap()
    {
        var found = Found();
        var expected = new Dictionary<string, string>
        {
            ["dune21"] = "dune84",       // same title, a writer in common (the novel's author)
            ["hxh11"] = "hxh99",         // « × » and « x »: the same title normalized; the same creator
            ["saw24"] = "saw08",         // a new adaptation (keyword) whose title only begins with the other
            ["oldboy13"] = "oldboy03",   // a remake (keyword) in another original language
        };
        Assert.Equal(expected.OrderBy(x => x.Key), found.OrderBy(x => x.Key));
    }

    [Fact]
    public void InARowItIsPushedBackByItsShareSetAsideAtTheEndUnlessBetter()
    {
        var (ctx, vec, cands, sc) = HomeRowsTests.Setup();
        var ordered = cands.OrderByDescending(x => sc[x]).ThenBy(x => x, StringComparer.Ordinal).ToList();
        // the best title of the row is another version of a title the account watched (a title of the fixture outside the row)
        var version = ordered[0];
        var watched = ctx.Ds.Titles.Keys.First(id => !cands.Contains(id));
        List<string> Row(int percent, bool unlessBetter = false) => HomeRows.Allocate(ctx, vec, "u", new List<string>(), ordered, sc, new RowOptions
        {
            Size = 10,
            Sections =
            {
                new SectionSpec
                {
                    Id = HomeRows.PourToi, OtherVersions = new Dictionary<string, string> { [version] = watched },
                    OtherVersionShare = percent / 100.0, OtherVersionUnlessBetter = unlessBetter,
                },
            },
        }).Rows[HomeRows.PourToi];
        Assert.Equal(0, Row(0).IndexOf(version));                                     // 0 %: as before, first
        // 50 % of a row of 10: five places further (a title the saga rule sets aside after it counts), the others in order
        int half = Row(50).IndexOf(version);
        Assert.InRange(half, 4, 5);
        Assert.Equal(Row(0).Where(id => id != version).Take(half), Row(50).Take(half));
        Assert.DoesNotContain(version, Row(100));                                     // set aside
        Assert.Equal(Row(0).Where(id => id != version).Take(9), Row(100).Take(9));    // the others keep their order
        // better rated or more popular than the version watched: keeps its place when the section says so
        ctx.Ds.Titles[version].Votes = 5000;
        ctx.Ds.Titles[watched].Votes = 10;
        Assert.Equal(0, Row(100, unlessBetter: true).IndexOf(version));
        Assert.DoesNotContain(version, Row(100, unlessBetter: false));
    }

    [Fact]
    public void ATitleIsComparedWithoutCaseAccentsPunctuationNorItsYear()
    {
        Assert.Equal("dune", OtherVersions.Normalize("Dune (2021)"));
        Assert.Equal("hunter x hunter", OtherVersions.Normalize("Hunter × Hunter"));
        Assert.Equal("amelie", OtherVersions.Normalize("Amélie"));
        Assert.Equal("1917", OtherVersions.Normalize("1917"));   // a title that is only a year stays
        Assert.Equal(string.Empty, OtherVersions.Normalize(null));
    }
}
