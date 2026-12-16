using System;
using System.Collections.Generic;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Configuration;

/// <summary>The experiment on a section setting (experiment mode, off by default).</summary>
public sealed partial class PluginConfiguration
{
    /// <summary>The experiment, running or not; null: none ever set.</summary>
    public ExperimentConfig? Experiment { get; set; }
}

/// <summary>
/// An experiment: one setting of a closed list (<see cref="Experiments.Setting"/>) takes, for each account of the chosen
/// sections, the value of its variant (or stays as it is for the control group), drawn from a stable hash.
/// </summary>
public sealed class ExperimentConfig
{
    /// <summary>On: each account gets its variant at each computation.</summary>
    public bool Running { get; set; }

    /// <summary>Stable identifier, the draw's seed (set when it starts).</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>The setting that varies.</summary>
    public Experiments.Setting Setting { get; set; }

    /// <summary>Its values, one per variant (1 to 4; one value is compared with the control group only).</summary>
    public List<double> Values { get; set; } = new();

    /// <summary>The sections where it varies.</summary>
    public List<string> Sections { get; set; } = new();

    /// <summary>Share of accounts kept on the current settings (control group), in percent (0 to 50).</summary>
    public int HoldoutPercent { get; set; } = 10;

    /// <summary>A variant per period rather than per account (few accounts: each one compares the variants).</summary>
    public bool ByPeriod { get; set; }

    /// <summary>Length of a period, in days (1 to 60).</summary>
    public int PeriodDays { get; set; } = 7;

    /// <summary>
    /// The draw, bounded; null when nothing varies: stopped, without a seed or a section, or without anything to compare
    /// (a single value and no control group). Values beyond the fourth are not drawn.
    /// </summary>
    public Experiments.Spec? Draw()
    {
        int n = Math.Min(Values.Count, 4);
        int holdout = Math.Clamp(HoldoutPercent, 0, 50);
        return Running && Id.Length > 0 && Sections.Count > 0 && n >= 1 && (n >= 2 || holdout > 0)
            ? new Experiments.Spec(Id, n, holdout / 100.0, ByPeriod ? Experiments.Unit.Period : Experiments.Unit.Account, Math.Clamp(PeriodDays, 1, 60))
            : null;
    }
}
