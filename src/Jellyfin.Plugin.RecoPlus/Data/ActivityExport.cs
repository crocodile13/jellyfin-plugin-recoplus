using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Export of the home activity, to study it off the server. Pseudonymized like the calibration's: accounts become u01,
/// u02…, and what was typed by hand in a section's settings (titles, tags, libraries) is emptied or numbered.
/// </summary>
public static class ActivityExport
{
    /// <summary>The export as JSON.</summary>
    /// <param name="events">Events per account (<see cref="HomeActivity.Anonymous"/>: totals without an account).</param>
    /// <param name="settings">Settings kept: fingerprint → (section, settings as JSON, first time seen).</param>
    /// <param name="now">Date of the export.</param>
    public static byte[] Write(IReadOnlyDictionary<string, List<HomeActivity.Event>> events, IReadOnlyDictionary<string, (string Section, string Json, double First)> settings, double now)
    {
        var names = events.Keys.Where(k => k != HomeActivity.Anonymous).OrderBy(k => k, StringComparer.Ordinal)
            .Select((k, i) => (k, n: "u" + (i + 1).ToString("00", CultureInfo.InvariantCulture))).ToDictionary(x => x.k, x => x.n, StringComparer.Ordinal);
        var typed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            format = 1,
            exported = Math.Floor(now),
            settings = settings.OrderBy(kv => kv.Value.First).ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .ToDictionary(kv => kv.Key, kv => new { section = kv.Value.Section, first = kv.Value.First, settings = Unnamed(kv.Value.Json, typed) }, StringComparer.Ordinal),
            accounts = events.ToDictionary(kv => names.GetValueOrDefault(kv.Key, "totals"), kv => kv.Value, StringComparer.Ordinal),
        });
    }

    // the same typed value has the same number everywhere: two settings can still be compared
    private static HomeSection? Unnamed(string json, Dictionary<string, string> typed)
    {
        HomeSection? s;
        try
        {
            s = JsonSerializer.Deserialize<HomeSection>(json);
        }
        catch (JsonException)
        {
            return null;   // written by another version: nothing of it is copied as is
        }

        List<string> Numbered(List<string>? values)
            => (values ?? new()).Select(v => typed.TryGetValue(v, out var n) ? n : typed[v] = "#" + (typed.Count + 1).ToString(CultureInfo.InvariantCulture)).ToList();

        if (s is not null)
        {
            (s.Title, s.TitleMovies, s.TitleSeries) = (string.Empty, string.Empty, string.Empty);
            (s.Tags, s.ExcludeTags) = (Numbered(s.Tags), Numbered(s.ExcludeTags));
            (s.Libraries, s.ExcludeLibraries) = (Numbered(s.Libraries), Numbered(s.ExcludeLibraries));
        }

        return s;
    }
}
