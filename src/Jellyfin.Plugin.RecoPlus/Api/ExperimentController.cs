using System.Linq;
using Jellyfin.Plugin.RecoPlus.Service;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Api;

/// <summary>The experiment on a section setting (experiment mode): where it stands. Administrator only.</summary>
[ApiController]
[Route("RecoPlus")]
public sealed class ExperimentController : RecoControllerBase
{
    private readonly RecoService _reco;

    public ExperimentController(RecoService reco) => _reco = reco;

    /// <summary>
    /// Results of the experiment as of the last full computation, one entry per variant seen (control group: variant −1,
    /// no value); an estimate that cannot be made yet (no card seen) is null. Null results: no experiment ever started.
    /// </summary>
    [HttpGet("Experiment/Results")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Results()
    {
        var values = Plugin.Instance!.Configuration.Experiment?.Values;
        if (_reco.Status.Experiment is not { } a)
        {
            return Ok(new { results = (object?)null });
        }

        return Ok(new
        {
            results = new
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
        });
    }

    // JSON has no infinity: an estimate that cannot be made yet is null
    private static double? Finite(double x) => double.IsFinite(x) ? x : null;
}
