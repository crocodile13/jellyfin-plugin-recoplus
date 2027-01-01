using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.RecoPlus.Seerr;
using Xunit;

namespace RecoPlus.Tests;

public class SeerrTests
{
    [Fact]
    public void WishedTitlesAreRequestsAndWatchlistOfThatAccountOnly()
    {
        // a watchlist entry counts even without a cached detail page (Suzume offered again outside the library, integration test)
        var snap = new SeerrSnapshot
        {
            RequestsByUser = new Dictionary<string, List<SeerrRequest>>
            {
                ["a"] = new() { new SeerrRequest(1, "movie", 10, 1, 0, DateTime.UtcNow), new SeerrRequest(1, "tv", 11, 3, 0, DateTime.UtcNow) },
                ["b"] = new() { new SeerrRequest(2, "movie", 20, 2, 0, DateTime.UtcNow) },
            },
            WatchlistByUser = new Dictionary<string, List<SeerrWatch>> { ["a"] = new() { new SeerrWatch("movie", 12, DateTime.UtcNow) } },
        };
        Assert.Equal(new[] { "movie:10", "movie:12" }, snap.Wished("a").OrderBy(x => x).ToArray());   // declined request excluded
        Assert.Equal(new[] { "movie:20" }, snap.Wished("b").ToArray());
        Assert.Empty(snap.Wished("inconnu"));
    }

    [Fact]
    public void SeerrNotAskedYetIsNotAFailure()
    {
        Assert.Null(new SeerrSnapshot().Answered);
        Assert.False(new SeerrSnapshot { Server = "http://seerr" }.Answered);
        Assert.True(new SeerrSnapshot { Server = "http://seerr", Ok = true }.Answered);
    }

    private sealed class Fake : HttpMessageHandler
    {
        public readonly List<HttpRequestMessage> Seen = new();
        public readonly List<string> Bodies = new();
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _f;

        public Fake(Func<HttpRequestMessage, HttpResponseMessage> f) => _f = f;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add(request);
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            return _f(request);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, object body)
        => new(code) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    [Fact]
    public void ACachedPageInAnotherTmdbLanguageIsReadAgain()
    {
        var now = DateTime.UtcNow;
        var ttl = TimeSpan.FromDays(14);
        var j = JsonDocument.Parse("{\"title\":\"Le Film\",\"voteCount\":10,\"genres\":[{\"id\":1,\"name\":\"Drame\"}]}").RootElement;
        var fr = SeerrClient.ParseDetails("tv", 7, j, "fr-FR");
        Assert.Equal("fr-FR", fr.Language);
        Assert.True(fr.UsableFor("fr-FR", now, ttl, requireVotes: false, requireLocalReleases: false));
        // the setting changed: its name and genres are in the old language, read again
        Assert.False(fr.UsableFor("de-DE", now, ttl, requireVotes: false, requireLocalReleases: false));
        // a page read before 1.8.0 (no language) is kept until it expires: no rush of calls at the update
        var old = SeerrClient.ParseDetails("tv", 7, j);
        Assert.True(old.UsableFor("de-DE", now, ttl, requireVotes: false, requireLocalReleases: false));
        Assert.False(old.UsableFor("de-DE", old.FetchedAt + ttl, ttl, requireVotes: false, requireLocalReleases: false));
    }

    [Fact]
    public void ACachedPageWithAnUnreadableNameIsReadAgainOnce()
    {
        static bool Usable(string name, int format, string language) => new SeerrDetails { MediaType = "tv", TmdbId = 7, Name = name, OriginalLanguage = "ja", Language = language, Format = format }
            .UsableFor(language, DateTime.UtcNow, TimeSpan.FromDays(14), requireVotes: false, requireLocalReleases: false);

        // written by 1.9.2 or earlier, maybe before the English name was asked
        Assert.False(Usable("カグラバチ", 4, "fr"));
        // read since: TMDb has no English name either, nothing more to ask
        Assert.True(Usable("カグラバチ", SeerrDetails.CurrentFormat, "fr"));
        // readable names are not read again: no rush of calls at the update
        Assert.True(Usable("Kagurabachi", 4, "fr"));
        Assert.True(Usable("カグラバチ", 4, "ja-JP"));
        Assert.True(Usable("カグラバチ", 4, "en"));
    }

    [Fact]
    public void AnAuthorsNameInAnotherScriptIsOnlyForThoseWhoReadIt()
    {
        // TMDb keeps the name as it is whatever the language asked, English included
        Assert.True(SeerrClient.OtherScript("倉田英之", "ja", "fr-FR"));
        Assert.True(SeerrClient.OtherScript("倉田英之", "ja", "en"));
        Assert.False(SeerrClient.OtherScript("倉田英之", "ja", "ja-JP"));
        Assert.False(SeerrClient.OtherScript("Hayao Miyazaki", "ja", "fr-FR"));
        Assert.False(SeerrClient.OtherScript("Michaël Dudok de Wit", "fr", "de-DE"));
    }

    [Fact]
    public async Task ATitleWithoutTranslationIsNamedInEnglishWhenItsScriptIsNotLatin()
    {
        static object Page(string name, string original, string lang) => new { name, originalName = original, originalLanguage = lang };
        // the name kept, and the number of calls, for the answers in the asked language and in English
        async Task<(string Name, int Calls)> Read(string language, object asked, object? english)
        {
            var http = new Fake(r => r.RequestUri!.Query.EndsWith("language=en", StringComparison.Ordinal) && language != "en"
                ? english is null ? Json(HttpStatusCode.InternalServerError, new { }) : Json(HttpStatusCode.OK, english)
                : Json(HttpStatusCode.OK, asked));
            using var client = new HttpClient(http);
            var d = await new SeerrClient(client, "http://seerr:5055", "k").DetailsAsync("tv", 7, language, CancellationToken.None);
            Assert.Equal(language, d.Language);
            return (d.Name, http.Seen.Count);
        }

        var ja = Page("葬送のフリーレン", "葬送のフリーレン", "ja");
        var en = Page("Frieren: Beyond Journey's End", "葬送のフリーレン", "ja");
        Assert.Equal(("Frieren: Beyond Journey's End", 2), await Read("fr", ja, en));
        // an English word in it does not make it readable
        Assert.Equal(("Frieren: Beyond Journey's End", 2), await Read("fr", Page("アイカツスターズ！～星々のProgress～", "アイカツスターズ！～星々のProgress～", "ja"), en));
        Assert.Equal(("Kindergarten Wars", 2), await Read("fr", Page("幼稚園WARS", "幼稚園WARS", "ja"), Page("Kindergarten Wars", "幼稚園WARS", "ja")));
        // no English title either, or no answer: the original one stays, and so does the page
        Assert.Equal(("葬送のフリーレン", 2), await Read("fr-FR", ja, ja));
        Assert.Equal(("葬送のフリーレン", 2), await Read("fr", ja, null));
        var late = new Fake(r => r.RequestUri!.Query.EndsWith("language=en", StringComparison.Ordinal) ? throw new TaskCanceledException("timeout") : Json(HttpStatusCode.OK, ja));
        using (var client = new HttpClient(late))
        {
            Assert.Equal("葬送のフリーレン", (await new SeerrClient(client, "http://seerr:5055", "k").DetailsAsync("tv", 7, "fr", CancellationToken.None)).Name);
        }

        // nothing more asked: translated, in Latin letters, for a reader of that language, or already asked in English
        Assert.Equal(("Frieren", 1), await Read("fr", Page("Frieren", "葬送のフリーレン", "ja"), en));
        Assert.Equal(("La Casa de Papel", 1), await Read("fr", Page("La Casa de Papel", "La Casa de Papel", "es"), en));
        Assert.Equal(("Đất Rừng Phương Nam", 1), await Read("fr", Page("Đất Rừng Phương Nam", "Đất Rừng Phương Nam", "vi"), en));
        Assert.Equal(("Moʻolelo", 1), await Read("fr", Page("Moʻolelo", "Moʻolelo", "haw"), en));
        Assert.Equal(("1899", 1), await Read("fr", Page("1899", "1899", "de"), en));
        Assert.Equal(("葬送のフリーレン", 1), await Read("ja-JP", ja, en));
        Assert.Equal(("葬送のフリーレン", 1), await Read("en", ja, en));
    }

    [Fact]
    public void ATitleSeerrAlreadyHasIsNeverOffered()
    {
        Assert.Equal(new[] { 2, 3, 4, 5, 6 }, Enumerable.Range(0, 9).Where(SeerrMedia.Handled));   // unknown (0, 1) and deleted (7) stay offerable
    }

    [Fact]
    public void ParsesMovieDetails()
    {
        var j = JsonDocument.Parse("""
        {"title":"Le Film","releaseDate":"2021-05-04","adult":false,"voteAverage":7.4,"posterPath":"/p.jpg",
         "genres":[{"id":1,"name":"Drame"}],"keywords":[{"id":2,"name":"Based On Manga"}],
         "productionCompanies":[{"name":"Studio A"}],"collection":{"id":99,"name":"Saga"},
         "credits":{"cast":[{"name":"B","order":1},{"name":"A","order":0}],"crew":[{"name":"R","job":"Director"},{"name":"S","job":"Screenplay"}]},
         "releases":{"results":[{"iso_3166_1":"FR","release_dates":[{"certification":""},{"certification":"12"}]},{"iso_3166_1":"US","release_dates":[{"certification":"PG-13"}]}]},
         "mediaInfo":{"status":5}}
        """).RootElement;
        var d = SeerrClient.ParseDetails("movie", 42, j);
        Assert.Equal("Le Film", d.Name);
        Assert.Equal(2021, d.Year);
        Assert.Equal(new[] { "A", "B" }, d.Actors);                     // credits order
        Assert.Equal(new[] { "R" }, d.Directors);
        Assert.Equal(new[] { "S" }, d.Writers);
        Assert.Equal(99, d.CollectionId);
        Assert.Equal("12", d.Certifications["FR"]);                      // first non-empty rating
        Assert.Equal("PG-13", d.Certifications["US"]);
        Assert.Equal(5, d.MediaStatus);
    }

    [Fact]
    public void ParsesTvDetails()
    {
        var j = JsonDocument.Parse("""
        {"name":"La Série","firstAirDate":"2019-01-01","numberOfEpisodes":24,"createdBy":[{"name":"C"}],"networks":[{"name":"Net"}],
         "contentRatings":{"results":[{"iso_3166_1":"FR","rating":"16"}]},"genres":[],"keywords":[]}
        """).RootElement;
        var d = SeerrClient.ParseDetails("tv", 7, j);
        Assert.Equal(24, d.EpisodeCount);
        Assert.Equal(new[] { "C" }, d.Creators);
        Assert.Equal(new[] { "Net" }, d.Studios);
        Assert.Equal("16", d.Certifications["FR"]);
        Assert.Null(d.CollectionId);
    }

    [Fact]
    public void ParsesIdsForExplorationAndPrefersTheatricalCertification()
    {
        var j = JsonDocument.Parse("""
        {"title":"F","genres":[{"id":16,"name":"Animation"},{"id":0,"name":"x"}],"keywords":[{"id":210024,"name":"anime"}],
         "productionCompanies":[{"id":10342,"name":"Studio Ghibli"}],
         "credits":{"cast":[],"crew":[{"id":608,"name":"Hayao Miyazaki","job":"Director"},{"id":608,"name":"Hayao Miyazaki","job":"Screenplay"},{"id":9,"name":"Z","job":"Editor"}]},
         "releases":{"results":[{"iso_3166_1":"FR","release_dates":[{"type":1,"certification":"16"},{"type":3,"certification":"U"}]}]}}
        """).RootElement;
        var d = SeerrClient.ParseDetails("movie", 1, j);
        Assert.Equal(SeerrDetails.CurrentFormat, d.Format);
        Assert.Equal(new[] { new SeerrRef(16, "Animation") }, d.GenreRefs);                    // identifier 0 dropped
        Assert.Equal(new[] { new SeerrRef(210024, "anime") }, d.KeywordRefs);
        Assert.Equal(new[] { new SeerrRef(10342, "Studio Ghibli") }, d.StudioRefs);
        Assert.Equal(new[] { new SeerrRef(608, "Hayao Miyazaki") }, d.PeopleRefs);             // author once, not the editor
        Assert.Equal("U", d.Certifications["FR"]);                                              // sortie en salle d'abord

        var tv = SeerrClient.ParseDetails("tv", 2, JsonDocument.Parse("""{"name":"S","createdBy":[{"id":5,"name":"C"}],"networks":[{"id":213,"name":"Netflix"}]}""").RootElement);
        Assert.Equal(new[] { new SeerrRef(5, "C") }, tv.PeopleRefs);
        Assert.Equal(new[] { new SeerrRef(213, "Netflix") }, tv.StudioRefs);
    }

    [Fact]
    public void MapsListResultsWithTheirOwnKind()
    {
        var items = JsonDocument.Parse("""
        [{"id":1,"mediaType":"movie","title":"M","voteAverage":8.1,"voteCount":900,"releaseDate":"2001-01-01","genreIds":[16,10751]},
         {"id":2,"mediaType":"tv","name":"T","voteAverage":7.9,"voteCount":50},
         {"id":3,"mediaType":"person","name":"P"},{"id":0,"title":"?"},{"id":4,"title":"Sans sorte"}]
        """).RootElement.EnumerateArray();
        var r = SeerrClient.MapResults(items, "movie");
        Assert.Equal(new[] { "movie:1", "tv:2", "movie:4" }, r.Select(x => x.MediaType + ":" + x.TmdbId));
        Assert.Equal("T", r[1].Name);
        Assert.Equal(900, r[0].VoteCount);
        Assert.Equal(new[] { 16, 10751 }, r[0].Genres);                       // the work's genres
        Assert.Null(r[1].Genres);                                              // missing: unknown, not empty
    }

    [Fact]
    public async Task DiscoverBuildsTheSeerrQuery()
    {
        string? path = null;
        var fake = new Fake(r =>
        {
            path = r.RequestUri!.PathAndQuery;
            return Json(HttpStatusCode.OK, new { results = new[] { new { id = 7, title = "X", voteAverage = 8.0, voteCount = 2000 } } });
        });
        var cl = new SeerrClient(new HttpClient(fake), "http://seerr:5055", "k");
        var res = await cl.DiscoverAsync("movie", new Dictionary<string, string> { ["sortBy"] = "vote_average.desc", ["voteCountGte"] = "500", ["genre"] = "16", ["language"] = "all", ["keywords"] = "" }, 3, CancellationToken.None);
        Assert.Equal("/api/v1/discover/movies?page=3&genre=16&language=all&sortBy=vote_average.desc&voteCountGte=500", path);
        Assert.Equal("movie:7", res[0].MediaType + ":" + res[0].TmdbId);
        await cl.DiscoverAsync("tv", new Dictionary<string, string>(), 1, CancellationToken.None);
        Assert.Equal("/api/v1/discover/tv?page=1", path);

        // lists of the moment: popular and new releases go through discovery, where `language` filters the original
        // language; never the server's (a French server would only get French series)
        await cl.ListAsync("tv", string.Empty, "tv", "fr", 2, CancellationToken.None);
        Assert.Equal("/api/v1/discover/tv?page=2&language=all", path);
        await cl.ListAsync("movies", "sortBy=popularity.desc", "movie", "fr", 1, CancellationToken.None);
        Assert.Equal("/api/v1/discover/movies?page=1&language=all&sortBy=popularity.desc", path);
        await cl.ListAsync("trending", "mediaType=tv&timeWindow=week", "tv", "fr", 1, CancellationToken.None);
        Assert.Equal("/api/v1/discover/trending?page=1&language=fr&mediaType=tv&timeWindow=week", path);
        // extra read of new releases: the original language asked (that of the accounts' country), only a code
        await cl.ListAsync("movies", "sortBy=popularity.desc", "movie", "en", 1, CancellationToken.None, original: "fr");
        Assert.Equal("/api/v1/discover/movies?page=1&language=fr&sortBy=popularity.desc", path);
        await cl.ListAsync("movies", "sortBy=popularity.desc", "movie", "en", 1, CancellationToken.None, original: "fr&x=1");
        Assert.Equal("/api/v1/discover/movies?page=1&language=all&sortBy=popularity.desc", path);
    }

    [Fact]
    public async Task RequestActsAsUserAndMapsErrors()
    {
        var fake = new Fake(r => r.RequestUri!.AbsolutePath.EndsWith("/api/v1/request", StringComparison.Ordinal)
            ? (r.Headers.GetValues("X-Api-User").Single() == "5" ? Json(HttpStatusCode.Created, new { id = 31 }) : Json(HttpStatusCode.Forbidden, new { message = "quota" }))
            : Json(HttpStatusCode.NotFound, new { }));
        var cl = new SeerrClient(new HttpClient(fake), "http://seerr:5055", "clé-secrète-1234");
        Assert.Equal(31, await cl.RequestAsync(5, "movie", 10, CancellationToken.None));
        Assert.Contains("\"mediaId\":10", fake.Bodies[0], StringComparison.Ordinal);
        Assert.Equal("clé-secrète-1234", fake.Seen[0].Headers.GetValues("X-Api-Key").Single());
        var ex = await Assert.ThrowsAsync<SeerrException>(() => cl.RequestAsync(6, "tv", 10, CancellationToken.None));
        Assert.Contains("quota", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("1234", ex.Message, StringComparison.Ordinal);    // never the key in a message
        Assert.Contains("\"seasons\":\"all\"", fake.Bodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyARequestsOwnOutcomeIsForTheAccountAndSeerrsTextIsBounded()
    {
        var fake = new Fake(r => r.Headers.GetValues("X-Api-User").Single() switch
        {
            "5" => Json(HttpStatusCode.Forbidden, new { message = "Movie Quota exceeded.\u0007" + new string('x', 5000) }),
            "6" => Json(HttpStatusCode.Conflict, new { }),
            _ => new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("http://10.0.0.5:5055/seerr") } },
        });
        var cl = new SeerrClient(new HttpClient(fake), "http://seerr:5055", "k");
        // refused by the account's quota: its outcome, with Seerr's reason, bounded and without control characters
        var quota = await Assert.ThrowsAsync<SeerrException>(() => cl.RequestAsync(5, "movie", 10, CancellationToken.None));
        Assert.True(quota.Outcome);
        Assert.Contains("Movie Quota exceeded.", quota.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\u0007", quota.Message, StringComparison.Ordinal);
        Assert.True(quota.Message.Length < SeerrException.MaxSeerrText + 100);
        Assert.True((await Assert.ThrowsAsync<SeerrException>(() => cl.RequestAsync(6, "movie", 10, CancellationToken.None))).Outcome);
        // a redirect names Seerr's address: the administrator's problem, never shown to the account
        var moved = await Assert.ThrowsAsync<SeerrException>(() => cl.RequestAsync(7, "movie", 10, CancellationToken.None));
        Assert.False(moved.Outcome);
        Assert.Contains("10.0.0.5", moved.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PagesUsersAndRequests()
    {
        var u1 = Guid.NewGuid();
        var fake = new Fake(r =>
        {
            var q = r.RequestUri!.Query;
            if (r.RequestUri.AbsolutePath.EndsWith("/user", StringComparison.Ordinal))
            {
                var skip = int.Parse(System.Web.HttpUtility.ParseQueryString(q)["skip"]!, System.Globalization.CultureInfo.InvariantCulture);
                var items = skip == 0
                    ? Enumerable.Range(0, 100).Select(i => (object)new { id = i + 1, jellyfinUserId = i == 0 ? u1.ToString() : null, displayName = "x" }).ToArray()
                    : new object[] { new { id = 101, jellyfinUserId = Guid.NewGuid().ToString("N"), displayName = "y" } };
                return Json(HttpStatusCode.OK, new { results = items });
            }

            return Json(HttpStatusCode.OK, new
            {
                results = new object[]
                {
                    new { status = 2, createdAt = "2026-10-01T10:00:00.000Z", media = new { tmdbId = 5, mediaType = "movie", status = 3 }, requestedBy = new { id = 1 } },
                    new { status = 1, createdAt = "2026-10-02T10:00:00.000Z", media = (object?)null, requestedBy = new { id = 1 } },
                },
            });
        });
        var cl = new SeerrClient(new HttpClient(fake), "http://seerr:5055/", "k");
        var users = await cl.UsersAsync(CancellationToken.None);
        Assert.Equal(2, users.Count);                                         // only the accounts linked to Jellyfin
        Assert.Equal(u1.ToString("N"), users[0].JellyfinUserId);             // normalized Guid
        var reqs = await cl.RequestsAsync(CancellationToken.None);
        Assert.Single(reqs);
        Assert.Equal(new DateTime(2026, 10, 1, 10, 0, 0, DateTimeKind.Utc), reqs[0].CreatedAt);
    }

    [Fact]
    public async Task ReadsWatchlistPagesAndSkipsUndatedEntries()
    {
        var fake = new Fake(r =>
        {
            Assert.EndsWith("/api/v1/user/7/watchlist", r.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            var page = int.Parse(System.Web.HttpUtility.ParseQueryString(r.RequestUri.Query)["page"]!, System.Globalization.CultureInfo.InvariantCulture);
            return page == 1
                ? Json(HttpStatusCode.OK, new
                {
                    page = 1, totalPages = 2, totalResults = 3,
                    results = new object[]
                    {
                        new { id = 1, mediaType = "movie", tmdbId = 603, createdAt = "2026-10-01T10:00:00.000Z" },
                        new { id = 2, mediaType = "tv", tmdbId = 1399 },                       // Plex list: no date
                    },
                })
                : Json(HttpStatusCode.OK, new { page = 2, totalPages = 2, results = new object[] { new { mediaType = "tv", tmdbId = 1396, createdAt = "2026-09-01T00:00:00Z" } } });
        });
        var cl = new SeerrClient(new HttpClient(fake), "http://seerr:5055", "k");
        var w = await cl.WatchlistAsync(7, CancellationToken.None);
        Assert.Equal(2, fake.Seen.Count);
        Assert.Equal(new[] { "movie:603", "tv:1396" }, w.Select(x => x.MediaType + ":" + x.TmdbId).ToArray());
        Assert.Equal(new DateTime(2026, 10, 1, 10, 0, 0, DateTimeKind.Utc), w[0].CreatedAt);
    }

    private static SeerrClient Answering(string json, string type = "application/json")
        => new(new HttpClient(new Fake(_ =>
        {
            var c = new ByteArrayContent(Encoding.UTF8.GetBytes(json));
            c.Headers.TryAddWithoutValidation("Content-Type", type);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = c };
        })), "http://seerr:5055", "k");

    [Fact]
    public async Task AnAnswerThatIsNotSeerrsIsAnErrorSaid()
    {
        foreach (var body in new[] { "[]", "null", "3", "\"x\"", "<html>", "" })
        {
            await Assert.ThrowsAsync<SeerrException>(() => Answering(body).CheckAsync(CancellationToken.None));
            await Assert.ThrowsAsync<SeerrException>(() => Answering(body).DetailsAsync("movie", 1, "en", CancellationToken.None));
        }

        // a character set .NET does not know: JSON is UTF-8 anyway
        Assert.Equal("Été", (await Answering("{\"title\":\"Été\"}", "application/json; charset=nope").DetailsAsync("movie", 1, "en", CancellationToken.None)).Name);
    }

    [Fact]
    public async Task NumbersAndTextsOfAnAnswerAreBounded()
    {
        // 1e999 is read as infinity: no JSON file could store the lists any more
        const string page = "{\"id\":5,\"title\":\"A\\nB\",\"voteAverage\":1e999,\"popularity\":1e999,\"voteCount\":1e999}";
        var d = await Answering(page).DetailsAsync("movie", 5, "en", CancellationToken.None);
        Assert.Equal(0, d.Vote);
        Assert.Null(d.VoteCount);
        Assert.Equal("AB", d.Name);
        var r = Assert.Single(await Answering("{\"results\":[" + page + "]}").RelatedAsync("movie", 1, "similar", "en", 1, CancellationToken.None));
        Assert.True(double.IsFinite(r.Vote) && double.IsFinite(r.Popularity));
        Assert.Contains("\"Vote\"", JsonSerializer.Serialize(d), StringComparison.Ordinal);   // can be stored
        Assert.Equal(10, (await Answering("{\"voteAverage\":1e308}").DetailsAsync("movie", 5, "en", CancellationToken.None)).Vote);
        Assert.True((await Answering("{\"title\":\"" + new string('x', 100_000) + "\"}").DetailsAsync("movie", 5, "en", CancellationToken.None)).Name.Length <= 500);
    }

    [Fact]
    public async Task ValuesOfTheWrongKindAreMissingValues()
    {
        var d = await Answering("""
            {"title":"\ud83d","mediaInfo":[],"collection":3,"credits":{"cast":[1,null,{"name":"A"}],"crew":["x",{"job":"Director","name":"D"}]},
             "genres":[7,{"id":1,"name":"Drama"}],"keywords":{},"releases":[],"productionCountries":[[]],"createdBy":4}
            """).DetailsAsync("movie", 5, "en", CancellationToken.None);
        Assert.Equal(string.Empty, d.Name);   // half of a character: not a text
        Assert.Equal(new[] { "A" }, d.Actors);
        Assert.Equal(new[] { "D" }, d.Directors.Where(x => x.Length > 0).ToArray());
        Assert.Equal(new[] { "Drama" }, d.Genres);
        Assert.Empty(await Answering("{\"results\":[1,null,\"x\",[],{\"id\":null}]}").RelatedAsync("movie", 1, "similar", "en", 1, CancellationToken.None));
        Assert.Empty(await Answering("{\"results\":[1,{\"media\":3},{\"media\":{\"tmdbId\":\"5\"}}]}").RequestsAsync(CancellationToken.None));
        // an account without a readable identifier is no account
        var id = Guid.NewGuid();
        Assert.Empty(await Answering($"{{\"results\":[{{\"jellyfinUserId\":\"{id}\"}},{{\"id\":99999999999,\"jellyfinUserId\":\"{id}\"}}]}}").UsersAsync(CancellationToken.None));
    }

    [Fact]
    public async Task EndlessPagesStopAtTheirBound()
    {
        // each page ignores the 100 items asked for, and there is always another one
        var item = "{\"status\":2,\"media\":{\"tmdbId\":5,\"mediaType\":\"movie\"},\"requestedBy\":{\"id\":1}}";
        var requests = await Answering("{\"results\":[" + string.Join(',', Enumerable.Repeat(item, 300)) + "]}").RequestsAsync(CancellationToken.None);
        Assert.Equal(100_000, requests.Count);
    }

    [Fact]
    public void RejectsBadConfiguration()
    {
        Assert.Throws<SeerrException>(() => new SeerrClient(new HttpClient(), "ftp://x", "k"));
        Assert.Throws<SeerrException>(() => new SeerrClient(new HttpClient(), "http://x", " "));
    }
}
