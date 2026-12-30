using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Export of the calibration dataset, to evaluate it off the server (test bench format: <c>prototype/</c> and tests).
/// Pseudonymized: accounts become u01, u02… (in the order of their identifier, without name or identifier), also in the
/// household reviews; tags are numbered. What stays: the library (titles, genres, studios, people, ratings, dates) and, per
/// account, what it did with each title, with its dates. No secret, no address, no device.
/// </summary>
public static class CalibrationExport
{
    /// <summary>Writes the dataset as JSON.</summary>
    public static void Write(Dataset ds, Stream output)
    {
        var alias = ds.Users.Keys.OrderBy(k => k, StringComparer.Ordinal)
            .Select((k, i) => (k, "u" + (i + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture)))
            .ToDictionary(x => x.k, x => x.Item2, StringComparer.Ordinal);
        using var w = new Utf8JsonWriter(output, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        w.WriteStartObject();
        w.WriteString("format", "reco-plus-calibration-1");
        w.WriteNumber("now", ds.Now);
        int utcHour = (int)(((ds.Now % 86400) + 86400) % 86400 / 3600);
        w.WriteNumber("utc_offset_hours", ((ds.HourOf(ds.Now) - utcHour + 36) % 24) - 12);   // time zone of the viewing hours

        var tags = TagNumbers(ds);
        w.WriteStartArray("titles");
        foreach (var t in ds.Titles.Values.OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            w.WriteStartObject();
            w.WriteString("id", t.Id);
            w.WriteString("kind", t.Kind == TitleKind.Movie ? "Movie" : "Series");
            w.WriteString("name", t.Name);
            Num(w, "year", t.Year);
            Strings(w, "genres", t.Genres);
            Strings(w, "tags", t.Tags.Select(tag => tags.GetValueOrDefault(tag.ToLowerInvariant(), tag)));
            Strings(w, "studios", t.Studios);
            w.WriteStartObject("people");
            foreach (var (role, names) in t.People)
            {
                Strings(w, role, names);
            }

            w.WriteEndObject();
            Num(w, "community", t.Community);
            Num(w, "added", t.Added);
            w.WriteNumber("episodes", t.EpisodeCount);
            Num(w, "released", t.Released);
            Num(w, "critic", t.Critic);
            Strings(w, "countries", t.Countries);
            w.WriteString("language", t.Language);   // null when unknown

            Num(w, "votes", t.Votes);
            w.WriteBoolean("external", t.External);
            w.WriteEndObject();
        }

        w.WriteEndArray();

        w.WriteStartObject("users");
        foreach (var (u, h) in ds.Users.OrderBy(kv => alias[kv.Key], StringComparer.Ordinal))
        {
            w.WriteStartArray(alias[u]);
            foreach (var x in h.Values.OrderBy(x => x.Title, StringComparer.Ordinal))
            {
                w.WriteStartObject();
                w.WriteString("title", x.Title);
                w.WriteNumber("start", x.Start);
                w.WriteNumber("last", x.Last);
                w.WriteNumber("completion", x.Completion);
                w.WriteBoolean("played", x.Played);
                w.WriteNumber("episodes", x.Episodes);
                w.WriteNumber("plays", x.Plays);
                w.WriteBoolean("fav", x.Favorite);
                w.WriteNumber("requested", x.Requested);
                w.WriteNumber("watchlisted", x.Watchlisted);
                w.WriteNumber("rewatch", x.Rewatch);
                w.WriteNumber("fav_seasons", x.FavSeasons);
                w.WriteNumber("fav_episodes", x.FavEpisodes);
                Num(w, "rating", x.Rating);
                w.WriteBoolean("hidden", x.Hidden);
                w.WriteNumber("hours", x.Hours);
                w.WriteBoolean("backfill", x.Backfill);
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }

        w.WriteEndObject();

        w.WriteStartObject("collections");
        foreach (var (id, items) in ds.Collections.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            Strings(w, id, items);
        }

        w.WriteEndObject();

        // collections that are not sagas (titles from several universes)
        w.WriteStartArray("thematic");
        foreach (var id in ds.Thematic.Order(StringComparer.Ordinal))
        {
            w.WriteStringValue(id);
        }

        w.WriteEndArray();

        w.WriteStartObject("reviews");
        foreach (var (title, by) in ds.Reviews.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            w.WriteStartObject(title);
            foreach (var (u, stars) in by.Where(kv => alias.ContainsKey(kv.Key)).OrderBy(kv => alias[kv.Key], StringComparer.Ordinal))
            {
                w.WriteNumber(alias[u], stars);
            }

            w.WriteEndObject();
        }

        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void Num(Utf8JsonWriter w, string name, double? v)
    {
        if (v is double d && double.IsFinite(d))
        {
            w.WriteNumber(name, d);
        }
        else
        {
            w.WriteNull(name);
        }
    }

    // a tag may be a note typed by hand (« for Emma »): numbered, in the same order; those the engine reads keep their name
    private static Dictionary<string, string> TagNumbers(Dataset ds)
        => ds.Titles.Values.SelectMany(t => t.Tags).Where(t => !Sagas.SequelTag(t) && !OtherVersions.RemakeTag(t)).Select(t => t.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal)
            .Select((t, i) => (t, "tag" + (i + 1).ToString("00000", System.Globalization.CultureInfo.InvariantCulture)))
            .ToDictionary(x => x.t, x => x.Item2, StringComparer.Ordinal);

    private static void Strings(Utf8JsonWriter w, string name, IEnumerable<string> values)
    {
        w.WriteStartArray(name);
        foreach (var v in values)
        {
            w.WriteStringValue(v);
        }

        w.WriteEndArray();
    }
}
