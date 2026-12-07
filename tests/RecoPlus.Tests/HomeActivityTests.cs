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
/// Mesure de l'activité de l'accueil (coupée par défaut) : événements validés, bornés, résumés avec les lectures qui
/// suivent, réglages gardés par empreinte, comptes mesurés ou non, effacement d'un compte ou de tous.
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
        Assert.False(c.ActivityFor(Alice, refused: true), "le compte refuse");
        c.UserCanSetActivity = false;
        Assert.True(c.ActivityFor(Alice, refused: true), "refus non ouvert aux utilisateurs : le serveur décide");
        c.ActivityAccounts = new List<string> { "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb" };
        Assert.False(c.ActivityFor(Alice, refused: false));
        Assert.True(c.ActivityFor(Bob, refused: false));
        c.ExcludedUsers = new List<string> { Bob };
        Assert.False(c.ActivityFor(Bob, refused: false), "un compte ignoré ne l'est jamais");
    }

    [Fact]
    public void ListsWithMissingOrMalformedEntriesNeverThrow()
    {
        // la configuration peut arriver en JSON par l'API : une liste ou une entrée nulle, ou un identifiant mal formé,
        // ne compte pas et ne casse rien (avant : une exception à chaque appel de l'accueil)
        var c = new PluginConfiguration { TrackActivity = true, ExcludedUsers = new List<string> { null!, "pas-un-compte" } };
        c.ActivityAccounts = new List<string> { null!, "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", "" };
        Assert.True(c.ActivityFor(Bob, refused: false));
        Assert.False(c.ActivityFor(Alice, refused: false));
        c.ActivityAccounts = null!;
        c.ActivitySections = null!;
        Assert.True(c.ActivityFor(Alice, refused: false), "liste absente : tous les comptes");
        Assert.True(c.ActivitySection("PourToi"), "liste absente : toutes les sections");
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
        Assert.Equal(0, s.BySection["Tendances"].Started);   // lu avant l'ouverture : ne doit rien à l'accueil
        Assert.Equal(2, s.ByPosition["1-5"].Opened);
        Assert.Equal(1, s.ByPosition["11-20"].Opened);
        Assert.Equal(1, s.Accounts);
        Assert.Equal(1.0, s.BySection["Tendances"].OpenRate);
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
                    sectionOf, keepItem: true, days: 90, maxPerUser: 1000, Now);
                Assert.Equal(1, n);
                // daté par le serveur, borné en nombre puis en durée
                st.Record(Bob, new[] { Ev(HomeActivity.Open, Serie, 200, "Tendances"), Ev(HomeActivity.Shown, Serie, 1, "Tendances") }, sectionOf, true, 90, 1000, Now);
                Assert.All(st.Snapshot()[Bob], e => Assert.Equal(Now, e.T));
                st.Expire(90, 1, Now);
                Assert.Single(st.Snapshot()[Bob]);
                // totaux seulement : ni compte ni titre
                st.Record(HomeActivity.Anonymous, new[] { Ev(HomeActivity.Open, Film, 1, "Tendances") }, sectionOf, keepItem: false, 90, 1000, Now);
                Assert.Equal(string.Empty, st.Snapshot()[HomeActivity.Anonymous].Single().Item);
                // réglages de la section gardés une fois, sous l'empreinte des événements
                var fp = st.Snapshot()[Alice].Single().Fp;
                Assert.Equal(ActivityStore.Fingerprint(sec), fp);
                Assert.Equal("Tendances", st.Settings()[fp].Section);
                // un compte supprimé est oublié ; les réglages et les totaux restent
                st.Retain(new HashSet<string> { Alice });
                Assert.False(st.Snapshot().ContainsKey(Bob));
                Assert.True(st.Snapshot().ContainsKey(HomeActivity.Anonymous));
                Assert.Single(st.Settings());
                // au-delà de la durée gardée : oublié
                st.Expire(90, 1000, Now + (91 * Core.Day));
                Assert.Empty(st.Snapshot()[Alice]);
                // effacement demandé : un compte, écrit tout de suite
                Assert.Equal(1, st.ForgetUsers(new[] { Alice }));
            }

            using (var again = new ActivityStore(() => file, NullLogger<ActivityStore>.Instance))
            {
                Assert.False(again.Snapshot().ContainsKey(Alice));
                Assert.Equal(2, again.ForgetAll());   // totaux et réglages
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
}
