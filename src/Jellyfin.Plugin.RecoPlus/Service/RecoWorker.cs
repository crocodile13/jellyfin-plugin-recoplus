using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Events.Users;
using Jellyfin.Plugin.RecoPlus.Data;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Service;

/// <summary>
/// Schedules the computations, without reacting to everything: an account is computed again after its activity (play
/// finished, watched, favorite, rating), once the activity has calmed down (a delay grouping close actions) and at most
/// once per minimum gap; every account after additions to the library, episodes included (at most once an hour). At
/// startup, only the accounts without a list (all at once if there are none). Saving the settings or applying a
/// calibration starts nothing: « Compute again » button.
/// </summary>
public sealed class RecoWorker : BackgroundService
{
    private static readonly TimeSpan LibraryDelay = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan LibraryMinGap = TimeSpan.FromHours(1);
    private readonly RecoService _reco;
    private readonly ILibraryManager _lib;
    private readonly IUserDataManager _userData;
    private readonly ITaskManager _tasks;
    private readonly ILogger<RecoWorker> _log;
    private readonly ConcurrentDictionary<Guid, DateTime> _dueUsers = new();
    private readonly ConcurrentDictionary<Guid, DateTime> _lastUserRun = new();
    private readonly object _allLock = new();
    private DateTime? _dueAll;
    private DateTime _lastLibraryRun = DateTime.MinValue;
    private bool _libraryPending;

    public RecoWorker(RecoService reco, ILibraryManager lib, IUserDataManager userData, ITaskManager tasks, ILogger<RecoWorker> log)
    {
        _reco = reco;
        _lib = lib;
        _userData = userData;
        _tasks = tasks;
        _log = log;
        Instance = this;
    }

    /// <summary>Instance (for the event consumers, of « scoped » lifetime).</summary>
    public static RecoWorker? Instance { get; private set; }

    private static bool Enabled => Plugin.Instance?.Configuration.Enabled == true;

    /// <summary>Asks for an account's computation (grouped).</summary>
    public void ScheduleUser(Guid user)
    {
        if (!Enabled)
        {
            return;
        }

        var cfg = Plugin.Instance!.Configuration;
        _dueUsers[user] = Due(DateTime.UtcNow, TimeSpan.FromSeconds(Math.Clamp(cfg.DebounceSeconds, 10, 3600)),
            _lastUserRun.TryGetValue(user, out var last) ? last : (DateTime?)null, TimeSpan.FromMinutes(Math.Clamp(cfg.UserMinIntervalMinutes, 0, 1440)));
    }

    /// <summary>
    /// Due time of a computation: <paramref name="quiet"/> after the last action (each new action pushes it back), and never
    /// less than <paramref name="minGap"/> after the previous computation.
    /// </summary>
    internal static DateTime Due(DateTime now, TimeSpan quiet, DateTime? lastRun, TimeSpan minGap)
    {
        var due = now + quiet;
        return lastRun is { } l && l + minGap > due ? l + minGap : due;
    }

    /// <summary>The « Compute recommendations » task is running (or stopping) right now.</summary>
    private bool FullRunActive
        => _tasks.ScheduledTasks.FirstOrDefault(t => t.ScheduledTask is Tasks.NightlyTask)?.State is TaskState.Running or TaskState.Cancelling;

    /// <summary>Asks for a full computation (grouped; if a full computation is already running, this one will follow).</summary>
    public void ScheduleAll(TimeSpan delay)
    {
        if (!Enabled)
        {
            return;
        }

        var due = DateTime.UtcNow + delay;
        lock (_allLock)
        {
            _dueAll = _dueAll is { } d && d < due ? d : due;
        }
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        // an episode counts too: new season or new episodes of a followed series (titles placed in front)
        if (e.Item is Movie or Series or Episode && Enabled)
        {
            // additions in bursts grouped; at most one full computation per hour for this reason
            lock (_allLock)
            {
                var due = Due(DateTime.UtcNow, LibraryDelay, _lastLibraryRun == DateTime.MinValue ? (DateTime?)null : _lastLibraryRun, LibraryMinGap);
                _dueAll = _dueAll is { } d && d < due ? d : due;
                _libraryPending = true;
            }
        }
    }

    /// <summary>Extended mode at the last save of the settings (null: not read yet).</summary>
    private bool? _extendedWas;

    private void OnConfigChanged(object? sender, MediaBrowser.Model.Plugins.BasePluginConfiguration e)
    {
        // extended mode turned back on: an account computed while it was off has no more titles outside the library, and
        // nothing would give them back before the next full computation (seen: home without them after turning it back on)
        if (e is Configuration.PluginConfiguration c)
        {
            bool was = _extendedWas ?? c.ExtendedEnabled;
            _extendedWas = c.ExtendedEnabled;
            if (c.ExtendedEnabled && !was && c.Enabled)
            {
                _log.LogInformation("Reco+: extended mode switched back on, computing all accounts");
                ScheduleAll(TimeSpan.Zero);
            }
        }
    }

    private void OnUserData(object? sender, UserDataSaveEventArgs e)
    {
        // marked watched / unwatched, favorite: strong signals
        if (e.SaveReason is UserDataSaveReason.TogglePlayed or UserDataSaveReason.UpdateUserRating
            or UserDataSaveReason.PlaybackFinished or UserDataSaveReason.UpdateUserData)
        {
            ScheduleUser(e.UserId);
        }
    }

    // time of the last round: a settings test drawn by period gives every account its new value when the period changes
    private double _lastRound;

    private void TurnExperiment(double now)
    {
        if (Plugin.Instance?.Configuration.Experiment?.Turned(_lastRound, now) == true)
        {
            _log.LogInformation("Reco+: new period of the settings test, computing all accounts");
            ScheduleAll(TimeSpan.Zero);
        }

        _lastRound = now;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _lib.ItemAdded += OnItemAdded;
        _userData.UserDataSaved += OnUserData;
        _extendedWas = Plugin.Instance?.Configuration.ExtendedEnabled;
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged += OnConfigChanged;
        }

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken).ConfigureAwait(false);
            await Faults.StepAsync(Started, _log, stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(false);
                if (!await Faults.StepAsync(() => RoundAsync(stoppingToken), _log, stoppingToken).ConfigureAwait(false))
                {
                    await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken).ConfigureAwait(false);   // a lasting fault does not fill the log
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Jellyfin shutting down: normal end of the loop
        }
        finally
        {
            _lib.ItemAdded -= OnItemAdded;
            _userData.UserDataSaved -= OnUserData;
            if (Plugin.Instance is { } current)
            {
                current.ConfigurationChanged -= OnConfigChanged;
            }

        }
    }

    // at startup: what the lists taken back from the disk cache miss
    private Task Started()
    {
        _lastRound = _reco.OldestMade();   // a period of a settings test may have changed while the server was off
        if (!Enabled)
        {
            return Task.CompletedTask;
        }

        // lists taken back from the disk cache; only the missing ones are computed: all at once if none exists (first
        // installation, cache lost), otherwise account by account (new account)
        var (tracked, missing) = _reco.UsersWithoutRecs();
        if (_reco.CachedFromOlderVersion)
        {
            _log.LogInformation("Reco+: cached lists were written by another version, computing all accounts");
            ScheduleAll(TimeSpan.Zero);
        }
        else if (missing.Count > 0 && missing.Count == tracked)
        {
            _log.LogInformation("Reco+: no cached list, computing all accounts");
            ScheduleAll(TimeSpan.Zero);
        }
        else
        {
            foreach (var u in missing)
            {
                _log.LogInformation("Reco+: account {User} has no list, computing this account only", u);
                _dueUsers[u] = DateTime.UtcNow;
            }
        }

        return Task.CompletedTask;
    }

    // what is due: every account (the scheduled task), otherwise the accounts whose activity has calmed down
    private async Task RoundAsync(CancellationToken stoppingToken)
    {
        if (!Enabled)
        {
            return;
        }

        var now = DateTime.UtcNow;
        TurnExperiment(Core.Unix(now));
        bool runAll = false;
        // a full computation already running does not take the changes made since its start (settings, Seerr): the request
        // waits for its end, instead of being lost (Jellyfin ignores a task already started)
        bool fullRunning = FullRunActive;
        lock (_allLock)
        {
            if (_dueAll is { } all && all <= now && !fullRunning)
            {
                _dueAll = null;
                runAll = true;
                if (_libraryPending)
                {
                    _libraryPending = false;
                    _lastLibraryRun = now;
                }
            }
        }

        if (runAll)
        {
            _dueUsers.Clear();

            // full computation = scheduled task « Compute recommendations » (visible, with its progress)
            _log.LogInformation("Reco+: recomputation of all accounts queued (Scheduled Tasks)");
            _tasks.QueueIfNotRunning<Tasks.NightlyTask>();
            return;
        }

        foreach (var (u, due) in _dueUsers)
        {
            if (due <= now && _dueUsers.TryRemove(u, out _))
            {
                _lastUserRun[u] = DateTime.UtcNow;
                try
                {
                    await _reco.ComputeAsync(u, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    // never stop the scheduler for a failed computation: the error is in the engine status
                    _log.LogError(ex, "Reco+: account recomputation failed");
                }
            }
        }
    }
}

/// <summary>Play start: date of the first start.</summary>
public sealed class PlaybackStartConsumer : IEventConsumer<PlaybackStartEventArgs>
{
    private readonly HistoryStore _store;
    private readonly LibraryIndex _index;

    public PlaybackStartConsumer(HistoryStore store, LibraryIndex index)
    {
        _store = store;
        _index = index;
    }

    /// <inheritdoc />
    public Task OnEvent(PlaybackStartEventArgs e)
    {
        if (e.Item is null || e.Users is null)
        {
            return Task.CompletedTask;
        }

        // an ignored account: nothing of it is kept (its history does not count)
        foreach (var u in e.Users.Where(u => !RecoService.IsExcluded(u.Id)))
        {
            // an episode: only the series is recorded (it is what the history reads; recording each episode would grow the file
            // without bringing anything)
            _store.Record(u.Id, e.Item is Episode ep && ep.SeriesId != Guid.Empty ? ep.SeriesId : e.Item.Id, DateTime.UtcNow);
        }

        return Task.CompletedTask;
    }
}

/// <summary>Play end: the account's computation (grouped).</summary>
public sealed class PlaybackStopConsumer : IEventConsumer<PlaybackStopEventArgs>
{
    /// <inheritdoc />
    public Task OnEvent(PlaybackStopEventArgs e)
    {
        if (e.Users is not null)
        {
            foreach (var u in e.Users)
            {
                RecoWorker.Instance?.ScheduleUser(u.Id);
            }
        }

        return Task.CompletedTask;
    }
}

/// <summary>Account deleted from Jellyfin: forgotten at once, without waiting for the next full computation.</summary>
public sealed class UserDeletedConsumer(RecoService reco) : IEventConsumer<UserDeletedEventArgs>
{
    /// <inheritdoc />
    public Task OnEvent(UserDeletedEventArgs e)
    {
        if (e.Argument is { } user)
        {
            reco.ForgetAccount(user.Id);
            Integration.HomeScreenSectionsIntegration.Instance?.EnableNewRows();   // the rows already offered to it are forgotten too
        }

        return Task.CompletedTask;
    }
}
