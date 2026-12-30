using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Data;
using Microsoft.Extensions.Logging.Abstractions;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>Measure of the offers' effect: ledger, rates by row and by place, share of plays.</summary>
public class MeasurementTests
{
    private const double Now = 1_790_000_000;
    private const double D = Core.Day;

    private static Dictionary<string, List<string>> Rows(params (string Row, string[] Ids)[] r)
        => r.ToDictionary(x => x.Row, x => x.Ids.ToList(), StringComparer.Ordinal);

    [Fact]
    public void LedgerKeepsTheFirstOfferAndForgetsStaleOnes()
    {
        var l = new Dictionary<string, Measurement.Entry>(StringComparer.Ordinal);
        // same title in two rows: the best place wins; title outside the library ignored
        Measurement.Record(l, Rows(("Films", new[] { "a", "b" }), ("PourToi", new[] { "x", "y", "b" }), ("ParceQue2", new[] { "c" }), ("Series", new[] { "tmdb:tv:1" })),
            id => !id.StartsWith("tmdb:", StringComparison.Ordinal), Now - (10 * D));
        Assert.Equal(("Films", 2), (l["b"].Row, l["b"].Position));
        Assert.Equal(("PourToi", 1), (l["x"].Row, l["x"].Position));
        Assert.Equal(("ParceQue", 1), (l["c"].Row, l["c"].Position));      // « ParceQue2 » → « ParceQue »
        Assert.False(l.ContainsKey("tmdb:tv:1"));

        // offered again elsewhere: the first offer stays, the last moves forward
        Measurement.Record(l, Rows(("Series", new[] { "b" })), _ => true, Now);
        Assert.Equal(("Films", 2, Now - (10 * D), Now), (l["b"].Row, l["b"].Position, l["b"].First, l["b"].Last));

        // not offered for more than ForgetDays: forgotten
        Measurement.Record(l, Rows(("Films", new[] { "b" })), _ => true, Now + ((Measurement.ForgetDays - 5) * D));
        Assert.Equal(new[] { "b" }, l.Keys.ToArray());

        // bounded size: the oldest last offers leave first
        var m = new Dictionary<string, Measurement.Entry>(StringComparer.Ordinal);
        Measurement.Record(m, Rows(("Films", new[] { "1", "2" })), _ => true, Now - D, max: 3);
        Measurement.Record(m, Rows(("Films", new[] { "3", "4" })), _ => true, Now, max: 3);
        Assert.Equal(new[] { "2", "3", "4" }, m.Keys.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void RatesCountOnlyTitlesOfferedLongEnoughAgoAndPlaysAfterTheOffer()
    {
        static Measurement.Entry E(string row, int pos, double daysAgo) => new() { Row = row, Position = pos, First = Now - (daysAgo * D), Last = Now - D };
        var ledger = new Dictionary<string, Dictionary<string, Measurement.Entry>>(StringComparer.Ordinal)
        {
            ["u"] = new(StringComparer.Ordinal)
            {
                ["m1"] = E("PourToi", 1, 40),   // started 2 d after, finished: counts everywhere
                ["m2"] = E("PourToi", 2, 40),   // jamais lu
                ["m3"] = E("Films", 8, 40),     // played 10 d after: not « within 7 d », finished within 30 d
                ["m4"] = E("Films", 25, 40),    // already played BEFORE the offer: nothing
                ["m5"] = E("PourToi", 3, 3),    // too recent, not played: not counted yet
                ["m6"] = E("PourToi", 4, 3),    // too recent: started already, not counted before the others of its age either
                ["s1"] = E("Series", 12, 40),   // series started, not finished (10 %)
                ["k1"] = E("PourToi", 5, 40),   // only liked (watchlist): not a play
            },
        };
        var titles = new Dictionary<string, Title>(StringComparer.Ordinal)
        {
            ["s1"] = new() { Id = "s1", Kind = TitleKind.Series, Name = "S" },
        };
        Interaction I(string id, double startDaysAgo, double lastDaysAgo, bool played, double comp, int eps = 0)
            => new() { Title = id, Start = Now - (startDaysAgo * D), Last = Now - (lastDaysAgo * D), Played = played, Completion = comp, Episodes = eps };
        var hist = new Dictionary<string, Dictionary<string, Interaction>>(StringComparer.Ordinal)
        {
            ["u"] = new(StringComparer.Ordinal)
            {
                ["m1"] = I("m1", 38, 38, true, 1),
                ["m3"] = I("m3", 30, 29, true, 1),
                ["m4"] = I("m4", 60, 60, true, 1),
                ["m6"] = I("m6", 1, 1, false, 0.3),
                ["s1"] = I("s1", 39, 20, true, 0.1, 2),
                ["k1"] = new() { Title = "k1", Start = Now - (39 * D), Watchlisted = Now - (39 * D), Rating = 1.0 },
                ["z"] = I("z", 5, 5, true, 1),           // played recently without having been offered
            },
        };

        var r = Measurement.Compute(ledger, hist, titles, Now);
        // within 7 d: m1, m2, m3, m4, s1, k1 (≥ 7 d); started: m1, s1. Not m6: a recent success without the recent failures
        // (m5) would raise the share
        Assert.Equal((6, 2), (r.All.Proposed7, r.All.Started7));
        // within 30 d: m1, m2, m3, m4, s1, k1; finished: m1, m3 (the series at 10 % is not)
        Assert.Equal((6, 2), (r.All.Proposed30, r.All.Finished30));
        Assert.Equal(Math.Round(2.0 / 6, 4), r.All.StartRate);
        Assert.Equal((3, 1), (r.ByRow["PourToi"].Proposed7, r.ByRow["PourToi"].Started7));
        Assert.Equal((2, 0, 2, 1), (r.ByRow["Films"].Proposed7, r.ByRow["Films"].Started7, r.ByRow["Films"].Proposed30, r.ByRow["Films"].Finished30));
        Assert.Equal(new[] { "1-5", "11-20", "21+", "6-10" }, r.ByPosition.Keys.ToArray());
        Assert.Equal(1, r.ByPosition["1-5"].Started7);              // m1
        // plays of the last 30 days: m3 (30 d ago), m6, z; offered shortly before: m3, m6
        Assert.Equal((3, 2), (r.RecentStarts, r.RecentFromReco));
        Assert.Equal(40, r.Days);
    }

    [Fact]
    public void EmptyInputsGiveAnEmptyReportWithoutRates()
    {
        var r = Measurement.Compute(new Dictionary<string, Dictionary<string, Measurement.Entry>>(), new Dictionary<string, Dictionary<string, Interaction>>(), new Dictionary<string, Title>(), Now);
        Assert.Null(r.All.StartRate);
        Assert.Null(r.All.FinishRate);
        Assert.Null(r.RecentShare);
        Assert.Equal(0, r.Days);
        Assert.Equal("1-5", Measurement.Bucket(1));
        Assert.Equal("6-10", Measurement.Bucket(10));
        Assert.Equal("21+", Measurement.Bucket(99));
    }

    [Fact]
    public void DeletedAccountsAreForgottenByBothRegisters()
    {
        using var led = new RecoLedger(() => null, NullLogger<RecoLedger>.Instance);
        led.Record("u", Rows(("PourToi", new[] { "a" })), _ => true, Now);
        led.Record("gone", Rows(("PourToi", new[] { "a" })), _ => true, Now);
        var keep = new HashSet<string>(StringComparer.Ordinal) { "u" };
        Assert.Equal(1, led.Retain(keep));
        Assert.Equal(new[] { "u" }, led.Snapshot().Keys.ToArray());
        Assert.Equal(0, led.Retain(keep));

        using var imp = new ImpressionStore(() => null, NullLogger<ImpressionStore>.Instance);
        imp.Record("u", new[] { "tmdb:movie:1" }, null, Now);
        imp.Record("gone", new[] { "tmdb:movie:1" }, null, Now);
        Assert.Equal(1, imp.Retain(keep));
        Assert.Empty(imp.For("gone", Now));
        Assert.Single(imp.For("u", Now));
    }

    [Fact]
    public void LedgerIsPersistedPerAccountAndBrokenEntriesAreDropped()
    {
        var dir = Path.Join(Path.GetTempPath(), "recoplus-led-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Join(dir, "propositions.json");
        try
        {
            using (var st = new RecoLedger(() => file, NullLogger<RecoLedger>.Instance))
            {
                st.Record("u", Rows(("PourToi", new[] { "a", "b" })), _ => true, Now);
                st.Record("v", Rows(("Films", new[] { "c" })), _ => true, Now);
                st.ForgetUsers(new[] { "v" });   // written right away (forgetting asked)
                var snap = st.Snapshot();
                snap["u"]["a"].Position = 99;                                    // copy: the ledger does not move
                Assert.Equal(1, st.Snapshot()["u"]["a"].Position);
            }

            using (var again = new RecoLedger(() => file, NullLogger<RecoLedger>.Instance))
            {
                var s = again.Snapshot();
                Assert.Equal(new[] { "u" }, s.Keys.ToArray());
                Assert.Equal(("PourToi", 2, Now), (s["u"]["b"].Row, s["u"]["b"].Position, s["u"]["b"].First));
            }

            File.WriteAllText(file, "{\"u\":{\"a\":{\"Row\":\"\",\"Position\":1,\"First\":1,\"Last\":2},\"b\":{\"Row\":\"Films\",\"Position\":0,\"First\":1,\"Last\":2},\"c\":{\"Row\":\"Films\",\"Position\":1,\"First\":3,\"Last\":2},\"d\":{\"Row\":\"Films\",\"Position\":4,\"First\":1,\"Last\":2}}}");
            using (var st = new RecoLedger(() => file, NullLogger<RecoLedger>.Instance))
            {
                Assert.Equal(new[] { "d" }, st.Snapshot()["u"].Keys.ToArray());
            }

            File.WriteAllText(file, "{ pas du json");
            using var broken = new RecoLedger(() => file, NullLogger<RecoLedger>.Instance);
            Assert.Empty(broken.Snapshot());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
