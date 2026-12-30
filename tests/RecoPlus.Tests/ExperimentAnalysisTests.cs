using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Configuration;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// Where an experiment stands: the home activity of its sections while it ran, credited to the variant each account had
/// at that moment, compared between variants, with the time still needed.
/// </summary>
public class ExperimentAnalysisTests
{
    private const double Since = 1_800_000_000;
    private const double Until = Since + (14 * Core.Day);
    private static readonly HashSet<string> Trending = new() { HomeRows.Tendances };

    // seen at t, on lists computed at that moment or at « made »
    private static HomeActivity.Event Ev(string kind, double t, string row = HomeRows.Tendances, string item = "x", double? made = null)
        => new() { Kind = kind, Item = item, Row = row, Pos = 1, T = t, Made = made ?? t };

    [Fact]
    public void OnlyTheExperimentsSectionsAndTimeCountAndTheBetterVariantComesOut()
    {
        var spec = new Experiments.Spec("exp-a", 2, 0, Experiments.Unit.Account, 7);
        var byUser = new Dictionary<string, List<HomeActivity.Event>>();
        for (int i = 0; i < 80; i++)
        {
            byUser["account" + i] = new()
            {
                Ev(HomeActivity.Shown, Since + Core.Day), Ev(HomeActivity.Open, Since + Core.Day),   // counted
                Ev(HomeActivity.Shown, Since - Core.Day),                                            // before it started
                Ev(HomeActivity.Shown, Until + Core.Day),                                            // after it stopped
                Ev(HomeActivity.Shown, Since + Core.Day, HomeRows.PourToi),                          // another section
                Ev(HomeActivity.Shown, Since + 60, made: Since - 60),                                // lists from before it: no variant
            };
        }

        byUser[HomeActivity.Anonymous] = new() { Ev(HomeActivity.Shown, Since + Core.Day) };     // no account: no variant
        // variant 1: every title opened is then started
        var a = Experiments.Analyse(spec, Trending, Since, Until, byUser, (user, e) => (Experiments.Assign(spec, user, e.T) == 1, false), Until + (30 * Core.Day));
        Assert.Equal(new[] { 0, 1 }, a.Variants.Select(v => v.Variant));
        Assert.Equal(80, a.Variants.Sum(v => v.Accounts));
        Assert.Equal(80.0, a.Variants.Sum(v => v.Exposure), 9);                                    // one card at place 1 each
        Assert.Equal(1.0, a.Variants.Single(v => v.Variant == 0).Rate, 9);
        Assert.Equal(1.0 + Experiments.StartGain, a.Variants.Single(v => v.Variant == 1).Rate, 9);
        Assert.True(a.Variants.Single(v => v.Variant == 1).ProbBest > 0.95);
        Assert.Equal(14, a.Days, 9);                                                              // until it stopped, not now
        var again = Experiments.Analyse(spec, Trending, Since, Until, byUser, (user, e) => (Experiments.Assign(spec, user, e.T) == 1, false), Until + (30 * Core.Day));
        Assert.Equal(a.Variants, again.Variants);                                                 // reproducible
    }

    [Fact]
    public void ByPeriodAnAccountCountsForEachVariantItHad()
    {
        var spec = new Experiments.Spec("exp-p", 2, 0, Experiments.Unit.Period, 7);
        var weeks = Enumerable.Range(0, 12).Select(w => Since + (w * 7.0 * Core.Day) + Core.Day).ToList();
        var byUser = new Dictionary<string, List<HomeActivity.Event>> { ["account1"] = weeks.Select(t => Ev(HomeActivity.Shown, t)).ToList() };
        var a = Experiments.Analyse(spec, Trending, Since, 0, byUser, (_, _) => (false, false), Since + (90 * Core.Day));
        Assert.Equal(new[] { 0, 1 }, a.Variants.Select(v => v.Variant));
        Assert.All(a.Variants, v => Assert.Equal(1, v.Accounts));
        Assert.Equal(12.0, a.Variants.Sum(v => v.Exposure), 9);
        Assert.Equal(
            weeks.Count(t => Experiments.Assign(spec, "account1", t) == 0),
            a.Variants.Single(v => v.Variant == 0).Exposure, 9);
    }

    [Fact]
    public void ACardCountsForTheValueItsListWasComputedWith()
    {
        // an account computed only after its plays keeps the previous value on screen when the period changes
        var spec = new Experiments.Spec("exp-p", 2, 0, Experiments.Unit.Period, 7);
        double week = 7 * Core.Day;
        double made = Enumerable.Range(1, 50).Select(w => Since + (w * week)).First(t => Experiments.Assign(spec, "account1", t) != Experiments.Assign(spec, "account1", t + week));
        var byUser = new Dictionary<string, List<HomeActivity.Event>> { ["account1"] = new() { Ev(HomeActivity.Shown, made + week, made: made) } };
        var a = Experiments.Analyse(spec, Trending, Since, 0, byUser, (_, _) => (false, false), made + (2 * week));
        Assert.Equal(Experiments.Assign(spec, "account1", made), Assert.Single(a.Variants).Variant);
        Assert.Equal("exp-p", a.Id);
        // every account is computed again when the period changes, and only then
        var x = new ExperimentConfig { Running = true, Id = "exp-p", Values = { 0.2, 0.8 }, Sections = { HomeRows.Tendances }, ByPeriod = true, PeriodDays = 7 };
        double start = System.Math.Ceiling(Since / week) * week;
        Assert.True(x.Turned(start - 1, start));
        Assert.False(x.Turned(start, start + week - 1));
        x.ByPeriod = false;
        Assert.False(x.Turned(start - 1, start));                         // one value per account: nothing turns
        (x.ByPeriod, x.Running) = (true, false);
        Assert.False(x.Turned(start - 1, start));                         // stopped
    }

    [Fact]
    public void TimeLeftShrinksWithAttentionAndCannotBeEstimatedWithoutIt()
    {
        var spec = new Experiments.Spec("exp-t", 2, 0.1, Experiments.Unit.Account, 7);
        var none = Experiments.Analyse(spec, Trending, Since, 0, new Dictionary<string, List<HomeActivity.Event>>(), (_, _) => (false, false), Since + (7 * Core.Day));
        Assert.Empty(none.Variants);
        Assert.Equal(double.PositiveInfinity, none.WeeksLeft);
        static Dictionary<string, List<HomeActivity.Event>> Seen(int accounts, int cards) => Enumerable.Range(0, accounts).ToDictionary(
            i => "account" + i,
            i => Enumerable.Range(0, cards).SelectMany(c => new[] { Ev(HomeActivity.Shown, Since + Core.Day + c, item: "t" + c) }
                .Concat(c % 10 == 0 ? new[] { Ev(HomeActivity.Open, Since + Core.Day + c, item: "t" + c) } : System.Array.Empty<HomeActivity.Event>())).ToList());
        double small = Experiments.Analyse(spec, Trending, Since, 0, Seen(4, 50), (_, _) => (false, false), Since + (7 * Core.Day)).WeeksLeft;
        double large = Experiments.Analyse(spec, Trending, Since, 0, Seen(400, 50), (_, _) => (false, false), Since + (7 * Core.Day)).WeeksLeft;
        Assert.True(small > 10, $"4 accounts: {small} weeks");
        Assert.Equal(0, large);
    }

    [Fact]
    public void ThePaceCountsTheLastWeeksOverTheDaysMeasured()
    {
        double now = Since + (60 * Core.Day);
        var byUser = new Dictionary<string, List<HomeActivity.Event>>
        {
            ["account1"] = new() { Ev(HomeActivity.Shown, now - (50 * Core.Day)), Ev(HomeActivity.Shown, now - (14 * Core.Day)), Ev(HomeActivity.Open, now - (14 * Core.Day)) },
            ["account2"] = new() { Ev(HomeActivity.Shown, now - (14 * Core.Day), item: "y") },
        };
        var pace = new Experiments.Pace(byUser, (_, _) => (false, false), now);
        var (perWeek, rate, _) = pace.In(System.Array.Empty<string>());
        Assert.Equal(1.0, perWeek, 9);                       // 2 cards over the 2 weeks measured (the one 50 days ago is too old)
        Assert.Equal(0.5, rate, 9);                          // one opening for 2 cards seen
        var fresh = new Dictionary<string, List<HomeActivity.Event>> { ["account1"] = new() { Ev(HomeActivity.Shown, now - Core.Day) } };
        // a title opened from two sections is watched once
        HomeActivity.Event Ev2(string kind, string row, double t) => new() { Kind = kind, Item = "x", Row = row, Pos = 1, T = t };
        var twice = new List<HomeActivity.Event> { Ev2("shown", HomeRows.PourToi, now - 100), Ev2("open", HomeRows.PourToi, now - 90), Ev2("shown", HomeRows.Tendances, now - 80), Ev2("open", HomeRows.Tendances, now - 70) };
        var both = new Experiments.Pace(new Dictionary<string, List<HomeActivity.Event>> { ["a"] = twice }, (_, _) => (true, true), now).In(System.Array.Empty<string>());
        var once = Experiments.Score(0, twice, _ => (true, true));
        Assert.Equal(once.Gain / once.Exposure, both.Rate, 9);
        Assert.Equal(1.0, new Experiments.Pace(fresh, (_, _) => (false, false), now).In(System.Array.Empty<string>()).PerWeek, 9);   // measured for a day: one week at least
        // only the sections tested count: nothing seen in this one
        Assert.Equal(perWeek, pace.In(Trending).PerWeek, 9);
        Assert.Equal(double.PositiveInfinity, pace.Weeks(new[] { HomeRows.PourToi }, 2));
        Assert.True(double.IsFinite(pace.Weeks(Trending, 2)));
    }

    [Fact]
    public void AnExperimentNeverStartedHasNoResultsAndAStoppedOneKeepsThem()
    {
        var byUser = new Dictionary<string, List<HomeActivity.Event>> { ["account1"] = new() { Ev(HomeActivity.Shown, Since + Core.Day) } };
        var x = new ExperimentConfig { Id = "exp-c", Values = { 0.2, 0.8 }, Sections = { HomeRows.Tendances } };
        Assert.Null(x.Analyse(byUser, (_, _) => (false, false), Until));                         // never started
        x.Since = double.NaN;
        Assert.Null(x.Analyse(byUser, (_, _) => (false, false), Until));                         // a stored time that is not one
        (x.Running, x.Since) = (true, Since);
        Assert.NotNull(x.Draw());
        Assert.Equal(1.0, x.Analyse(byUser, (_, _) => (false, false), Until)!.Variants.Sum(v => v.Exposure), 9);
        (x.Running, x.Until) = (false, Since + (0.5 * Core.Day));
        Assert.Null(x.Draw());                                                                    // stopped: nothing varies
        var stopped = x.Analyse(byUser, (_, _) => (false, false), Until)!;                       // its results stay readable
        Assert.Equal(0.5, stopped.Days, 9);
        Assert.Empty(stopped.Variants);                                                           // the card came after it stopped
    }
}
