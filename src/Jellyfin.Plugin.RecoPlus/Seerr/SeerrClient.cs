using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Seerr;

/// <summary>Seerr error with a readable message (never the key).</summary>
public sealed class SeerrException : Exception
{
    /// <summary>Error of a call to Seerr, with its message to translate.</summary>
    /// <param name="packed">Packed message (<see cref="Texts.Pack"/>); <see cref="Exception.Message"/> is its English rendering (log).</param>
    /// <param name="status">HTTP code, if any.</param>
    /// <param name="outcome">Seerr's answer to a request itself (see <see cref="Outcome"/>).</param>
    public SeerrException(string packed, HttpStatusCode? status = null, bool outcome = false)
        : base(Texts.Render(packed, "en"))
    {
        Packed = packed;
        Status = status;
        Outcome = outcome;
    }

    /// <summary>
    /// Seerr's answer to a request itself (refused by the account's rights or quota, already requested, nothing to
    /// request): shown to the account that asked. Any other error (address, key, redirect, Seerr down) is the
    /// administrator's: its detail, which names Seerr's address and paths, never goes to an account.
    /// </summary>
    public bool Outcome { get; }

    /// <summary>Longest text of Seerr's own kept in a message (Seerr is outside: its answer is bounded).</summary>
    public const int MaxSeerrText = 200;

    /// <summary>Packed message, to render in the reader's language.</summary>
    public string Packed { get; }

    /// <summary>Message of an error to show: packed for a Seerr error, as is otherwise.</summary>
    public static string TextOf(Exception ex) => ex is SeerrException s ? s.Packed : ex.Message;

    /// <summary>HTTP code, if any.</summary>
    public HttpStatusCode? Status { get; }
}

/// <summary>Seerr account linked to a Jellyfin account.</summary>
public sealed record SeerrUser(int Id, string JellyfinUserId, string Name);

/// <summary>Demande Seerr.</summary>
public sealed record SeerrRequest(int RequestedBy, string MediaType, int TmdbId, int RequestStatus, int MediaStatus, DateTime CreatedAt);

/// <summary>Seerr's state of a title (« mediaInfo.status »).</summary>
public static class SeerrMedia
{
    /// <summary>
    /// Seerr already has the title: pending (2), processing (3), partially available (4), available (5) or blocklisted
    /// (6). Such a title is never offered outside the library (the home script's stillProposable says the same).
    /// </summary>
    public static bool Handled(int status) => status is >= 2 and <= 6;
}

/// <summary>Title of an account's Seerr watchlist.</summary>
public sealed record SeerrWatch(string MediaType, int TmdbId, DateTime CreatedAt);

/// <summary>Result of a TMDb list (recommendations, similar, discovery, saga, filmography).</summary>
/// <remarks><c>Genres</c>: TMDb genre identifiers of the title's kind; null when the list does not give them (or cache from before 1.0.48).</remarks>
public sealed record SeerrResult(string MediaType, int TmdbId, string Name, bool Adult, int MediaStatus, double Vote, string? PosterPath, string? Date, int VoteCount = 0, double Popularity = 0, IReadOnlyList<int>? Genres = null);

/// <summary>Named TMDb element (genre, keyword, person, studio, network).</summary>
public sealed record SeerrRef(int Id, string Name);

/// <summary>Detail page of a TMDb title (what the engine and parental control need).</summary>
public sealed class SeerrDetails
{
    /// <summary>Version of the detail page format: a page of an older format is read again.</summary>
    public const int CurrentFormat = 4;

    /// <summary>
    /// Minimum format accepted in cache: 3 for a film (length, 1.0.29: short films set aside), 4 for a series (1.7.0:
    /// start of the current season, for the lists of the moment).
    /// </summary>
    public static int MinFormat(string mediaType) => mediaType == "movie" ? 3 : 4;

    /// <summary>Format of this page (0: written by a version before 1.0.15).</summary>
    public int Format { get; init; }

    public required string MediaType { get; init; }

    public required int TmdbId { get; init; }

    public string Name { get; init; } = string.Empty;

    public int? Year { get; init; }

    public bool Adult { get; init; }

    public int MediaStatus { get; init; }

    public double Vote { get; init; }

    public string? PosterPath { get; init; }

    /// <summary>TMDb backdrop image (landscape cards).</summary>
    public string? BackdropPath { get; init; }

    public List<string> Genres { get; init; } = new();

    public List<string> Keywords { get; init; } = new();

    public List<string> Studios { get; init; } = new();

    public List<string> Actors { get; init; } = new();

    public List<string> Directors { get; init; } = new();

    public List<string> Writers { get; init; } = new();

    public List<string> Creators { get; init; } = new();

    public int EpisodeCount { get; init; }

    public int? CollectionId { get; init; }

    /// <summary>Genres with their TMDb identifier (exploration by genre).</summary>
    public List<SeerrRef> GenreRefs { get; init; } = new();

    /// <summary>Keywords with their TMDb identifier (exploration by theme).</summary>
    public List<SeerrRef> KeywordRefs { get; init; } = new();

    /// <summary>Directors, creators and writers with their TMDb identifier (exploration by author).</summary>
    public List<SeerrRef> PeopleRefs { get; init; } = new();

    /// <summary>Studios (films) or networks (series) with their TMDb identifier (exploration by studio).</summary>
    public List<SeerrRef> StudioRefs { get; init; } = new();

    /// <summary>Number of TMDb votes (null: page read by an old version, to read again).</summary>
    public int? VoteCount { get; init; }

    /// <summary>A film's length in minutes (null: unknown, or page read by an earlier version).</summary>
    public int? Runtime { get; init; }

    /// <summary>Release or first air date (yyyy-mm-dd).</summary>
    public string? ReleaseDate { get; init; }
    /// <summary>Series: start of the current season, the most recent already started (yyyy-mm-dd; specials excluded), otherwise null.</summary>
    public string? SeasonStart { get; init; }

    /// <summary>Langue originale (ISO 639-1).</summary>
    public string? OriginalLanguage { get; init; }

    /// <summary>Production countries (names, like Jellyfin).</summary>
    public List<string> Countries { get; init; } = new();

    /// <summary>Rating per country (ISO 3166-1): « FR » → « 12 ».</summary>
    public Dictionary<string, string> Certifications { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Films: first release per country (ISO 3166-1 → yyyy-mm-dd; theatrical, digital, TV, see <see cref="Releases"/>);
    /// null: series, or page read by an earlier version.
    /// </summary>
    public Dictionary<string, string>? LocalReleases { get; init; }

    public DateTime FetchedAt { get; init; } = DateTime.UtcNow;

    /// <summary>TMDb language the page was read in (its name and genres are in it); null: read before 1.8.0.</summary>
    public string? Language { get; init; }

    /// <summary>
    /// The cached page can still be used: younger than <paramref name="ttl"/>, of a recent enough format, with what the
    /// caller needs, and read in the TMDb language asked (a page in another language would mix names and genres of two
    /// languages after the setting changes; a page read before 1.8.0 is kept until it expires).
    /// </summary>
    public bool UsableFor(string language, DateTime now, TimeSpan ttl, bool requireVotes, bool requireLocalReleases)
        => now - FetchedAt < ttl && Format >= MinFormat(MediaType) && InLanguage(language) && Has(requireVotes, requireLocalReleases);

    // read in that language, or before the language was recorded
    private bool InLanguage(string language) => Language is null || Language == language;

    // what the caller needs is there (pages of older versions lack the votes or a film's release dates per country)
    private bool Has(bool votes, bool localReleases) => (!votes || VoteCount is not null) && (!localReleases || MediaType != "movie" || LocalReleases is not null);
}

/// <summary>
/// Seerr client (API v1, API key; X-Api-User to act on behalf of an account with ITS rights and quotas).
/// Does not depend on Jellyfin: testable alone.
/// </summary>
public sealed class SeerrClient
{
    /// <summary>Named HTTP client of Seerr (no redirect followed, see the service registration).</summary>
    public const string HttpName = "RecoPlusSeerr";

    /// <summary>Largest size of a Seerr answer (a detail page or a list page weighs a few hundred KB).</summary>
    public const long MaxResponseBytes = 16 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly Uri _base;
    private readonly string _key;

    public SeerrClient(HttpClient http, string baseUrl, string apiKey)
    {
        if (!Uri.TryCreate(baseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var b) || (b.Scheme != "http" && b.Scheme != "https"))
        {
            throw new SeerrException("Invalid Seerr URL (expected: http(s)://host:port)");
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new SeerrException("Seerr API key not set");
        }

        _http = http;
        _base = b;
        _key = apiKey;
    }

    /// <summary>
    /// Redirect (not followed: the API key would go with it): a clear error, with the address to store instead (without
    /// its query, which could carry something else).
    /// </summary>
    private static void Redirected(HttpResponseMessage res)
    {
        if ((int)res.StatusCode is >= 300 and < 400)
        {
            var to = res.Headers.Location is { } l ? (l.IsAbsoluteUri ? l.GetLeftPart(UriPartial.Path) : l.OriginalString.Split('?')[0]) : "?";
            throw new SeerrException(Texts.Pack("Seerr redirects to {0}: save this address as the Seerr URL", to), res.StatusCode);
        }
    }

    private async Task<JsonElement> Get(string path, CancellationToken ct, int? asUser = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(_base, path.TrimStart('/')));
        req.Headers.Add("X-Api-Key", _key);
        if (asUser is int u)
        {
            req.Headers.Add("X-Api-User", u.ToString(CultureInfo.InvariantCulture));
        }

        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        Redirected(res);
        var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
        {
            throw new SeerrException(Texts.Pack("Seerr answered {0} on {1}", (int)res.StatusCode, path.Split('?')[0]), res.StatusCode);
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new SeerrException(Texts.Pack("non-JSON response on {0} (wrong URL?)", path.Split('?')[0]));
        }
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;

    // date yyyy-mm-dd at the start of a value, otherwise null
    private static string? Day(string s) => s.Length >= 10 && DateTime.TryParseExact(s[..10], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
        System.Globalization.DateTimeStyles.None, out _) ? s[..10] : null;

    private static int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    private static double Dbl(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static IEnumerable<JsonElement> Arr(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();

    private static int MediaStatusOf(JsonElement e)
        => e.TryGetProperty("mediaInfo", out var m) && m.ValueKind == JsonValueKind.Object ? Int(m, "status") : 0;

    /// <summary>Seerr's version (and key check: /status is public, /auth/me is not).</summary>
    public async Task<string> CheckAsync(CancellationToken ct)
    {
        var st = await Get("api/v1/status", ct).ConfigureAwait(false);
        var me = await Get("api/v1/auth/me", ct).ConfigureAwait(false);
        if (Int(me, "id") == 0)
        {
            throw new SeerrException("API key rejected");
        }

        return Str(st, "version");
    }

    /// <summary>Every Seerr account linked to a Jellyfin account.</summary>
    public async Task<List<SeerrUser>> UsersAsync(CancellationToken ct)
    {
        var res = new List<SeerrUser>();
        for (int skip = 0; skip < 10_000; skip += 100)
        {
            var page = await Get($"api/v1/user?take=100&skip={skip}", ct).ConfigureAwait(false);
            var items = Arr(page, "results").ToList();
            foreach (var u in items)
            {
                var jf = NormalizeGuid(Str(u, "jellyfinUserId"));
                if (jf is not null)
                {
                    res.Add(new SeerrUser(Int(u, "id"), jf, Str(u, "displayName")));
                }
            }

            if (items.Count < 100)
            {
                break;
            }
        }

        return res;
    }

    /// <summary>Every request (every status).</summary>
    public async Task<List<SeerrRequest>> RequestsAsync(CancellationToken ct)
    {
        var res = new List<SeerrRequest>();
        for (int skip = 0; skip < 100_000; skip += 100)
        {
            var page = await Get($"api/v1/request?take=100&skip={skip}&filter=all&sort=added", ct).ConfigureAwait(false);
            var items = Arr(page, "results").ToList();
            foreach (var r in items)
            {
                if (!r.TryGetProperty("media", out var m) || m.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                int by = r.TryGetProperty("requestedBy", out var rb) && rb.ValueKind == JsonValueKind.Object ? Int(rb, "id") : 0;
                var created = DateTime.TryParse(Str(r, "createdAt"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var c) ? c : DateTime.UtcNow;
                var type = Str(m, "mediaType");
                if (Int(m, "tmdbId") > 0 && (type == "movie" || type == "tv"))
                {
                    res.Add(new SeerrRequest(by, type, Int(m, "tmdbId"), Int(r, "status"), Int(m, "status"), created));
                }
            }

            if (items.Count < 100)
            {
                break;
            }
        }

        return res;
    }

    /// <summary>
    /// Watchlist of a Seerr account (20 per page, 25 pages at most). Entries without a date (Plex list) are ignored: an
    /// intention without a date cannot age.
    /// </summary>
    public async Task<List<SeerrWatch>> WatchlistAsync(int seerrUserId, CancellationToken ct)
    {
        var res = new List<SeerrWatch>();
        for (int page = 1; page <= 25; page++)
        {
            var j = await Get($"api/v1/user/{seerrUserId}/watchlist?page={page}", ct).ConfigureAwait(false);
            foreach (var r in Arr(j, "results"))
            {
                var type = Str(r, "mediaType");
                int tmdb = Int(r, "tmdbId");
                if (tmdb > 0 && (type == "movie" || type == "tv")
                    && DateTime.TryParse(Str(r, "createdAt"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var c))
                {
                    res.Add(new SeerrWatch(type, tmdb, c));
                }
            }

            if (page >= Int(j, "totalPages"))
            {
                break;
            }
        }

        return res;
    }

    /// <summary>TMDb recommendations or similar titles (one page of results, about 20 titles).</summary>
    public async Task<List<SeerrResult>> RelatedAsync(string mediaType, int tmdbId, string relation, string language, int page, CancellationToken ct)
    {
        var j = await Get($"api/v1/{mediaType}/{tmdbId}/{relation}?page={Math.Clamp(page, 1, 10)}&language={Uri.EscapeDataString(language)}", ct).ConfigureAwait(false);
        return MapResults(Arr(j, "results"), mediaType);
    }

    /// <summary>Titles of a TMDb list (public for the tests); each title's kind comes from the title, otherwise from the list.</summary>
    public static List<SeerrResult> MapResults(IEnumerable<JsonElement> items, string defaultType)
        => items.Select(r =>
            {
                var type = Str(r, "mediaType") is { Length: > 0 } t ? t : defaultType;
                bool movie = type == "movie";
                return new SeerrResult(type, Int(r, "id"), Str(r, movie ? "title" : "name"), Bool(r, "adult"), MediaStatusOf(r),
                    Dbl(r, "voteAverage"), Str(r, "posterPath"), Str(r, movie ? "releaseDate" : "firstAirDate"), Int(r, "voteCount"), Dbl(r, "popularity"),
                    r.TryGetProperty("genreIds", out var g) && g.ValueKind == JsonValueKind.Array
                        ? g.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out _)).Select(x => x.GetInt32()).ToList()
                        : null);
            })
            .Where(r => r.TmdbId > 0 && r.MediaType is "movie" or "tv")
            .ToList();

    /// <summary>
    /// TMDb discovery (films or series): <paramref name="query"/> = Seerr parameters (genre, keywords, studio, network,
    /// sortBy, voteAverageGte, voteCountGte, language = ORIGINAL language or « all »…). One page.
    /// </summary>
    public async Task<List<SeerrResult>> DiscoverAsync(string mediaType, IReadOnlyDictionary<string, string> query, int page, CancellationToken ct)
    {
        var qs = string.Join("&", query.Where(kv => !string.IsNullOrEmpty(kv.Value)).OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
        var j = await Get($"api/v1/discover/{(mediaType == "tv" ? "tv" : "movies")}?page={Math.Clamp(page, 1, 500)}" + (qs.Length > 0 ? "&" + qs : string.Empty), ct).ConfigureAwait(false);
        return MapResults(Arr(j, "results"), mediaType == "tv" ? "tv" : "movie");
    }

    /// <summary>
    /// A page of a Seerr TMDb list: « trending » (<paramref name="query"/> = mediaType and timeWindow), « movies » / « tv »
    /// (popular: discovery sorted by popularity), « movies/upcoming » / « tv/upcoming » (upcoming).
    /// </summary>
    /// <param name="original">Discovery only: original language asked (ISO 639-1), instead of all.</param>
    public async Task<List<SeerrResult>> ListAsync(string list, string query, string defaultType, string language, int page, CancellationToken ct, string? original = null)
    {
        // discovery (« movies », « tv »): Seerr reads `language` as the titles' ORIGINAL language (the display language is its
        // account's); « all » also lifts its « discovery language » setting. With the server's language, the popular titles of
        // a French server were only French series (Oggy, Miraculous…). Seerr v3.5.2, server/routes/discover.ts:
        // `originalLanguage: query.language`.
        var lang = list is "movies" or "tv" ? (original is { Length: 2 } o && o.All(char.IsAsciiLetterLower) ? o : "all") : language;
        var j = await Get($"api/v1/discover/{list}?page={Math.Clamp(page, 1, 20)}&language={Uri.EscapeDataString(lang)}" + (query.Length > 0 ? "&" + query : string.Empty), ct).ConfigureAwait(false);
        return MapResults(Arr(j, "results"), defaultType);
    }

    /// <summary>Films of a TMDb saga, by release date.</summary>
    public async Task<List<SeerrResult>> CollectionAsync(int collectionId, CancellationToken ct)
    {
        var j = await Get($"api/v1/collection/{collectionId}", ct).ConfigureAwait(false);
        return MapResults(Arr(j, "parts"), "movie");
    }

    /// <summary>Titles a person directed, created or wrote (TMDb filmography, without their acting roles).</summary>
    public async Task<List<SeerrResult>> PersonWorksAsync(int personId, CancellationToken ct)
    {
        var j = await Get($"api/v1/person/{personId}/combined_credits", ct).ConfigureAwait(false);
        return MapResults(Arr(j, "crew").Where(IsAuthorCredit), "movie").DistinctBy(r => r.MediaType + ":" + r.TmdbId).ToList();
    }

    /// <summary>Author credit: direction, creation, writing (not the rest of the crew).</summary>
    public static bool IsAuthorCredit(JsonElement c)
        => Str(c, "job") is "Director" or "Creator" or "Screenplay" or "Writer" or "Story" or "Novel" or "Original Story" or "Series Composition";   // i18n:skip (valeurs TMDb)

    /// <summary>Detail page.</summary>
    public async Task<SeerrDetails> DetailsAsync(string mediaType, int tmdbId, string language, CancellationToken ct)
    {
        var d = await Get($"api/v1/{mediaType}/{tmdbId}?language={Uri.EscapeDataString(language)}", ct).ConfigureAwait(false);
        return ParseDetails(mediaType, tmdbId, d, language);
    }

    /// <summary>Parses a detail page (public for the tests).</summary>
    public static SeerrDetails ParseDetails(string mediaType, int tmdbId, JsonElement d, string? language = null)
    {
        bool movie = mediaType == "movie";
        var date = Str(d, movie ? "releaseDate" : "firstAirDate");
        int? year = date.Length >= 4 && int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var y) ? y : null;
        var credits = d.TryGetProperty("credits", out var cr) ? cr : default;
        var cast = credits.ValueKind == JsonValueKind.Object ? Arr(credits, "cast").OrderBy(c => Int(c, "order")).Select(c => Str(c, "name")).Where(n => n.Length > 0).Distinct().ToList() : new();
        var crew = credits.ValueKind == JsonValueKind.Object ? Arr(credits, "crew").ToList() : new();
        var (certs, local) = CountryReleases(d, movie);

        int? coll = movie && d.TryGetProperty("collection", out var co) && co.ValueKind == JsonValueKind.Object && Int(co, "id") > 0 ? Int(co, "id") : null;
        static List<SeerrRef> Refs(IEnumerable<JsonElement> items)
            => items.Select(g => new SeerrRef(Int(g, "id"), Str(g, "name"))).Where(r => r.Id > 0 && r.Name.Length > 0).DistinctBy(r => r.Id).ToList();
        var authors = crew.Where(IsAuthorCredit).Concat(Arr(d, "createdBy"));
        return new SeerrDetails
        {
            Format = SeerrDetails.CurrentFormat,
            Language = language,
            GenreRefs = Refs(Arr(d, "genres")),
            KeywordRefs = Refs(Arr(d, "keywords")),
            PeopleRefs = Refs(authors),
            StudioRefs = Refs(movie ? Arr(d, "productionCompanies") : Arr(d, "networks")),
            MediaType = mediaType,
            TmdbId = tmdbId,
            Name = Str(d, movie ? "title" : "name"),
            Year = year,
            Adult = Bool(d, "adult"),
            MediaStatus = MediaStatusOf(d),
            Vote = Dbl(d, "voteAverage"),
            PosterPath = Str(d, "posterPath"),
            BackdropPath = Str(d, "backdropPath") is { Length: > 0 } bp ? bp : null,
            Genres = Arr(d, "genres").Select(g => Str(g, "name")).Where(n => n.Length > 0).ToList(),
            Keywords = Arr(d, "keywords").Select(g => Str(g, "name")).Where(n => n.Length > 0).ToList(),
            Studios = (movie ? Arr(d, "productionCompanies") : Arr(d, "networks")).Select(g => Str(g, "name")).Where(n => n.Length > 0).ToList(),
            Actors = cast,
            Directors = crew.Where(c => Str(c, "job") == "Director").Select(c => Str(c, "name")).Distinct().ToList(),
            Writers = crew.Where(c => Str(c, "job") is "Screenplay" or "Writer").Select(c => Str(c, "name")).Distinct().ToList(),
            Creators = Arr(d, "createdBy").Select(c => Str(c, "name")).Where(n => n.Length > 0).ToList(),
            EpisodeCount = Int(d, "numberOfEpisodes"),
            CollectionId = coll,
            Certifications = certs,
            LocalReleases = local,
            VoteCount = d.TryGetProperty("voteCount", out var vc) && vc.ValueKind == JsonValueKind.Number && vc.TryGetInt32(out var vcn) ? vcn : null,
            ReleaseDate = date.Length >= 10 ? date[..10] : null,
            SeasonStart = movie ? null : Arr(d, "seasons").Where(x => Int(x, "seasonNumber") > 0).Select(x => Day(Str(x, "airDate")))
                .Where(x => x is not null && string.CompareOrdinal(x, DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)) <= 0)
                .Max(StringComparer.Ordinal),
            Runtime = movie && Int(d, "runtime") is > 0 and var rt ? rt : null,
            OriginalLanguage = Str(d, "originalLanguage") is { Length: > 0 } ol ? ol : null,
            Countries = Arr(d, "productionCountries").Select(c => Str(c, "name")).Where(n => n.Length > 0).ToList(),
        };
    }

    // ratings by country (a series' content ratings, a film's theatrical one first) and a film's first release by country
    private static (Dictionary<string, string> Certs, Dictionary<string, string>? Local) CountryReleases(JsonElement d, bool movie)
    {
        var certs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var local = movie ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : null;
        if (movie && d.TryGetProperty("releases", out var rel))
        {
            foreach (var c in Arr(rel, "results"))
            {
                // first release kept in this country (ISO dates: the text order is the dates' order)
                var first = Arr(c, "release_dates").Where(r => Array.IndexOf(Releases.Types, Int(r, "type")) >= 0)
                    .Select(r => Str(r, "release_date")).Where(x => Releases.Parse(x) is not null).Select(x => x[..10])
                    .OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault();
                if (first is not null && Regions.Clean(Str(c, "iso_3166_1")) is { } where)
                {
                    local![where] = first;
                }

                // like Jellyfin Enhanced: the theatrical release (type 3) first, otherwise the first rating
                var dates = Arr(c, "release_dates").ToList();
                var cert = dates.Where(r => Int(r, "type") == 3).Select(r => Str(r, "certification")).FirstOrDefault(x => x.Length > 0)
                           ?? dates.Select(r => Str(r, "certification")).FirstOrDefault(x => x.Length > 0);
                if (cert is not null)
                {
                    certs[Str(c, "iso_3166_1")] = cert;
                }
            }
        }
        else if (!movie && d.TryGetProperty("contentRatings", out var cra))
        {
            foreach (var c in Arr(cra, "results"))
            {
                var r = Str(c, "rating");
                if (r.Length > 0)
                {
                    certs[Str(c, "iso_3166_1")] = r;
                }
            }
        }

        return (certs, local);
    }

    /// <summary>Creates a request on behalf of the Seerr account `asUser` (its rights, its quotas, its automatic approval).</summary>
    public async Task<int> RequestAsync(int asUser, string mediaType, int tmdbId, CancellationToken ct)
    {
        var body = mediaType == "tv"
            ? JsonSerializer.Serialize(new { mediaType, mediaId = tmdbId, seasons = "all" })
            : JsonSerializer.Serialize(new { mediaType, mediaId = tmdbId });
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(_base, "api/v1/request"))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("X-Api-Key", _key);
        req.Headers.Add("X-Api-User", asUser.ToString(CultureInfo.InvariantCulture));
        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        Redirected(res);
        var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (res.StatusCode == HttpStatusCode.Created)
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                return Int(doc.RootElement, "id");
            }
            catch (JsonException)
            {
                return 0; // request created, unreadable answer: the request exists anyway
            }
        }

        string msg = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(text);
            msg = new string(Str(doc.RootElement, "message").Where(c => !char.IsControl(c)).Take(SeerrException.MaxSeerrText).ToArray());
        }
        catch (JsonException)
        {
            // an error answer that is not JSON (a proxy's HTML page…): empty message, the HTTP code is enough
        }

        throw (int)res.StatusCode switch
        {
            403 => new SeerrException(msg.Length > 0 ? Texts.Pack("request refused by Seerr (permissions or quota): {0}", msg) : "request refused by Seerr (permissions or quota)", res.StatusCode, outcome: true),
            409 => new SeerrException("already requested", res.StatusCode, outcome: true),
            202 => new SeerrException("nothing to request (seasons already available)", res.StatusCode, outcome: true),
            _ => new SeerrException(msg.Length > 0 ? Texts.Pack("Seerr answered {0}: {1}", (int)res.StatusCode, msg) : Texts.Pack("Seerr answered {0}", (int)res.StatusCode), res.StatusCode),
        };
    }

    /// <summary>Jellyfin Guid normalized in lowercase « N » format, or null.</summary>
    public static string? NormalizeGuid(string? s) => Guid.TryParse(s, out var g) ? g.ToString("N") : null;
}
