using System;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Configuration;
using Jellyfin.Plugin.RecoPlus.Service;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Api;

/// <summary>
/// The experiment on a section setting (experiment mode): where it stands, start, stop, keep a value, undo. Administrator
/// only. Each change is saved, then every account is computed again (its variant, or the shared settings).
/// </summary>
[ApiController]
[Route("RecoPlus")]
public sealed class ExperimentController : RecoControllerBase
{
    private const int BodyLimit = 16 * 1024;

    private readonly RecoService _reco;

    public ExperimentController(RecoService reco) => _reco = reco;

    private static double Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>
    /// Results of the experiment as of the last full computation, one entry per variant seen (control group: variant −1,
    /// no value); an estimate that cannot be made yet (no card seen) is null. Null results: no experiment ever started.
    /// Also the weeks a new experiment would take at the server's pace, by number of groups compared (2 to 5), in the
    /// sections given (identifiers separated by commas; none: in all).
    /// </summary>
    [HttpGet("Experiment/Results")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Results([FromQuery] string? sections = null)
    {
        var values = Plugin.Instance!.Configuration.Experiment?.Values;
        var wanted = (sections ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        var weeksNeeded = Enumerable.Range(2, 4).ToDictionary(g => g.ToString(System.Globalization.CultureInfo.InvariantCulture), g => Finite(_reco.Status.ExperimentPace?.Weeks(wanted, g) ?? double.PositiveInfinity));
        // those of the previous test until the first computation of a new one: not shown under its values
        var a = _reco.Status.Experiment is { } last && last.Id == Plugin.Instance.Configuration.Experiment?.Id ? last : null;
        return Ok(new
        {
            results = a is null ? null : new
            {
                days = a.Days,
                weeksLeft = Finite(a.WeeksLeft),
                variants = a.Variants.Select(v => new
                {
                    variant = v.Variant,
                    value = v.Variant >= 0 && values is not null && v.Variant < values.Count ? values[v.Variant] : (double?)null,
                    accounts = v.Accounts,
                    exposure = v.Exposure,
                    gain = v.Gain,
                    rate = v.Rate,
                    stdError = Finite(v.StdError),
                    probBest = v.ProbBest,
                }),
            },
            weeksNeeded,
        });
    }

    /// <summary>Starts an experiment (setting, values, sections, control group, draw), in place of the previous one.</summary>
    [HttpPost("Experiment/Start")]
    [MaxBody(BodyLimit)]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Start([FromBody] ExperimentConfig wanted)
        => Change(c => c.StartExperiment(wanted, Now), "test started: every account is being computed again");

    /// <summary>Stops the experiment: every account is back on the shared settings.</summary>
    [HttpPost("Experiment/Stop")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Stop()
        => Change(c => c.StopExperiment(Now) ? null : "no test running", "test stopped: every account is back on the shared settings");

    /// <summary>Writes a variant's value into the setting of the experiment's sections, and stops it.</summary>
    [HttpPost("Experiment/Adopt")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Adopt([FromQuery] int variant)
        => Change(c => c.Adopt(variant, Now) ? null : "no such value", "value kept in the tested sections");

    /// <summary>Puts back the values the last adoption replaced.</summary>
    [HttpPost("Experiment/Undo")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Undo()
        => Change(c => c.UndoAdoption() ? null : "nothing to restore", "previous values put back");

    // a change of the configuration: refused with its reason (said on the page, like a webhook test), or saved, then
    // every account computed again
    private ActionResult Change(Func<PluginConfiguration, string?> change, string done)
    {
        var p = Plugin.Instance!;
        if (change(p.Configuration) is { } refused)
        {
            return Ok(new { ok = false, message = L(refused) });
        }

        p.SaveConfiguration();
        RecoWorker.Instance?.ScheduleAll(TimeSpan.Zero);
        return Ok(new { ok = true, message = L(done) });
    }

    // JSON has no infinity: an estimate that cannot be made yet is null
    private static double? Finite(double x) => double.IsFinite(x) ? x : null;
}
