using System.Linq;
using Jellyfin.Plugin.RecoPlus.Configuration;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// The experiment's actions on the configuration: start (refused with its reason when it could not be read), stop, keep a
/// value in the tested sections, and put the previous values back.
/// </summary>
public class ExperimentActionsTests
{
    private const double Now = 1_800_000_000;

    private static PluginConfiguration Measured()
    {
        var c = new PluginConfiguration { TrackActivity = true };
        c.Sections();   // default sections stored
        return c;
    }

    private static ExperimentConfig Wanted(params double[] values) => new()
    {
        Setting = Experiments.Setting.TasteShare, Values = values.ToList(), Sections = { HomeRows.Tendances }, HoldoutPercent = 0,
    };

    private static double Taste(PluginConfiguration c) => c.HomeSections.Single(s => s.Id == HomeRows.Tendances).TasteShare;

    [Fact]
    public void AStartIsRefusedWithItsReasonWhenTheTestCouldNotBeRead()
    {
        Assert.NotNull(new PluginConfiguration().StartExperiment(Wanted(0.2, 0.8), Now));            // activity not measured
        var c = Measured();
        c.ActivityPerAccount = false;
        Assert.NotNull(c.StartExperiment(Wanted(0.2, 0.8), Now));                                   // totals only: no variant to credit
        c.ActivityPerAccount = true;
        c.ActivitySections = new() { HomeRows.PourToi };
        Assert.NotNull(c.StartExperiment(Wanted(0.2, 0.8), Now));                                   // the tested section is not measured
        c.ActivitySections = new();
        Assert.NotNull(c.StartExperiment(Wanted(0.5), Now));                                        // one value, no control group
        Assert.NotNull(c.StartExperiment(Wanted(0.1, 0.2, 0.3, 0.4, 0.5), Now));                             // more than 4 values
        var unknown = Wanted(0.2, 0.8);
        unknown.Sections = new() { "Perso999" };
        Assert.NotNull(c.StartExperiment(unknown, Now));
        Assert.NotNull(c.StartExperiment(Wanted(5, 9), Now));                                      // both brought back to 1: one value, twice
        var without = Wanted(0.2, 0.8);
        without.Sections = new() { HomeRows.Tendances, HomeRows.PourToi };
        Assert.NotNull(c.StartExperiment(without, Now));                                           // no share of taste in « For you »
        var same = Wanted(Taste(c));
        same.HoldoutPercent = 50;
        Assert.NotNull(c.StartExperiment(same, Now));                                              // the current value against itself
        var diverse = new ExperimentConfig { Setting = Experiments.Setting.DiversityPercent, Values = { 50, 200 }, Sections = { "Perso1" } };
        var own = HomeSection.Blank();
        (own.Id, own.Enabled, own.Pins, own.TopRandomPercent) = ("Perso1", true, false, 40);
        c.HomeSections.Add(own);
        (c.Engine.SectionDiversity, c.Engine.Mmr) = (true, 0.5);
        Assert.NotNull(c.StartExperiment(diverse, Now));                                           // a top of the list of its own: no diversity in it
        Assert.Null(c.Experiment);                                                                 // nothing started
        own.TopRandomPercent = c.HomeSections.Single(s => s.Id == HomeRows.PourToi).TopRandomPercent;
        Assert.Null(c.StartExperiment(diverse, Now));
        c.Experiment = null;
    }

    [Fact]
    public void AStartedTestRunsUntilStoppedAndASecondOneWaits()
    {
        var c = Measured();
        var wanted = Wanted(0.2, 0.8);
        wanted.HoldoutPercent = 80;
        Assert.Null(c.StartExperiment(wanted, Now));
        var x = c.Experiment!;
        Assert.True(x.Running);
        Assert.Equal((Now, 0.0, 50), (x.Since, x.Until, x.HoldoutPercent));                       // control group bounded
        Assert.Equal(32, x.Id.Length);
        Assert.NotNull(x.Draw());
        Assert.NotNull(c.StartExperiment(Wanted(0.1, 0.2), Now + 1));                                // one at a time
        Assert.True(c.StopExperiment(Now + 100));
        Assert.Equal((false, Now + 100), (x.Running, x.Until));
        Assert.False(c.StopExperiment(Now + 200));                                                 // already stopped
        Assert.Null(c.StartExperiment(Wanted(0.1, 0.2), Now + 300));                                 // a new one replaces it
        Assert.NotEqual(x.Id, c.Experiment!.Id);
    }

    [Fact]
    public void KeepingAValueWritesItWithinBoundsAndUndoPutsTheOldOneBack()
    {
        var c = Measured();
        double before = Taste(c);
        double other = c.HomeSections.Single(s => s.Id == HomeRows.PourToi).TasteShare;
        Assert.Null(c.StartExperiment(Wanted(0.5, 1e9), Now));
        Assert.False(c.Adopt(2, Now + 1));                                                         // no third value
        Assert.False(c.Adopt(Experiments.Control, Now + 1));
        Assert.True(c.Adopt(1, Now + 1));
        Assert.Equal(1, Taste(c));                                                             // within the section's bounds
        Assert.False(c.Experiment!.Running);                                                       // keeping a value stops the test
        Assert.Equal(other, c.HomeSections.Single(s => s.Id == HomeRows.PourToi).TasteShare);   // another section untouched
        Assert.False(c.Adopt(0, Now + 2));                                                         // a second click: the values from before stay those to put back
        Assert.True(c.UndoAdoption());
        Assert.Equal(before, Taste(c));
        Assert.False(c.UndoAdoption());                                                            // nothing left to put back
    }
}
