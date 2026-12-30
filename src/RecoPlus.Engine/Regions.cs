using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>A clue to an account's country: where it comes from (to explain it), the country it points to, its weight.</summary>
public sealed record RegionClue(string Source, string Country, double Weight);

/// <summary>
/// Countries kept for an account (one or more; none in international mode), with the clues that pointed to them.
/// </summary>
public sealed record RegionGuess(IReadOnlyList<string> Countries, bool International, bool Detected, IReadOnlyList<RegionClue> Clues)
{
    /// <summary>Short notation: « * » (international), « FR » or « FR,BE,CH ».</summary>
    public string Spec => International ? Regions.InternationalSpec : string.Join(",", Countries);

    /// <summary>Premier pays (affichage) ; « US » en mode international.</summary>
    public string Country => Countries.Count > 0 ? Countries[0] : "US";
}

/// <summary>
/// Weight of each clue to an account's country (adjustable, expert level; 0 = clue ignored). A language without a
/// country (« fr » rather than « fr-FR ») counts half; the browser's next languages too.
/// </summary>
/// <param name="TimeZone">The browser's time zone: points to a country.</param>
/// <param name="Browser">The browser's language with a country.</param>
/// <param name="Interface">The language of the account's Jellyfin interface with a country.</param>
/// <param name="Subtitles">Preferred subtitle language.</param>
/// <param name="Audio">Preferred audio language (many watch in the original version).</param>
/// <param name="Server">The server's country, language and time zone (they hold for every account).</param>
/// <param name="LanguageCap">Cap, per country, of the clues drawn from a language.</param>
public sealed record RegionWeights(double TimeZone = 3, double Browser = 2, double Interface = 2, double Subtitles = 1, double Audio = 0.5, double Server = 0.5, double LanguageCap = 2.5)
{
    /// <summary>Default weights.</summary>
    public static RegionWeights Default { get; } = new();

    /// <summary>Each weight brought between 0 and 10 (a non-finite value: the default one).</summary>
    public RegionWeights Sanitized()
    {
        static double B(double v, double d) => double.IsFinite(v) ? Math.Clamp(v, 0, 10) : d;
        var d = Default;
        return new(B(TimeZone, d.TimeZone), B(Browser, d.Browser), B(Interface, d.Interface), B(Subtitles, d.Subtitles), B(Audio, d.Audio), B(Server, d.Server), B(LanguageCap, d.LanguageCap));
    }
}

/// <summary>
/// An account's country (« region »): the one it watches from, for release dates (released in theatres, on video or on
/// television in that country). Never a title's production country. Detection without sending anything outside: the
/// browser's time zone and languages (reported by the home script), the account's preferred audio and subtitle languages,
/// the server's settings; each clue votes for a country, the strongest wins. No IP address: locating it needs an outside
/// service (the address would go to it) or a database to keep up to date, is wrong behind a VPN or a relay, and says
/// nothing on the local network; the browser's time zone gives the same information without sending anything.
/// </summary>
public static class Regions
{
    // Default weights (RegionWeights): a time zone points to one country, a language often to several. Audio: half the
    // weight of a language, many watch in the original version (Japanese audio for an anime fan, English with subtitles);
    // the subtitle language says the everyday language better. Cap on a country's languages (browser, interface, audio,
    // subtitles, server language): they often say the same thing (« French ») and must not, added up, win over the time
    // zone (a Belgian with a browser in fr-FR and French audio and subtitles stays in Belgium).

    private static readonly HashSet<string> LanguageSources = new(StringComparer.Ordinal) { "ui", "browser", "audio", "subtitles", "serverlang" };

    private static readonly Lazy<Dictionary<string, string>> Zones = new(LoadZones);

    private static readonly Lazy<string[]> AllCountries = new(() => Zones.Value.Values.Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToArray());

    /// <summary>Countries an account can choose (ISO 3166-1, those with a time zone), in code order.</summary>
    public static IReadOnlyList<string> Countries => AllCountries.Value;

    /// <summary>
    /// Default country of a language (ISO 639-1) when it says no more (« fr » without « -CA »): the country where it is
    /// most spoken as an everyday language, lacking another clue. English has none: too many countries at once.
    /// </summary>
    private static readonly Dictionary<string, string> LanguageCountry = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fr"] = "FR", ["de"] = "DE", ["es"] = "ES", ["it"] = "IT", ["pt"] = "PT", ["nl"] = "NL", ["pl"] = "PL", ["sv"] = "SE",
        ["da"] = "DK", ["nb"] = "NO", ["nn"] = "NO", ["no"] = "NO", ["fi"] = "FI", ["cs"] = "CZ", ["sk"] = "SK", ["hu"] = "HU",
        ["ro"] = "RO", ["el"] = "GR", ["tr"] = "TR", ["ru"] = "RU", ["uk"] = "UA", ["bg"] = "BG", ["hr"] = "HR", ["sr"] = "RS",
        ["sl"] = "SI", ["lt"] = "LT", ["lv"] = "LV", ["et"] = "EE", ["is"] = "IS", ["ja"] = "JP", ["ko"] = "KR", ["zh"] = "CN",
        ["he"] = "IL", ["th"] = "TH", ["vi"] = "VN", ["id"] = "ID", ["ms"] = "MY", ["hi"] = "IN", ["fa"] = "IR", ["ca"] = "ES",
        ["eu"] = "ES", ["gl"] = "ES",
    };

    /// <summary>ISO 639-2/B codes (Jellyfin's, « fre », « ger ») that differ from the /T code (« fra », « deu »).</summary>
    private static readonly Dictionary<string, string> Iso6392B = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fre"] = "fr", ["ger"] = "de", ["dut"] = "nl", ["cze"] = "cs", ["slo"] = "sk", ["gre"] = "el", ["rum"] = "ro",
        ["chi"] = "zh", ["per"] = "fa", ["ice"] = "is", ["baq"] = "eu", ["may"] = "ms", ["alb"] = "sq", ["arm"] = "hy",
        ["geo"] = "ka", ["mac"] = "mk", ["bur"] = "my", ["tib"] = "bo", ["wel"] = "cy",
    };

    /// <summary>Notation of the international mode (every release, no country) in the settings.</summary>
    public const string InternationalSpec = "*";

    /// <summary>Most countries in a custom list.</summary>
    public const int MaxCountries = 12;

    /// <summary>
    /// Reads a country notation: empty = automatic (null); « * » (or « international ») = international; « FR » or
    /// « FR, BE, CH » = a list of known countries (unknown ones ignored, duplicates removed, at most <see cref="MaxCountries"/>).
    /// A notation with no known country counts as automatic.
    /// </summary>
    public static (bool International, IReadOnlyList<string> Countries)? ParseSpec(string? spec)
    {
        var s = spec?.Trim();
        if (string.IsNullOrEmpty(s) || s.Length > 200)
        {
            return null;
        }

        if (s == InternationalSpec || s.Equals("international", StringComparison.OrdinalIgnoreCase))
        {
            return (true, Array.Empty<string>());
        }

        var list = s.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(Clean).OfType<string>()
            .Distinct(StringComparer.Ordinal).Take(MaxCountries).ToList();
        return list.Count > 0 ? (false, list) : null;
    }

    /// <summary>
    /// Main languages of the countries for which .NET gives several, the most used in their cinema and television first:
    /// .NET also lists small regional languages and English, in alphabetical order (France → br, ca, en, fr, oc). TMDb's
    /// codes: « no » for Norwegian, « cn » for Cantonese, « tl » for Filipino.
    /// </summary>
    private const string MainLanguages = """
        AE=ar AF=fa,ps AO=pt AT=de BA=bs,hr,sr BE=fr,nl BF=fr BI=rn,fr BJ=fr BO=es BR=pt BW=en,tn BY=ru,be BZ=en,es
        CA=en,fr CD=fr,ln,sw CF=fr,sg CG=fr,ln CH=de,fr,it CM=fr,en CN=zh CY=el,tr CZ=cs DE=de DJ=fr,so,ar DK=da DZ=ar,fr
        EC=es EE=et ER=ti,ar ES=es,ca,gl,eu ET=am,om FI=fi,sv FR=fr GB=en GE=ka GH=en,ak GL=kl,da GM=en GN=fr GQ=es GW=pt
        HK=cn,zh HU=hu ID=id IE=en,ga IL=he,ar IM=en IN=hi,ta,te,ml,kn,bn,mr,pa IQ=ar,ku IT=it JP=ja KE=sw,en KG=ky,ru
        KM=fr,ar KZ=kk,ru LK=si,ta LR=en LS=st,en LT=lt LU=fr,de,lb LV=lv MA=ar,fr MD=ro,ru MG=mg,fr MK=mk,sq ML=fr,bm
        MO=cn,zh,pt MR=ar,fr MT=mt,en MU=fr,en MY=ms,zh,ta NA=en,af NE=fr,ha NG=en,yo,ha,ig NL=nl NO=no NZ=en,mi PE=es
        PH=tl,en PK=ur,pa PL=pl PR=es,en PT=pt RO=ro RU=ru RW=rw,en,fr SC=fr,en SD=ar,en SE=sv SG=en,zh,ms,ta SI=sl SK=sk
        SL=en SN=fr,wo SO=so,ar SS=en,ar SX=nl,en SY=ar TD=fr,ar TG=fr TN=ar,fr TO=to TR=tr TZ=sw,en UA=uk,ru UG=en,sw
        US=en VU=fr,en XK=sq,sr ZA=en,af,zu,xh ZW=en,sn
        """;

    private static readonly Lazy<Dictionary<string, string[]>> CountryLanguages = new(() =>
    {
        var res = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var c in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            try
            {
                var region = new RegionInfo(c.Name).TwoLetterISORegionName.ToUpperInvariant();
                var lang = c.TwoLetterISOLanguageName.ToLowerInvariant();
                if (region.Length == 2 && lang.Length == 2)
                {
                    (res.TryGetValue(region, out var set) ? set : res[region] = new SortedSet<string>(StringComparer.Ordinal)).Add(lang);
                }
            }
            catch (ArgumentException)
            {
                // culture without a recognized region
            }
        }

        var all = res.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray(), StringComparer.Ordinal);
        foreach (var country in MainLanguages.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            all[country[..2]] = country[3..].Split(',');
        }

        return all;
    });

    /// <summary>
    /// The <paramref name="count"/> languages most shared by the accounts; between equals, the one that comes first in
    /// their countries.
    /// </summary>
    /// <param name="accounts">Each account's languages, the main one first.</param>
    /// <param name="count">Most languages returned.</param>
    public static List<string> MostShared(IEnumerable<IEnumerable<string>> accounts, int count)
        => accounts.SelectMany(a => a.Distinct(StringComparer.Ordinal).Select((l, i) => (Language: l, Rank: i))).GroupBy(x => x.Language, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Average(x => x.Rank)).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).Take(count).ToList();

    /// <summary>
    /// Languages of an account's countries (two letters, the main one first: France → fr; Belgium → fr, nl; Switzerland
    /// → de, fr, it); none in international mode. Starting preference for the titles' origin (<see cref="Origin"/>).
    /// </summary>
    public static IReadOnlyList<string> LanguagesOf(RegionGuess region)
        => region.International ? Array.Empty<string>()
            : region.Countries.SelectMany(c => CountryLanguages.Value.GetValueOrDefault(c) ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// Country names as TMDb and Jellyfin write them (production countries) when they differ from .NET's English name.
    /// </summary>
    private static readonly Dictionary<string, string[]> TmdbNames = new(StringComparer.Ordinal)
    {
        ["US"] = new[] { "United States of America", "USA" }, ["GB"] = new[] { "United Kingdom", "UK" }, ["KR"] = new[] { "South Korea", "Korea" }, // i18n:skip
        ["KP"] = new[] { "North Korea" }, ["HK"] = new[] { "Hong Kong" }, ["MO"] = new[] { "Macao", "Macau" }, ["CZ"] = new[] { "Czech Republic", "Czechia" }, // i18n:skip
        ["RU"] = new[] { "Russia" }, ["TW"] = new[] { "Taiwan" }, ["VN"] = new[] { "Vietnam" }, ["IR"] = new[] { "Iran" }, // i18n:skip
        ["SY"] = new[] { "Syria" }, ["LA"] = new[] { "Laos" }, ["BO"] = new[] { "Bolivia" }, ["VE"] = new[] { "Venezuela" }, // i18n:skip
        ["TZ"] = new[] { "Tanzania" }, ["MD"] = new[] { "Moldova" }, ["MK"] = new[] { "North Macedonia", "Macedonia" }, // i18n:skip
        ["PS"] = new[] { "Palestine", "Palestinian Territory" }, ["CI"] = new[] { "Cote D'Ivoire", "Côte d'Ivoire", "Ivory Coast" }, // i18n:skip
        ["CD"] = new[] { "Congo" }, ["TR"] = new[] { "Turkey", "Türkiye" }, ["BA"] = new[] { "Bosnia and Herzegovina" }, // i18n:skip
    };

    /// <summary>
    /// Origins of an account's country in the format of <see cref="Origin.Keys"/>: its languages (« l:fr ») and its names
    /// (« c:france », with TMDb's); none in international mode. The starting preference for the titles' origin.
    /// </summary>
    public static IReadOnlyList<string> HomeOrigins(RegionGuess region)
    {
        var res = new List<string>();
        foreach (var l in LanguagesOf(region))
        {
            res.Add("l:" + l);
        }

        foreach (var c in region.International ? Array.Empty<string>() : region.Countries)
        {
            var names = new List<string>(TmdbNames.GetValueOrDefault(c) ?? Array.Empty<string>());
            try
            {
                names.Add(new RegionInfo(c).EnglishName);
            }
            catch (ArgumentException)
            {
                // country unknown to .NET: only TMDb's names
            }

            foreach (var n in names)
            {
                var k = "c:" + n.Trim().ToLowerInvariant();
                if (!res.Contains(k))
                {
                    res.Add(k);
                }
            }
        }

        return res;
    }

    /// <summary>Clean notation of a list read by <see cref="ParseSpec"/>; null for automatic.</summary>
    public static string? NormalizeSpec(string? spec) => ParseSpec(spec) is { } p ? (p.International ? InternationalSpec : string.Join(",", p.Countries)) : null;

    private static readonly Lazy<HashSet<string>> Known = new(() => new HashSet<string>(Zones.Value.Values, StringComparer.Ordinal));

    /// <summary>
    /// Clean ISO 3166-1 alpha-2 country code (« fr » → « FR »); null if it does not have that form or is not a known country
    /// (« UK » does not exist: it is « GB »; an unknown code would match no release date).
    /// </summary>
    public static string? Clean(string? country)
    {
        var c = country?.Trim().ToUpperInvariant();
        return c is { Length: 2 } && Known.Value.Contains(c) ? c : null;
    }

    private static readonly Lazy<Dictionary<string, string>> Iso6392T = new(() =>
    {
        var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
        {
            if (c.ThreeLetterISOLanguageName.Length == 3 && c.TwoLetterISOLanguageName.Length == 2)
            {
                res.TryAdd(c.ThreeLetterISOLanguageName, c.TwoLetterISOLanguageName);
            }
        }

        return res;
    });

    /// <summary>Country of an IANA time zone (« Europe/Paris » → « FR »); null for a zone without a country (« UTC »).</summary>
    public static string? OfTimeZone(string? zone)
        => zone is { Length: > 0 and <= 64 } && Zones.Value.TryGetValue(zone.Trim(), out var c) ? c : null;

    /// <summary>
    /// Country of a language: its region if it has one (« fr-CA » → « CA », « pt_BR » → « BR »), otherwise the language's
    /// default country (ISO 639-1 or 639-2, « fre » → « FR »); null for English alone or an unknown language.
    /// </summary>
    public static (string? Country, bool FromRegion) OfLanguage(string? tag)
    {
        var t = tag?.Trim().Replace('_', '-');
        if (string.IsNullOrEmpty(t) || t.Length > 35)
        {
            return (null, false);
        }

        var parts = t.Split('-');
        // region: two letters after the language (« zh-Hant-TW »: the region comes after the script)
        foreach (var p in parts.Skip(1))
        {
            if (Clean(p) is { } r)
            {
                return (r, true);
            }
        }

        var lang = parts[0].ToLowerInvariant();
        if (lang.Length == 3)
        {
            lang = Iso6392B.TryGetValue(lang, out var b) ? b : Iso6392T.Value.TryGetValue(lang, out var two) ? two : lang;
        }

        return (LanguageCountry.TryGetValue(lang, out var c) ? c : null, false);
    }

    /// <summary>
    /// An account's country: the one chosen (by the account or the administrator) if there is one, otherwise the one most
    /// pointed to by the clues (on a tie, the clues' order), otherwise <paramref name="fallback"/>.
    /// </summary>
    public static RegionGuess Detect(string? chosen, IEnumerable<RegionClue> clues, string fallback, RegionWeights? weights = null)
    {
        double cap = (weights ?? RegionWeights.Default).LanguageCap;
        var list = clues.Where(c => Clean(c.Country) is not null && c.Weight > 0).ToList();
        if (ParseSpec(chosen) is { } fixedSpec)
        {
            return new RegionGuess(fixedSpec.Countries, fixedSpec.International, false, list);
        }

        var best = list.Select((c, i) => (C: Clean(c.Country)!, c.Weight, Lang: LanguageSources.Contains(c.Source), i)).GroupBy(x => x.C)
            .Select(g => (Country: g.Key, W: g.Where(x => !x.Lang).Sum(x => x.Weight) + Math.Min(cap, g.Where(x => x.Lang).Sum(x => x.Weight)),
                First: g.Min(x => x.i)))
            .OrderByDescending(g => g.W).ThenBy(g => g.First).FirstOrDefault();
        return best.Country is null ? new RegionGuess(new[] { Clean(fallback) ?? "US" }, false, false, list) : new RegionGuess(new[] { best.Country }, false, true, list);
    }

    /// <summary>
    /// An account's clues: the browser's time zone and languages (the first counts more), preferred audio and subtitle
    /// languages, then the server's (country and language of the metadata, the machine's time zone), weaker: they hold for
    /// every account and often keep their default values.
    /// </summary>
    /// <param name="uiLanguage">Language of the account's Jellyfin interface (chosen in Jellyfin, sometimes with a region: « pt-BR »).</param>
    public static List<RegionClue> Clues(string? browserZone, IEnumerable<string>? browserLanguages, string? audioLanguage, string? subtitleLanguage,
        string? serverCountry, string? serverLanguage, string? serverZone, string? uiLanguage = null, RegionWeights? weights = null)
    {
        var w = weights ?? RegionWeights.Default;
        var res = new List<RegionClue>();
        if (OfLanguage(uiLanguage) is ({ } ui, var uiRegion))
        {
            res.Add(new RegionClue("ui", ui, uiRegion ? w.Interface : w.Interface / 2));
        }

        if (OfTimeZone(browserZone) is { } z)
        {
            res.Add(new RegionClue("timezone", z, w.TimeZone));
        }

        int i = 0;
        foreach (var l in (browserLanguages ?? Array.Empty<string>()).Take(4))
        {
            var (c, region) = OfLanguage(l);
            if (c is not null)
            {
                // the browser's first language is the interface's; the next ones count half as much
                res.Add(new RegionClue("browser", c, (region ? w.Browser : w.Browser / 2) / (i == 0 ? 1 : 2)));
            }

            i++;
        }

        foreach (var (src, l, weight) in new[] { ("audio", audioLanguage, w.Audio), ("subtitles", subtitleLanguage, w.Subtitles) })
        {
            if (OfLanguage(l).Country is { } c)
            {
                res.Add(new RegionClue(src, c, weight));
            }
        }

        if (Clean(serverCountry) is { } sc)
        {
            res.Add(new RegionClue("server", sc, w.Server));
        }

        if (OfLanguage(serverLanguage).Country is { } sl)
        {
            res.Add(new RegionClue("serverlang", sl, w.Server));
        }

        if (OfTimeZone(serverZone) is { } sz)
        {
            res.Add(new RegionClue("server", sz, w.Server));
        }

        return res;
    }

    private static Dictionary<string, string> LoadZones()
    {
        var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var s = typeof(Regions).Assembly.GetManifestResourceStream("RecoPlus.Engine.zones.txt");
        if (s is null)
        {
            return res;
        }

        using var r = new StreamReader(s);
        while (r.ReadLine() is { } line)
        {
            var p = line.Split(' ');
            if (p.Length == 2 && !line.StartsWith('#'))
            {
                res[p[0]] = p[1];
            }
        }

        return res;
    }
}
