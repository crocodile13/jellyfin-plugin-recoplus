using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RecoPlus.Configuration;
using Jellyfin.Plugin.RecoPlus.Data;
using Jellyfin.Plugin.RecoPlus.Seerr;
using Jellyfin.Plugin.RecoPlus.Service;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>One account's whole computation, from a snapshot built in the test: no Jellyfin, no Seerr, no file.</summary>
public class AccountComputationTests
{
    private static (RecoService.Run Run, RecoService.Job Job, HashSet<string> Watched) Snapshot()
    {
        var (ctx, vec, _, _) = HomeRowsTests.Setup();
        var ds = ctx.Ds;
        var user = new User("u", "DefaultAuthenticationProvider", "DefaultPasswordResetProvider");
        var key = user.Id.ToString("N");
        // the fixture's history is the account « u »: the same, under the account's key
        var h = ds.Users["u"];
        ds.Users[key] = h;
        var c = new Context(ds, ds.Now, ds.Users, new EngineSettings());
        var cfg = new PluginConfiguration();
        cfg.AddNewPresets(fresh: true);
        var sections = cfg.Sections();
        var run = new RecoService.Run
        {
            Cfg = cfg, Settings = new EngineSettings(), ListOptions = cfg.Lists.Sanitized(cfg.RowSize), Seerr = new SeerrSnapshot(),
            Library = new LibrarySnapshot { Titles = ds.Titles, Collections = new(), ByTmdb = new(), EpisodeSeries = new() },
            Histories = ds.Users, UserData = new(), Titles = ds.Titles, HiddenTmdb = new(), Lists = new(), Now = ds.Now, Dataset = ds, Context = c,
            ExtendedCandidates = new(), LibraryAgreement = new(), Vectors = vec, Similarities = new SimilarityIndex(vec, 1_000_000),
            Sections = sections.ToDictionary(x => x.Id, StringComparer.Ordinal), MainTop = cfg.MainTop(sections),
            Details = (_, _) => null, Rating = (_, _) => null,
        };
        var rows = RecoService.RowOptionsOf(cfg, null);
        var job = new RecoService.Job(user, ds.Titles.Keys.ToHashSet(StringComparer.Ordinal), rows, new RegionGuess(new[] { "FR" }, false, false, Array.Empty<RegionClue>()),
            Extended: false, Exposure: null, Previous: null);
        return (run, job, h.Keys.ToHashSet(StringComparer.Ordinal));
    }

    [Fact]
    public void AnAccountGetsItsRowsFromTheSnapshotAlone()
    {
        var (run, job, watched) = Snapshot();
        var r = RecoService.AccountRecs(run, job);
        Assert.NotEmpty(r.Ranked);
        Assert.NotEmpty(r.Rows);
        var shown = r.Rows.Values.SelectMany(x => x).ToList();
        Assert.DoesNotContain(shown, watched.Contains);                       // never a title already watched
        Assert.Equal(shown.Count, shown.Distinct().Count());                  // no title in two rows (repeats off)
        // the « Because you liked » rows of a new installation: three rows, three different liked titles
        var because = r.RowAnchors.Where(x => x.Key.StartsWith(HomeRows.ParceQue, StringComparison.Ordinal)).ToList();
        Assert.InRange(because.Count, 1, 3);
        Assert.Equal(because.Count, because.Select(x => x.Value).Distinct().Count());
        // each library title of the rows says why it is there
        Assert.All(r.Rows.Values.SelectMany(x => x).Where(id => !run.Titles[id].External), id => Assert.True(r.Reasons.ContainsKey(id), id));
    }

    [Fact]
    public void TheSameSnapshotGivesTheSameLists()
    {
        var (run1, job1, _) = Snapshot();
        var (run2, job2, _) = Snapshot();
        var a = RecoService.AccountRecs(run1, job1);
        var b = RecoService.AccountRecs(run2, job2);
        Assert.Equal(a.Ranked, b.Ranked);
        // the time is the snapshot's, never the clock's: a computation crossing midnight keeps one day for every account
        Assert.Equal(run1.At, a.ComputedAt);
        Assert.Equal(a.Rows.OrderBy(x => x.Key).Select(x => x.Key + ":" + string.Join(",", x.Value)), b.Rows.OrderBy(x => x.Key).Select(x => x.Key + ":" + string.Join(",", x.Value)));
    }
}
