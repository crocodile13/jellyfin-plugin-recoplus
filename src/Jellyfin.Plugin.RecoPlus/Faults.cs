using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.RecoPlus;

/// <summary>
/// Where any fault of the plugin is contained: a boundary between Reco+ and a page or a task of Jellyfin (a row, the
/// suggestions, « More like this », a background step) catches whatever the plugin throws, reports it and falls back, so
/// that a defect of Reco+ never breaks Jellyfin. Every other catch filters what it expects (code charter, checked by
/// CatchRulesTests).
/// </summary>
internal static class Faults
{
    /// <summary>The fault is contained at a boundary: anything but the process running out of memory.</summary>
    public static bool Contained(Exception ex) => ex is not OutOfMemoryException;

    /// <summary>
    /// A timer whose work never stops the server: a fault escaping a bare timer ends the whole process (.NET). It is logged,
    /// and the next round tries again. The only place a timer is created (checked by FaultsTests).
    /// </summary>
    /// <param name="period">Gap between two rounds; <see cref="Timeout.InfiniteTimeSpan"/>: only one.</param>
    public static Timer Repeat(Action work, ILogger log, TimeSpan due, TimeSpan period) => new(
        _ =>
        {
            try
            {
                work();
            }
            catch (Exception ex) when (Contained(ex))
            {
                log.LogError(ex, "Reco+: a background write failed");
            }
        },
        null, due, period);

    /// <summary>
    /// A step of a background service: a fault escaping the service stops the whole server (.NET's default). It is logged;
    /// only the shutdown goes through.
    /// </summary>
    /// <returns>The step went to its end.</returns>
    public static async Task<bool> StepAsync(Func<Task> work, ILogger log, CancellationToken stop)
    {
        try
        {
            await work().ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (!stop.IsCancellationRequested && Contained(ex))
        {
            log.LogError(ex, "Reco+: a background step failed, tried again later");
            return false;
        }
    }
}
