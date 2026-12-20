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
        Setting = Experiments.Setting.DiversityPercent, Values = values.ToList(), Sections = { HomeRows.Tendances }, HoldoutPercent = 0,
    };

    private static double Diversity(PluginConfiguration c) => c.HomeSections.Single(s => s.Id == HomeRows.Tendances).DiversityPercent;

    [Fact]
    public void AStartIsRefusedWithItsReasonWhenTheTestCouldNotBeRead()
    {
        Assert.NotNull(new PluginConfiguration().StartExperiment(Wanted(50, 200), Now));            // activity not measured
        var c = Measured();
        c.ActivityPerAccount = false;
        Assert.NotNull(c.StartExperiment(Wanted(50, 200), Now));                                   // totals only: no variant to credit
        c.ActivityPerAccount = true;
        c.ActivitySections = new() { HomeRows.PourToi };
        Assert.NotNull(c.StartExperiment(Wanted(50, 200), Now));                                   // the tested section is not measured
        c.ActivitySections = new();
        Assert.NotNull(c.StartExperiment(Wanted(50), Now));                                        // one value, no control group
        Assert.NotNull(c.StartExperiment(Wanted(1, 2, 3, 4, 5), Now));                             // more than 4 values
        var unknown = Wanted(50, 200);
        unknown.Sections = new() { "Perso999" };
        Assert.NotNull(c.StartExperiment(unknown, Now));
        Assert.Null(c.Experiment);                                                                 // nothing started
    }

    [Fact]
    public void AStartedTestRunsUntilStoppedAndASecondOneWaits()
    {
        var c = Measured();
        var wanted = Wanted(50, 200);
        wanted.HoldoutPercent = 80;
        Assert.Null(c.StartExperiment(wanted, Now));
        var x = c.Experiment!;
        Assert.True(x.Running);
        Assert.Equal((Now, 0.0, 50), (x.Since, x.Until, x.HoldoutPercent));                       // control group bounded
        Assert.Equal(32, x.Id.Length);
        Assert.NotNull(x.Draw());
        Assert.NotNull(c.StartExperiment(Wanted(10, 20), Now + 1));                                // one at a time
        Assert.True(c.StopExperiment(Now + 100));
        Assert.Equal((false, Now + 100), (x.Running, x.Until));
        Assert.False(c.StopExperiment(Now + 200));                                                 // already stopped
        Assert.Null(c.StartExperiment(Wanted(10, 20), Now + 300));                                 // a new one replaces it
        Assert.NotEqual(x.Id, c.Experiment!.Id);
    }

    [Fact]
    public void KeepingAValueWritesItWithinBoundsAndUndoPutsTheOldOneBack()
    {
        var c = Measured();
        double before = Diversity(c);
        int other = c.HomeSections.Single(s => s.Id == HomeRows.PourToi).DiversityPercent;
        Assert.Null(c.StartExperiment(Wanted(50, 1e9), Now));
        Assert.False(c.Adopt(2, Now + 1));                                                         // no third value
        Assert.False(c.Adopt(Experiments.Control, Now + 1));
        Assert.True(c.Adopt(1, Now + 1));
        Assert.Equal(300, Diversity(c));                                                           // within the section's bounds
        Assert.False(c.Experiment!.Running);                                                       // keeping a value stops the test
        Assert.Equal(other, c.HomeSections.Single(s => s.Id == HomeRows.PourToi).DiversityPercent);   // another section untouched
        Assert.True(c.UndoAdoption());
        Assert.Equal(before, Diversity(c));
        Assert.False(c.UndoAdoption());                                                            // nothing left to put back
    }
}
