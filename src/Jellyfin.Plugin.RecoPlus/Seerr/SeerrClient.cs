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

    /// <summary>Items read in a page of 100 (Seerr's accounts and requests): what a page holds beyond is not Seerr's.</summary>
    private const int PageSize = 100;

    // bounds of one answer, far above TMDb's (a film's crew: a few hundred people): 16 MB of one list would be kept in memory
    private const int MaxItems = 5000;
    private const int MaxText = 500;
    private const double MaxNumber = 1e9;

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

    /// <summary>A call that failed, a timeout included (HttpClient cancels it), unless it is the computation that is cancelled.</summary>
    internal static bool Transient(Exception ex, CancellationToken ct)
        => ex is SeerrException or HttpRequestException or JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested);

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
        var body = await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);   // JSON is UTF-8, whatever character set the header names
        if (!res.IsSuccessStatusCode)
        {
            throw new SeerrException(Texts.Pack("Seerr answered {0} on {1}", (int)res.StatusCode, path.Split('?')[0]), res.StatusCode);
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                return doc.RootElement.Clone();
            }
        }
        catch (JsonException)
        {
            // not JSON: said below, like JSON that is not one of Seerr's answers
        }

        throw new SeerrException(Texts.Pack("non-JSON response on {0} (wrong URL?)", path.Split('?')[0]));
    }

    // nothing below throws, whatever the answer holds: a value of the wrong kind, out of range or unreadable is a missing one
    private static bool Prop(JsonElement e, string name, JsonValueKind kind, out JsonElement value)
    {
        value = default;
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out value) && value.ValueKind == kind;
    }

    /// <summary>Text of a value, without control characters (it goes to the log and to the pages) and of a bounded length.</summary>
    private static string Str(JsonElement e, string name)
    {
        if (!Prop(e, name, JsonValueKind.String, out var v))
        {
            return string.Empty;
        }

        try
        {
            var text = v.GetString() ?? string.Empty;
            return text.Length <= MaxText && !text.Any(char.IsControl) ? text : new string(text.Where(c => !char.IsControl(c)).Take(MaxText).ToArray());
        }
        catch (InvalidOperationException)
        {
            return string.Empty;   // half of a character (« \ud83d » alone): not a text
        }
    }

    // date yyyy-mm-dd at the start of a value, otherwise null
    private static string? Day(string s) => s.Length >= 10 && DateTime.TryParseExact(s[..10], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
        System.Globalization.DateTimeStyles.None, out _) ? s[..10] : null;

    private static int Int(JsonElement e, string name) => Prop(e, name, JsonValueKind.Number, out var v) && v.TryGetInt32(out var i) ? i : 0;

    // « 1e999 » is read as infinity, which no JSON file can store
    private static double Dbl(JsonElement e, string name)
        => Prop(e, name, JsonValueKind.Number, out var v) && v.TryGetDouble(out var d) && double.IsFinite(d) ? Math.Clamp(d, -MaxNumber, MaxNumber) : 0;

    private static double Vote(JsonElement e) => Math.Clamp(Dbl(e, "voteAverage"), 0, 10);

    private static bool Bool(JsonElement e, string name) => Prop(e, name, JsonValueKind.True, out _);

    private static IEnumerable<JsonElement> Arr(JsonElement e, string name, int max = MaxItems)
        => Prop(e, name, JsonValueKind.Array, out var v) ? v.EnumerateArray().Take(max) : Enumerable.Empty<JsonElement>();

    private static int MediaStatusOf(JsonElement e) => Prop(e, "mediaInfo", JsonValueKind.Object, out var m) ? Int(m, "status") : 0;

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
            var items = Arr(page, "results", PageSize).ToList();
            foreach (var u in items)
            {
                var jf = NormalizeGuid(Str(u, "jellyfinUserId"));
                if (jf is not null && Int(u, "id") is > 0 and var id)
                {
                    res.Add(new SeerrUser(id, jf, Str(u, "displayName")));
                }
            }

            if (items.Count < PageSize)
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
            var items = Arr(page, "results", PageSize).ToList();
            foreach (var r in items)
            {
                if (!Prop(r, "media", JsonValueKind.Object, out var m))
                {
                    continue;
                }

                int by = Prop(r, "requestedBy", JsonValueKind.Object, out var rb) ? Int(rb, "id") : 0;
                var created = DateTime.TryParse(Str(r, "createdAt"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var c) ? c : DateTime.UtcNow;
                var type = Str(m, "mediaType");
                if (Int(m, "tmdbId") > 0 && (type == "movie" || type == "tv"))
                {
                    res.Add(new SeerrRequest(by, type, Int(m, "tmdbId"), Int(r, "status"), Int(m, "status"), created));
                }
            }

            if (items.Count < PageSize)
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
                    Vote(r), Str(r, "posterPath"), Str(r, movie ? "releaseDate" : "firstAirDate"), Int(r, "voteCount"), Dbl(r, "popularity"),
                    Prop(r, "genreIds", JsonValueKind.Array, out _)
                        ? Arr(r, "genreIds").Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out _)).Select(x => x.GetInt32()).ToList()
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
        return ParseDetails(mediaType, tmdbId, d, language, Unread(d, mediaType, language) ? await EnglishName(mediaType, tmdbId, ct).ConfigureAwait(false) : null);
    }

    /// <summary>
    /// TMDb has no title in <paramref name="language"/> and gave the original one, in another script than the Latin one
    /// (Japanese, Korean, Russian…, even with English words in it): most readers cannot read it. An untranslated title in
    /// Latin letters is kept. The home script says the same of Jellyfin Enhanced's titles (named, in enhanced.js).
    /// </summary>
    public static bool Unread(JsonElement d, string mediaType, string language)
    {
        bool movie = mediaType == "movie";
        var name = Str(d, movie ? "title" : "name");
        return name == Str(d, movie ? "originalTitle" : "originalName") && Unreadable(name, Str(d, "originalLanguage"), language);
    }

    /// <summary>A name with letters of another script than the Latin one, for a reader of neither English nor the title's language.</summary>
    public static bool Unreadable(string name, string? original, string language)
        => !language.Split('-', '_')[0].Equals("en", StringComparison.OrdinalIgnoreCase) && OtherScript(name, original, language);

    /// <summary>A name with letters of another script than the Latin one, for a reader of another language than the title's.</summary>
    public static bool OtherScript(string name, string? original, string language)
        => name.Any(Foreign) && !language.Split('-', '_')[0].Equals(original, StringComparison.OrdinalIgnoreCase);

    // a letter of another script than the Latin one (whose last letters, Vietnamese among others, are at 1E00-1EFF)
    private static bool Foreign(char ch) => char.IsLetter(ch) && ch >= '\u0370' && ch is not (>= '\u1e00' and <= '\u1eff');

    // the English title of a detail page; null when TMDb has none, mostly in Latin letters, or does not answer: the original
    // one stays
    private async Task<string?> EnglishName(string mediaType, int tmdbId, CancellationToken ct)
    {
        try
        {
            var d = await Get($"api/v1/{mediaType}/{tmdbId}?language=en", ct).ConfigureAwait(false);
            var name = Str(d, mediaType == "movie" ? "title" : "name");
            return name.Any(char.IsLetter) && name.Count(Foreign) * 2 <= name.Count(char.IsLetter) ? name : null;
        }
        catch (Exception ex) when (Transient(ex, ct))
        {
            return null;
        }
    }

    /// <summary>Parses a detail page (public for the tests).</summary>
    /// <param name="mediaType">Kind of the title: « movie » or « tv ».</param>
    /// <param name="tmdbId">TMDb identifier.</param>
    /// <param name="d">Seerr's answer.</param>
    /// <param name="language">Language it was asked in.</param>
    /// <param name="name">Title that replaces the page's own (null: the page's).</param>
    public static SeerrDetails ParseDetails(string mediaType, int tmdbId, JsonElement d, string? language = null, string? name = null)
    {
        bool movie = mediaType == "movie";
        var date = Str(d, movie ? "releaseDate" : "firstAirDate");
        int? year = date.Length >= 4 && int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var y) ? y : null;
        var credits = Prop(d, "credits", JsonValueKind.Object, out var cr) ? cr : default;
        var cast = Arr(credits, "cast").OrderBy(c => Int(c, "order")).Select(c => Str(c, "name")).Where(n => n.Length > 0).Distinct().ToList();
        var crew = Arr(credits, "crew").ToList();
        var (certs, local) = CountryReleases(d, movie);

        int? coll = movie && Prop(d, "collection", JsonValueKind.Object, out var co) && Int(co, "id") > 0 ? Int(co, "id") : null;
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
            Name = name ?? Str(d, movie ? "title" : "name"),
            Year = year,
            Adult = Bool(d, "adult"),
            MediaStatus = MediaStatusOf(d),
            Vote = Vote(d),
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
            VoteCount = Prop(d, "voteCount", JsonValueKind.Number, out var vc) && vc.TryGetInt32(out var vcn) ? vcn : null,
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
        if (movie && Prop(d, "releases", JsonValueKind.Object, out var rel))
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
        else if (!movie && Prop(d, "contentRatings", JsonValueKind.Object, out var cra))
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
        var text = await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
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
            msg = Str(doc.RootElement, "message");
            msg = msg[..Math.Min(msg.Length, SeerrException.MaxSeerrText)];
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
