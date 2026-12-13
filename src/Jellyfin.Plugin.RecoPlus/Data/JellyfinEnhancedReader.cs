using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>What the account said explicitly in Jellyfin Enhanced.</summary>
public sealed class ExplicitFeedback
{
    /// <summary>Library titles hidden everywhere (« not interested »), Jellyfin identifiers in « N » format.</summary>
    public HashSet<string> HiddenItems { get; } = new(StringComparer.Ordinal);

    /// <summary>Hidden titles found by TMDb (« movie:123 », « tv:456 »): library or Seerr catalogue.</summary>
    public HashSet<string> HiddenTmdb { get; } = new(StringComparer.Ordinal);

    /// <summary>Review ratings (1 to 5) by TMDb (« movie:123 », « tv:456 »).</summary>
    public Dictionary<string, double> Ratings { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Reads, read-only, Jellyfin Enhanced's hidden items and rated reviews (JSON files of its configuration).
/// Format missing or unexpected: nothing is read, the status says so, the rest of the plugin does not depend on it.
/// </summary>
public sealed class JellyfinEnhancedReader
{
    private const long MaxBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private readonly string _base;
    private readonly ILogger<JellyfinEnhancedReader> _log;

    /// <summary>Reader of Jellyfin Enhanced's files (hidden items and reviews), writing nothing there.</summary>
    /// <param name="basePath">Jellyfin Enhanced's configuration folder (plugins/configurations/Jellyfin.Plugin.JellyfinEnhanced).</param>
    public JellyfinEnhancedReader(string basePath, ILogger<JellyfinEnhancedReader> log)
    {
        _base = basePath;
        _log = log;
    }

    /// <summary>Readable status (configuration page; packed: <see cref="Texts.Pack"/>).</summary>
    public string State { get; private set; } = "not read";

    /// <summary>Each account's explicit feedback (key: identifier in « N » format).</summary>
    public Dictionary<string, ExplicitFeedback> ReadAll(IEnumerable<Guid> users)
    {
        var res = new Dictionary<string, ExplicitFeedback>(StringComparer.Ordinal);
        if (!Directory.Exists(_base))
        {
            State = "Jellyfin Enhanced missing: hidden titles and reviews not taken into account";
            return res;
        }

        int hidden = 0, ratings = 0, errors = 0;
        foreach (var u in users)
        {
            var key = u.ToString("N");
            var fb = new ExplicitFeedback();
            res[key] = fb;
            var file = Path.Join(_base, key, "hidden-content.json");
            try
            {
                if (Load<HiddenFile>(file) is { Items: not null } hf)
                {
                    foreach (var it in hf.Items.Values)
                    {
                        // only « hidden everywhere » says « not interested »; the other scopes only remove a home row
                        if (it is null || !string.Equals(it.HideScope ?? "global", "global", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var type = (it.Type ?? string.Empty).ToLowerInvariant();
                        if (type is not ("movie" or "series" or "tv"))
                        {
                            continue; // an episode or a season hidden is not a rejection of the series
                        }

                        if (Guid.TryParse(it.ItemId, out var g))
                        {
                            fb.HiddenItems.Add(g.ToString("N"));
                        }

                        if (TmdbOf(it.TmdbId) is int tmdb && tmdb > 0)
                        {
                            fb.HiddenTmdb.Add((type == "movie" ? "movie:" : "tv:") + tmdb);
                        }

                        hidden++;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidDataException)
            {
                errors++;
                _log.LogWarning("Reco+: unreadable Jellyfin Enhanced hidden titles for an account ({Msg})", ex.Message);
            }
        }

        try
        {
            if (Load<ReviewsFile>(Path.Join(_base, "reviews.json")) is { Reviews: not null } rf)
            {
                foreach (var r in rf.Reviews.Values)
                {
                    if (r?.Rating is not double v || v <= 0 || !Guid.TryParse(r.UserId, out var g) || TmdbOf(r.TmdbId) is not int tmdb
                        || !res.TryGetValue(g.ToString("N"), out var fb))
                    {
                        continue;
                    }

                    var mt = string.Equals(r.MediaType, "tv", StringComparison.OrdinalIgnoreCase) ? "tv:" : "movie:";
                    fb.Ratings[mt + tmdb] = Math.Clamp(v, 1, 5);
                    ratings++;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidDataException)
        {
            errors++;
            _log.LogWarning("Reco+: unreadable Jellyfin Enhanced reviews ({Msg})", ex.Message);
        }

        State = errors > 0
            ? Texts.Pack("read: {0} hidden titles, {1} star reviews, {2, plural, one {# unreadable file} other {# unreadable files}}", hidden, ratings, errors)
            : Texts.Pack("read: {0} hidden titles, {1} star reviews", hidden, ratings);
        return res;
    }

    /// <summary>TMDb identifier written as text or as a number depending on the versions.</summary>
    private static int? TmdbOf(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Number when e.TryGetInt32(out var n) && n > 0 => n,
        JsonValueKind.String when int.TryParse(e.GetString(), out var n) && n > 0 => n,
        _ => null,
    };

    private static T? Load<T>(string path)
        where T : class
    {
        var fi = new FileInfo(path);
        if (!fi.Exists || fi.Length == 0)
        {
            return null;
        }

        if (fi.Length > MaxBytes)
        {
            throw new InvalidDataException("file too large");   // i18n:skip (internal, never shown)
        }

        using var s = fi.OpenRead();
        return JsonSerializer.Deserialize<T>(s, Json);
    }

    private sealed class HiddenFile
    {
        public Dictionary<string, HiddenItem?>? Items { get; set; }
    }

    private sealed class HiddenItem
    {
        public string? ItemId { get; set; }

        public string? Type { get; set; }

        public JsonElement TmdbId { get; set; }

        public string? HideScope { get; set; }
    }

    private sealed class ReviewsFile
    {
        public Dictionary<string, Review?>? Reviews { get; set; }
    }

    private sealed class Review
    {
        public string? UserId { get; set; }

        public JsonElement TmdbId { get; set; }

        public string? MediaType { get; set; }

        public double? Rating { get; set; }
    }
}
