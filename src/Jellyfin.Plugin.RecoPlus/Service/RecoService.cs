using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.RecoPlus.Data;
using Jellyfin.Plugin.RecoPlus.Integration;
using Jellyfin.Plugin.RecoPlus.Seerr;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Globalization;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Service;

/// <summary>
/// Computes the recommendations (in the background, one computation at a time) and serves them from a memory and disk
/// cache: no page waits for a computation. An account without a ready result gets Jellyfin's normal answer.
/// </summary>
public sealed partial class RecoService : IDisposable
{
    // configured time zone, resolved once: an immutable record swapped whole (a struct of several fields read by request
    // threads while another writes it could be seen half-written)
    private sealed record ZoneCache(string Id, TimeZoneInfo Zone);

    private static ZoneCache? _zone;

    private readonly LibraryIndex _index;

    private readonly UserHistory _history;

    private readonly UserDataReader _userData;

    private readonly PlaybackReportingReader _pr;

    private readonly SeerrService _seerr;

    private readonly IUserManager _users;

    private readonly ILocalizationManager _loc;
    private readonly AccountData _accountData;

    private readonly ILogger<RecoService> _log;

    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly JellyfinEnhancedReader _je;

    private readonly ImpressionStore _impressions;

    private readonly RecoLedger _ledger;

    private readonly ActivityStore _activity;

    private readonly UserPrefsStore _prefs;

    private readonly IServiceProvider _services;

    private readonly Notifier _notifier;

    private readonly ConcurrentDictionary<string, UserRecs> _recs = new(StringComparer.Ordinal);

    private Dictionary<string, Dictionary<string, Interaction>> _lastHist = new(StringComparer.Ordinal);

    private PrDates? _prCache;

    /// <summary>
    /// Recent Seerr exploration of each account: a recomputation of a single account (after a play) reuses it instead of
    /// reading everything again (the long part of the computation); the full computation redoes it.
    /// </summary>
    private readonly ConcurrentDictionary<string, (DateTime At, ExtCandidates C)> _extMemo = new(StringComparer.Ordinal);

    private static readonly TimeSpan ExtMemoTtl = TimeSpan.FromHours(6);

    // titles outside the library of an inactive account: explored again after this delay at the latest
    private static readonly TimeSpan ExtendedRefresh = TimeSpan.FromDays(7);

    private DateTime _prAt;
    private readonly ConcurrentDictionary<string, bool> _deleted = new(StringComparer.Ordinal);

    private readonly object _loadLock = new();

    private readonly object _vecLock = new();

    private readonly Timer _flush;

    private volatile bool _loaded;

    private int _dirty;

    private IReadOnlyDictionary<string, SparseVector>? _vectors;

    private LibrarySnapshot? _library;

    private GenreAgreement? _genres;

    public RecoService(LibraryIndex index, UserHistory history, UserDataReader userData, PlaybackReportingReader pr, SeerrService seerr,
        JellyfinEnhancedReader je, ImpressionStore impressions, RecoLedger ledger, IUserManager users, ILocalizationManager loc, ILogger<RecoService> log, IServiceProvider services,
        Notifier notifier, UserPrefsStore prefs, ActivityStore activity, AccountData accountData)
    {
        _accountData = accountData;
        WriteFailures.Changed += _ => DataFolderAlert();
        _prefs = prefs;
        _activity = activity;
        _services = services;
        _notifier = notifier;
        _je = je;
        _impressions = impressions;
        _ledger = ledger;
        _index = index;
        _history = history;
        _userData = userData;
        _pr = pr;
        _seerr = seerr;
        _users = users;
        _loc = loc;
        _log = log;
        // lists recomputed account by account: written to disk at most every 5 minutes (and at shutdown)
        _flush = Faults.Repeat(Flush, log, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
    }

    /// <summary>Current state.</summary>
    public EngineStatus Status { get; } = new();

    /// <summary>The lists read back from disk were written by another version of the plugin (update).</summary>
    public bool CachedFromOlderVersion { get; private set; }

    /// <summary>
    /// Content vectors (for « More like this »): those of the last computation, otherwise built on demand from the library
    /// (after a restart, without waiting for a computation). Null only if the library cannot be read.
    /// </summary>
    public IReadOnlyDictionary<string, SparseVector>? Vectors
    {
        get
        {
            if (_vectors is { } v)
            {
                return v;
            }

            lock (_vecLock)
            {
                if (_vectors is null)
                {
                    try
                    {
                        var lib = _index.Get();
                        (_library, _genres, _vectors) = (lib, new GenreAgreement(lib.Titles.Values), Core.BuildVectors(lib.Titles, Settings));
                    }
                    catch (Exception ex) when (Faults.Contained(ex))
                    {
                        _log.LogWarning("Reco+: content vectors unavailable ({Msg})", ex.Message);
                    }
                }

                return _vectors;
            }
        }
    }

    /// <summary>
    /// Sagas of the last computation (<see cref="Sagas.Refine"/>: TMDb collections, consistent Jellyfin collections, name
    /// rule) and thematic groupings, for « More like this »; null before the first computation.
    /// </summary>
    public Sagas.Result? SagaCollections { get; private set; }

    /// <summary>Library snapshot of the vectors above.</summary>
    public LibrarySnapshot? Library
    {
        get
        {
            _ = Vectors; // construits ensemble
            return _library;
        }
    }

    /// <summary>Genre agreement of the titles of the vectors above (« More like this »).</summary>
    public GenreAgreement? GenresInCommon
    {
        get
        {
            _ = Vectors; // built together
            return _genres;
        }
    }

    private static string CachePath => Path.Join(Plugin.Instance!.DataFolderPath, "recommandations.json");

    private static EngineSettings Settings => (Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration()).ComputationEngine();

    /// <summary>When the account's lists were computed (Unix seconds; 0: it has none).</summary>
    public double MadeAt(Guid user) => For(user) is { } r ? Core.Unix(r.ComputedAt) : 0;

    /// <summary>When the oldest lists still served were computed (Unix seconds; now without any).</summary>
    public double OldestMade()
    {
        EnsureLoaded();
        return Core.Unix(_recs.Values.Select(r => r.ComputedAt).DefaultIfEmpty(DateTime.UtcNow).Min());
    }

    /// <summary>Ready result for an account (null otherwise).</summary>
    public UserRecs? For(Guid user)
    {
        EnsureLoaded();
        var key = user.ToString("N");
        if (Excluded(key))
        {
            return null; // excluded account: Jellyfin answers normally, immediate effect
        }

        if (!_recs.TryGetValue(key, out var r))
        {
            return null;
        }

        // time of day: the list of the request's time slot
        if (r.Slots.Count == 4 && Plugin.Instance is { } pl)
        {
            int slot = LocalHourFunc(pl.Configuration)(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0) / 6;
            if (r.Slots.TryGetValue(slot, out var v))
            {
                return r.WithSlot(v);
            }
        }

        return r;
    }

    /// <summary>Accounts followed by Reco+ (not ignored), and those that have no list yet (neither computed nor read back from the disk cache).</summary>
    public (int Tracked, List<Guid> Missing) UsersWithoutRecs()
    {
        var tracked = _users.GetUsers().Where(u => !Excluded(u.Id.ToString("N"))).ToList();
        return (tracked.Count, tracked.Where(u => For(u.Id) is null).Select(u => u.Id).ToList());
    }

    /// <summary>Account ignored by Reco+ (« Ignored accounts » setting): Jellyfin answers it normally everywhere.</summary>
    public static bool IsExcluded(Guid user) => Excluded(user.ToString("N"));

    private static bool Excluded(string userKey)
        => Configuration.PluginConfiguration.ListsAccount(Plugin.Instance?.Configuration.ExcludedUsers, userKey);

    private void EnsureLoaded()
    {
        if (_loaded || Plugin.Instance is null)
        {
            return;
        }

        lock (_loadLock)
        {
            if (_loaded)
            {
                return;
            }

            try
            {
                var f = JsonFile.Read<RecsFile>(CachePath, 1024L * 1024 * 1024);
                if (f?.Format == 1)
                {
                    // lists written by another version: served meanwhile, but everything is recomputed at startup
                    // (new row, new filters, accounts' settings: otherwise only at their next activity)
                    CachedFromOlderVersion = f.PluginVersion != (typeof(RecoService).Assembly.GetName().Version?.ToString() ?? string.Empty);
                    foreach (var (u, r) in f.Users)
                    {
                        _recs.TryAdd(u, r);
                    }

                    Status.UsersWithRecs = _recs.Count;
                    _log.LogInformation("Reco+: {N} lists reloaded from the disk cache", _recs.Count);
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _log.LogWarning("Reco+: unreadable disk cache ({Type}), kept as .unreadable, it will be recomputed", ex.GetType().Name);
            }

            // lists taken back from the disk: no computation has read Seerr yet, which does not make it « disabled »
            if (_seerr.Configured)
            {
                Status.Seerr = Status.TmdbLists = "read at the next computation";
                Status.TmdbLibrary = Plugin.Instance.Configuration.UseTmdbLibrarySignal ? Status.Seerr : Status.TmdbLibrary;
            }

            _loaded = true;
        }
    }

    /// <summary>Writes the lists to disk if they changed since the last write.</summary>
    public void Flush()
    {
        if (Interlocked.Exchange(ref _dirty, 0) == 1)
        {
            Persist();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _flush.Dispose();
        Flush();
    }

    private void Persist()
    {
        // one write at a time (timer, full computation, cache forgotten, shutdown): the same temporary file for all
        lock (_persistLock)
        {
            PersistLocked();
        }
    }

    private void PersistLocked()
    {
        try
        {
            var f = new RecsFile
            {
                PluginVersion = typeof(RecoService).Assembly.GetName().Version?.ToString() ?? string.Empty,
                Users = new Dictionary<string, UserRecs>(_recs, StringComparer.Ordinal),
            };
            JsonFile.Write(CachePath, f);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Interlocked.Exchange(ref _dirty, 1);   // written at the next try; the data folder alert says why meanwhile
            _log.LogWarning(ex, "Reco+: could not write the cache");
        }
    }

    // the data folder alert: raised while one of the plugin's files cannot be written (any store: lists, preferences,
    // history, Seerr caches…), gone once they are all written again (banner, activity log, webhook)
    private void DataFolderAlert()
    {
        if (WriteFailures.Failing.Count == 0)
        {
            _notifier.Clear(DataFolderAlertKey);
            return;
        }

        _notifier.Raise(DataFolderAlertKey, Texts.Pack("cannot write to the Reco+ data folder"),
            Texts.Pack("{0}. What Reco+ keeps stays in memory while Jellyfin runs and is written as soon as the folder accepts it. Check the disk space and the permissions of the folder {1}.",
                WriteFailures.Summary(), Plugin.Instance?.DataFolderPath ?? string.Empty));
    }

    /// <summary>Forgets an account deleted from Jellyfin: its lists and all that is kept about it, on disk right away.</summary>
    public void ForgetAccount(Guid user)
    {
        var key = user.ToString("N");
        _deleted[key] = true;   // a computation under way does not bring it back
        if (_recs.TryRemove(key, out _))
        {
            Persist();
        }

        _accountData.Forget(key);
    }

    /// <summary>Forgets the cache (after a setting change, the next computation starts from scratch).</summary>
    public void Invalidate()
    {
        _recs.Clear();
        _extMemo.Clear();
        Persist();
    }

    /// <summary>
    /// Recomputes. `only` = one account (after a play); null = all (night, library change).
    /// One computation at a time, on a single core (the computation is sequential).
    /// </summary>
    public async Task ComputeAsync(Guid? only, CancellationToken ct, IProgress<double>? progress = null)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Status.Running = true;
            var sw = Stopwatch.StartNew();
            await ComputeCore(only, ct, progress).ConfigureAwait(false);
            if (only is null)
            {
                Status.LastFullRun = DateTime.UtcNow;
                Status.LastFullRunSeconds = Math.Round(sw.Elapsed.TotalSeconds, 1);
                _log.LogInformation("Reco+: full computation finished in {S:0.0} s — {N} accounts, {E} titles outside the library; Seerr: {Seerr}",
                    sw.Elapsed.TotalSeconds, Status.UsersWithRecs, Status.ExternalTitles, Texts.Render(Status.Seerr, "en"));
            }
            else
            {
                Status.LastUserRun = DateTime.UtcNow;
                _log.LogInformation("Reco+: account {User} recomputed in {Ms} ms", _users.GetUserById(only.Value)?.Username ?? only.Value.ToString("N"), sw.ElapsedMilliseconds);
            }

            Status.LastError = null;
            _notifier.Clear(ComputeAlert);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (Faults.Contained(ex))
        {
            Status.LastError = $"{DateTime.UtcNow:u} {ex.GetType().Name}: {ex.Message}";
            _log.LogError(ex, "Reco+: computation failed (previous lists are still served)");
            // warn (banner, activity log, webhook): a computation failing every time, for example after a change of
            // Jellyfin's database, would otherwise leave frozen lists without anyone knowing
            _notifier.Raise(ComputeAlert, Texts.Pack("recommendation computation failed"),
                Texts.Pack("{0} The previous lists are still served. If the error comes back at every computation, the Jellyfin version probably no longer matches the plugin.", ex.GetType().Name + ": " + ex.Message));
        }
        finally
        {
            Status.Running = false;
            _gate.Release();
        }
    }

    /// <summary>Key of the « computation failed » alert.</summary>
    private const string ComputeAlert = "compute";

    private const string DataFolderAlertKey = "cache";   // the key of before: an alert raised by 1.7 is replaced, not doubled

    /// <summary>Longest Seerr exploration of a full computation (the accounts not explored are explored in the next one).</summary>
    private static readonly TimeSpan ExplorationBudget = TimeSpan.FromMinutes(8);

    private readonly object _persistLock = new();
}
