using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.RecoPlus.Tasks;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Service;

/// <summary>
/// Manual calibration. It runs as a scheduled task (« Reco+: calibration on the history », visible with its progress in
/// Dashboard → Scheduled tasks); nothing is applied without a click.
/// </summary>
public sealed class CalibrationService
{
    private readonly RecoService _reco;
    private readonly ITaskManager _tasks;
    private readonly ILogger<CalibrationService> _log;

    public CalibrationService(RecoService reco, ITaskManager tasks, ILogger<CalibrationService> log)
    {
        _reco = reco;
        _tasks = tasks;
        _log = log;
    }

    private IScheduledTaskWorker? Worker => _tasks.ScheduledTasks.FirstOrDefault(t => t.ScheduledTask is CalibrationTask);

    /// <summary>Running (according to the task manager).</summary>
    public bool Running => Worker?.State is TaskState.Running or TaskState.Cancelling;

    /// <summary>Avancement 0-100.</summary>
    public double Progress => Math.Round(Worker?.CurrentProgress ?? 0, 1);

    /// <summary>Dernier rapport.</summary>
    public CalibrationReport? Report { get; private set; }

    /// <summary>Date of the last report.</summary>
    public DateTime? ReportAt { get; private set; }

    /// <summary>Error, if any.</summary>
    public string? Error { get; private set; }

    /// <summary>Queues the task (no effect if already running).</summary>
    public void Start() => _tasks.QueueIfNotRunning<CalibrationTask>();

    /// <summary>Interrompt.</summary>
    public void Cancel() => _tasks.CancelIfRunning<CalibrationTask>();

    private sealed record CaseCount(int N, DateTime At);

    private CaseCount _cases = new(-1, DateTime.MinValue);   // replaced at once: never read half-done

    /// <summary>Number of evaluation cases available (read again at most every 10 minutes, off the request's thread).</summary>
    public async Task<int> CaseCountAsync(CancellationToken ct = default)
    {
        var c = _cases;
        if (c.N < 0 || DateTime.UtcNow - c.At > TimeSpan.FromMinutes(10))
        {
            // no network call (Seerr: cache only), but reads the whole history: on a worker thread
            var ds = await Task.Run(() => _reco.BuildCalibrationDatasetAsync(ct), ct).ConfigureAwait(false);
            _cases = c = new CaseCount(Calibrator.Cases(ds).Count, DateTime.UtcNow);
        }

        return c.N;
    }

    /// <summary>Body of the task.</summary>
    public async Task RunAsync(IProgress<double> progress, CancellationToken ct)
    {
        Error = null;
        try
        {
            progress.Report(1);
            var ds = await _reco.BuildCalibrationDatasetAsync(ct).ConfigureAwait(false);
            var cur = Plugin.Instance!.Configuration.ComputationEngine();
            Cpu.Threads = Plugin.Instance.Configuration.Threads;
            var method = Plugin.Instance.Configuration.CalibrationMethod;
            var options = Plugin.Instance.Configuration.BuildCalibrationOptions();
            Report = await Task.Run(() => Calibrator.Calibrate(ds, cur, new Progress<double>(p => progress.Report(Math.Max(1, p))), ct, method: method, options: options), ct).ConfigureAwait(false);
            ReportAt = DateTime.UtcNow;
            _log.LogInformation("Reco+: calibration finished — {Verdict}", Report.VerdictIn("en"));
        }
        catch (OperationCanceledException)
        {
            Error = Texts.Pack("interrupted");
            throw;
        }
        catch (Exception ex)
        {
            Error = ex.GetType().Name + ": " + ex.Message;
            _log.LogError(ex, "Reco+: calibration failed");
            throw;
        }
    }
}
