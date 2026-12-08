using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RecoPlus.Engine;

/// <summary>
/// Displayed texts, in English (the source language), French, German or Spanish. The English text is the key: the
/// dictionaries <c>french.json</c>, <c>german.json</c>, <c>spanish.json</c> (embedded resources; never ".de." in the
/// name, MSBuild would make a satellite assembly of it) give its translations; a text missing from a dictionary falls
/// back to English. A key may carry a context after <see cref="Context"/> ("on|feminine"): two texts English writes
/// alike and another language does not (French agreement); the context is dropped in English. A message that depends on
/// values is a template with parameters {0}, {1}… To be translated when displayed (in the language of its reader, not the
/// server's when it was produced), it is kept "packed" (<see cref="Pack"/>): template and parameters, rendered by
/// <see cref="Render"/>. A parameter may itself be a packed message (nested without limit) or a label to translate
/// (<see cref="Translatable"/>). Up to 1.7, French was the source language: a French key still found (a packed message
/// written to a file by an older version) is read through the reverse of <c>french.json</c>.
/// </summary>
public static class Texts
{
    /// <summary>Mark of a packed message; followed by a JSON array [template, parameters…].</summary>
    private const char Mark = '\u0001';

    /// <summary>Separates a key from its context ("on|feminine").</summary>
    public const char Context = '|';

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Languages of the interface: English (source), then those with a dictionary.</summary>
    public static IReadOnlyList<string> Languages { get; } = new[] { "en", "fr", "de", "es" };

    private static readonly Dictionary<string, Lazy<IReadOnlyDictionary<string, string>>> Dicts = new(StringComparer.Ordinal)
    {
        ["fr"] = new(() => Load("RecoPlus.Engine.french.json")),
        ["de"] = new(() => Load("RecoPlus.Engine.german.json")),
        ["es"] = new(() => Load("RecoPlus.Engine.spanish.json")),
    };

    // French text of 1.7 and before → its English key (texts no key of which is also a French text: checked by a test)
    private static readonly Lazy<IReadOnlyDictionary<string, string>> Legacy = new(() =>
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (en, fr) in Dicts["fr"].Value)
        {
            d.TryAdd(fr, en);
        }

        return d;
    });

    /// <summary>Every text of the interface (English keys, contexts included).</summary>
    public static IEnumerable<string> Keys => Dicts["fr"].Value.Keys;

    /// <summary>Dictionary English key → <paramref name="lang"/> (empty in English, the source language, or an unknown language).</summary>
    public static IReadOnlyDictionary<string, string> Dictionary(string lang)
        => Dicts.TryGetValue(lang, out var d) ? d.Value : new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Language of the interface from any code (fr-FR, de-AT, es-419, pt…): English for a language without a dictionary.</summary>
    public static string Normalize(string? lang)
    {
        var l = string.IsNullOrWhiteSpace(lang) ? string.Empty : lang.Trim();
        var two = l.Length >= 2 ? l[..2].ToLowerInvariant() : string.Empty;
        return two is "fr" or "de" or "es" && (l.Length == 2 || l[2] is '-' or '_') ? two : "en";
    }

    /// <summary>English key of a text: itself, or the key of a French text of 1.7 and before; null for data (a title).</summary>
    public static string? KeyOf(string text)
        => Dicts["fr"].Value.ContainsKey(text) ? text : Legacy.Value.TryGetValue(text, out var k) ? k : null;

    /// <summary>A key as English displays it: without its context.</summary>
    public static string English(string key)
    {
        int i = key.IndexOf(Context, StringComparison.Ordinal);
        return i < 0 ? key : key[..i];
    }

    /// <summary>Text in the wanted language (English is the source; a missing translation: English). Data is returned as it is.</summary>
    public static string T(string text, string lang)
    {
        if (KeyOf(text) is not { } key)
        {
            return text;
        }

        return lang != "en" && Dictionary(lang).TryGetValue(key, out var t) && t.Length > 0 ? t : English(key);
    }

    /// <summary>Template translated then filled ({0}, {1}… replaced by the parameters; a packed parameter is rendered too).</summary>
    public static string T(string text, string lang, params object?[] args)
    {
        var a = new string[args.Length];
        for (int i = 0; i < args.Length; i++)
        {
            a[i] = args[i] is string s && IsPacked(s) ? Render(s, lang) : Invariant(args[i]);
        }

        return Fill(T(text, lang), a);
    }

    /// <summary>Label passed as a parameter and translated too when rendered (name of a method, of a language…).</summary>
    public static string Translatable(string text) => Mark + JsonSerializer.Serialize(new[] { text }, Json);

    /// <summary>Packed message: English template and parameters, translated only when rendered.</summary>
    /// <remarks>Un paramètre texte déjà emballé (ou <see cref="Translatable"/>) est imbriqué tel quel ; les autres sont figés (culture invariante).</remarks>
    public static string Pack(string text, params object?[] args)
    {
        if (args.Length == 0)
        {
            return text;
        }

        var arr = new JsonArray { text };
        foreach (var a in args)
        {
            arr.Add(a is string s && IsPacked(s) && TryParsePacked(s) is { } node ? node : JsonValue.Create(Invariant(a)));
        }

        return Mark + arr.ToJsonString(Json);
    }

    /// <summary>Textes (emballés ou non) mis bout à bout avec un séparateur, chacun rendu dans la langue du lecteur.</summary>
    public static string Join(string separator, IReadOnlyList<string> parts)
    {
        var tpl = new System.Text.StringBuilder();
        for (int i = 0; i < parts.Count; i++)
        {
            tpl.Append(i > 0 ? separator : string.Empty).Append('{').Append(i.ToString(CultureInfo.InvariantCulture)).Append('}');
        }

        var args = new object?[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            args[i] = IsPacked(parts[i]) ? parts[i] : Translatable(parts[i]);
        }

        return parts.Count == 1 ? parts[0] : Pack(tpl.ToString(), args);
    }

    /// <summary>Le texte est un message emballé.</summary>
    public static bool IsPacked(string? s) => s is { Length: > 1 } && s[0] == Mark && s[1] == '[';

    // message emballé lu comme tableau JSON ; une donnée qui en a seulement l'air (titre venu des métadonnées) : null,
    // gardée comme texte
    private static JsonNode? TryParsePacked(string s)
    {
        try
        {
            return JsonNode.Parse(s[1..]) is JsonArray a && a.Count > 0 && a[0] is JsonValue v && v.TryGetValue<string>(out _) ? a : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Rendu d'un texte (emballé ou non) dans la langue voulue ; un texte simple est traduit s'il est connu.</summary>
    public static string Render(string? packed, string lang)
    {
        if (string.IsNullOrEmpty(packed))
        {
            return string.Empty;
        }

        if (!IsPacked(packed))
        {
            return T(packed, lang);
        }

        try
        {
            return JsonNode.Parse(packed[1..]) is JsonArray arr ? RenderArray(arr, lang) : packed;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            // une donnée qui en a seulement l'air (titre venu des métadonnées : tableau JSON sans texte en tête…)
            return packed[1..];
        }
    }

    private static string RenderArray(JsonArray arr, string lang)
    {
        if (arr.Count == 0)
        {
            return string.Empty;
        }

        var tpl = arr[0]?.GetValue<string>() ?? string.Empty;
        if (arr.Count == 1)
        {
            return T(tpl, lang);
        }

        var args = new string[arr.Count - 1];
        for (int i = 1; i < arr.Count; i++)
        {
            args[i - 1] = arr[i] switch
            {
                JsonArray nested => RenderArray(nested, lang),
                JsonValue v when v.TryGetValue<string>(out var s) => s,
                var n => n?.ToJsonString() ?? string.Empty,
            };
        }

        return Fill(T(tpl, lang), args);
    }

    private static string Invariant(object? a) => Convert.ToString(a, CultureInfo.InvariantCulture) ?? string.Empty;

    /// <summary>Remplit {0}, {1}… en une passe : un paramètre qui contient lui-même « {1} » n'est pas re-rempli.</summary>
    private static string Fill(string s, string[] args)
    {
        if (args.Length == 0 || s.IndexOf('{', StringComparison.Ordinal) < 0)
        {
            return s;
        }

        var sb = new System.Text.StringBuilder(s.Length + 32);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '{')
            {
                int j = s.IndexOf('}', i + 1);
                if (j > i + 1 && int.TryParse(s.AsSpan(i + 1, j - i - 1), NumberStyles.None, CultureInfo.InvariantCulture, out int k) && k < args.Length)
                {
                    sb.Append(args[k]);
                    i = j;
                    continue;
                }
            }

            sb.Append(s[i]);
        }

        return sb.ToString();
    }

    private static IReadOnlyDictionary<string, string> Load(string resource)
    {
        using var s = typeof(Texts).Assembly.GetManifestResourceStream(resource);
        if (s is null)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        using var r = new StreamReader(s);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(r.ReadToEnd()) ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }
}
