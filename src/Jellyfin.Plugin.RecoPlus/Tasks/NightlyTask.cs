using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.RecoPlus.Service;
using MediaBrowser.Model.Tasks;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Tasks;

/// <summary>
/// Full computation of every account: after additions to the library (at most once an hour), at startup if no account
/// has a list, or by hand (« Compute again » button of the page or Scheduled tasks). No time trigger by default (each
/// active account is computed again after its activity); one can be added here.
/// </summary>
public sealed class NightlyTask : IScheduledTask
{
    private readonly RecoService _reco;

    public NightlyTask(RecoService reco) => _reco = reco;

    /// <inheritdoc />
    public string Name => Texts.T("Recompute recommendations", I18n.Lang());

    /// <inheritdoc />
    public string Key => "RecoPlusNightly";

    /// <inheritdoc />
    public string Description => Texts.T("Recomputes recommendations for all accounts (library, histories, Seerr, extended mode).", I18n.Lang());

    /// <inheritdoc />
    public string Category => "Reco+";

    /// <inheritdoc />
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
        => Plugin.Instance?.Configuration.Enabled == true ? _reco.ComputeAsync(null, cancellationToken, progress) : Task.CompletedTask;

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();
}

/// <summary>Calibration on the history (manual only: no trigger by default).</summary>
public sealed class CalibrationTask : IScheduledTask
{
    private readonly CalibrationService _calib;

    public CalibrationTask(CalibrationService calib) => _calib = calib;

    /// <inheritdoc />
    public string Name => Texts.T("Calibration on history", I18n.Lang());

    /// <inheritdoc />
    public string Key => "RecoPlusCalibration";

    /// <inheritdoc />
    public string Description => Texts.T("Replays the history to propose engine settings. Applies nothing: the result is shown on the plugin page.", I18n.Lang());

    /// <inheritdoc />
    public string Category => "Reco+";

    /// <inheritdoc />
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
        => _calib.RunAsync(progress, cancellationToken);

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();
}
