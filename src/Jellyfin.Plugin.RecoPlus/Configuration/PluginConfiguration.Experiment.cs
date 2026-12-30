using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Configuration;

/// <summary>The experiment on a section setting (experiment mode, off by default).</summary>
public sealed partial class PluginConfiguration
{
    /// <summary>The experiment, running or not; null: none ever set.</summary>
    public ExperimentConfig? Experiment { get; set; }

    /// <summary>
    /// Starts <paramref name="wanted"/> (its setting, values, sections, control group and draw) as a new experiment, in
    /// place of the previous one; null when started, otherwise why not (packed text). Its accounts need the home activity
    /// measured per account, cards seen and opened, in each of its sections: otherwise nothing could be credited.
    /// </summary>
    public string? StartExperiment(ExperimentConfig wanted, double now)
    {
        if (Experiment?.Running == true)
        {
            return "a test is already running: stop it first";
        }

        var ids = Sections().Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var sections = (wanted.Sections ?? new List<string>()).Distinct(StringComparer.Ordinal).ToList();
        if (sections.Count == 0 || sections.Any(id => !ids.Contains(id)))
        {
            return "choose one or more existing sections";
        }

        // within the setting's bounds, each once: two values brought back to the same one would be the same test twice
        var chosen = HomeSections.Where(c => c is not null && sections.Contains(c.Id, StringComparer.Ordinal)).ToList();
        var values = (wanted.Values ?? new List<double>()).Where(double.IsFinite)
            .Select(v => Experiments.ValueOf(Experiments.Apply(chosen[0], wanted.Setting, v), wanted.Setting)).Distinct().ToList();
        var x = new ExperimentConfig
        {
            Running = true, Id = Guid.NewGuid().ToString("N"), Setting = wanted.Setting, Values = values, Sections = sections,
            HoldoutPercent = Math.Clamp(wanted.HoldoutPercent, 0, 50), ByPeriod = wanted.ByPeriod, PeriodDays = Math.Clamp(wanted.PeriodDays, 1, 60), Since = now,
        };
        if (!Enum.IsDefined(wanted.Setting) || values.Count is < 1 or > 4 || x.Plan() is null)
        {
            return "enter 2 to 4 values, or a single one with a control group";
        }

        if (!chosen.All(c => Experiments.Matters(c, x.Setting, Engine, ExtendedEnabled && SeerrEnabled, c.ComposesTop && !HomeSection.SameTop(c.Top(RowSize), MainTop()))))
        {
            return "this setting has no effect in one of these sections: its card says why";
        }

        if (values.Count == 1 && chosen.All(c => Experiments.ValueOf(c.Sanitized(), x.Setting).Equals(values[0])))
        {
            return "this value is already the current one: choose another";
        }

        if (!TrackActivity || !ActivityPerAccount || !ActivityShown || !ActivityOpens || !sections.All(ActivitySection))
        {
            return "turn on the home activity measurement first (General tab): cards seen and opened, account and title kept, in every section tested";
        }

        Experiment = x;
        return null;
    }

    /// <summary>Stops the experiment: every account is back on the shared settings; its results stay readable.</summary>
    public bool StopExperiment(double now)
    {
        if (Experiment is not { Running: true } x)
        {
            return false;
        }

        (x.Running, x.Until) = (false, now);
        return true;
    }

    /// <summary>
    /// Writes <paramref name="variant"/>'s value into the setting of each section of the experiment, within the section's
    /// bounds, and stops it; the values from before are kept for <see cref="UndoAdoption"/>. False for a variant it does
    /// not have.
    /// </summary>
    public bool Adopt(int variant, double now)
    {
        // a value already kept: a second click would take it for the one from before
        if (Experiment is not { } x || x.Before is { Count: > 0 } || variant < 0 || variant >= Math.Min(x.Values.Count, 4))
        {
            return false;
        }

        StopExperiment(now);
        x.Before = new List<SectionValue>();
        foreach (var c in HomeSections.Where(c => c is not null && x.Sections.Contains(c.Id, StringComparer.Ordinal)))
        {
            x.Before.Add(new SectionValue { Section = c.Id, Value = Experiments.ValueOf(c, x.Setting) });
            Experiments.Put(c, x.Setting, Experiments.ValueOf(Experiments.Apply(c, x.Setting, x.Values[variant]), x.Setting));
        }

        return true;
    }

    /// <summary>Puts back the values the last adoption replaced; false when there is nothing to put back.</summary>
    public bool UndoAdoption()
    {
        if (Experiment is not { Before.Count: > 0 } x)
        {
            return false;
        }

        // a section deleted since then has nothing to put back
        foreach (var (c, b) in HomeSections.Where(c => c is not null).Join(x.Before, c => c.Id, b => b.Section, (c, b) => (c, b), StringComparer.Ordinal))
        {
            Experiments.Put(c, x.Setting, b.Value);
        }

        x.Before = new List<SectionValue>();
        return true;
    }
}

/// <summary>A section's value of the experiment's setting before an adoption.</summary>
public sealed class SectionValue
{
    /// <summary>The section.</summary>
    public string Section { get; set; } = string.Empty;

    /// <summary>Its value, as it was stored.</summary>
    public double Value { get; set; }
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

    /// <summary>When it started (Unix seconds; 0: never started).</summary>
    public double Since { get; set; }

    /// <summary>When it was stopped (Unix seconds; 0: not stopped).</summary>
    public double Until { get; set; }

    /// <summary>Values the last adoption replaced, one per section (empty: nothing to put back).</summary>
    public List<SectionValue> Before { get; set; } = new();

    /// <summary>
    /// The draw, bounded, while the experiment runs; null when nothing varies: stopped, or nothing to draw
    /// (<see cref="Plan"/>).
    /// </summary>
    public Experiments.Spec? Draw() => Running ? Plan() : null;

    /// <summary>
    /// A running test drawn by period changed period between two times: every account is computed again, also those that
    /// watch nothing (nothing else would give them their new value).
    /// </summary>
    public bool Turned(double from, double to) => Draw() is { } draw && Experiments.Period(draw, from) != Experiments.Period(draw, to);

    /// <summary>
    /// The draw, bounded, running or not (what its results are read with once stopped); null without a seed or a section,
    /// or without anything to compare (a single value and no control group). Values beyond the fourth are not drawn.
    /// </summary>
    public Experiments.Spec? Plan()
    {
        int n = Math.Min(Values.Count, 4);
        int holdout = Math.Clamp(HoldoutPercent, 0, 50);
        return Id.Length > 0 && Sections.Count > 0 && n >= 1 && (n >= 2 || holdout > 0)
            ? new Experiments.Spec(Id, n, holdout / 100.0, ByPeriod ? Experiments.Unit.Period : Experiments.Unit.Account, Math.Clamp(PeriodDays, 1, 60))
            : null;
    }

    /// <summary>
    /// Where it stands, from the home activity recorded while it ran; null before it ever started. A stored time that is
    /// not a number counts as never started.
    /// </summary>
    public Experiments.Analysis? Analyse(IReadOnlyDictionary<string, List<HomeActivity.Event>> byUser,
        Func<string, HomeActivity.Event, (bool Started, bool Finished)> outcome, double now)
        => Plan() is { } plan && double.IsFinite(Since) && Since > 0
            ? Experiments.Analyse(plan, new HashSet<string>(Sections, StringComparer.Ordinal), Since, double.IsFinite(Until) ? Math.Max(0, Until) : 0, byUser, outcome, now)
            : null;
}
