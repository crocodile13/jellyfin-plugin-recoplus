using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.RecoPlus.Integration;
using Jellyfin.Plugin.RecoPlus.Service;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Api;

/// <summary>Calibration of the engine on the history: start, follow, export, apply or roll back. Administrator only.</summary>
[ApiController]
[Route("RecoPlus")]
public sealed class CalibrationController : RecoControllerBase
{
    private readonly RecoService _reco;
    private readonly Notifier _notifier;
    private readonly CalibrationService _calib;

    public CalibrationController(RecoService reco, Notifier notifier, CalibrationService calib) => (_reco, _notifier, _calib) = (reco, notifier, calib);

    /// <summary>Starts calibration.</summary>
    [HttpPost("Calibration/Start")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult CalibrationStart()
    {
        if (_calib.Running)
        {
            return Conflict(Msg("already running"));
        }

        _calib.Start();
        return Accepted();
    }

    /// <summary>
    /// History available for calibration: number of cases and, for each method, whether it is enough (warning of the
    /// configuration page). Reads the history only, nothing is computed.
    /// </summary>
    [HttpGet("Calibration/Data")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult> CalibrationData(CancellationToken ct)
    {
        int n = await _calib.CaseCountAsync(ct).ConfigureAwait(false);
        return Ok(new
        {
            cases = n,
            methods = Enum.GetValues<CalibrationMethod>().ToDictionary(m => m.ToString(), m =>
            {
                var (level, message) = Calibrator.Sufficiency(m, n);
                return new { level, label = L(level), message = L(message) };
            }),
        });
    }

    /// <summary>
    /// Pseudonymized calibration dataset (accounts u01, u02…), to evaluate it off the server: exactly the calibration's
    /// data. Read-only; Seerr is not queried (last read and cache).
    /// </summary>
    [HttpGet("Calibration/Export")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult> ExportCalibration(CancellationToken ct)
    {
        var ds = await _reco.BuildCalibrationDatasetAsync(ct).ConfigureAwait(false);
        var ms = new MemoryStream();
        Data.CalibrationExport.Write(ds, ms);
        ms.Position = 0;
        Response.Headers.CacheControl = "no-store";
        return File(ms, "application/json", "reco-calibration-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmm", System.Globalization.CultureInfo.InvariantCulture) + ".json");
    }

    /// <summary>Stops calibration.</summary>
    [HttpPost("Calibration/Cancel")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult CalibrationCancel()
    {
        _calib.Cancel();
        return NoContent();
    }

    /// <summary>Applies the proposed setting (the current one is kept to go back).</summary>
    [HttpPost("Calibration/Apply")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult CalibrationApply()
    {
        var rep = _calib.Report;
        if (rep is null)
        {
            return BadRequest(Msg("no calibration"));
        }

        var p = Plugin.Instance!;
        p.Configuration.ReplaceEngine(p.Configuration.Engine.WithChange(rep.Measured, rep.ProposedSettings));   // a setting changed since stays
        p.SaveConfiguration();
        return Ok(Msg("applied; “Recompute” for all accounts now, otherwise each one at its next activity"));
    }

    /// <summary>Goes back to the previous setting.</summary>
    [HttpPost("Calibration/Rollback")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult CalibrationRollback()
    {
        var p = Plugin.Instance!;
        if (p.Configuration.PreviousEngine is null)
        {
            return BadRequest(Msg("nothing to restore"));
        }

        (p.Configuration.Engine, p.Configuration.PreviousEngine) = (p.Configuration.PreviousEngine, p.Configuration.Engine);
        p.SaveConfiguration();
        return Ok(Msg("previous settings restored; “Recompute” for all accounts now"));
    }
}
