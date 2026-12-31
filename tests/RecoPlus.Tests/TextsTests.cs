using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>French / English texts: packed messages, rendering, and dictionary coverage.</summary>
public class TextsTests
{
    [Fact]
    public void NormalizeKnowsTheFourLanguagesAndFallsBackToEnglish()
    {
        Assert.Equal("fr", Texts.Normalize("fr-FR"));
        Assert.Equal("fr", Texts.Normalize(" FR "));
        Assert.Equal("en", Texts.Normalize("en-US"));
        Assert.Equal("de", Texts.Normalize("de"));
        Assert.Equal("de", Texts.Normalize("de-AT"));
        Assert.Equal("es", Texts.Normalize("es_419"));
        Assert.Equal("en", Texts.Normalize("pt-BR"));
        Assert.Equal("en", Texts.Normalize("desu"));                     // not a « de » code
        Assert.Equal("en", Texts.Normalize(null));
    }

    [Fact]
    public void FrenchGermanAndSpanishCoverEveryTextWithTheSamePlaceholders()
    {
        // a plural block (« {0, plural, … } ») counts as its parameter
        var ph = new Regex(@"\{[\w:]+\}|\{\d{1,2}(?=, plural,)");
        // {titre} and {title} name the same liked title (both accepted in a row title)
        static List<string> Of(Regex r, string t) => r.Matches(t).Select(m => m.Value == "{titre}" ? "{title}" : m.Value.TrimEnd('}') + "}").Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
        var keys = Texts.Keys.ToHashSet(StringComparer.Ordinal);
        Assert.True(keys.Count > 1000, "keys: " + keys.Count);
        foreach (var lang in new[] { "fr", "de", "es" })
        {
            var d = Texts.Dictionary(lang);
            var missing = keys.Where(k => !d.ContainsKey(k)).ToList();
            Assert.True(missing.Count == 0, lang + ": untranslated:\n" + string.Join("\n", missing.Take(20)));
            var extra = d.Keys.Where(k => !keys.Contains(k)).ToList();
            Assert.True(extra.Count == 0, lang + ": unknown keys:\n" + string.Join("\n", extra.Take(20)));
            foreach (var (en, t) in d)
            {
                Assert.False(string.IsNullOrWhiteSpace(t), lang + ": empty translation: " + en);
                Assert.True(Of(ph, en).SequenceEqual(Of(ph, t)), lang + ": different parameters: “" + en + "” → “" + t + "”");
            }
        }

        Assert.Equal("Discovery boldness", Texts.T("Discovery boldness", "en"));
        Assert.Equal("Audace des découvertes", Texts.T("Discovery boldness", "fr"));
        Assert.NotEqual("Discovery boldness", Texts.T("Discovery boldness", "de"));
    }

    [Fact]
    public void APluralTakesTheFormOfItsNumberInEachLanguage()
    {
        const string Accounts = "{0, plural, one {# account} other {# accounts}}";
        Assert.Equal(("0 accounts", "1 account", "2 accounts"), (Texts.T(Accounts, "en", 0), Texts.T(Accounts, "en", 1), Texts.T(Accounts, "en", 2)));
        Assert.Equal(("0 compte", "1 compte", "2 comptes"), (Texts.T(Accounts, "fr", 0), Texts.T(Accounts, "fr", 1), Texts.T(Accounts, "fr", 2)));   // French: 0 singular
        Assert.Equal(("0 Konten", "1 Konto"), (Texts.T(Accounts, "de", 0), Texts.T(Accounts, "de", 1)));
        Assert.Equal("1.5 accounts", Texts.T(Accounts, "en", 1.5));
        // a packed message (notification, status) takes it when rendered, in the reader's language
        var ready = Texts.Pack("Recommendations ready: {0, plural, one {# account} other {# accounts}} out of {1}.", 1, 3);
        Assert.Equal(("Recommendations ready: 1 account out of 3.", "Recommandations prêtes : 1 compte sur 3."), (Texts.Render(ready, "en"), Texts.Render(ready, "fr")));
    }

    [Fact]
    public void ContextSeparatesTextsEnglishWritesAlikeAndIsDroppedInEnglish()
    {
        Assert.Equal("on", Texts.T("on|feminine", "en"));
        Assert.Equal("activée", Texts.T("on|feminine", "fr"));
        Assert.Equal("activé", Texts.T("on", "fr"));
        Assert.Equal("English", Texts.T("English|endonym", "de"));
        Assert.Equal("Englisch", Texts.T("English", "de"));
        // data is never cut at a "|" (only a known key carries a context)
        Assert.Equal("A|b", Texts.T("A|b", "en"));
        foreach (var k in Texts.Keys.Where(k => k.Contains(Texts.Context, StringComparison.Ordinal)))
        {
            Assert.Matches(@"^[^|]+\|[a-z-]+$", k);
        }
    }

    [Fact]
    public void FrenchKeysOfOlderVersionsStillRender()
    {
        // a packed message written by 1.7 (French template) in a file, or a French state text: same rendering as then
        Assert.Equal("read (12 entries)", Texts.Render(Texts.Pack("lue ({0} entrées)", 12), "en"));
        Assert.Equal("lue (12 entrées)", Texts.Render(Texts.Pack("lue ({0} entrées)", 12), "fr"));
        Assert.Equal("activée", Texts.T("activée", "fr"));
        Assert.Equal("on", Texts.T("activée", "en"));
        // the reverse of french.json is unambiguous: no French text is also the English key of another text. Allowed: a word
        // written alike in both, whose key only adds a context ("English" for "English|endonym", the language list naming
        // each language in itself): 1.7 used that French text only in the page's language list, switched with the page
        foreach (var (en, fr) in Texts.Dictionary("fr"))
        {
            Assert.True(fr == Texts.English(en) || !Texts.Dictionary("fr").ContainsKey(fr), "“" + fr + "” is French for “" + en + "” and an English key itself");
        }
    }

    [Fact]
    public void FrenchQuotationMarksKeepTheirWord()
    {
        // texts rendered by the server: a non-breaking space inside « », never a mark alone at the end of a line
        Assert.Equal("rangée «\u00a0Pour toi\u00a0»", Texts.T("row “{0}”", "fr", "Pour toi"));
        // a French text of 1.7, stored with plain spaces, is still recognised
        Assert.Equal("row “Pour toi”", Texts.Render(Texts.Pack("rangée « {0} »", "Pour toi"), "en"));
        Assert.Equal("rangée «\u00a0Pour toi\u00a0»", Texts.Render(Texts.Pack("rangée « {0} »", "Pour toi"), "fr"));
    }

    [Fact]
    public void PackedMessagesRenderInTheReadersLanguage()
    {
        var m = Texts.Pack("lue ({0} entrées)", 12);
        Assert.True(Texts.IsPacked(m));
        Assert.Equal("lue (12 entrées)", Texts.Render(m, "fr"));
        Assert.Equal("read (12 entries)", Texts.Render(m, "en"));
        // a known plain text is translated, an unknown text stays as is, nothing breaks on null
        Assert.Equal("disabled", Texts.Render("désactivé", "en"));
        Assert.Equal("Mon titre", Texts.Render("Mon titre", "en"));
        Assert.Equal(string.Empty, Texts.Render(null, "en"));
        // without a parameter: the text itself (found by the coverage test)
        Assert.Equal("actif", Texts.Pack("actif"));
    }

    [Fact]
    public void NestedAndTranslatableArgumentsAreRenderedToo()
    {
        var inner = Texts.Pack("Seerr a répondu {0} sur {1}", 503, "/api/v1/status");
        var outer = Texts.Pack("indisponible : {0}", inner);
        Assert.Equal("indisponible : Seerr a répondu 503 sur /api/v1/status", Texts.Render(outer, "fr"));
        Assert.Equal("unavailable: Seerr answered 503 on /api/v1/status", Texts.Render(outer, "en"));
        var lang = Texts.Pack("Bien noté en {0} (version originale)", Texts.Translatable("japonais"));
        Assert.Equal("Highly rated in Japanese (original language)", Texts.Render(lang, "en"));
        // data (title, genre) is never translated, even if it looks like a key
        Assert.Equal("Highly rated in série", Texts.Render(Texts.Pack("Bien noté en {0}", "série"), "en"));
        var joined = Texts.Join(" ; ", new[] { Texts.Pack("{0} absente", "GetSuggestions"), "conforme" });
        Assert.Equal("GetSuggestions missing ; compliant", Texts.Render(joined, "en"));
    }

    [Fact]
    public void ParametersAreFilledOnceAndAreNeverReinterpreted()
    {
        // a parameter that itself contains « {1} » or the separator must break nothing
        var m = Texts.Pack("{0} — {1} entrées", "a{1}b\u001f\u0001[", 3);
        Assert.Equal("a{1}b\u001f\u0001[ — 3 entries", Texts.Render(m, "en"));
        Assert.Equal("x {9} y", Texts.T("x {9} y", "en", 1));
        // numbers in invariant culture, whatever the server
        Assert.Equal("1.5", Texts.Render(Texts.Pack("{0}", 1.5), "fr"));
    }

    [Fact]
    public void VerdictIsRenderedInBothLanguages()
    {
        var rep = Calibrator.Sufficiency(CalibrationMethod.ChoiceModel, 30);
        Assert.StartsWith("30 cas pour", Texts.Render(rep.Message, "fr"), StringComparison.Ordinal);
        Assert.StartsWith("30 cases for", Texts.Render(rep.Message, "en"), StringComparison.Ordinal);
        Assert.Equal("insufficient", Texts.Render(rep.Level, "en"));
    }

    // ------------------------------------------------------------------ dictionary

    internal static string Root()
    {
        var env = Environment.GetEnvironmentVariable("RECOPLUS_ROOT");
        if (!string.IsNullOrEmpty(env))
        {
            return env;
        }

        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            if (File.Exists(Path.Join(d.FullName, "src", "RecoPlus.Engine", "Texts.cs")))
            {
                return d.FullName;
            }
        }

        throw new InvalidOperationException("repository root not found (RECOPLUS_ROOT)");
    }

    private static readonly Regex Literal = new(@"(\$?@?)""((?:[^""\\\n]|\\.)*)""", RegexOptions.Compiled);
    private static readonly Regex French = new(@"[a-zà-ÿ]{2,}[ '’][a-zà-ÿ«»]|[à-ÿ]", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Skip = new(@"^\s*//|_log\.|\bLog(Information|Warning|Error|Debug|Trace|Critical)\b|CommandText|\[Route|\[Http|GetManifestResourceStream|i18n:skip", RegexOptions.Compiled);
    private static readonly Regex Call = new(@"(?:Texts\.(?:Pack|T|Translatable)|\bL|\bMsg)\(\s*(?:[^""()]*\?\s*)?""((?:[^""\\\n]|\\.)*)""(?:\s*:\s*""((?:[^""\\\n]|\\.)*)"")?", RegexOptions.Compiled);

    /// <summary>
    /// French texts of the C# sources: any literal that looks like French (outside the log, comments and lines marked
    /// <c>i18n:skip</c>) and any text passed to Texts.Pack / T / Translatable, L or Msg.
    /// </summary>
    private static Dictionary<string, string> SourceTexts()
    {
        var res = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Join(Root(), "src"), "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                     // data compared, never displayed: titles written by 1.x, genre names of TMDb in several languages
                     .Where(f => Path.GetFileName(f) is not ("PluginConfiguration.Legacy.cs" or "GenreAgreement.cs")))
        {
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (Skip.IsMatch(lines[i]))
                {
                    continue;
                }

                var where = Path.GetFileName(file) + ":" + (i + 1);
                foreach (Match m in Literal.Matches(lines[i]))
                {
                    if (French.IsMatch(m.Groups[2].Value))
                    {
                        Assert.True(m.Groups[1].Value.Length == 0 || !m.Groups[1].Value.Contains('$'),
                            "interpolated text, hence untranslatable (use Texts.Pack): " + where);
                        res.TryAdd(Regex.Unescape(m.Groups[2].Value), where);
                    }
                }

                foreach (Match m in Call.Matches(lines[i]))
                {
                    foreach (var g in new[] { m.Groups[1], m.Groups[2] }.Where(g => g.Success && Regex.IsMatch(g.Value, "[A-Za-zÀ-ÿ]")))
                    {
                        res.TryAdd(Regex.Unescape(g.Value), where);
                    }
                }
            }
        }

        return res;
    }

    [Fact]
    public void EveryDisplayedTextOfTheServerIsKnown()
    {
        var texts = SourceTexts();
        Assert.True(texts.Count > 150, "texts found: " + texts.Count);
        // labels built at run time
        foreach (var name in Calibrator.Knobs.Select(k => k.Name).Concat(Calibrator.Choices.Select(c => c.Name)).Concat(ChoiceModel.Weights.Select(w => w.Name))
                     .Concat(Exploration.LanguageNames.Values).Concat(new[] { "insufficient", "borderline", "sufficient" }))
        {
            texts.TryAdd(name, "exécution");
        }

        // an English key (a French text of 1.7 would still render, through the reverse dictionary, but the code is English)
        var missing = texts.Where(kv => Texts.KeyOf(kv.Key) != kv.Key).Select(kv => kv.Value + " « " + kv.Key + " »").ToList();
        Assert.True(missing.Count == 0, "untranslated:\n" + string.Join("\n", missing));
    }
}
