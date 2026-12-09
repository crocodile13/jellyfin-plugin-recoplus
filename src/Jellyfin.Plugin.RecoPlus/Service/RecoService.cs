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
/// Calcule les recommandations (en arrière-plan, un seul calcul à la fois) et les sert depuis un cache mémoire + disque :
/// aucune page n'attend un calcul. Un compte sans résultat prêt reçoit la réponse normale de Jellyfin.
/// </summary>
public sealed partial class RecoService : IDisposable
{
    private static (string Id, TimeZoneInfo Zone)? _zone;   // fuseau configuré, résolu une fois

    private readonly LibraryIndex _index;

    private readonly UserHistory _history;

    private readonly UserDataReader _userData;

    private readonly PlaybackReportingReader _pr;

    private readonly SeerrService _seerr;

    private readonly IUserManager _users;

    private readonly ILocalizationManager _loc;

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
    /// Exploration Seerr récente de chaque compte : un recalcul d'un seul compte (après une lecture) la reprend au lieu
    /// de tout relire (la partie longue du calcul) ; le calcul complet la refait.
    /// </summary>
    private readonly ConcurrentDictionary<string, (DateTime At, ExtCandidates C)> _extMemo = new(StringComparer.Ordinal);

    private static readonly TimeSpan ExtMemoTtl = TimeSpan.FromHours(6);

    // titres hors bibliothèque d'un compte inactif : réexplorés au plus tard après ce délai
    private static readonly TimeSpan ExtendedRefresh = TimeSpan.FromDays(7);

    private DateTime _prAt;

    private readonly object _loadLock = new();

    private readonly object _vecLock = new();

    private readonly Timer _flush;

    private volatile bool _loaded;

    private int _dirty;

    private IReadOnlyDictionary<string, SparseVector>? _vectors;

    private LibrarySnapshot? _library;

    public RecoService(LibraryIndex index, UserHistory history, UserDataReader userData, PlaybackReportingReader pr, SeerrService seerr,
        JellyfinEnhancedReader je, ImpressionStore impressions, RecoLedger ledger, IUserManager users, ILocalizationManager loc, ILogger<RecoService> log, IServiceProvider services,
        Notifier notifier, UserPrefsStore prefs, ActivityStore activity)
    {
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
        // listes recalculées compte par compte : écrites sur disque au plus toutes les 5 minutes (et à l'arrêt)
        _flush = new Timer(_ => Flush(), null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
    }

    /// <summary>État courant.</summary>
    public EngineStatus Status { get; } = new();

    /// <summary>Les listes reprises du disque ont été écrites par une autre version du plugin (mise à jour).</summary>
    public bool CachedFromOlderVersion { get; private set; }

    /// <summary>
    /// Vecteurs de contenu (pour « Plus comme ceci ») : ceux du dernier calcul, sinon construits à la demande depuis la
    /// bibliothèque (après un redémarrage, sans attendre un calcul). Null seulement si la bibliothèque est illisible.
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
                        (_library, _vectors) = (lib, Core.BuildVectors(lib.Titles, Settings));
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        _log.LogWarning("Reco+: content vectors unavailable ({Msg})", ex.Message);
                    }
                }

                return _vectors;
            }
        }
    }

    /// <summary>
    /// Sagas du dernier calcul (<see cref="Sagas.Refine"/> : collections TMDb, collections de Jellyfin cohérentes, règle du
    /// nom) et regroupements thématiques, pour « Plus comme ceci » ; null avant le premier calcul.
    /// </summary>
    public Sagas.Result? SagaCollections { get; private set; }

    /// <summary>Instantané de la bibliothèque des vecteurs ci-dessus.</summary>
    public LibrarySnapshot? Library
    {
        get
        {
            _ = Vectors; // construits ensemble
            return _library;
        }
    }

    private static string CachePath => Path.Join(Plugin.Instance!.DataFolderPath, "recommandations.json");

    private static EngineSettings Settings => (Plugin.Instance?.Configuration.Engine ?? new EngineSettings()).Sanitized();

    /// <summary>Résultat prêt pour un compte (null sinon).</summary>
    public UserRecs? For(Guid user)
    {
        EnsureLoaded();
        var key = user.ToString("N");
        if (Excluded(key))
        {
            return null; // compte exclu : Jellyfin répond normalement, effet immédiat
        }

        if (!_recs.TryGetValue(key, out var r))
        {
            return null;
        }

        // heure de la journée : la liste de la tranche horaire de la demande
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

    /// <summary>Comptes suivis par Reco+ (non ignorés), et ceux qui n'ont pas encore de liste (ni calculée, ni reprise du cache disque).</summary>
    public (int Tracked, List<Guid> Missing) UsersWithoutRecs()
    {
        var tracked = _users.GetUsers().Where(u => !Excluded(u.Id.ToString("N"))).ToList();
        return (tracked.Count, tracked.Where(u => For(u.Id) is null).Select(u => u.Id).ToList());
    }

    /// <summary>Compte ignoré par Reco+ (réglage « Comptes ignorés ») : Jellyfin lui répond normalement partout.</summary>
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
                    // listes écrites par une autre version : servies en attendant, mais tout est recalculé au démarrage
                    // (nouvelle rangée, nouveaux filtres, réglages des comptes : sinon seulement à leur prochaine activité)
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
                _log.LogWarning("Reco+: unreadable disk cache ({Type}), it will be recomputed", ex.GetType().Name);
            }

            _loaded = true;
        }
    }

    /// <summary>Écrit les listes sur disque si elles ont changé depuis la dernière écriture.</summary>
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
        // une écriture à la fois (minuterie, calcul complet, oubli du cache, arrêt) : même fichier temporaire pour toutes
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
            _notifier.Clear(CacheAlert);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Interlocked.Exchange(ref _dirty, 1);
            _log.LogWarning(ex, "Reco+: could not write the cache");
            // prévenir : le même problème (disque plein, droits du dossier) touche sans doute les autres fichiers du plugin
            // (préférences des comptes, secrets), et les listes seraient perdues au prochain redémarrage
            _notifier.Raise(CacheAlert, Texts.Pack("cannot write to the Reco+ data folder"),
                Texts.Pack("{0} The lists are still served while Jellyfin runs. Check the disk space and the permissions of the folder {1}.", ex.GetType().Name + ": " + ex.Message, Path.GetDirectoryName(CachePath) ?? string.Empty));
        }
    }

    /// <summary>Oublie le cache (après un changement de réglage, le prochain calcul repart de zéro).</summary>
    public void Invalidate()
    {
        _recs.Clear();
        _extMemo.Clear();
        Persist();
    }

    /// <summary>
    /// Recalcule. `only` = un compte (après une lecture) ; null = tous (nuit, changement de bibliothèque).
    /// Un seul calcul à la fois, sur un seul cœur (le calcul est séquentiel).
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
        catch (Exception ex)
        {
            Status.LastError = $"{DateTime.UtcNow:u} {ex.GetType().Name}: {ex.Message}";
            _log.LogError(ex, "Reco+: computation failed (previous lists are still served)");
            // prévenir (bannière, journal d'activité, webhook) : un calcul qui échoue à chaque fois, par exemple après un
            // changement de la base de Jellyfin, laisserait sinon des listes figées sans que personne le sache
            _notifier.Raise(ComputeAlert, Texts.Pack("recommendation computation failed"),
                Texts.Pack("{0} The previous lists are still served. If the error comes back at every computation, the Jellyfin version probably no longer matches the plugin.", ex.GetType().Name + ": " + ex.Message));
        }
        finally
        {
            Status.Running = false;
            _gate.Release();
        }
    }

    /// <summary>Clé de l'alerte « échec du calcul ».</summary>
    private const string ComputeAlert = "compute";

    private const string CacheAlert = "cache";

    /// <summary>Durée maximale de l'exploration Seerr d'un calcul complet (les comptes non explorés le sont au suivant).</summary>
    private static readonly TimeSpan ExplorationBudget = TimeSpan.FromMinutes(8);

    private readonly object _persistLock = new();

    /// <summary>
    /// Déjà vu ou écarté : regardé (même un peu), masqué ou mal noté. Un titre seulement voulu (liste de suivi, demande
    /// ancienne, favori sans visionnage) reste proposable — c'est même le meilleur candidat.
    /// </summary>
    internal static bool Seen(IReadOnlyDictionary<string, Interaction> h, string id)
        => h.TryGetValue(id, out var x) && (x.Hidden || x.Last != 0 || x.Played || x.Episodes > 0 || x.Completion > 0 || x.Rating is < 0);

    /// <summary>
    /// Déjà connu du compte, donc pas à recommander : vu ou écarté (<see cref="Seen"/>), et — sauf si la configuration
    /// le demande — ce qu'il a déjà marqué : noté (un avis ou un pouce, c'est un titre vu), en favori (titre, saison ou
    /// épisode), et hors bibliothèque, en liste de suivi ou demandé. Ces marques restent des signaux de goût pour tout le
    /// reste.
    /// </summary>
    /// <param name="h">Historique du compte.</param>
    /// <param name="id">Titre.</param>
    /// <param name="proposeMarked">Proposer aussi les titres marqués.</param>
    /// <param name="intentAllowed">
    /// Un titre demandé ou mis de côté reste candidat (titres de la bibliothèque) : classé sans ses propres signaux et
    /// d'abord écarté, il revient peu à peu s'il n'est toujours pas vu (<see cref="Recommender.ScoreAll"/>).
    /// </param>
    internal static bool Known(IReadOnlyDictionary<string, Interaction> h, string id, bool proposeMarked, bool intentAllowed = false)
        => Seen(h, id) || (!proposeMarked && h.TryGetValue(id, out var x)
            && (x.Rating is not null || x.Favorite || x.FavSeasons > 0 || x.FavEpisodes > 0 || (!intentAllowed && (x.Watchlisted > 0 || x.Requested > 0))));

    private static double Unix(DateTime d) => new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc)).ToUnixTimeMilliseconds() / 1000.0;
}
