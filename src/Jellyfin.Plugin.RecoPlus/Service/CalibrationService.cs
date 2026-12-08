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
/// Calibrage manuel. Il s'exécute comme tâche planifiée (« Reco+ : calibrage sur l'historique », visible avec sa
/// progression dans Tableau de bord → Tâches planifiées) ; rien n'est appliqué sans clic.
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

    /// <summary>En cours (d'après le gestionnaire de tâches).</summary>
    public bool Running => Worker?.State is TaskState.Running or TaskState.Cancelling;

    /// <summary>Avancement 0-100.</summary>
    public double Progress => Math.Round(Worker?.CurrentProgress ?? 0, 1);

    /// <summary>Dernier rapport.</summary>
    public CalibrationReport? Report { get; private set; }

    /// <summary>Date du dernier rapport.</summary>
    public DateTime? ReportAt { get; private set; }

    /// <summary>Erreur éventuelle.</summary>
    public string? Error { get; private set; }

    /// <summary>Met la tâche en file (sans effet si déjà en cours).</summary>
    public void Start() => _tasks.QueueIfNotRunning<CalibrationTask>();

    /// <summary>Interrompt.</summary>
    public void Cancel() => _tasks.CancelIfRunning<CalibrationTask>();

    private sealed record CaseCount(int N, DateTime At);

    private CaseCount _cases = new(-1, DateTime.MinValue);   // remplacé d'un bloc : jamais lu à moitié

    /// <summary>Nombre de cas d'évaluation disponibles (relu au plus toutes les 10 minutes, hors du fil de la requête).</summary>
    public async Task<int> CaseCountAsync(CancellationToken ct = default)
    {
        var c = _cases;
        if (c.N < 0 || DateTime.UtcNow - c.At > TimeSpan.FromMinutes(10))
        {
            // aucun appel réseau (Seerr : cache seul), mais lecture de tout l'historique : sur un fil de travail
            var ds = await Task.Run(() => _reco.BuildCalibrationDatasetAsync(ct), ct).ConfigureAwait(false);
            _cases = c = new CaseCount(Calibrator.Cases(ds).Count, DateTime.UtcNow);
        }

        return c.N;
    }

    /// <summary>Corps de la tâche.</summary>
    public async Task RunAsync(IProgress<double> progress, CancellationToken ct)
    {
        Error = null;
        try
        {
            progress.Report(1);
            var ds = await _reco.BuildCalibrationDatasetAsync(ct).ConfigureAwait(false);
            var cur = Plugin.Instance!.Configuration.Engine;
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
