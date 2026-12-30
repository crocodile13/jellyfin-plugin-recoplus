using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

public class OriginTests
{
    private static Title T(string id, string? lang, params string[] countries)
        => new() { Id = id, Kind = TitleKind.Movie, Name = id, Language = lang, Countries = countries };

    private static Dataset Ds(Dictionary<string, Title> titles, IReadOnlyList<string> home)
        => new() { Titles = titles, Users = new(StringComparer.Ordinal), HomeOrigins = new(StringComparer.Ordinal) { ["u"] = home } };

    [Fact]
    public void AFrenchComedyComesBeforeABelarusianDramaForAFrenchAccountWithoutHistory()
    {
        var titles = new Dictionary<string, Title>(StringComparer.Ordinal)
        {
            ["comedie"] = T("comedie", "fr", "France"), ["drame"] = T("drame", "be", "Belarus"), ["film"] = T("film", "en", "United States of America"),
            ["inconnu"] = T("inconnu", null),
        };
        var cands = new[] { "comedie", "drame", "film", "inconnu" };
        var d = Origin.Deviation(Ds(titles, new[] { "l:fr", "c:france" }), "u", Array.Empty<KeyValuePair<string, double>>(), cands, 5);
        Assert.True(d[0] > 0 && d[1] < 0, string.Join(" ", d));
        Assert.Equal(d[1], d[2], 9);       // without history: nothing tells English from Belarusian
        Assert.Equal(0, d[3]);             // origine inconnue : neutre
        Assert.Equal(0, d.Take(3).Sum(), 9);   // centered on the candidates of known origin

        // international mode (no language of the country) and without history: nothing favored
        Assert.All(Origin.Deviation(Ds(titles, Array.Empty<string>()), "u", Array.Empty<KeyValuePair<string, double>>(), cands, 5), x => Assert.Equal(0, x));
    }

    [Fact]
    public void WhatTheAccountWatchesOutweighsTheStartingPreference()
    {
        var titles = new Dictionary<string, Title>(StringComparer.Ordinal) { ["fr"] = T("fr", "fr", "France"), ["ko"] = T("ko", "ko", "South Korea") };
        for (int i = 0; i < 20; i++)
        {
            titles["k" + i] = T("k" + i, "ko", "South Korea");
        }

        var liked = Enumerable.Range(0, 20).Select(i => new KeyValuePair<string, double>("k" + i, 1.0)).ToList();
        var d = Origin.Deviation(Ds(titles, new[] { "l:fr", "c:france" }), "u", liked, new[] { "fr", "ko" }, 5);
        Assert.True(d[1] > d[0], "an account that likes Korean series keeps them ahead: " + string.Join(" ", d));
    }

    [Fact]
    public void WithoutHistoryTheCountryIsAHintNotTheWholeTaste()
    {
        var titles = new Dictionary<string, Title>(StringComparer.Ordinal) { ["fr"] = T("fr", "fr", "France"), ["en"] = T("en", "en", "United States of America") };
        for (int i = 0; i < 60; i++)
        {
            titles["f" + i] = T("f" + i, "fr", "France");
        }

        var ds = Ds(titles, new[] { "l:fr", "c:france" });
        double Gap(int liked, double prior)
        {
            var d = Origin.Deviation(ds, "u", Enumerable.Range(0, liked).Select(i => new KeyValuePair<string, double>("f" + i, 1.0)), new[] { "fr", "en" }, prior);
            return d[0] - d[1];
        }

        double start = new EngineSettings().OriginPrior;
        Assert.InRange(Gap(0, start), 0.05, 0.5);                  // a preference, far from the whole familiarity (1)
        Assert.True(Gap(3, start) > Gap(0, start));                // it grows with what the account really watches
        Assert.True(Gap(60, start) > 0.9);                         // and an account that only watches French titles keeps them ahead
    }

    [Fact]
    public void ACountrysOwnLanguagesComeFirstAndSmallOnesAreLeftOut()
    {
        static string Of(params string[] countries) => string.Join(",", Regions.LanguagesOf(new RegionGuess(countries, false, false, Array.Empty<RegionClue>())));
        Assert.Equal("fr", Of("FR"));               // not br, ca, en, fr, oc
        Assert.Equal("de", Of("DE"));
        Assert.Equal("ja", Of("JP"));
        Assert.Equal("no", Of("NO"));               // TMDb's code, not .NET's « nb »
        Assert.Equal("fr,nl", Of("BE"));
        Assert.Equal("de,fr,it", Of("CH"));
        Assert.Equal("ko", Of("KR"));               // a single language: .NET's
        Assert.Equal("fr,en", Of("FR", "CA"));
        // every country known has at least one, in two letters
        Assert.All(new[] { "HK", "IN", "PH", "ZA", "US" }, c => Assert.All(Of(c).Split(','), l => Assert.Equal(2, l.Length)));

        // new releases read three languages: India's first ones, not the first ones of the alphabet
        var india = Regions.LanguagesOf(new RegionGuess(new[] { "IN" }, false, false, Array.Empty<RegionClue>()));
        Assert.Equal(new[] { "hi", "ta", "te" }, Regions.MostShared(new[] { india }, 3));
        Assert.Equal(new[] { "fr", "de", "nl" }, Regions.MostShared(new[] { new[] { "fr" }, new[] { "fr", "nl" }, new[] { "de" } }, 3));
    }

    [Fact]
    public void OriginKeysAreNormalizedLikeThePrototype()
    {
        Assert.Equal(new[] { "l:en", "c:france", "c:japan" }, Origin.Keys(T("x", " EN-us ", " France ", "Japan", "france ")));
        Assert.Empty(Origin.Keys(T("x", "e")));
        var be = Regions.LanguagesOf(new RegionGuess(new[] { "BE" }, false, false, Array.Empty<RegionClue>()));
        Assert.Contains("fr", be);
        Assert.Contains("nl", be);
        Assert.Empty(Regions.LanguagesOf(new RegionGuess(Array.Empty<string>(), true, false, Array.Empty<RegionClue>())));
        // country names of TMDb and Jellyfin (« United States of America »): the starting preference recognizes them
        var us = Regions.HomeOrigins(new RegionGuess(new[] { "US" }, false, false, Array.Empty<RegionClue>()));
        Assert.Contains("c:united states of america", us);
        Assert.Contains("l:en", us);
        Assert.Contains("c:south korea", Regions.HomeOrigins(new RegionGuess(new[] { "KR" }, false, false, Array.Empty<RegionClue>())));
        // title without a language (Jellyfin metadata): its country is enough
        var titles = new Dictionary<string, Title>(StringComparer.Ordinal) { ["a"] = T("a", null, "France"), ["b"] = T("b", null, "Japan") };
        var d = Origin.Deviation(Ds(titles, Regions.HomeOrigins(new RegionGuess(new[] { "FR" }, false, false, Array.Empty<RegionClue>()))), "u",
            Array.Empty<KeyValuePair<string, double>>(), new[] { "a", "b" }, 5);
        Assert.True(d[0] > d[1]);
    }
}
