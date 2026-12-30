using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Configuration;
using Jellyfin.Plugin.RecoPlus.Data;
using Microsoft.Extensions.Logging.Abstractions;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// Measure of home activity (off by default): events validated, bounded, summed up with the plays that follow, settings
/// kept by fingerprint, accounts measured or not, erasure of one account or all.
/// </summary>
public class HomeActivityTests
{
    private const string Alice = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Bob = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Film = "11111111111111111111111111111111", Serie = "22222222222222222222222222222222";
    private const double Now = 1_800_000_000;

    private static HomeActivity.Event Ev(string kind, string item, double ago, string row = "PourToi", int pos = 3)
        => new() { Kind = kind, Item = item, Row = row, Pos = pos, T = Now - (ago * Core.Day) };

    private static string TempFile() => Path.Join(Path.GetTempPath(), "recoplus-activity-" + Guid.NewGuid().ToString("N") + ".json");

    [Fact]
    public void ByDefaultNothingIsMeasured()
    {
        var c = new PluginConfiguration();
        Assert.False(c.TrackActivity);
        Assert.Empty(c.ActivityKinds());
        Assert.False(c.ActivityFor(Alice, refused: false));
    }

    [Fact]
    public void OnlyTheChosenKindsAndAccountsAreMeasuredAndARefusalIsRespected()
    {
        var c = new PluginConfiguration { TrackActivity = true, ActivityShown = false };
        Assert.Equal(new[] { HomeActivity.Open, HomeActivity.Request }, c.ActivityKinds().OrderBy(x => x));
        Assert.True(c.ActivityFor(Alice, refused: false));
        Assert.False(c.ActivityFor(Alice, refused: true), "the account refuses");
        c.UserCanSetActivity = false;
        Assert.True(c.ActivityFor(Alice, refused: true), "refusal not open to users: the server decides");
        c.ActivityAccounts = new List<string> { "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb" };
        Assert.False(c.ActivityFor(Alice, refused: false));
        Assert.True(c.ActivityFor(Bob, refused: false));
        c.ExcludedUsers = new List<string> { Bob };
        Assert.False(c.ActivityFor(Bob, refused: false), "an ignored account never is");
    }

    [Fact]
    public void ARefusalAlsoStopsTheCardsSeenWhileThePageOffersIt()
    {
        var c = new PluginConfiguration();
        Assert.True(c.ImpressionsFor(refused: false));
        Assert.True(c.ImpressionsFor(refused: true), "the page no longer shows the choice: an old refusal does not count");
        c.TrackActivity = true;
        Assert.False(c.ImpressionsFor(refused: true), "« nothing is recorded for your account »");
        Assert.True(c.ImpressionsFor(refused: false));
        c.UserCanSetActivity = false;
        Assert.True(c.ImpressionsFor(refused: true));
        c.TrackImpressions = false;
        Assert.False(c.ImpressionsFor(refused: false));
    }

    [Fact]
    public void ListsWithMissingOrMalformedEntriesNeverThrow()
    {
        // the configuration may arrive as JSON through the API: a null list or entry, or a malformed identifier, does not count
        // and breaks nothing (before: an exception at each home call)
        var c = new PluginConfiguration { TrackActivity = true, ExcludedUsers = new List<string> { null!, "pas-un-compte" } };
        c.ActivityAccounts = new List<string> { null!, "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", "" };
        Assert.True(c.ActivityFor(Bob, refused: false));
        Assert.False(c.ActivityFor(Alice, refused: false));
        c.ActivityAccounts = null!;
        c.ActivitySections = null!;
        Assert.True(c.ActivityFor(Alice, refused: false), "no list: every account");
        Assert.True(c.ActivitySection("PourToi"), "no list: every section");
        Assert.False(PluginConfiguration.ListsAccount(null, Alice));
    }

    [Fact]
    public void AnOpenedTitleStartedOrFinishedAfterwardsIsCreditedOnceToItsSectionAndPlace()
    {
        var events = new Dictionary<string, List<HomeActivity.Event>>
        {
            [Alice] = new()
            {
                Ev(HomeActivity.Shown, Film, 10), Ev(HomeActivity.Open, Film, 10), Ev(HomeActivity.Open, Film, 9),
                Ev(HomeActivity.Shown, Serie, 10, "Tendances", 15), Ev(HomeActivity.Open, Serie, 10, "Tendances", 15),
                new() { Kind = "invented", Item = Film, Row = "PourToi", Pos = 1, T = Now },
            },
        };
        var history = new Dictionary<string, Dictionary<string, Interaction>>
        {
            [Alice] = new()
            {
                [Film] = new Interaction { Title = Film, Start = Now - (8 * Core.Day), Last = Now - (8 * Core.Day), Played = true },
                [Serie] = new Interaction { Title = Serie, Start = Now - (30 * Core.Day), Last = Now - Core.Day, Completion = 0.5, Episodes = 3 },
            },
        };
        var s = HomeActivity.Summarize(events, history, new Dictionary<string, Title>(), Now, 7, 30);
        Assert.Equal((2, 3, 1, 1), (s.All.Shown, s.All.Opened, s.All.Started, s.All.Finished));
        Assert.Equal(1, s.BySection["PourToi"].Started);
        Assert.Equal(0, s.BySection["Tendances"].Started);   // played before the opening: owes nothing to the home screen
        Assert.Equal(2, s.ByPosition["1-5"].Opened);
        Assert.Equal(1, s.ByPosition["11-20"].Opened);
        Assert.Equal(1, s.Accounts);
        Assert.Equal(1.0, s.BySection["Tendances"].OpenRate);
    }

    [Fact]
    public void InTotalsOnlyModeOneAccountDoesNotPushTheOthersOut()
    {
        var sec = HomeSection.Preset(HomeRows.Tendances);
        using var st = new ActivityStore(() => null, NullLogger<ActivityStore>.Instance);
        IEnumerable<HomeActivity.Event> Many(int call) => Enumerable.Range(1, 300).Select(i => Ev(HomeActivity.Shown, $"tmdb:movie:{(call * 1000) + i}", 1, "Tendances"));
        st.Record(Bob, Many(0).Take(5), _ => sec, perAccount: false, days: 90, maxPerUser: 1000, Now);
        for (int call = 1; call <= 10; call++)
        {
            st.Record(Alice, Many(call), _ => sec, perAccount: false, days: 90, maxPerUser: 1000, Now + call);
        }

        var totals = st.Snapshot()[HomeActivity.Anonymous];
        Assert.Equal(5, totals.Count(e => e.T <= Now));
        Assert.Equal(100, totals.Count(e => e.T > Now));   // a tenth of the room a day
        Assert.Equal(100, st.Record(Alice, Many(11), _ => sec, perAccount: false, days: 90, maxPerUser: 1000, Now + Core.Day));
        Assert.Equal(new[] { HomeActivity.Anonymous }, st.Snapshot().Keys);   // the account itself is not kept
    }

    [Fact]
    public void InTotalsOnlyModeTheFileNamesNeitherTheTitleNorTheAccount()
    {
        var file = TempFile();
        try
        {
            var sec = HomeSection.Preset(HomeRows.Tendances);
            using (var st = new ActivityStore(() => file, NullLogger<ActivityStore>.Instance))
            {
                // two events of the same second: both counted
                Assert.Equal(2, st.Record(Alice, new[] { Ev(HomeActivity.Open, Film, 1, "Tendances"), Ev(HomeActivity.Open, Serie, 1, "Tendances") }, _ => sec, perAccount: false, 90, 1000, Now, made: Now - 1234));
            }

            var text = File.ReadAllText(file);
            Assert.DoesNotContain(Film, text);
            Assert.DoesNotContain(Serie, text);
            Assert.DoesNotContain(Alice, text);
            Assert.DoesNotContain((Now - 1234).ToString("F0", System.Globalization.CultureInfo.InvariantCulture), text);

            // a file of an older version, whose keys held the title: cleaned when read, and on disk at the next write
            File.WriteAllText(file, text.Replace("\"#1\"", $"\"{Now:F0}:open:Tendances:{Film}\"", StringComparison.Ordinal));
            Assert.Contains(Film, File.ReadAllText(file));
            using (var st = new ActivityStore(() => file, NullLogger<ActivityStore>.Instance))
            {
                Assert.Equal(2, st.Snapshot()[HomeActivity.Anonymous].Count);
            }

            Assert.DoesNotContain(Film, File.ReadAllText(file));

            // read again, the numbers go on: nothing already counted is replaced
            using (var st = new ActivityStore(() => file, NullLogger<ActivityStore>.Instance))
            {
                st.Record(Bob, new[] { Ev(HomeActivity.Open, Film, 1, "Tendances") }, _ => sec, perAccount: false, 90, 1000, Now);
                Assert.Equal(3, st.Snapshot()[HomeActivity.Anonymous].Count);
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void ACardSeenCountsOnceADayPerTitleWhateverTheReloads()
    {
        var sec = HomeSection.Preset(HomeRows.Tendances);
        foreach (var perAccount in new[] { true, false })
        {
            using var st = new ActivityStore(() => null, NullLogger<ActivityStore>.Instance);
            int See(string who, double at) => st.Record(who, new[] { Ev(HomeActivity.Shown, Film, 1, "Tendances") }, _ => sec, perAccount, 90, 1000, at);
            double morning = Math.Floor(Now / Core.Day) * Core.Day;
            Assert.Equal((1, 0, 1), (See(Alice, morning), See(Alice, morning + 3600), See(Bob, morning + 3600)));
            Assert.Equal(1, See(Alice, morning + Core.Day));
            Assert.Equal(1, st.Record(Alice, new[] { Ev(HomeActivity.Open, Film, 1, "Tendances") }, _ => sec, perAccount, 90, 1000, morning + Core.Day + 5));
        }
    }

    [Fact]
    public void TheStoreKeepsValidEventsWithTheirSettingsDropsOldOnesAndErasesOnRequest()
    {
        var file = TempFile();
        try
        {
            var sec = HomeSection.Preset(HomeRows.Tendances);
            Func<string, HomeSection?> sectionOf = row => row == "Tendances" ? sec : null;
            using (var st = new ActivityStore(() => file, NullLogger<ActivityStore>.Instance))
            {
                var n = st.Record(Alice, new[] { Ev(HomeActivity.Open, Film, 1, "Tendances"), Ev(HomeActivity.Open, Film, 1, "Inconnue"), Ev(HomeActivity.Shown, "pas un titre", 1, "Tendances") },
                    sectionOf, perAccount: true, days: 90, maxPerUser: 1000, Now);
                Assert.Equal(1, n);
                // dated by the server, bounded in number then in age
                st.Record(Bob, new[] { Ev(HomeActivity.Open, Serie, 200, "Tendances"), Ev(HomeActivity.Shown, Serie, 1, "Tendances") }, sectionOf, true, 90, 1000, Now);
                Assert.All(st.Snapshot()[Bob], e => Assert.Equal(Now, e.T));
                st.Expire(90, 1, Now);
                Assert.Single(st.Snapshot()[Bob]);
                // totals only: neither account nor title
                st.Record(Alice, new[] { Ev(HomeActivity.Open, Film, 1, "Tendances") }, sectionOf, perAccount: false, 90, 1000, Now);
                Assert.Equal(string.Empty, st.Snapshot()[HomeActivity.Anonymous].Single().Item);
                // the section's settings kept once, under the events' fingerprint
                var fp = st.Snapshot()[Alice].Single().Fp;
                Assert.Equal(ActivityStore.Fingerprint(sec), fp);
                Assert.Equal("Tendances", st.Settings()[fp].Section);
                // a deleted account is forgotten; settings and totals stay
                st.Retain(new HashSet<string> { Alice });
                Assert.False(st.Snapshot().ContainsKey(Bob));
                Assert.True(st.Snapshot().ContainsKey(HomeActivity.Anonymous));
                Assert.Single(st.Settings());
                // beyond the age kept: forgotten
                st.Expire(90, 1000, Now + (91 * Core.Day));
                Assert.Empty(st.Snapshot()[Alice]);
                // erasure asked: one account, written right away
                Assert.Equal(1, st.ForgetUsers(new[] { Alice }));
            }

            using (var again = new ActivityStore(() => file, NullLogger<ActivityStore>.Instance))
            {
                Assert.False(again.Snapshot().ContainsKey(Alice));
                Assert.Equal(2, again.ForgetAll());   // totals and settings
                Assert.Empty(again.Snapshot());
                Assert.Empty(again.Settings());
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void TheSameSettingsHaveTheSameFingerprintAndAChangeChangesIt()
    {
        var a = HomeSection.Preset(HomeRows.Tendances);
        var b = a.Copy();
        b.Id = "Perso7";
        Assert.Equal(ActivityStore.Fingerprint(a), ActivityStore.Fingerprint(b));
        b.TasteShare = 0.4;
        Assert.NotEqual(ActivityStore.Fingerprint(a), ActivityStore.Fingerprint(b));
    }

    [Fact]
    public void ErasingForgetsTheCardsSeenTodayTooAndTheyAreBounded()
    {
        var sec = HomeSection.Preset(HomeRows.Tendances);
        using var st = new ActivityStore(() => null, NullLogger<ActivityStore>.Instance);
        int Seen(int from, int n, int max = 1000) => st.Record(Alice, Enumerable.Range(from, n).Select(i => Ev(HomeActivity.Shown, $"tmdb:movie:{i}", 1, "Tendances")).ToList(), _ => sec, true, 90, max, Now);
        Assert.Equal((1, 0), (Seen(1, 1), Seen(1, 1)));
        st.ForgetUsers(new[] { Alice });
        Assert.Equal(1, Seen(1, 1));
        st.ForgetAll();
        Assert.Equal(1, Seen(1, 1));
        Assert.Equal(299, Seen(1, 300));
        Assert.Equal(100, Seen(1000, 300, max: 400));   // no more cards in a day than events kept
    }
}
