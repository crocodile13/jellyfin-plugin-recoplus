using Jellyfin.Plugin.RecoPlus.Configuration;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>Applying a calibration, or the default engine settings: what changes, and what the way back finds.</summary>
public class EngineReplacedTests
{
    [Fact]
    public void ACalibrationAppliedTwiceKeepsTheSettingsFromBeforeForTheWayBack()
    {
        var c = new PluginConfiguration { Engine = new EngineSettings { WQuality = 0.33 }.Sanitized() };
        var before = c.Engine;
        var measured = c.ComputationEngine();
        var proposed = measured.Clone();
        proposed.WQuality = 0.5;
        proposed.Neural = new double[] { 1, 2 };
        for (int click = 0; click < 2; click++)
        {
            c.ReplaceEngine(c.Engine.WithChange(measured, proposed));
            Assert.Equal(0.5, c.Engine.WQuality);
            Assert.Same(before, c.PreviousEngine);
        }

        c.ReplaceEngine(new EngineSettings());
        c.ReplaceEngine(new EngineSettings());
        Assert.Equal(0.5, c.PreviousEngine!.WQuality);
    }

    [Fact]
    public void ACalibrationWritesOnlyWhatItChanged()
    {
        var c = new PluginConfiguration();
        var measured = c.ComputationEngine().WithSaga(!c.Engine.Saga);   // the presented section's own rule: not a setting of the engine
        var proposed = measured.Clone();
        proposed.WQuality = 0.5;
        c.Engine.HalfLifeDays = 123;                                     // changed by hand while the calibration ran
        bool saga = c.Engine.Saga;
        c.ReplaceEngine(c.Engine.WithChange(measured, proposed));
        Assert.Equal((0.5, 123, saga), (c.Engine.WQuality, c.Engine.HalfLifeDays, c.Engine.Saga));
    }
}
