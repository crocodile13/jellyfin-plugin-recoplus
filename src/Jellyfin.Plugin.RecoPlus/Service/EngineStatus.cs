using System;
using System.Collections.Generic;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Service;

/// <summary>Engine status, for the configuration page (packed texts: <see cref="Texts.Pack"/>).</summary>
public sealed class EngineStatus
{
    public DateTime? LastFullRun { get; set; }

    public double LastFullRunSeconds { get; set; }

    public DateTime? LastUserRun { get; set; }

    public int UsersWithRecs { get; set; }

    public string? LastError { get; set; }

    public string PlaybackReporting { get; set; } = "not read|feminine";

    public string Seerr { get; set; } = "disabled";

    public string JellyfinEnhanced { get; set; } = "not read";

    public int ExternalTitles { get; set; }

    /// <summary>TMDb agreement for the library: liked titles explored and links to the library.</summary>
    public string TmdbLibrary { get; set; } = "disabled";

    /// <summary>TMDb lists (trending, popular, upcoming): titles read and share present in the library.</summary>
    public string TmdbLists { get; set; } = "disabled";

    /// <summary>
    /// Summary of each TMDb list (diagnosis: integration test, status): titles returned by Seerr, kept after the minimums,
    /// in the library, outside the library with their detail page.
    /// </summary>
    public Dictionary<string, int[]> TmdbListCounts { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Measure of the offers' effect (null before the first computation).</summary>
    public Measurement.Report? Measure { get; set; }

    /// <summary>Home activity summed up (null without data; measure off by default).</summary>
    public HomeActivity.Summary? Activity { get; set; }

    /// <summary>Where the experiment stands (null before one ever started; recomputed at each full computation).</summary>
    public Experiments.Analysis? Experiment { get; set; }

    /// <summary>Attention per week and gain per unit of attention of the last weeks (time an experiment would take).</summary>
    public (double PerWeek, double Rate) ExperimentPace { get; set; }

    public bool Running { get; set; }
}
