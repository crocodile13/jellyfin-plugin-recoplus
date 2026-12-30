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
    // titles outside the library of the extended mode: a list of the moment (Trending) and the account's exploration
    private static readonly string[] InTrending = { "tmdb:movie:9001", "tmdb:movie:9002", "tmdb:movie:9003" };
    private const string Explored = "tmdb:movie:9004";

    internal static (RecoService.Run Run, RecoService.Job Job, HashSet<string> Watched) Snapshot(bool extended = false, string? hidden = null,
        Action<PluginConfiguration>? settings = null, Action<Dataset, Dictionary<string, Interaction>>? change = null, Dictionary<string, string[]>? copies = null,
        SeerrSnapshot? seerr = null, bool forgetExploration = false)
    {
        var (ctx, _, _, _) = HomeRowsTests.Setup();
        var ds = ctx.Ds;
        var user = new User("u", "DefaultAuthenticationProvider", "DefaultPasswordResetProvider");
        var key = user.Id.ToString("N");
        // the fixture's history is the account « u »: the same, under the account's key
        var h = ds.Users["u"];
        ds.Users[key] = h;
        if (change is not null)
        {
            ds.Users.Remove("u");
            change(ds, h);
            ds.LinkCollections();
        }

        var details = new Dictionary<string, SeerrDetails>(StringComparer.Ordinal);
        var lists = new Dictionary<string, RecoService.TmdbList>(StringComparer.Ordinal);
        var explored = new Dictionary<string, RecoService.ExtCandidates>(StringComparer.Ordinal);
        if (extended)
        {
            var genre = ds.Titles.Values.First(t => t.Genres.Count > 0).Genres[0];
            foreach (var id in InTrending.Append(Explored))
            {
                ds.Titles[id] = new Title { Id = id, Kind = TitleKind.Movie, Name = id, Genres = new[] { genre }, External = true, Community = 7, Votes = 5000 };
                details[id] = new SeerrDetails { MediaType = "movie", TmdbId = int.Parse(id[11..], System.Globalization.CultureInfo.InvariantCulture), Name = id, Genres = new() { genre }, VoteCount = 5000, Vote = 7 };
            }

            lists[HomeRows.Tendances] = new RecoService.TmdbList(InTrending.ToList(), InTrending.ToDictionary(x => x, _ => 1.0), InTrending.ToList());
            explored[key] = new RecoService.ExtCandidates(new() { Explored }, new() { [Explored] = 1 }, new(), new(), new(), new(), new() { [Explored] = details[Explored] });
        }

        var c = new Context(ds, ds.Now, ds.Users, new EngineSettings());
        var vec = Core.BuildVectors(ds.Titles, new EngineSettings());   // the titles outside the library have theirs, as in a computation
        var cfg = new PluginConfiguration();
        cfg.AddNewPresets(fresh: true);
        settings?.Invoke(cfg);
        var sections = cfg.Sections();

        var run = new RecoService.Run
        {
            Cfg = cfg, Settings = new EngineSettings(), ListOptions = cfg.Lists.Sanitized(cfg.RowSize), Seerr = seerr ?? new SeerrSnapshot(),
            Library = new LibrarySnapshot { Titles = ds.Titles, Collections = new(), ByTmdb = new(), EpisodeSeries = new(), Copies = copies ?? new() },
            Histories = ds.Users, UserData = new(), Titles = ds.Titles, Now = ds.Now, Dataset = ds, Context = c,
            HiddenTmdb = hidden is null ? new() : new() { [key] = new HashSet<string>(StringComparer.Ordinal) { hidden[5..] } },
            Lists = lists, ExtendedCandidates = forgetExploration ? new() : explored, LibraryAgreement = new(), Vectors = vec, Similarities = new SimilarityIndex(vec, 1_000_000),
            Sections = sections.ToDictionary(x => x.Id, StringComparer.Ordinal), MainTop = cfg.MainTop(sections),
            MarkedOffered = sections.Any(x => x.Enabled && x.ProposeMarked), MarkedPresented = cfg.PresentedOffersMarked(sections),
            OtherVersionsAsked = sections.Any(x => x.Enabled && x.OtherVersionPercent > 0),
            Details = (type, id) => details.GetValueOrDefault("tmdb:" + type + ":" + id), Rating = (_, _) => null,
        };
        var rows = RecoService.RowOptionsOf(cfg, null);
        var job = new RecoService.Job(user, ds.Titles.Values.Where(t => !t.External).Select(t => t.Id).ToHashSet(StringComparer.Ordinal), rows, new RegionGuess(new[] { "FR" }, false, false, Array.Empty<RegionClue>()),
            Extended: extended, Exposure: null, Previous: null);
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

    [Fact]
    public void AMarkedTitleComesOnlyWhereASectionOffersIt()
    {
        // a library title the account rated without playing it here: marked
        string marked = "";
        void Mark(PluginConfiguration c, string? offering)
        {
            foreach (var s in c.HomeSections)
            {
                s.ProposeMarked = s.Id == offering;
            }
        }

        UserRecs Recs(string? offering)
        {
            var (run, job, watched) = Snapshot(settings: c => Mark(c, offering));
            var h = run.Histories[job.User.Id.ToString("N")];
            marked = job.Accessible.Where(id => !watched.Contains(id)).OrderBy(id => id, StringComparer.Ordinal).First();
            h[marked] = new Interaction { Title = marked, Rating = 1.0 };
            return RecoService.AccountRecs(run, job);
        }

        bool InRows(UserRecs r, Func<string, bool> section) => r.Rows.Any(x => section(HomeRows.SectionOf(x.Key)) && x.Value.Contains(marked));
        var none = Recs(null);
        Assert.DoesNotContain(marked, none.Ranked);                          // as before 1.8.0: no section offers it
        Assert.False(InRows(none, _ => true));
        var suite = Recs(HomeRows.Suite);
        Assert.DoesNotContain(marked, suite.Ranked);                         // the presented list follows « For you »
        Assert.False(InRows(suite, id => id != HomeRows.Suite));             // shown nowhere else
        var main = Recs(HomeRows.PourToi);
        Assert.Contains(marked, main.Ranked);                                // « For you » offers it: in its list
        Assert.False(InRows(main, id => id != HomeRows.PourToi));
    }

    [Fact]
    public void AnExperimentVariesEveryRowOfAnAnchoredSection()
    {
        var experiment = new ExperimentConfig
        {
            Running = true, Id = "exp-1", Setting = Experiments.Setting.TasteShare, Values = { 0.2, 0.95 }, Sections = { "ParceQue1" }, HoldoutPercent = 0,
        };
        var (run, _, _) = Snapshot(settings: c => c.Experiment = experiment);   // a new installation: one « Because » section of three rows
        var own = RecoService.SectionsOf(run, "account1");
        var value = experiment.Values[Experiments.Assign(experiment.Draw()!, "account1", run.Now)];
        foreach (var id in new[] { "ParceQue1", "ParceQue1_2", "ParceQue1_3" })
        {
            Assert.NotEqual(value, run.Sections[id].TasteShare);
            Assert.Equal(value, own[id].TasteShare);
        }
    }

    [Fact]
    public void AnExperimentGivesEachAccountItsVariantInItsSectionsOnly()
    {
        var experiment = new ExperimentConfig
        {
            Running = true, Id = "exp-1", Setting = Experiments.Setting.TasteShare, Values = { 0.2, 0.95 }, Sections = { HomeRows.Tendances }, HoldoutPercent = 0,
        };
        // without an experiment: the shared sections themselves, nothing copied
        var (plain, plainJob, _) = Snapshot();
        Assert.Same(plain.Sections, RecoService.SectionsOf(plain, plainJob.User.Id.ToString("N")));
        var (run, job, _) = Snapshot(settings: c => c.Experiment = experiment);
        var shared = run.Sections[HomeRows.Tendances].TasteShare;
        var values = new HashSet<double>();
        foreach (var account in Enumerable.Range(0, 40).Select(i => "account" + i))
        {
            var own = RecoService.SectionsOf(run, account);
            int v = Experiments.Assign(experiment.Draw()!, account, run.Now);
            Assert.Equal(experiment.Values[v], own[HomeRows.Tendances].TasteShare);
            Assert.Same(run.Sections[HomeRows.PourToi], own[HomeRows.PourToi]);     // another section: the shared one
            values.Add(own[HomeRows.Tendances].TasteShare);
        }

        Assert.Equal(new HashSet<double> { 0.2, 0.95 }, values);                     // both variants drawn
        Assert.Equal(shared, run.Sections[HomeRows.Tendances].TasteShare);          // the shared section untouched
        // a control group: its accounts keep the shared sections; stopped, nothing varies
        experiment.HoldoutPercent = 50;
        Assert.Contains(Enumerable.Range(0, 40).Select(i => RecoService.SectionsOf(run, "account" + i)), x => ReferenceEquals(x, run.Sections));
        experiment.Running = false;
        Assert.Same(run.Sections, RecoService.SectionsOf(run, "account1"));
        // the whole computation of an account under its variant
        experiment.Running = true;
        Assert.NotEmpty(RecoService.AccountRecs(run, job).Rows);
    }

    [Fact]
    public void ATitleTheAccountHidIsNeverInAListOfTheMoment()
    {
        // titles outside the library: offered (Extended) and placed in their row (Layouts, « movie:123 »)
        static bool Offered(UserRecs r, int id) => r.Extended.Any(e => e.TmdbId == id) || r.Layouts.Values.Any(l => l.Contains("movie:" + id));
        // the list of the moment receives its titles outside the library while the account's exploration runs
        var (run, job, _) = Snapshot(extended: true);
        var all = RecoService.AccountRecs(run, job);
        Assert.True(Offered(all, 9002));
        Assert.Contains("movie:9002", all.Layouts.GetValueOrDefault(HomeRows.Tendances) ?? new List<string>());
        // hidden by the account (Home Screen Sections): offered nowhere, whatever the order of the steps
        var (run2, job2, _) = Snapshot(extended: true, hidden: "tmdb:movie:9002");
        var r = RecoService.AccountRecs(run2, job2);
        Assert.False(Offered(r, 9002));
        Assert.True(Offered(r, 9001) && Offered(r, 9003));   // the list still gets the others
    }
}
