using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.RecoPlus.Configuration;
using Jellyfin.Plugin.RecoPlus.Data;
using Jellyfin.Plugin.RecoPlus.Seerr;
using Jellyfin.Plugin.RecoPlus.Service;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>Titles outside the library kept from one computation to the next, when Seerr is not explored again.</summary>
public class KeptOffersTests
{
    private const string Explored = "tmdb:movie:9004";

    private static List<string> Ids(UserRecs r) => r.Extended.Select(e => "tmdb:" + e.MediaType + ":" + e.TmdbId).ToList();

    // a first computation with an exploration, then one without: Seerr as given, settings and title changed in between
    private static (UserRecs First, UserRecs Then) Twice(Action<SeerrRunChange>? change = null)
    {
        var (run, job, _) = AccountComputationTests.Snapshot(extended: true);
        var first = RecoService.AccountRecs(run, job);
        var c = new SeerrRunChange { Titles = run.Titles, User = job.User };
        change?.Invoke(c);
        var (run2, job2, _) = AccountComputationTests.Snapshot(extended: true, settings: c.Settings, seerr: c.Seerr, forgetExploration: true);
        foreach (var gone in c.GoneFromCache)
        {
            run2.Titles.Remove(gone);
        }

        return (first, RecoService.AccountRecs(run2, job2 with { Previous = first }));
    }

    private sealed class SeerrRunChange
    {
        public required Dictionary<string, Title> Titles { get; init; }

        public required User User { get; init; }

        public SeerrSnapshot Seerr { get; set; } = new() { Ok = true };

        public Action<PluginConfiguration>? Settings { get; set; }

        public List<string> GoneFromCache { get; } = new();
    }

    [Fact]
    public void WithoutANewExplorationTheTitlesStayAndKeepAPlace()
    {
        var (first, then) = Twice();
        Assert.Contains(Explored, Ids(first));
        Assert.Contains(Explored, Ids(then));
        Assert.Contains(then.Extended, e => e.TmdbId == 9004 && e.Row.Length > 0);
        Assert.Contains(then.Layouts.Values, l => l.Contains("movie:9004"));
        Assert.All(first.Extended, e => Assert.DoesNotContain(then.Extended, x => ReferenceEquals(x, e)));   // copies: the first list is still served
    }

    [Fact]
    public void ATitleRequestedOrFilteredSinceIsNoLongerKept()
    {
        var (_, requested) = Twice(c => c.Seerr = new SeerrSnapshot { Ok = true, Requested = new(StringComparer.Ordinal) { "movie:9004" } });
        Assert.DoesNotContain(Explored, Ids(requested));
        var (_, filtered) = Twice(c => c.Settings = cfg => cfg.Lists.ExcludedGenres = c.Titles[Explored].Genres.ToList());
        Assert.DoesNotContain(Explored, Ids(filtered));
    }

    [Fact]
    public void WhileSeerrDoesNotAnswerTheAccountStaysLinked()
    {
        var known = new SeerrSnapshot { Ok = true, UserMap = new(StringComparer.Ordinal) { ["x"] = 3 } };
        Assert.True((known with { Ok = false }).Known);
        Assert.False(new SeerrSnapshot().Known);
        // nothing known (server started while Seerr is down): the account linked at the last computation stays so
        var (run, job, _) = AccountComputationTests.Snapshot(seerr: new SeerrSnapshot());
        Assert.Equal(7, RecoService.AccountRecs(run, job with { Previous = new UserRecs { SeerrUserId = 7 } }).SeerrUserId);
        // Seerr answered and no longer has it: no more
        var (run2, job2, _) = AccountComputationTests.Snapshot(seerr: new SeerrSnapshot { Ok = true });
        Assert.Equal(0, RecoService.AccountRecs(run2, job2 with { Previous = new UserRecs { SeerrUserId = 7 } }).SeerrUserId);
    }

    [Fact]
    public void ARequestIsRememberedUntilAReadingStartedAfterIt()
    {
        var p = new PendingRequests();
        var before = DateTime.UtcNow.AddSeconds(-1);
        p.Add("movie:5");
        p.ReadSince(before);   // this reading started before the request: it may have missed it
        Assert.True(p.Contains("movie:5"));
        var s = new SeerrSnapshot { Ok = true, Requested = new(StringComparer.Ordinal) { "movie:1" } };
        Assert.Equal(new[] { "movie:1", "movie:5" }, p.AddTo(s).Requested.OrderBy(x => x));
        Assert.Single(s.Requested);   // the snapshot itself is shared: never changed
        p.ReadSince(DateTime.UtcNow.AddSeconds(1));
        Assert.False(p.Contains("movie:5"));
        Assert.Same(s, p.AddTo(s));
    }

    [Fact]
    public void AnExplorationReusedLeavesOutWhatChangedSince()
    {
        var user = new User("u", "a", "b");
        SeerrDetails Page(int id, string? certificate = null, string keyword = "calm") => new()
        {
            MediaType = "movie", TmdbId = id, Name = "T" + id, Keywords = new() { keyword },
            Certifications = certificate is null ? new() : new(StringComparer.Ordinal) { ["FR"] = certificate },
        };
        var pages = new[] { Page(1), Page(2), Page(3), Page(4), Page(5, "18"), Page(6, keyword: "gore") }.ToDictionary(d => "tmdb:movie:" + d.TmdbId, d => d);
        var kept = new RecoService.ExtCandidates(pages.Keys.Append("tmdb:movie:7").ToList(), new(), new(), new(), new(), new(), pages);
        var key = user.Id.ToString("N");
        var corpus = new RecoService.Corpus(new PluginConfiguration { RatingCountry = "FR" }, new EngineSettings(),
            new LibrarySnapshot { Titles = new(), Collections = new(), EpisodeSeries = new(), ByTmdb = new(StringComparer.Ordinal) { ["movie:1"] = "local" } }, new(),
            new SeerrSnapshot { Ok = true, Requested = new(StringComparer.Ordinal) { "movie:2" }, WatchlistByUser = new(StringComparer.Ordinal) { [key] = new() { new SeerrWatch("movie", 3, DateTime.UtcNow) } } },
            new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(), null!, 0);
        MediaBrowser.Model.Entities.ParentalRatingScore? Score(string c, string _) => new(int.Parse(c, System.Globalization.CultureInfo.InvariantCulture), null);

        // 1 arrived, 2 requested, 3 on the watchlist, 7 without its page
        Assert.Equal(new[] { "tmdb:movie:4", "tmdb:movie:5", "tmdb:movie:6" }, RecoService.Reuse(kept, corpus, user, Score).Ids);
        Assert.Equal(3, corpus.Titles.Count);   // back in the dataset
        // the account's parental control tightened since the exploration
        user.MaxParentalRatingScore = 12;
        user.SetPreference(PreferenceKind.BlockedTags, new[] { "gore" });
        Assert.Equal(new[] { "tmdb:movie:4" }, RecoService.Reuse(kept, corpus, user, Score).Ids);
    }

    [Fact]
    public void ThePlayDateOfJellyfinCountsWhenPlaybackReportingMissedIt()
    {
        // marked as watched by hand long after the real play: the real one
        Assert.Equal(100, HistoryMath.LastPlay(jellyfin: 500, reported: 100, until: 1000));
        // played after the last reading, or after the plugin was uninstalled: Jellyfin's
        Assert.Equal(1500, HistoryMath.LastPlay(jellyfin: 1500, reported: 100, until: 1000));
        Assert.Equal(500, HistoryMath.LastPlay(jellyfin: 500, reported: 0, until: 1000));
        Assert.Equal(100, HistoryMath.LastPlay(jellyfin: 0, reported: 100, until: 1000));
    }

    [Fact]
    public void ATitleGoneFromTrendingIsNotTakenForATasteOfTheAccount()
    {
        var (run, job, _) = AccountComputationTests.Snapshot(extended: true);
        var first = RecoService.AccountRecs(run, job);
        Assert.Contains(first.Extended, e => e.Source == ExternalRec.ListSource && e.TmdbId is 9001 or 9002);
        // no exploration; 9001 and 9002 left the list, 9003 is still in it
        var (run2, job2, _) = AccountComputationTests.Snapshot(extended: true, forgetExploration: true);
        run2.Lists[HomeRows.Tendances] = new RecoService.TmdbList(new() { "tmdb:movie:9003" }, new() { ["tmdb:movie:9003"] = 1.0 }, new() { "tmdb:movie:9003" });
        var then = RecoService.AccountRecs(run2, job2 with { Previous = first });
        Assert.DoesNotContain(then.Layouts.SelectMany(l => l.Value), t => t is "movie:9001" or "movie:9002");
        Assert.DoesNotContain(then.Extended, e => e.TmdbId is 9001 or 9002);
        Assert.Contains(Explored, Ids(then));   // explored for the account: kept
    }

    [Fact]
    public void AnAccountNumberOfAnotherSeerrIsNotUsed()
    {
        int Kept(string server, UserRecs previous)
        {
            var (run, job, _) = AccountComputationTests.Snapshot(seerr: new SeerrSnapshot { Server = server });   // not read yet
            return RecoService.AccountRecs(run, job with { Previous = previous }).SeerrUserId;
        }

        var previous = new UserRecs { SeerrUserId = 7, SeerrServer = "http://seerr:5055" };
        Assert.Equal(7, Kept("http://seerr:5055/", previous));
        Assert.Equal(0, Kept("http://other:5055", previous));
        Assert.Equal((7, 0), (previous.SeerrUserOf("http://seerr:5055"), previous.SeerrUserOf("http://other:5055")));   // the request button, before any computation
        Assert.Equal(7, new UserRecs { SeerrUserId = 7 }.SeerrUserOf("http://seerr:5055"));                              // written before 1.9.0
    }

    [Fact]
    public void AnImagePathThatIsNotOneOfTmdbIsNeverServed()
    {
        var hostile = new[] { "javascript:alert(1)//", "/../../x.jpg\" onerror=\"alert(1)", "//elsewhere.example/x.jpg", "https://elsewhere.example/x.jpg", "/", string.Empty, "/" + new string('a', 200) };
        Assert.All(hostile, x => Assert.Equal((null, null), (new ExternalRec { PosterPath = x }.PosterPath, new ExternalRec { BackdropPath = x }.BackdropPath)));
        // also what an earlier version wrote in the lists
        var read = System.Text.Json.JsonSerializer.Deserialize<ExternalRec>("{\"PosterPath\":\"javascript:alert(1)//\",\"BackdropPath\":\"/a_B-1.jpg\"}")!;
        Assert.Equal((null, "/a_B-1.jpg"), (read.PosterPath, read.BackdropPath));
    }
}
