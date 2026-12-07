using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.RecoPlus.Data;
using Jellyfin.Plugin.RecoPlus.Integration;
using Jellyfin.Plugin.RecoPlus.Seerr;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Globalization;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;
using HomeSection = RecoPlus.Engine.HomeSection;

namespace Jellyfin.Plugin.RecoPlus.Service;

/// <summary>État du moteur, pour la page de configuration (textes emballés : <see cref="Texts.Pack"/>).</summary>
public sealed class EngineStatus
{
    public DateTime? LastFullRun { get; set; }

    public double LastFullRunSeconds { get; set; }

    public DateTime? LastUserRun { get; set; }

    public int UsersWithRecs { get; set; }

    public string? LastError { get; set; }

    public string PlaybackReporting { get; set; } = "non lue";

    public string Seerr { get; set; } = "désactivé";

    public string JellyfinEnhanced { get; set; } = "non lu";

    public int ExternalTitles { get; set; }

    /// <summary>Accord TMDb pour la bibliothèque : titres aimés explorés et liens vers la bibliothèque.</summary>
    public string TmdbLibrary { get; set; } = "désactivé";

    /// <summary>Listes TMDb (tendances, populaires, à venir) : titres lus et part présente dans la bibliothèque.</summary>
    public string TmdbLists { get; set; } = "désactivé";

    /// <summary>
    /// Bilan de chaque liste TMDb (diagnostic : test d'intégration, état) : titres renvoyés par Seerr, gardés après les
    /// minimums, dans la bibliothèque, hors bibliothèque avec leur fiche.
    /// </summary>
    public Dictionary<string, int[]> TmdbListCounts { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Mesure de l'effet des propositions (null avant le premier calcul).</summary>
    public Measurement.Report? Measure { get; set; }

    /// <summary>Activité de l'accueil résumée (null sans données ; mesure coupée par défaut).</summary>
    public HomeActivity.Summary? Activity { get; set; }

    public bool Running { get; set; }
}

/// <summary>
/// Calcule les recommandations (en arrière-plan, un seul calcul à la fois) et les sert depuis un cache mémoire + disque :
/// aucune page n'attend un calcul. Un compte sans résultat prêt reçoit la réponse normale de Jellyfin.
/// </summary>
public sealed class RecoService : IDisposable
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

    /// <summary>Titres hors bibliothèque pour ce compte : mode étendu actif, et pas coupé par le compte dans sa page (si elle le lui permet).</summary>
    public bool ExtendedFor(string userKey, Configuration.PluginConfiguration cfg)
        => cfg.ExtendedEnabled && !(UserPageAvailable(cfg) && cfg.UserCanSetExtended && _prefs.For(userKey).Extended == false);

    /// <summary>
    /// Page de l'utilisateur ouverte : activée par l'administrateur et Plugin Pages installé. Sans elle, les choix enregistrés
    /// par les comptes ne s'appliquent pas (aucune page pour les voir ni les annuler) : le serveur décide.
    /// </summary>
    public static bool UserPageAvailable(Configuration.PluginConfiguration cfg) => cfg.UserPageEnabled && PluginPagesIntegration.Available;

    /// <summary>
    /// Réglages que la page de l'utilisateur propose vraiment : le pays sert aux nouvelles sorties (Seerr) et à l'origine des
    /// titres (facteur du moteur, sans Seerr aussi), les titres hors bibliothèque au mode étendu (Seerr), le refus d'être
    /// mesuré à la mesure de l'activité de l'accueil ; rien sans page.
    /// </summary>
    public static (bool Region, bool Extended, bool Activity) UserPageOffers(Configuration.PluginConfiguration cfg)
        => UserPageAvailable(cfg)
            ? (cfg.UserCanSetRegion && CountryMatters(cfg), cfg.UserCanSetExtended && cfg.ExtendedEnabled && cfg.SeerrEnabled, cfg.UserCanSetActivity && cfg.TrackActivity)
            : (false, false, false);

    /// <summary>La page de l'utilisateur a au moins un réglage à proposer (plugin actif, page disponible).</summary>
    public static bool UserPageOpen(Configuration.PluginConfiguration cfg)
        => cfg.Enabled && UserPageOffers(cfg) is var o && (o.Region || o.Extended || o.Activity);

    /// <summary>Le pays d'un compte sert à quelque chose : nouvelles sorties (Seerr) ou origine des titres (facteur actif).</summary>
    public static bool CountryMatters(Configuration.PluginConfiguration cfg)
        => cfg.SeerrEnabled || (cfg.Engine.WOrigin > 0 && cfg.Engine.OriginPrior > 0);

    /// <summary>
    /// Pays d'un compte (dates des nouvelles sorties) : le sien s'il l'a choisi dans sa page (si elle le lui permet), sinon
    /// celui fixé par l'administrateur, sinon détecté (<see cref="Regions"/>), sinon le pays de repli.
    /// </summary>
    /// <param name="u">Compte.</param>
    /// <param name="cfg">Configuration.</param>
    /// <param name="withChoice">Faux : sans le choix du compte (ce que donnerait « automatique »).</param>
    public RegionGuess RegionOf(Jellyfin.Database.Implementations.Entities.User u, Configuration.PluginConfiguration cfg, bool withChoice = true)
    {
        var p = _prefs.For(u.Id.ToString("N"));
        var (lang, country) = I18n.Metadata();
        // repli : le réglage, sinon le pays des métadonnées du serveur (même laissé aux États-Unis par défaut), sinon les États-Unis
        var fallback = Regions.Clean(cfg.RegionFallback) ?? Regions.Clean(country) ?? "US";
        // pays et langue des métadonnées laissés aux valeurs par défaut de Jellyfin (États-Unis, anglais) : ils ne disent rien
        if (string.Equals(country, "US", StringComparison.OrdinalIgnoreCase) && (lang is null || lang.StartsWith("en", StringComparison.OrdinalIgnoreCase)))
        {
            (lang, country) = (null, null);
        }

        var weights = cfg.RegionWeightsOf();
        var clues = Regions.Clues(p.BrowserZone, p.BrowserLanguages, u.AudioLanguagePreference, u.SubtitleLanguagePreference, country, lang, ServerZone(), p.UiLanguage, weights);
        var chosen = withChoice && UserPageAvailable(cfg) && cfg.UserCanSetRegion && p.Region is not null ? p.Region : cfg.Region;
        return Regions.Detect(chosen, clues, fallback, weights);
    }

    /// <summary>Origines du pays de chaque compte (origine des titres : préférence de départ ; aucune en mode international).</summary>
    private Dictionary<string, IReadOnlyList<string>> HomeOriginsOf(IEnumerable<Jellyfin.Database.Implementations.Entities.User> users, Configuration.PluginConfiguration cfg)
        => users.ToDictionary(u => u.Id.ToString("N"), u => Regions.HomeOrigins(RegionOf(u, cfg)), StringComparer.Ordinal);

    /// <summary>Fuseau horaire IANA de la machine (converti depuis Windows au besoin) ; null s'il est illisible.</summary>
    private static string? ServerZone()
    {
        var id = TimeZoneInfo.Local.Id;
        return TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) ? iana : id;
    }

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

    /// <summary>
    /// Retire un titre hors bibliothèque des propositions d'un compte (il vient d'être demandé) : dans la liste gardée,
    /// pas seulement dans la vue de la tranche horaire servie.
    /// </summary>
    public void DropExtended(Guid user, string mediaType, int tmdbId)
    {
        if (_recs.TryGetValue(user.ToString("N"), out var r))
        {
            r.Extended = r.Extended.Where(e => !(e.MediaType == mediaType && e.TmdbId == tmdbId)).ToList();
            Interlocked.Exchange(ref _dirty, 1);
        }
    }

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
        => Plugin.Instance?.Configuration.ExcludedUsers is { Count: > 0 } ex
           && ex.Any(e => Guid.TryParse(e, out var g) && g.ToString("N") == userKey);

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
            _notifier.Raise(CacheAlert, Texts.Pack("écriture impossible dans le dossier de données de Reco+"),
                Texts.Pack("{0} Les listes restent servies tant que Jellyfin tourne. Vérifiez l'espace disque et les droits du dossier {1}.", ex.GetType().Name + ": " + ex.Message, Path.GetDirectoryName(CachePath) ?? string.Empty));
        }
    }

    /// <summary>Oublie le cache (après un changement de réglage, le prochain calcul repart de zéro).</summary>
    public void Invalidate()
    {
        _recs.Clear();
        _extMemo.Clear();
        Persist();
    }

    /// <summary>Recommandations et titres similaires TMDb d'un titre (clé « movie:123 ») ; liste vide pour une clé mal formée.</summary>
    private Task<List<SeerrResult>> Related(SeerrClient cl, string? key, int pages, CancellationToken ct)
        => Exploration.TryTmdbKey(key, out var type, out var tid) ? _seerr.RelatedAsync(cl, type, tid, pages, ct) : Task.FromResult(new List<SeerrResult>());

    /// <summary>Hasard du jour sur le classement des titres hors bibliothèque (réglage borné entre 0 et 1).</summary>
    private static double NoiseOf(Configuration.PluginConfiguration cfg) => double.IsFinite(cfg.ExtendedNoise) ? Math.Clamp(cfg.ExtendedNoise, 0, 1) : 0;

    /// <summary>Œuvre d'un titre aimé pour les pistes d'exploration : sa saga TMDb, sinon le titre lui-même.</summary>
    private static string WorkOf(SeerrDetails d, string id) => d.CollectionId is int c ? "c:" + c : "t:" + id;

    /// <summary>Dates de Playback Reporting : premier et dernier lancement réels de chaque élément par compte.</summary>
    private sealed record PrDates(IReadOnlyDictionary<(Guid, Guid), double> First, IReadOnlyDictionary<(Guid, Guid), double> Last);

    private PrDates? PlaybackReporting(bool force)
    {
        if (!force && _prCache is not null && DateTime.UtcNow - _prAt < TimeSpan.FromHours(6))
        {
            return _prCache;
        }

        try
        {
            _prCache = ReadPr(out var st);
            Status.PlaybackReporting = st;
        }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or TypeLoadException or DllNotFoundException or TypeInitializationException)
        {
            // pilote SQLite absent de cet environnement : on s'en passe
            Status.PlaybackReporting = Texts.Pack("indisponible ({0})", ex.GetType().Name);
            _prCache = null;
        }

        _prAt = DateTime.UtcNow;
        return _prCache;
    }

    // anciens lancements rattachés au titre actuel (fichiers remplacés par Radarr/Sonarr) : il faut la bibliothèque
    private PrDates ReadPr(out string status)
    {
        var rows = _pr.FirstStarts(out status);
        var lib = _index.Get();
        var movies = HistoryMath.NameIndex(lib.Titles.Values.Where(t => t.Kind == TitleKind.Movie && !t.External).Select(t => (Guid.ParseExact(t.Id, "N"), t.Name)));
        var series = HistoryMath.NameIndex(lib.Titles.Values.Where(t => t.Kind == TitleKind.Series && !t.External).Select(t => (Guid.ParseExact(t.Id, "N"), t.Name)));
        bool Known(Guid g) => lib.Titles.ContainsKey(g.ToString("N")) || lib.EpisodeSeries.ContainsKey(g);
        var map = HistoryMath.MapPlaybackStarts(rows, Known, movies, series, out var remapped);
        if (remapped > 0)
        {
            status = Texts.Pack("{0}, {1} lectures d'anciens fichiers rattachées", status, remapped);
        }

        return new PrDates(map, HistoryMath.MapPlaybackLasts(rows, Known, movies, series));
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
            _notifier.Raise(ComputeAlert, Texts.Pack("échec du calcul des recommandations"),
                Texts.Pack("{0} Les listes précédentes restent servies. Si l'erreur revient à chaque calcul, la version de Jellyfin ne correspond probablement plus au plugin.", ex.GetType().Name + ": " + ex.Message));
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

    private async Task ComputeCore(Guid? only, CancellationToken ct, IProgress<double>? progress)
    {
        EnsureLoaded();
        var cfg = Plugin.Instance!.Configuration;
        Cpu.Threads = cfg.Threads;
        var s = Settings;
        var lib = _index.Get(metadata: only is null);
        var pr = PlaybackReporting(only is null);
        // comptes exclus : ni recommandations, ni historique pris en compte pour le foyer
        var all = _users.GetUsers().ToList();
        var users = all.Where(u => !Excluded(u.Id.ToString("N"))).ToList();
        foreach (var gone in _recs.Keys.Where(Excluded).ToList())
        {
            _recs.TryRemove(gone, out _);
        }

        // comptes supprimés de Jellyfin : leurs listes, propositions et affichages sont oubliés
        var existing = all.Select(u => u.Id.ToString("N")).ToHashSet(StringComparer.Ordinal);
        if (only is null && existing.Count > 0)
        {
            foreach (var gone in _recs.Keys.Where(k => !existing.Contains(k)).ToList())
            {
                _recs.TryRemove(gone, out _);
            }

            // comptes supprimés : oubliés sur disque tout de suite, pas à la prochaine minuterie
            if (_ledger.Retain(existing) > 0)
            {
                _ledger.Flush();
            }

            if (_impressions.Retain(existing) > 0)
            {
                _impressions.Flush();
            }

            if (_activity.Retain(existing) > 0)
            {
                _activity.Flush();
            }

            _prefs.Retain(existing);
        }

        var lo = cfg.Lists.Sanitized(cfg.RowSize);
        progress?.Report(5);

        // Seerr : relu à chaque calcul complet ; pour un calcul d'un seul compte, réutilisé s'il a moins de 30 min (sinon
        // les demandes faites depuis ne seraient vues qu'au prochain calcul complet, qui n'a plus lieu chaque nuit)
        SeerrSnapshot seerr = _seerr.Last;
        if (_seerr.Configured && (only is null || !seerr.Ok || DateTime.UtcNow - seerr.At > TimeSpan.FromMinutes(30)))
        {
            seerr = await _seerr.RefreshAsync(ct).ConfigureAwait(false);
        }
        else if (!_seerr.Configured)
        {
            seerr = new SeerrSnapshot { Status = "désactivé ou non configuré" };
        }

        Status.Seerr = seerr.Status;

        // historiques (tous les comptes servent : popularité dans le foyer, « vus ensemble »)
        var hist = new Dictionary<string, Dictionary<string, Interaction>>(StringComparer.Ordinal);
        bool needAll = only is null || users.Any(u => !_lastHist.ContainsKey(u.Id.ToString("N")));
        var rows = _userData.ReadAll(needAll ? null : only);   // une seule requête légère pour tous les comptes
        foreach (var u in users)
        {
            var key = u.Id.ToString("N");
            if (needAll || only == u.Id || !_lastHist.TryGetValue(key, out var h))
            {
                h = _history.Build(u.Id, rows.GetValueOrDefault(u.Id), lib, pr?.First, pr?.Last);
            }

            hist[key] = h.ToDictionary(kv => kv.Key, kv => kv.Value.Copy(), StringComparer.Ordinal);
        }

        // copie de travail : les demandes Seerr ajoutées ci-dessous ne doivent pas polluer le cache
        _lastHist = hist.ToDictionary(kv => kv.Key, kv => kv.Value.ToDictionary(e => e.Key, e => e.Value.Copy(), StringComparer.Ordinal), StringComparer.Ordinal);
        progress?.Report(25);

        // client seulement si Seerr répond : plus bas, « cl non nul » veut dire « Seerr disponible »
        var cl = seerr.Ok ? _seerr.Client() : null;
        var (titles, colls, tmdbOf, reviews, hiddenTmdb) = await Assemble(lib, hist, users, seerr, cl, only is null, cfg, ct).ConfigureAwait(false);

        // listes TMDb du moment (tendances, populaires, à venir) : rangées dédiées, et tendances dans la popularité
        var (lists, trendScore) = cl is not null
            ? await TmdbListsAsync(cl, lib, titles, colls, cfg, LocalLanguages(users, cfg), ct).ConfigureAwait(false)
            : (new Dictionary<string, TmdbList>(StringComparer.Ordinal), new Dictionary<string, double>(StringComparer.Ordinal));
        if (cl is null)
        {
            // Seerr coupé ou non configuré : « désactivé » ; configuré mais injoignable : « Seerr indisponible »
            Status.TmdbLists = _seerr.Configured ? "Seerr indisponible" : "désactivé";
            Status.TmdbListCounts = new Dictionary<string, int[]>(StringComparer.Ordinal);
        }

        double now = Unix(DateTime.UtcNow);
        var ds = new Dataset
        {
            Titles = titles, Users = hist, Collections = colls, Now = now, Reviews = reviews, LocalHour = LocalHourFunc(cfg),
            Trending = trendScore,
            HomeOrigins = HomeOriginsOf(users, cfg),
        };
        var ctx = new Context(ds, now, hist, s);
        progress?.Report(40);

        // mode étendu : candidats TMDb des titres aimés de chaque compte ciblé
        var targets = only is null ? users : users.Where(u => u.Id == only).ToList();
        var extCands = new Dictionary<string, ExtCandidates>(StringComparer.Ordinal);
        if (cfg.ExtendedEnabled && cl is not null)
        {
            // au calcul complet, l'exploration Seerr (la partie longue) n'est refaite que pour les comptes actifs récemment ;
            // les autres gardent leurs titres hors bibliothèque jusqu'à leur prochaine activité
            int activeDays = Math.Clamp(cfg.ExtendedActiveDays, 0, 3650);
            bool Active(Jellyfin.Database.Implementations.Entities.User u)
            {
                var k = u.Id.ToString("N");
                if (only is not null || !_recs.TryGetValue(k, out var prev))
                {
                    return true;
                }

                double lastPlay = hist.TryGetValue(k, out var h) && h.Count > 0 ? h.Values.Max(x => Math.Max(x.Last, x.Start)) : 0;
                return Exploration.Due(prev.Extended.Count, prev.Extended.Any(e => e.Row.Length > 0) || !cfg.AnyExternalRow(),
                    prev.ExtendedAt is { } at ? Unix(at) : null, u.LastActivityDate is { } la ? Unix(la) : null, lastPlay, now,
                    activeDays, ExtendedRefresh.TotalDays);
            }

            var extTargets = targets.Where(u => ExtendedFor(u.Id.ToString("N"), cfg) && Active(u)).ToList();
            if (only is null)
            {
                _log.LogInformation("Reco+: Seerr exploration for {N} active account(s) out of {T}", extTargets.Count, targets.Count);
            }
            var exploreStart = DateTime.UtcNow;
            for (int i = 0; i < extTargets.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                // budget de temps d'un calcul complet : avec des réglages d'exploration poussés à leurs maximums, des dizaines
                // de milliers d'appels à Seerr (33 min mesurées sur le banc) ; au-delà, les comptes restants gardent leurs
                // titres hors bibliothèque précédents et restent dus : ils sont explorés au calcul suivant
                if (only is null && DateTime.UtcNow - exploreStart > ExplorationBudget)
                {
                    _log.LogWarning("Reco+: Seerr exploration stopped after {Min} min; {N} account(s) keep their previous titles outside the library until the next computation",
                        ExplorationBudget.TotalMinutes, extTargets.Count - i);
                    break;
                }

                var uk = extTargets[i].Id.ToString("N");
                if (only is not null && _extMemo.TryGetValue(uk, out var memo) && DateTime.UtcNow - memo.At < ExtMemoTtl)
                {
                    extCands[uk] = Reuse(memo.C, hist.GetValueOrDefault(uk), lib, seerr, seerr.Wished(uk), titles, colls, cfg);
                    continue;
                }

                var explored = await ExtendedCandidates(extTargets[i], ctx, lib, tmdbOf, seerr, cl, titles, colls, cfg, ct).ConfigureAwait(false);
                if (_seerr.Down)
                {
                    _log.LogWarning("Reco+: Seerr went down during exploration; {N} account(s) keep their previous titles outside the library", extTargets.Count - i);
                    break; // Seerr a lâché en route : ce compte et les suivants gardent leurs titres hors bibliothèque précédents
                }

                extCands[uk] = explored;
                _extMemo[uk] = (DateTime.UtcNow, explored);
                progress?.Report(40 + (20.0 * (i + 1) / extTargets.Count));
            }

            _seerr.SaveCache();
        }

        // accord TMDb pour la bibliothèque : recommandations TMDb des titres aimés (cache partagé avec le mode étendu)
        var libAgree = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        if (cfg.UseTmdbLibrarySignal && cl is not null && s.WTmdbAgreement > 0)
        {
            libAgree = await LibraryAgreement(targets, ctx, lib, tmdbOf, cl, cfg, ct).ConfigureAwait(false);
        }
        else
        {
            Status.TmdbLibrary = !cfg.UseTmdbLibrarySignal ? "désactivé" : !seerr.Ok ? "Seerr indisponible" : "poids nul (onglet Moteur)";
        }

        Status.ExternalTitles = titles.Values.Count(t => t.External);
        ApplySagas(ds, lib, tmdbOf);
        SagaCollections = new Sagas.Result(new Dictionary<string, List<string>>(ds.Collections, StringComparer.Ordinal), new HashSet<string>(ds.Thematic, StringComparer.Ordinal));
        var vec = Core.BuildVectors(titles, s);
        // produits scalaires gardés le temps du calcul (classement avec diversité : ~10× plus rapide, mêmes listes) ;
        // budget mémoire borné, au-delà calcul direct
        var simIdx = new SimilarityIndex(vec, 8_000_000);
        progress?.Report(60);

        int done = 0;
        // droits d'accès et rangées Home Screen Sections de chaque compte : lus d'abord, un compte à la fois (bibliothèque
        // de Jellyfin, autre plugin) ; ensuite les comptes sont calculés en parallèle (réglage « Threads »)
        // tout ce qui interroge Jellyfin ou HSS se fait ici, avant la boucle parallèle (pays : configuration du serveur, compte)
        // sections de l'accueil (bornées), lues une fois pour tout le calcul
        var sections = cfg.Sections();
        var secs = sections.ToDictionary(x => x.Id, StringComparer.Ordinal);
        // composition du haut de la liste présentée (« Pour toi » par défaut) ; une section du classement d'une autre
        // composition a sa propre liste présentée
        var mainTop = cfg.MainTop(sections);
        var prep = targets.Select(u => (U: u, Accessible: _history.Accessible(u), Rows: RowOptionsOf(cfg, HomeScreenSectionsIntegration.EnabledFor(_services, u.Id)),
            Region: RegionOf(u, cfg))).ToList();
        foreach (var p in prep)
        {
            (p.Rows.Saga, p.Rows.SagaMax) = (s.Saga, s.SagaMax);
        }
        var po = new ParallelOptions { MaxDegreeOfParallelism = Cpu.Degree, CancellationToken = ct };
        Parallel.ForEach(prep, po, job =>
        {
            var u = job.U;
            var uc = ctx.Fork(); // tranche horaire propre à ce calcul, le reste partagé (lecture seule)
            var key = u.Id.ToString("N");
            var h = hist[key];
            var accessible = job.Accessible;
            // un titre demandé ou mis de côté n'est proposé nulle part tant qu'il est « retenu » (moins d'une demi-vie depuis
            // la demande ou l'arrivée) : le compte sait déjà qu'il le veut
            var cands = accessible.Where(id => titles.TryGetValue(id, out var ct0) && !Known(h, id, cfg.ProposeMarked, intentAllowed: true) && ListPolicy.Allows(ct0, lo)
                    && !Recommender.HeldBack(h.GetValueOrDefault(id), ct0, now, s)
                    // titre en double dans la bibliothèque : un seul exemplaire proposé, aucun si l'un d'eux est déjà vu
                    && !(lib.Copies.TryGetValue(id, out var cp) && (cp.TakeWhile(o => o != id).Any(accessible.Contains) || cp.Any(o => o != id && Known(h, o, cfg.ProposeMarked)))))
                .OrderBy(id => id, StringComparer.Ordinal).ToList();
            var r = new UserRecs { ComputedAt = DateTime.UtcNow, SeerrUserId = seerr.UserMap.GetValueOrDefault(key) };

            // en tête : les demandes du compte qui viennent d'arriver, puis les nouveautés de ce qu'il suit (nouveaux
            // épisodes, nouvelle saison, volet suivant d'une saga), pendant un temps
            // épisodes que le compte n'a pas encore vus : un fichier remplacé (meilleure version) d'un épisode vu n'est
            // pas une nouveauté
            var urows = rows.GetValueOrDefault(u.Id);
            var pinned = Pins.Select(ds, h, uc.Sig.GetValueOrDefault(key) ?? new Dictionary<string, double>(), accessible.Contains,
                id => Guid.TryParse(id, out var sg) && lib.EpisodeDates.TryGetValue(sg, out var ed)
                    ? ed.Where(e => !(urows is not null && urows.TryGetValue(e.Id, out var er) && er.Played)).Select(e => (e.Added, e.Aired)).ToList()
                    : null, now,
                new PinOptions(Math.Clamp(cfg.NewEpisodesPinned, 0, 20), Math.Clamp(cfg.NewEpisodesMaxDays, 1, 365), s.SagaMax, lo, Math.Clamp(cfg.RequestArrivedDays, 0, 30)));
            // demande arrivée : en tête de « Pour toi », des suggestions (bandeaux), ou des deux ; r.Pinned sert aux
            // suggestions, homePins à la rangée « Pour toi »
            var arrivedPins = pinned.Where(id => h.TryGetValue(id, out var px) && titles.TryGetValue(id, out var pt) && Pins.Arrived(px, pt)).ToHashSet(StringComparer.Ordinal);
            var homePins = cfg.HomeArrivedFirst ? pinned : pinned.Where(id => !arrivedPins.Contains(id)).ToList();
            // usages : tous les épinglés, chacun choisit d'y mettre ou non les demandes arrivées (SuggestionsFilter.PinsFor)
            r.Pinned = pinned;
            r.PinnedArrived = pinned.Where(arrivedPins.Contains).ToList();

            // rangées que HSS montre à ce compte : les autres ne « réservent » aucun titre
            var rowOpts = job.Rows;
            // pays du compte : dates de sortie de la rangée des nouvelles sorties
            var region = job.Region;

            // montré sans être ouvert (seulement ce que le compte a vraiment vu à l'écran)
            var expo = cfg.TrackImpressions && s.WImpression > 0 ? _impressions.For(key, now) : null;
            var views = new List<HomeView>();
            if (cands.Count > 0)
            {
                // heure de la journée : une liste par tranche horaire, servie selon l'heure de la demande
                var slots = s.WTimeOfDay > 0 ? new int?[] { 0, 1, 2, 3 } : new int?[] { null };
                foreach (var slot in slots)
                {
                    uc.Slot = slot;
                    var sc = Recommender.ScoreAll(uc, vec, key, cands, s, tmdbAgreement: libAgree.GetValueOrDefault(key), exposure: expo);
                    var ranked = Recommender.Rank(uc, vec, cands, sc, Math.Clamp(cfg.ListSize, 20, 1000), s, key, simIdx).Where(id => !pinned.Contains(id)).ToList();

                    // présentation : hasard du jour et minimums films/séries (le classement par goût reste intact pour les catégories)
                    var pool = cands.Where(id => !pinned.Contains(id)).ToList();
                    var topSeed = ListPolicy.Seed(key, DateTime.UtcNow);
                    List<string> Shaped(ListOptions top) => ListPolicy.Shape(ranked, pool, id => titles.TryGetValue(id, out var kt) ? (TitleKind?)kt.Kind : null, top, topSeed);
                    var shaped = Shaped(mainTop);

                    // aucune section à épinglés (« Pour toi ») montrée ni calculée (coupée, masquée par HSS) : les épinglés
                    // (nouveaux épisodes, volet suivant, demande arrivée) passent en tête des autres, soumis à leurs filtres
                    bool pinsAhead = !rowOpts.Sections.Any(sp => sp.Pins && !sp.Anchored && sp.Source == SectionSource.Ranking && RowShown(rowOpts, sp.Id));

                    // ordre des titres de la bibliothèque : la liste présentée, puis le reste par score ; les usages ne
                    // dépendent pas de ce que HSS montre au compte (feed : leur classement, sans épinglés devant)
                    List<string> OrderOf(List<string> sh, bool feed)
                    {
                        var shownSet = new HashSet<string>(sh, StringComparer.Ordinal);
                        var o = sh.Concat(pool.Where(id => !shownSet.Contains(id)).OrderByDescending(id => sc[id]).ThenBy(id => id, StringComparer.Ordinal)).ToList();
                        return !feed && pinsAhead ? homePins.Where(id => !shownSet.Contains(id)).Concat(o).ToList() : o;
                    }

                    var ordered = OrderOf(shaped, false);
                    var feedOrdered = OrderOf(shaped, true);

                    // sections du classement d'une autre composition du haut de liste : leur propre liste présentée (une par
                    // composition, partagée entre les sections qui ont la même)
                    var tops = new List<(ListOptions Top, List<string> Presented, List<string> Ordered, List<string> Feed)>();
                    (List<string> Presented, List<string> Ordered, List<string> Feed)? OwnTop(HomeSection hs)
                    {
                        if (!hs.ComposesTop || HomeSection.SameTop(hs.Top(cfg.RowSize), mainTop))
                        {
                            return null;
                        }

                        var top = hs.Top(cfg.RowSize);
                        foreach (var x in tops.Where(x => HomeSection.SameTop(x.Top, top)))
                        {
                            return (x.Presented, x.Ordered, x.Feed);
                        }

                        var sh = Shaped(top);
                        tops.Add((top, homePins.Concat(sh).ToList(), OrderOf(sh, false), OrderOf(sh, true)));
                        return (tops[^1].Presented, tops[^1].Ordered, tops[^1].Feed);
                    }

                    // sections de ce compte : titres de leur liste du moment dans son ordre (tendance et goût), filtres
                    var ro = rowOpts.Clone();
                    ro.Diversify = SectionDiversify(uc, vec, sc, s, key, simIdx);
                    var candSet = cands.ToHashSet(StringComparer.Ordinal);
                    // un titre vu il y a très longtemps peut revenir dans les listes (réglage, coupé par défaut) : regardé
                    // jusqu'au bout, jamais abandonné ni masqué, dernière lecture assez ancienne
                    double oldCut = now - (Math.Clamp(cfg.ListsLongAgoYears, 1, 50) * 365.25 * Core.Day);
                    bool LongAgo(string id) => cfg.ListsLongAgoWatched && h.TryGetValue(id, out var ox) && !ox.Hidden && ox.Played && ox.Last > 0 && ox.Last < oldCut
                        && uc.Sig.GetValueOrDefault(key)?.GetValueOrDefault(id) >= 0 && accessible.Contains(id) && titles.TryGetValue(id, out var otl) && ListPolicy.Allows(otl, lo);
                    string daySeed = key + "|" + Exploration.Day(DateTime.UtcNow);
                    // même tirage du jour pour toutes les sections qui lisent une même liste (graine : la liste, pas la section)
                    IReadOnlyList<string> ListOrder(HomeSection hs, TmdbList tl) => Trending.Order(CapPerKind(hs, tl.Ids.Where(id => (candSet.Contains(id) || LongAgo(id)) && tl.NewIn(id, region, now, hs.ReleasedDays)), titles),
                        tl.Score, sc, hs.TasteShare, hs.Rotation, daySeed + "|" + hs.List);
                    ro.Revivable = cfg.ListsLongAgoWatched ? lists.Values.SelectMany(tl => tl.Ids).Where(LongAgo).ToHashSet(StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
                    // une section de liste du moment n'existe que si sa liste a été lue (Seerr) ; ses filtres sur les titres de la
                    // bibliothèque (bibliothèques inconnues, lecture impossible : ce filtre-là est sans effet plutôt que de tout écarter) ;
                    // une section ajoutée pendant le calcul attend le suivant
                    List<SectionSpec> Complete(RowOptions o, bool feed) => o.Sections.Where(sp => secs.ContainsKey(sp.Id) && (sp.Source != SectionSource.List || lists.ContainsKey(sp.Id))).Select(sp =>
                    {
                        var hs = lib.Libraries.Count == 0 ? secs[sp.Id].WithoutLibraries() : secs[sp.Id];
                        Func<string, bool>? accept = hs.Filtered ? id => titles.TryGetValue(id, out var ct) && hs.Accepts(ct, lib.Libraries.GetValueOrDefault(id) ?? Array.Empty<string>()) : null;
                        var own = OwnTop(hs);
                        return SpecOf(hs, hs.Source == SectionSource.List ? ListOrder(hs, lists[sp.Id]) : null, accept, daySeed, own?.Presented, feed ? own?.Feed : own?.Ordered);
                    }).ToList();
                    ro.Sections = Complete(rowOpts, false);
                    var home = HomeRows.Allocate(uc, vec, key, homePins.Concat(shaped).ToList(), ordered, sc, ro);
                    // usages (suggestions, recommandations de films) : les sections qu'ils lisent, calculées seules, comme si
                    // elles étaient les seules rangées (ni coupées par les autres, ni dépendantes de ce que HSS montre au compte) ;
                    // titres de la bibliothèque seulement. La liste présentée (« Pour toi ») : Ranked elle-même.
                    var feeds = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                    var anchoredCategories = new List<AnchorCategory>();
                    foreach (var fs in FeedSections(cfg))
                    {
                        var fo = FeedOptions(cfg, fs);
                        fo.Revivable = ro.Revivable;
                        fo.Diversify = ro.Diversify;
                        fo.Saga = ro.Saga;          // règle de saga du réglage, comme sur l'accueil
                        fo.SagaMax = ro.SagaMax;
                        fo.Sections = Complete(fo, true);
                        var alone = HomeRows.Allocate(uc, vec, key, homePins.Concat(shaped).ToList(), feedOrdered, sc, fo);
                        var forms = FeedForms(cfg, fs).ToList();
                        feeds[fs] = HomeRows.RoundRobin(forms.Select(f => (IReadOnlyList<string>)(alone.Rows.GetValueOrDefault(f) ?? new List<string>())).ToList());
                        if (fs == Configuration.PluginConfiguration.AnchoredFeed)
                        {
                            // une catégorie par rangée ancrée : son titre aimé, ses films
                            anchoredCategories = forms.Where(f => alone.AnchorIds.ContainsKey(f) && alone.Rows.GetValueOrDefault(f) is { Count: > 0 })
                                .Select(f => new AnchorCategory
                                {
                                    AnchorId = alone.AnchorIds[f], AnchorName = alone.Anchors[f],
                                    Items = alone.Rows[f].Where(id => titles.TryGetValue(id, out var mt) && mt.Kind == TitleKind.Movie).ToList(),
                                })
                                .Where(c => c.Items.Count > 0).ToList();
                        }
                    }

                    var view = new SlotRecs
                    {
                        Ranked = shaped,
                        Taste = shaped.ToDictionary(id => id, id => Math.Round(sc[id], 5), StringComparer.Ordinal),
                        Rows = home.Rows,
                        RowAnchors = home.Anchors,
                        RowAnchorIds = home.AnchorIds,
                        Feeds = feeds,
                    };
                    views.Add(new HomeView(slot, view, shaped, ordered, sc) { Opts = ro });
                    if (slot is int sl)
                    {
                        r.Slots[sl] = view;
                    }

                    if (slot is null || slot == uc.Ds.HourOf(now) / 6)
                    {
                        // vue par défaut (et seule vue sans heure de la journée)
                        (r.Ranked, r.Taste, r.Rows, r.RowAnchors, r.RowAnchorIds, r.Feeds) = (view.Ranked, view.Taste, view.Rows, view.RowAnchors, view.RowAnchorIds, view.Feeds);
                        r.MovieCategories = Categories(uc, vec, key, ranked, titles);
                        r.AnchoredCategories = anchoredCategories;
                        views[^1].Default = true;
                    }
                }

                uc.Slot = null;
            }

            // accueil : titres hors bibliothèque dans les rangées qui en reçoivent, pour chaque vue (tranche horaire) ;
            // renvoie la source de chaque titre placé dans la vue par défaut (bilan de l'aperçu)
            List<string>? PlaceAll(List<(string Id, ExternalRec Rec)> general, Dictionary<string, ListPool> pools, double noise, string noiseSeed)
            {
                if (!cfg.AnyExternalRow() || views.Count == 0)
                {
                    return null;
                }

                List<string>? from = null;
                foreach (var hv in views)
                {
                    uc.Slot = hv.Slot;
                    var placed = PlaceExternals(uc, vec, key, homePins, general, pools, hv, cfg, secs, s, expo, noise, noiseSeed, titles, now);
                    if (hv.Default)
                    {
                        (r.Rows, r.RowAnchors, r.RowAnchorIds, r.Layouts) = (hv.View.Rows, hv.View.RowAnchors, hv.View.RowAnchorIds, hv.View.Layouts);
                        var known = r.Extended.Select(e => e.MediaType + ":" + e.TmdbId).ToHashSet(StringComparer.Ordinal);
                        foreach (var (rec, row, after) in placed)
                        {
                            (rec.Row, rec.After) = (row, after);
                            if (known.Add(rec.MediaType + ":" + rec.TmdbId))
                            {
                                r.Extended.Add(rec);   // titre d'une liste TMDb : servi au client comme les autres
                            }
                        }

                        from = placed.Select(x => x.Rec.Source).ToList();
                    }
                }

                uc.Slot = null;
                return from;
            }

            var hid = hiddenTmdb.GetValueOrDefault(key);
            var wished = seerr.Wished(key);   // demandes et liste de suivi du compte : jamais reproposées hors bibliothèque
            // saga : un volet hors bibliothèque seulement si les précédents sont vus (ou aimés), où qu'ils soient
            var usig = uc.Sig.GetValueOrDefault(key) ?? new Dictionary<string, double>();
            bool SeenPart(string p) => (h.TryGetValue(p, out var px) && titles.TryGetValue(p, out var pt) && HomeRows.Watched(px, pt)) || usig.GetValueOrDefault(p) > 0;
            bool NextPart(string id) => !s.Saga || Sagas.IsNextToWatch(ds, id, SeenPart, s.SagaMax);
            var extIds = extCands.TryGetValue(key, out var ex)
                ? ex.Ids.Where(id => ListPolicy.Allows(titles[id], lo) && (hid is null || !hid.Contains(id.StartsWith("tmdb:", StringComparison.Ordinal) ? id[5..] : id)) && NextPart(id)).ToList()
                : new List<string>();
            if (ex is not null && extIds.Count > 0)
            {
                // bruit du jour (réglable) : les titres de valeur proche changent de place d'un jour à l'autre
                double noise = NoiseOf(cfg);
                string noiseSeed = key + "|" + Exploration.Day(DateTime.UtcNow);
                var sc = Exploration.Noisy(Recommender.Score(uc, vec, key, extIds, s, ex.Agree, exposure: expo), noise, noiseSeed);
                var extRanked = Recommender.Rank(uc, vec, extIds, sc, Math.Clamp(cfg.ExtendedCount, 1, 100), s, key, simIdx);
                var recs = extRanked.Select(id => (Id: id, Rec: ToExternalRec(id, titles, ex.Because, ex.Reasons))).Where(p => p.Rec is not null).ToList();
                foreach (var p in recs)
                {
                    p.Rec!.Source = ex.SourceOf.GetValueOrDefault(p.Id, string.Empty);
                }

                r.Extended = recs.Select(p => p.Rec!).ToList();
                r.ExtendedAt = DateTime.UtcNow;
                var pools = ListPools(u, region, h, hid, lists, rowOpts, secs, titles, lib, seerr, cfg, lo, NextPart);
                var placedFrom = PlaceAll(recs.Select(p => (p.Id, p.Rec!)).ToList(), pools, noise, noiseSeed);

                // bilan par source (aperçu) : trouvés, détaillés et autorisés, proposés, placés dans la rangée
                // listes du moment : « trouvés » = leurs titres hors bibliothèque proposables au compte (avant le goût minimal)
                var found = new Dictionary<string, int>(ex.Found, StringComparer.Ordinal);
                int inLists = pools.Values.Sum(p => p.Items.Count);
                if (inLists > 0)
                {
                    found[ExternalRec.ListSource] = inLists;
                }

                r.Sources = Exploration.Stats(found, extIds.Select(id => ex.SourceOf.GetValueOrDefault(id, string.Empty)), r.Extended.Select(e => e.Source), placedFrom);
            }

            // pas d'exploration pour ce compte (inactif, ou Seerr injoignable) : ses titres hors bibliothèque précédents restent
            // (sans ce qui a changé depuis : vu, masqué, demandé, arrivé dans la bibliothèque, ou interdit au compte)
            if (ExtendedFor(key, cfg) && !extCands.ContainsKey(key) && _recs.TryGetValue(key, out var prevRecs))
            {
                var policy = PolicyOf(u);
                var country = cfg.ClassificationCountry();
                r.Extended = prevRecs.Extended.Where(e =>
                {
                    var k = e.MediaType + ":" + e.TmdbId;
                    var d = _seerr.CachedDetails(e.MediaType, e.TmdbId);
                    return !Known(h, "tmdb:" + k, cfg.ProposeMarked) && !lib.ByTmdb.ContainsKey(k) && !seerr.Requested.Contains(k) && !wished.Contains(k) && hid?.Contains(k) != true
                           && (d is null || (d.MediaStatus is not (2 or 3 or 4 or 5 or 6) && ParentalAllowed(policy, d, country)));
                }).Select(e => e.Copy()).ToList();   // copies : la liste précédente est encore servie pendant le calcul
                r.Sources = prevRecs.Sources;
                r.ExtendedAt = prevRecs.ExtendedAt;
                // leur place dans les rangées aussi (une rangée recalculée depuis se recompose sans ce qui a disparu)
                var still = r.Extended.Select(e => e.MediaType + ":" + e.TmdbId).ToHashSet(StringComparer.Ordinal);
                r.Layouts = prevRecs.Layouts.ToDictionary(kv => kv.Key, kv => kv.Value.Where(t => t.Length == 0 || still.Contains(t)).ToList(), StringComparer.Ordinal);
            }

            // pas d'exploration pour ce compte : les listes du moment reçoivent quand même leurs titres hors bibliothèque,
            // et les titres hors bibliothèque gardés se replacent avec elles (rangées recomposées)
            if (ExtendedFor(key, cfg) && !(ex is not null && extIds.Count > 0))
            {
                var pools = ListPools(u, region, h, hid, lists, rowOpts, secs, titles, lib, seerr, cfg, lo, NextPart);
                if (pools.Count > 0)
                {
                    var kept = r.Extended.Select(e => (Id: "tmdb:" + e.MediaType + ":" + e.TmdbId, Rec: e)).Where(p => titles.ContainsKey(p.Id)).ToList();
                    foreach (var (_, e) in kept)
                    {
                        (e.Row, e.After) = (string.Empty, -1);   // replacés ci-dessous, ou plus dans une rangée
                    }

                    double noise = NoiseOf(cfg);
                    PlaceAll(kept, pools, noise, key + "|" + Exploration.Day(DateTime.UtcNow));
                }
            }

            // pourquoi chaque titre est là (fiche du titre, quand on y arrive depuis une rangée Reco+)
            r.Reasons = Reasons.For(uc, vec, key, r.Rows, r.RowAnchorIds, pinned, row => secs.TryGetValue(HomeRows.SectionOf(row), out var rs) && RowReason(rs) is { } why ? Texts.Pack(why) : null);
            _recs[key] = r;
            // mesure : ce qui a été proposé à ce compte (titres de la bibliothèque), pour le bilan de l'état du moteur
            _ledger.Record(key, r.Rows, id => titles.TryGetValue(id, out var lt) && !lt.External, now);
            progress?.Report(60 + (40.0 * Interlocked.Increment(ref done) / Math.Max(1, targets.Count)));
        });

        lock (_vecLock)
        {
            (_library, _vectors) = (lib, vec);
        }

        Status.UsersWithRecs = _recs.Count;
        Status.Measure = Measurement.Compute(_ledger.Snapshot(), hist, titles, now);
        // activité de l'accueil : oubliée au-delà de la durée gardée, puis résumée (lectures recoupées avec l'historique)
        _activity.Expire(cfg.ActivityKeepDays(), cfg.ActivityMaxPerAccount(), now);
        var activity = _activity.Snapshot();
        Status.Activity = activity.Values.Any(l => l.Count > 0)
            ? HomeActivity.Summarize(activity, hist, titles, now, Math.Clamp(cfg.ActivityStartDays, 1, 60), Math.Clamp(cfg.ActivityFinishDays, 1, 180))
            : null;
        if (only is null)
        {
            Interlocked.Exchange(ref _dirty, 0);
            Persist();
        }
        else
        {
            Interlocked.Exchange(ref _dirty, 1);
        }
    }

    /// <summary>Fuseau des heures de visionnage : celui de la configuration (identifiant IANA), sinon celui du serveur.</summary>
    internal static TimeZoneInfo Zone(Configuration.PluginConfiguration cfg)
    {
        var id = cfg.TimeZone?.Trim() ?? string.Empty;
        var cached = _zone;
        if (cached is not null && cached.Value.Id == id)
        {
            return cached.Value.Zone;
        }

        var z = FindZone(cfg);
        _zone = (id, z);
        return z;
    }

    private static TimeZoneInfo FindZone(Configuration.PluginConfiguration cfg)
    {
        if (!string.IsNullOrWhiteSpace(cfg.TimeZone))
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(cfg.TimeZone.Trim());
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                // fuseau inconnu : celui du serveur
            }
        }

        return TimeZoneInfo.Local;
    }

    /// <summary>Heure locale d'un instant (secondes Unix), selon le fuseau configuré.</summary>
    internal static Func<double, int> LocalHourFunc(Configuration.PluginConfiguration cfg)
    {
        var tz = Zone(cfg);
        return t => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UnixEpoch.AddSeconds(t), tz).Hour;
    }

    /// <summary>
    /// Section prête pour la répartition : ses réglages, et pour un compte ses titres de liste du moment (dans son ordre),
    /// ses filtres et sa graine du jour.
    /// </summary>
    internal static SectionSpec SpecOf(HomeSection h, IReadOnlyList<string>? list = null, Func<string, bool>? accept = null, string seed = "",
        IReadOnlyList<string>? presented = null, IReadOnlyList<string>? ordered = null) => new()
    {
        Presented = presented,
        Ordered = ordered,
        Id = h.Id,
        Source = h.Source,
        Kind = h.Kind,
        Pins = h.Pins,
        List = list ?? Array.Empty<string>(),
        NewDays = h.NewDays,
        NewTopShare = h.NewTopPercent / 100.0,
        Accept = accept,
        OrderBy = h.OrderBy,
        Size = h.Size,
        MinTitles = h.MinTitles,
        RepeatShare = h.RepeatPercent / 100.0,
        Anchored = h.Anchored,
        SimilarityShare = h.SimilarityShare,
        Diversity = h.DiversityPercent / 100.0,
        Seed = seed,
    };

    /// <summary>
    /// Diversité dans chaque section (réglage commun « Diversité dans chaque section ») : le classement du moteur sur les
    /// titres libres de la section, à sa force relative (réglages d'une force gardés, un compte à la fois) ; null = coupée.
    /// </summary>
    internal static Func<IReadOnlyList<string>, double, int, List<string>>? SectionDiversify(Context ctx, IReadOnlyDictionary<string, SparseVector> vec,
        IReadOnlyDictionary<string, double> sc, EngineSettings s, string user, SimilarityIndex sim)
    {
        if (!s.SectionDiversity)
        {
            return null;
        }

        var byForce = new Dictionary<double, EngineSettings>();
        return (ids, factor, n) =>
        {
            if (!byForce.TryGetValue(factor, out var w))
            {
                byForce[factor] = w = s.WithDiversity(factor);
            }

            return Recommender.Rank(ctx, vec, ids, sc, n, w, user, sim);
        };
    }

    /// <summary>
    /// Rangées d'accueil à remplir pour un compte : ses sections actives dans l'ordre de priorité, celles que Home Screen
    /// Sections lui affiche (null = toutes, si HSS ne dit rien). Les usages (suggestions, recommandations de films) ont leur
    /// propre calcul de la section qu'ils lisent (<see cref="FeedOptions"/>). Les titres de liste et les filtres d'un compte
    /// sont ajoutés au calcul (<see cref="SpecOf"/>).
    /// </summary>
    internal static RowOptions RowOptionsOf(Configuration.PluginConfiguration cfg, HashSet<string>? shown, bool switches = true) => new()
    {
        Size = Math.Clamp(cfg.RowSize, 5, 60),
        RepeatMax = Math.Clamp(cfg.RowRepeatMax, 1, 10),
        Shown = shown,
        // section coupée dans Reco+ : ni calculée ni réservant de titre
        Sections = cfg.Sections().Where(h => !switches || h.Enabled).Select(h => SpecOf(h)).ToList(),
    };

    /// <summary>
    /// Sections à calculer seules pour les usages (suggestions, recommandations de films) : celles choisies, sauf la liste
    /// présentée elle-même (« Pour toi ») et les catégories « Parce que » des recommandations de films (calculées à part,
    /// <see cref="Categories"/>).
    /// </summary>
    internal static IEnumerable<string> FeedSections(Configuration.PluginConfiguration cfg)
    {
        var res = new List<string>();
        var sugg = cfg.SuggestionsFeed();
        if (sugg != Configuration.PluginConfiguration.JellyfinAnswers && !cfg.ReadsRankedList(sugg))
        {
            res.Add(sugg);
        }

        var recs = cfg.MovieRecsFeed();
        if (recs is not Configuration.PluginConfiguration.JellyfinAnswers and not Configuration.PluginConfiguration.BecauseFeed && !cfg.ReadsRankedList(recs) && !res.Contains(recs))
        {
            res.Add(recs);
        }

        return res;
    }

    /// <summary>Sections lues par un usage : les sections ancrées (« Parce que », une catégorie par section), sinon la sienne.</summary>
    internal static List<HomeSection> FeedTargets(Configuration.PluginConfiguration cfg, string feed)
        => cfg.Sections().Where(h => feed is Configuration.PluginConfiguration.BecauseFeed or Configuration.PluginConfiguration.AnchoredFeed ? h.Anchored : h.Id == feed).ToList();

    /// <summary>Formes des sections d'un usage (moitiés séparées, sections ancrées), dans l'ordre.</summary>
    internal static IEnumerable<string> FeedForms(Configuration.PluginConfiguration cfg, string feed)
        => FeedTargets(cfg, feed).SelectMany(h => HomeRows.Expand(h.Id, h.Kind));

    /// <summary>
    /// Rangées d'un usage : seulement les sections qu'il lit, même coupées sur l'accueil (l'interrupteur vaut pour la rangée)
    /// et quel que soit ce que HSS montre au compte ; plus larges qu'une rangée (60 titres), sans reprise.
    /// </summary>
    internal static RowOptions FeedOptions(Configuration.PluginConfiguration cfg, string feed)
    {
        var o = RowOptionsOf(cfg, FeedForms(cfg, feed).ToHashSet(StringComparer.Ordinal), switches: false);
        var ids = FeedTargets(cfg, feed).Select(h => h.Id).ToHashSet(StringComparer.Ordinal);
        o.Sections = o.Sections.Where(sp => ids.Contains(sp.Id)).ToList();
        o.Size = 60;
        o.RepeatMax = 1;
        return o;
    }

    /// <summary>Section affichée au compte (l'une de ses moitiés si elle est séparée).</summary>
    internal static bool RowShown(RowOptions o, string baseRow)
        => o.Shown is null || o.Shown.Contains(baseRow) || HomeRows.Expand(baseRow, o.KindSetting(baseRow)).Any(o.Shown.Contains);

    /// <summary>Une vue des rangées d'accueil (tranche horaire) et ce qui a servi à la calculer.</summary>
    private sealed class HomeView(int? slot, SlotRecs view, List<string> shaped, List<string> ordered, Dictionary<string, double> sc)
    {
        public int? Slot { get; } = slot;

        public SlotRecs View { get; } = view;

        public List<string> Shaped { get; } = shaped;

        public List<string> Ordered { get; } = ordered;

        public Dictionary<string, double> Sc { get; } = sc;

        public bool Default { get; set; }

        /// <summary>Rangées de cette vue (listes TMDb dans l'ordre du compte).</summary>
        public RowOptions Opts { get; set; } = new();
    }

    /// <summary>
    /// Titres hors bibliothèque sur l'accueil : chaque rangée reçoit ceux qui lui vont selon sa section (ses sortes et ses
    /// filtres, sa liste du moment, ses nouveautés sorties récemment, sa ressemblance au titre aimé si elle est ancrée),
    /// selon son contenu (Seerr seul ou mélange) et sa façon de mélanger ; un titre ne va que dans une rangée. La répartition des rangées est refaite : les
    /// titres de la bibliothèque sortis d'une rangée passent aux suivantes. Met à jour la vue (rangées et composition) et
    /// renvoie les titres placés, leur rangée et leur place.
    /// </summary>
    private static List<(ExternalRec Rec, string Row, int After)> PlaceExternals(Context ctx, IReadOnlyDictionary<string, SparseVector> vec,
        string key, List<string> pinned, List<(string Id, ExternalRec Rec)> general, Dictionary<string, ListPool> pools, HomeView hv,
        Configuration.PluginConfiguration cfg, IReadOnlyDictionary<string, HomeSection> secs, EngineSettings s, IReadOnlyDictionary<string, Exposure>? expo, double noise,
        string noiseSeed, IReadOnlyDictionary<string, Title> titles, double now)
    {
        var rowOpts = hv.Opts;
        // titres hors bibliothèque : ceux de l'exploration (toutes les rangées), puis ceux des listes TMDb (leur rangée seule)
        var recs = general.ToList();
        var index = recs.Select((p, i) => (p.Id, i)).ToDictionary(x => x.Id, x => x.i, StringComparer.Ordinal);
        var poolIdx = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        foreach (var (row, pool) in pools)
        {
            var set = poolIdx[row] = new HashSet<int>();
            foreach (var p in pool.Items)
            {
                if (!index.TryGetValue(p.Id, out var i))
                {
                    index[p.Id] = i = recs.Count;
                    recs.Add(p);
                }

                set.Add(i);
            }
        }

        // score commun (ce que bibliothèque et hors bibliothèque ont en commun), même bruit du jour pour les titres hors bibliothèque
        var joint = Recommender.ScoreAll(ctx, vec, key, hv.Ordered.Concat(recs.Select(p => p.Id)).Distinct().ToList(), Recommender.Shared(s), exposure: expo, shared: true);
        var jointExt = Exploration.Noisy(recs.ToDictionary(p => p.Id, p => joint[p.Id], StringComparer.Ordinal), noise, noiseSeed);
        double Key(string id) => jointExt.TryGetValue(id, out var e) ? e : joint.GetValueOrDefault(id);

        // goût minimal : score commun du titre de la bibliothèque du compte placé au quantile voulu (0 = aucun ; 0,5 = la
        // médiane ; 1 = le meilleur), interpolé entre deux places
        var libKeys = hv.Ordered.Select(id => joint.GetValueOrDefault(id)).OrderBy(x => x).ToArray();
        double TasteBar(double q)
        {
            if (q <= 0 || libKeys.Length == 0)
            {
                return double.NegativeInfinity;
            }

            double pos = Math.Clamp(q, 0, 1) * (libKeys.Length - 1);
            int lo = (int)Math.Floor(pos);
            int hi = Math.Min(lo + 1, libKeys.Length - 1);
            return libKeys[lo] + ((pos - lo) * (libKeys[hi] - libKeys[lo]));
        }

        int discoveryVotes = Math.Clamp(cfg.ExtendedGemMinVotes, 0, 1_000_000);
        var taken = new HashSet<int>();
        var placed = new List<(ExternalRec, string, int)>();
        var layouts = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var pinnedSet = new HashSet<string>(pinned, StringComparer.Ordinal);

        int Fit(string row, string? anchor, IReadOnlyList<string> shown)
        {
            if (!secs.TryGetValue(HomeRows.SectionOf(row), out var hs) || hs.Content == RowSource.Local)
            {
                return -1;
            }

            var source = hs.Content;
            // demandes et nouvelles saisons en tête d'une section à épinglés (« Pour toi ») : jamais déplacées
            int skip = hs.Pins && !hs.Anchored && hs.Source == SectionSource.Ranking ? shown.TakeWhile(pinnedSet.Contains).Count() : 0;
            var lib = shown.Skip(skip).ToList();
            var kind = rowOpts.KindOf(row);
            // titres hors bibliothèque possibles : ceux de sa liste du moment (lue avec ses réglages), sinon ceux de
            // l'exploration ; mêmes filtres que ses titres de la bibliothèque (un titre hors bibliothèque n'est dans aucune
            // bibliothèque) ; nouveautés : sorties depuis son nombre de jours ; seuils TMDb (une liste les applique à la lecture)
            var pool = hs.Source == SectionSource.List ? pools.GetValueOrDefault(hs.Id) : null;
            bool fromList = pool is not null;
            bool ReleasedRecently(Title t) => (t.Released ?? 0) >= now - (hs.NewReleasedDays * Core.Day) && t.Released <= now;
            bool PassesThresholds(Title t) => hs.PassesTmdb(t.Kind == TitleKind.Series, t.Votes, t.Community, t.Released is double rd ? (now - rd) / Core.Day : null, Releases.ConfidentRating);
            bool Fits(Title t)
            {
                if (!Trending.Allows(kind, t.Kind) || (hs.Filtered && !hs.Accepts(t, null)))
                {
                    return false;
                }

                return (hs.Source != SectionSource.New || ReleasedRecently(t)) && (fromList || PassesThresholds(t));
            }
            // goût minimal : un titre hors bibliothèque doit aussi convenir au compte
            double floor = TasteBar(hs.TasteFloor);
            var cand = Enumerable.Range(0, recs.Count).Where(i => !taken.Contains(i) && (fromList ? poolIdx[hs.Id].Contains(i) : i < general.Count)
                && titles.TryGetValue(recs[i].Id, out var t) && Fits(t) && Key(recs[i].Id) >= floor).ToList();

            // clé de classement : celle de la rangée (section ancrée : surtout la ressemblance avec le titre aimé ; liste du
            // moment : la place dans la liste mêlée au goût du compte, comme pour ses titres de la bibliothèque)
            // score commun ramené à 0..1 parmi les titres de la rangée (bibliothèque et candidats) ; tous égaux : flat
            Func<string, double> Normalized(double flat)
            {
                double min = double.PositiveInfinity, max = double.NegativeInfinity;
                foreach (var k in lib.Concat(cand.Select(i => recs[i].Id)).Select(Key))
                {
                    min = Math.Min(min, k);
                    max = Math.Max(max, k);
                }

                double span = max - min;
                return id => span > 0 ? (Key(id) - min) / span : flat;
            }

            Func<string, double> rank = Key;
            if (anchor is not null && vec.TryGetValue(anchor, out var av))
            {
                double Sim(string id) => vec.TryGetValue(id, out var v) ? av.Dot(v) : 0;
                cand = cand.Where(i => Sim(recs[i].Id) >= HomeRows.MinSimilarity).ToList();
                var taste = Normalized(0.0);
                double ws = hs.SimilarityShare, wt = HomeRows.Complement(ws);
                rank = id => (ws * Sim(id)) + (wt * taste(id));
            }
            else if (fromList)
            {
                var taste = Normalized(1.0);
                // même tirage du jour que l'ordre des titres de la bibliothèque (Trending.Order) : une seule liste mêlée
                rank = id => Trending.Daily(((1.0 - hs.TasteShare) * pool!.Score.GetValueOrDefault(id)) + (hs.TasteShare * taste(id)), hs.Rotation, noiseSeed + "|" + hs.List + "|" + id);
            }

            if (cand.Count == 0)
            {
                return -1; // rien pour cette rangée : la bibliothèque seule
            }

            cand = cand.OrderByDescending(i => rank(recs[i].Id)).ThenBy(i => i).ToList();
            // places découverte : les mieux notés (note fiable, votes minimum des pépites), sinon un 9,2 sur 4 votes passe devant tout
            var discovery = Enumerable.Range(0, cand.Count)
                .Where(j => (titles[recs[cand[j]].Id].Votes ?? 0) >= discoveryVotes)
                .OrderByDescending(j => Exploration.ConfidentRating(titles[recs[cand[j]].Id].Community, titles[recs[cand[j]].Id].Votes))
                .ThenBy(j => j);
            int rsize = hs.Size > 0 ? Math.Clamp(hs.Size, 5, 60) : Math.Clamp(cfg.RowSize, 5, 60);
            var (after, kept) = HomeRows.PlaceRow(lib.Select(rank).ToList(), cand.Select(i => rank(recs[i].Id)).ToList(), source, MixOptions.Of(hs), discovery, rsize - skip);
            // mélange : une rangée trop courte (liste du moment, nouveautés d'un mois calme) est complétée à la suite
            var mine = source == RowSource.Seerr
                ? Enumerable.Range(0, Math.Min(cand.Count, rsize - skip)).ToList()
                : Enumerable.Range(0, cand.Count).Where(j => after[j] < lib.Count).Concat(HomeRows.FillTail(after, lib.Count, kept, rsize - skip)).ToList();
            if (mine.Count == 0)
            {
                return -1;
            }

            // composition : demandes en tête, puis bibliothèque et hors bibliothèque dans l'ordre des places
            var layout = Enumerable.Repeat(string.Empty, skip).ToList();
            for (int l = 0; l <= kept; l++)
            {
                foreach (var j in mine.Where(j => after[j] == l))
                {
                    var rec = recs[cand[j]].Rec;
                    layout.Add(rec.MediaType + ":" + rec.TmdbId);
                    taken.Add(cand[j]);
                    placed.Add((rec, row, l));
                }

                if (l < kept)
                {
                    layout.Add(string.Empty);
                }
            }

            layouts[row] = layout;
            return skip + kept;
        }

        var home = HomeRows.Allocate(ctx, vec, key, pinned.Concat(hv.Shaped).ToList(), hv.Ordered, hv.Sc, rowOpts, Fit);
        (hv.View.Rows, hv.View.RowAnchors, hv.View.RowAnchorIds, hv.View.Layouts) = (home.Rows, home.Anchors, home.AnchorIds, layouts);
        return placed;
    }

    /// <summary>
    /// Données d'un calcul à partir des historiques : titres (copies, date d'ajout effective), sagas, votes TMDb (fiches
    /// Seerr en cache, complétées au calcul complet), demandes et listes de suivi Seerr, masquages et avis de Jellyfin
    /// Enhanced. Sans client Seerr (calibrage), rien n'est demandé à Seerr : seul le cache sert. Modifie les historiques.
    /// </summary>
    private async Task<(Dictionary<string, Title> Titles, Dictionary<string, List<string>> Colls, Dictionary<string, string> TmdbOf,
        Dictionary<string, Dictionary<string, double>> Reviews, Dictionary<string, HashSet<string>> HiddenTmdb)> Assemble(LibrarySnapshot lib,
        Dictionary<string, Dictionary<string, Interaction>> hist, IReadOnlyList<User> users, SeerrSnapshot seerr, SeerrClient? cl, bool full,
        Configuration.PluginConfiguration cfg, CancellationToken ct)
    {
        // titres : copies de la bibliothèque (date d'ajout effective = min(ajout, premier contact connu))
        var titles = lib.Titles.ToDictionary(kv => kv.Key, kv => kv.Value.Copy(), StringComparer.Ordinal);
        foreach (var h in hist.Values)
        {
            foreach (var (tid, x) in h)
            {
                if (x.Start != 0 && titles.TryGetValue(tid, out var t) && (t.Added is null || x.Start < t.Added))
                {
                    t.Added = x.Start;
                }
            }
        }

        var colls = lib.Collections.ToDictionary(kv => kv.Key, kv => kv.Value.ToList(), StringComparer.Ordinal);
        var tmdbOf = lib.ByTmdb.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.Ordinal);

        // confiance dans les notes : nombre de votes TMDb, lu dans les fiches Seerr en cache ; au calcul complet, on
        // complète au plus 150 fiches manquantes (le cache se remplit en quelques nuits, sans charger Seerr)
        if (cfg.UseSeerrVotes)
        {
            var keys = new List<(Title T, string Type, int Tmdb)>();
            foreach (var (id, t) in titles)
            {
                if (!t.External && tmdbOf.TryGetValue(id, out var tk) && Exploration.TryTmdbKey(tk, out var type, out var tid))
                {
                    keys.Add((t, type, tid));
                }
            }

            // au plus 150 fiches manquantes par calcul complet, demandées en parallèle
            if (full && seerr.Ok && cl is not null)
            {
                await Task.WhenAll(keys.Where(k => _seerr.CachedDetails(k.Type, k.Tmdb)?.VoteCount is null).Take(150)
                    .Select(k => _seerr.DetailsAsync(cl, k.Type, k.Tmdb, ct, requireVotes: true))).ConfigureAwait(false);
                _seerr.SaveCache();
            }

            foreach (var (t, type, tmdb) in keys)
            {
                if (_seerr.CachedDetails(type, tmdb)?.VoteCount is int v)
                {
                    t.Votes = v;
                }
            }
        }

        // demandes Seerr → signal (titre voulu) ; titres demandés absents → titres externes (profil seulement)
        if (seerr.Ok)
        {
            // fiches des titres demandés hors bibliothèque : chargées en parallèle d'abord (ensuite lues dans le cache) ;
            // sans client (calibrage) : le cache seul
            await Task.WhenAll(cl is null ? Array.Empty<Task>() : seerr.RequestsByUser.Where(kv => hist.ContainsKey(kv.Key)).SelectMany(kv => kv.Value)
                .Where(r => r.RequestStatus != 3 && !lib.ByTmdb.ContainsKey(r.MediaType + ":" + r.TmdbId))
                .DistinctBy(r => r.MediaType + ":" + r.TmdbId)
                .Select(r => (Task)_seerr.DetailsAsync(cl, r.MediaType, r.TmdbId, ct)).ToArray()).ConfigureAwait(false);

            foreach (var (jf, reqs) in seerr.RequestsByUser)
            {
                if (!hist.TryGetValue(jf, out var h))
                {
                    continue;
                }

                foreach (var r in reqs.Where(r => r.RequestStatus != 3)) // refusées ignorées
                {
                    var key = r.MediaType + ":" + r.TmdbId;
                    string? id = lib.ByTmdb.TryGetValue(key, out var lid) ? lid : null;
                    if (id is null)
                    {
                        var d = cl is null ? _seerr.CachedDetails(r.MediaType, r.TmdbId) : await _seerr.DetailsAsync(cl, r.MediaType, r.TmdbId, ct).ConfigureAwait(false);
                        if (d is null || d.Adult)
                        {
                            continue;
                        }

                        id = "tmdb:" + key;
                        if (!titles.ContainsKey(id))
                        {
                            titles[id] = ExternalTitle(d, id, colls);
                        }
                    }

                    if (!h.TryGetValue(id, out var x))
                    {
                        h[id] = x = new Interaction { Title = id };
                    }

                    x.Requested = x.Requested == 0 ? Unix(r.CreatedAt) : Math.Min(x.Requested, Unix(r.CreatedAt));
                }
            }

            // liste de suivi Seerr : intention plus faible qu'une demande, même traitement (titres de la bibliothèque,
            // ou titres externes déjà connus — on n'interroge pas Seerr pour chaque titre suivi)
            if (cfg.UseSeerrWatchlist)
            {
                foreach (var (jf, list) in seerr.WatchlistByUser)
                {
                    if (!hist.TryGetValue(jf, out var h))
                    {
                        continue;
                    }

                    foreach (var w in list)
                    {
                        var key = w.MediaType + ":" + w.TmdbId;
                        string? id = lib.ByTmdb.TryGetValue(key, out var lid) ? lid : titles.ContainsKey("tmdb:" + key) ? "tmdb:" + key : null;
                        if (id is null)
                        {
                            var d = _seerr.CachedDetails(w.MediaType, w.TmdbId);
                            if (d is null || d.Adult)
                            {
                                continue;
                            }

                            id = "tmdb:" + key;
                            titles[id] = ExternalTitle(d, id, colls);
                        }

                        if (!h.TryGetValue(id, out var x))
                        {
                            h[id] = x = new Interaction { Title = id };
                        }

                        double at = Unix(w.CreatedAt);
                        x.Watchlisted = x.Watchlisted == 0 ? at : Math.Min(x.Watchlisted, at);
                    }
                }
            }
        }

        // un « J'aime » de Jellyfin sur un titre de la liste de suivi pas encore vu n'est pas un avis : c'est la liste de
        // suivi elle-même (que Seerr ou Jellyfin Enhanced reportent dans Jellyfin) ; l'intention compte déjà comme telle.
        // Vu et toujours aimé : un avis. Un avis noté (ci-dessous) reste un avis.
        foreach (var h in hist.Values)
        {
            foreach (var x in h.Values)
            {
                if (Core.LikeIsWatchlistIntent(x, titles.TryGetValue(x.Title, out var wt) ? wt.Kind : null))
                {
                    x.Rating = null;
                }
            }
        }

        // Jellyfin Enhanced : « pas intéressé » (masqué partout) et avis notés — ce que le compte a dit explicitement
        var hiddenTmdb = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var reviews = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        if (cfg.UseJellyfinEnhanced)
        {
            var fb = _je.ReadAll(users.Select(u => u.Id));
            Status.JellyfinEnhanced = _je.State;
            foreach (var (jf, f) in fb)
            {
                if (!hist.TryGetValue(jf, out var h))
                {
                    continue;
                }

                hiddenTmdb[jf] = f.HiddenTmdb;
                Interaction Get(string id) => h.TryGetValue(id, out var x) ? x : h[id] = new Interaction { Title = id };
                foreach (var id in f.HiddenItems.Where(titles.ContainsKey)
                             .Concat(f.HiddenTmdb.Select(k => lib.ByTmdb.GetValueOrDefault(k)).OfType<string>()).Distinct())
                {
                    Get(id).Hidden = true;
                }

                foreach (var (k, stars) in f.Ratings)
                {
                    var id = lib.ByTmdb.TryGetValue(k, out var lid) ? lid : titles.ContainsKey("tmdb:" + k) ? "tmdb:" + k : null;
                    if (id is not null)
                    {
                        Get(id).Rating = HistoryMath.ReviewRating(stars); // un avis prime sur la note ou le pouce Jellyfin
                        if (!reviews.TryGetValue(id, out var by))
                        {
                            reviews[id] = by = new Dictionary<string, double>(StringComparer.Ordinal);
                        }

                        by[jf] = stars;                                    // avis du foyer, pour les autres comptes
                    }
                }
            }
        }
        else
        {
            Status.JellyfinEnhanced = "désactivé";
        }

        return (titles, colls, tmdbOf, reviews, hiddenTmdb);
    }

    /// <summary>
    /// Jeu de données pour le calibrage : les mêmes données que le calcul (comptes ignorés exclus, historiques complets,
    /// demandes et listes de suivi Seerr, votes TMDb, masquages et avis de Jellyfin Enhanced), sans aucun appel à Seerr :
    /// ce qui vient de Seerr est lu dans le dernier relevé et dans le cache des fiches.
    /// </summary>
    public async Task<Dataset> BuildCalibrationDatasetAsync(CancellationToken ct = default)
    {
        var cfg = Plugin.Instance!.Configuration;
        var lib = _index.Get();
        var pr = PlaybackReporting(true);
        var users = _users.GetUsers().Where(u => !Excluded(u.Id.ToString("N"))).ToList();
        var hist = new Dictionary<string, Dictionary<string, Interaction>>(StringComparer.Ordinal);
        var rows = _userData.ReadAll();
        foreach (var u in users)
        {
            hist[u.Id.ToString("N")] = _history.Build(u.Id, rows.GetValueOrDefault(u.Id), lib, pr?.First, pr?.Last).ToDictionary(kv => kv.Key, kv => kv.Value.Copy(), StringComparer.Ordinal);
        }

        var seerr = _seerr.Configured ? _seerr.Last : new SeerrSnapshot { Status = "désactivé ou non configuré" };
        var (titles, colls, tmdbOf, reviews, _) = await Assemble(lib, hist, users, seerr, null, false, cfg, ct).ConfigureAwait(false);
        var ds = new Dataset
        {
            Titles = titles,
            Users = hist,
            Collections = colls,
            Reviews = reviews,
            Now = Unix(DateTime.UtcNow),
            LocalHour = LocalHourFunc(cfg),
            HomeOrigins = HomeOriginsOf(users, cfg),
        };
        ApplySagas(ds, lib, tmdbOf);
        return ds;
    }

    /// <summary>
    /// Raison propre aux titres d'une section selon sa source (texte français, clé de traduction) : liste du moment,
    /// nouveautés ; null pour une autre source (la raison vient alors du titre aimé le plus proche).
    /// </summary>
    private static string? RowReason(HomeSection hs) => hs.Source switch
    {
        SectionSource.List => hs.List switch
        {
            HomeRows.Tendances => hs.Window == TrendWindow.Day ? "En tendance aujourd'hui" : "En tendance cette semaine",
            HomeRows.Populaires => "Parmi les plus populaires de tous les temps",
            HomeRows.Meilleurs => "Parmi les mieux notés de tous les temps",
            HomeRows.Sorties => "Sortie récente",
            _ => "Bientôt à l'affiche",
        },
        SectionSource.New => "Arrivé récemment",
        _ => null,
    };

    /// <summary>
    /// Nouvelles sorties : les N premières de la liste par sorte (films, séries) parmi celles sorties dans le pays du compte
    /// (« titres lus par sorte ») ; les autres listes passent telles quelles.
    /// </summary>
    private static IEnumerable<string> CapPerKind(HomeSection hs, IEnumerable<string> ids, IReadOnlyDictionary<string, Title> titles)
    {
        if (hs.List != HomeRows.Sorties)
        {
            return ids;
        }

        int n = hs.ListCount, movies = 0, series = 0;
        return ids.Where(id => titles.TryGetValue(id, out var t) && (t.Kind == TitleKind.Movie ? movies++ < n : series++ < n)).ToList();
    }

    /// <summary>Titres hors bibliothèque d'une section de liste TMDb pour un compte : titres (dans l'ordre de la liste), intensité, réglages.</summary>
    private sealed record ListPool(List<(string Id, ExternalRec Rec)> Items, Dictionary<string, double> Score, HomeSection Section);

    /// <summary>
    /// Titres hors bibliothèque des listes TMDb proposables à un compte, pour les sections actives affichées qui en reçoivent
    /// (une réserve par section, sa liste lue avec ses réglages) : pas vus, pas déjà demandés ni masqués, pas arrivés
    /// entre-temps, autorisés par son contrôle parental et les filtres des listes. Mode étendu seulement (cartes et bouton
    /// Demander).
    /// </summary>
    private Dictionary<string, ListPool> ListPools(User u, RegionGuess region, Dictionary<string, Interaction> h, HashSet<string>? hidden, Dictionary<string, TmdbList> lists,
        RowOptions rowOpts, IReadOnlyDictionary<string, HomeSection> secs, Dictionary<string, Title> titles, LibrarySnapshot lib, SeerrSnapshot seerr,
        Configuration.PluginConfiguration cfg, ListOptions lo, Func<string, bool> nextPart)
    {
        var res = new Dictionary<string, ListPool>(StringComparer.Ordinal);
        if (!ExtendedFor(u.Id.ToString("N"), cfg))
        {
            return res;
        }

        double now = Unix(DateTime.UtcNow);
        var policy = PolicyOf(u);
        var country = cfg.ClassificationCountry();
        var wished = seerr.Wished(u.Id.ToString("N"));
        int minRuntime = Math.Clamp(cfg.ExtendedMinRuntime, 0, 600);   // courts métrages écartés, comme pour l'exploration
        foreach (var (id, tl) in lists)
        {
            // section coupée (lue pour un usage), affichée nulle part, en bibliothèque seule, ou sans titre hors bibliothèque
            if (rowOpts.Section(id) is null || !secs.TryGetValue(id, out var hs) || hs.Content == RowSource.Local || !RowShown(rowOpts, id) || tl.External.Count == 0)
            {
                continue;
            }

            int size = hs.Size > 0 ? Math.Clamp(hs.Size, 5, 60) : Math.Clamp(cfg.RowSize, 5, 60);
            string reason = RowReason(hs) ?? string.Empty;
            var items = new List<(string, ExternalRec)>();
            var noBecause = new Dictionary<string, string>();
            foreach (var x in CapPerKind(hs, tl.External.Where(e => tl.NewIn(e, region, now, hs.ReleasedDays)), titles))
            {
                var k = x[5..];
                var d = Exploration.TryTmdbKey(k, out var type, out var tid) ? _seerr.CachedDetails(type, tid) : null;
                if (d is null || !titles.TryGetValue(x, out var t) || Known(h, x, cfg.ProposeMarked) || lib.ByTmdb.ContainsKey(k) || seerr.Requested.Contains(k) || wished.Contains(k)
                    || hidden?.Contains(k) == true || d.MediaStatus is 2 or 3 or 4 or 5 or 6 || !ListPolicy.Allows(t, lo) || !ParentalAllowed(policy, d, country)
                    || (minRuntime > 0 && d.Runtime is int rt && rt < minRuntime) || Exploration.IsReEdit(d.KeywordRefs.Select(kw => kw.Name)) || !nextPart(x))
                {
                    continue;
                }

                if (ToExternalRec(x, titles, noBecause, new Dictionary<string, string> { [x] = reason }) is { } rec)
                {
                    rec.Source = ExternalRec.ListSource;
                    items.Add((x, rec));
                }

                // réservoir du tirage du jour : plus large quand la liste se renouvelle
                if (items.Count >= size * (2 + (int)Math.Ceiling(4 * hs.Rotation)))
                {
                    break;
                }
            }

            res[id] = new ListPool(items, tl.Score, hs);
        }

        return res;
    }

    /// <summary>À venir : titres lus au plus, par sorte, avant de garder les plus attendus.</summary>
    private const int UpcomingMaxRead = 100;

    /// <summary>
    /// Une liste TMDb du moment pour une rangée : ses titres (identifiant de la bibliothèque, sinon « tmdb:sorte:id »),
    /// leur intensité 0..1 (<see cref="Trending.Scores"/>) et ceux qui manquent à la bibliothèque, fiche chargée, du plus
    /// fort au plus faible.
    /// </summary>
    private sealed record TmdbList(List<string> Ids, Dictionary<string, double> Score, List<string> External)
    {
        /// <summary>
        /// Nouvelles sorties : dates de sortie de chaque titre (par pays pour les films, date principale sinon) ; null pour les
        /// autres listes, où tout titre convient.
        /// </summary>
        public Dictionary<string, (IReadOnlyDictionary<string, string>? Local, string? Primary)>? Released { get; init; }

        /// <summary>Le titre a sa place pour un compte de ce pays : toujours, sauf dans les nouvelles sorties (sorti là-bas depuis peu).</summary>
        public bool NewIn(string id, RegionGuess region, double now, int days)
            => Released is null || (Released.TryGetValue(id, out var r) && Releases.IsNew(Releases.For(region, r.Local, r.Primary), now, days));
    }

    /// <summary>
    /// Nouvelles sorties : jours lus avant la fenêtre (date principale TMDb), car un film sort souvent dans un pays
    /// des mois après sa première sortie dans le monde (festival, pays d'origine).
    /// </summary>
    private const int ReleasesLeadDays = 180;

    /// <summary>Filtres TMDb de la rangée des nouvelles sorties (dates, votes, note), lus par Seerr.</summary>
    private static string ReleasesQuery(string type, int days, DateTime today)
    {
        string D(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var from = today.AddDays(-(Math.Clamp(days, 1, 365) + (type == "movie" ? ReleasesLeadDays : 0)));
        var q = type == "movie"
            ? "primaryReleaseDateGte=" + D(from) + "&primaryReleaseDateLte=" + D(today)
            : "firstAirDateGte=" + D(from) + "&firstAirDateLte=" + D(today);
        // votes et note filtrés ensuite, selon l'âge et en note fiable (TMDb les filtrerait bruts)
        return q + "&sortBy=popularity.desc";
    }

    /// <summary>
    /// Listes TMDb via Seerr (cache 6 h, partagé), une par section de liste du moment active ou lue par un usage, avec ses
    /// réglages (période, titres lus, seuils) ; films et séries lus séparément, chacun dans l'ordre de TMDb. Deux sections
    /// aux mêmes réglages de lecture partagent la même lecture. Les fiches des titres hors bibliothèque ne sont chargées que
    /// si la section en reçoit (mode étendu). Renvoie aussi les tendances qui entrent dans la popularité
    /// (<c>Dataset.Trending</c>) : celles de la première section de tendances, sinon celles de la semaine aux réglages par défaut.
    /// </summary>
    /// <summary>
    /// Références des époques d'une sorte (correction de l'époque des listes « de tous les temps ») : pour chaque tranche de
    /// dates de sortie, la médiane des votes de ses titres les plus votés (une page de la découverte, en cache 6 heures).
    /// </summary>
    private async Task<List<Eras.Reference>> EraReferences(SeerrClient cl, string list, string type, CancellationToken ct)
    {
        var res = new List<Eras.Reference>();
        foreach (var w in Eras.Windows)
        {
            var page = await _seerr.ListAsync(cl, list, "sortBy=vote_count.desc&" + EraRange(type, w), type, 1, ct).ConfigureAwait(false);
            res.Add(new Eras.Reference(Eras.MidYear(w, DateTime.UtcNow.Year), Eras.ReferenceOf(page.Where(r => r.MediaType == type && !r.Adult).Select(r => r.VoteCount))));
        }

        return res;
    }

    // tranche de dates de sortie d'une époque, pour la découverte (films : sortie ; séries : première diffusion)
    private static string EraRange(string type, (int From, int To) w)
    {
        var (gte, lte) = type == "movie" ? ("primaryReleaseDateGte", "primaryReleaseDateLte") : ("firstAirDateGte", "firstAirDateLte");
        return FormattableString.Invariant($"{gte}={w.From}-01-01&{lte}={w.To}-12-31");
    }

    // année d'une date aaaa-mm-jj (null : illisible)
    private static int? YearOf(string? date)
        => date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var y) && y > 1800 ? y : null;

    /// <summary>
    /// Langues des pays des comptes (ISO 639-1, les trois plus partagées) : lues en plus pour les nouvelles sorties, dont la
    /// liste générale (triée par popularité mondiale) rate le cinéma de chaque pays (relevé du 6 décembre 2026 : aucun des
    /// films français du box-office de la semaine). Aucune en mode international.
    /// </summary>
    private List<string> LocalLanguages(IEnumerable<Jellyfin.Database.Implementations.Entities.User> users, Configuration.PluginConfiguration cfg)
        => HomeOriginsOf(users, cfg).Values.SelectMany(o => o.Where(x => x.StartsWith("l:", StringComparison.Ordinal)).Select(x => x[2..]).Distinct(StringComparer.Ordinal))
            .Where(l => l.Length == 2).GroupBy(l => l, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key).Take(3).ToList();

    private async Task<(Dictionary<string, TmdbList> Lists, Dictionary<string, double> Trend)> TmdbListsAsync(SeerrClient cl, LibrarySnapshot lib, Dictionary<string, Title> titles,
        Dictionary<string, List<string>> colls, Configuration.PluginConfiguration cfg, IReadOnlyList<string> localLanguages, CancellationToken ct)
    {
        var res = new Dictionary<string, TmdbList>(StringComparer.Ordinal);
        var memo = new Dictionary<string, (TmdbList List, int Raw)>(StringComparer.Ordinal);
        int read = 0, inLib = 0;
        var counts = new Dictionary<string, int[]>(StringComparer.Ordinal);
        var sections = cfg.Sections();
        // section coupée : sa liste n'est pas lue, sauf celle qu'un usage lit (même coupée sur l'accueil)
        var feeds = FeedSections(cfg).SelectMany(f => FeedTargets(cfg, f)).Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var wanted = sections.Where(x => x.Source == SectionSource.List && (x.Enabled || feeds.Contains(x.Id))).ToList();
        // tendances dans la popularité (Dataset.Trending) : la première section de tendances, lue même coupée
        var trendSource = cfg.Engine.TrendingShare > 0
            ? sections.FirstOrDefault(x => x.Source == SectionSource.List && x.List == HomeRows.Tendances) ?? HomeSection.Preset(HomeRows.Tendances).Sanitized()
            : null;
        if (trendSource is not null && !wanted.Any(x => x.Id == trendSource.Id))
        {
            wanted.Add(trendSource);
        }

        TmdbList? trendList = null;
        foreach (var hs in wanted)
        {
            // une section réelle (pas la lecture par défaut des tendances pour la popularité)
            bool real = sections.Contains(hs);
            var (tl, raw) = await ReadList(hs, real && cfg.ExtendedEnabled && hs.Content != RowSource.Local).ConfigureAwait(false);
            if (real)
            {
                res[hs.Id] = tl;
                counts[hs.Id] = new[] { raw, tl.Ids.Count, tl.Ids.Count(id => !id.StartsWith("tmdb:", StringComparison.Ordinal)), tl.External.Count };
            }

            if (ReferenceEquals(hs, trendSource))
            {
                trendList = tl;
            }
        }

        async Task<(TmdbList, int)> ReadList(HomeSection hs, bool external)
        {
            // à venir : pas encore sortis, donc ni votes ni note (relevé : 0 vote pour tous) ; l'attente (popularité) et le goût font le tri
            bool upcoming = hs.List == HomeRows.AVenir, releases = hs.List == HomeRows.Sorties;
            var th = hs.Copy();
            if (upcoming)
            {
                (th.MinVotesMovies, th.MinVotesSeries, th.MinTmdbRating) = (0, 0, 0);
            }

            string key = string.Join('|', hs.List, hs.Window, hs.ListCount, hs.Rotation.ToString("R", CultureInfo.InvariantCulture), releases ? hs.ReleasedDays : 0,
                th.MinPopularity.ToString("R", CultureInfo.InvariantCulture), th.MinVotesMovies, th.MinVotesSeries, th.MinTmdbRating.ToString("R", CultureInfo.InvariantCulture),
                th.LibraryThresholds, external, hs.SeriesSeasonDays, hs.EraCorrection.ToString("R", CultureInfo.InvariantCulture), releases ? string.Join(',', localLanguages) : string.Empty, hs.Ranking, hs.QualityShare.ToString("R", CultureInfo.InvariantCulture), hs.KeepShare.ToString("R", CultureInfo.InvariantCulture));
            if (memo.TryGetValue(key, out var done))
            {
                return done;
            }

            int count = hs.ListCount, raw = 0;
            var perKind = new List<IReadOnlyList<string>>();
            var dates = new Dictionary<string, string?>(StringComparer.Ordinal);   // nouvelles sorties : date principale par clé TMDb
            foreach (var type in new[] { "movie", "tv" })
            {
                var (list, query) = hs.List switch
                {
                    HomeRows.Tendances => ("trending", "mediaType=" + type + "&timeWindow=" + (hs.Window == TrendWindow.Day ? "day" : "week")),
                    // les plus populaires de tous les temps : les plus votés sur TMDb (la popularité du moment doublait les tendances)
                    HomeRows.Populaires => (type == "movie" ? "movies" : "tv", "sortBy=vote_count.desc"),
                    // les mieux notés de tous les temps : triés par note, avec le minimum de votes de la section envoyé à TMDb
                    // (sinon la note de titres à trois votes) ; 50 au moins, même réglé à 0
                    HomeRows.Meilleurs => (type == "movie" ? "movies" : "tv", "sortBy=vote_average.desc&voteCountGte="
                        + Math.Max(50, type == "movie" ? th.MinVotesMovies : th.MinVotesSeries).ToString(CultureInfo.InvariantCulture)),
                    HomeRows.Sorties => (type == "movie" ? "movies" : "tv", ReleasesQuery(type, hs.ReleasedDays, DateTime.UtcNow.Date)),
                    _ => (type == "movie" ? "movies/upcoming" : "tv/upcoming", string.Empty),
                };
                // à venir : la liste de TMDb n'est pas triée par intérêt ; on en lit trois fois plus et on garde les plus
                // attendues (popularité TMDb). Tendances et populaires sont déjà dans l'ordre de TMDb.
                // nouvelles sorties : une partie des films lus n'est pas encore sortie dans le pays du compte, on en lit plus
                // renouvellement du jour : un réservoir plus large où tirer (jusqu'à 3 fois plus à 1)
                int want = upcoming || releases ? Math.Min(3 * count, UpcomingMaxRead) : (int)Math.Round(count * (1 + (2 * hs.Rotation)));
                // seulement les titres qui comptent (popularité, votes selon l'âge et la sorte, note fiable) ; les écartés ne
                // prennent pas de place : on lit au plus deux fois plus de pages pour garder le nombre voulu. Les titres de la
                // bibliothèque passent, sauf si les seuils valent aussi pour eux (nouvelles sorties : c'est ce qui fait la rangée)
                double nowUnix = Unix(DateTime.UtcNow);
                // correction de l'époque (réglage de la section, listes « de tous les temps ») : votes rapportés à ceux des
                // titres de la même époque, références lues sur TMDb (une page par tranche, en cache)
                bool era = hs.EraCorrection > 0 && hs.List is HomeRows.Populaires or HomeRows.Meilleurs;
                var refs = era ? await EraReferences(cl, list, type, ct).ConfigureAwait(false) : new List<Eras.Reference>();
                double FactorOf(SeerrResult r) => Eras.Factor(refs, YearOf(r.Date), hs.EraCorrection);
                int VotesOf(SeerrResult r) => era ? Eras.Adjusted(r.VoteCount, FactorOf(r)) : r.VoteCount;
                bool Counts(SeerrResult r) => (!th.LibraryThresholds && lib.ByTmdb.ContainsKey(r.MediaType + ":" + r.TmdbId))
                    || (r.Popularity >= th.MinPopularity && th.PassesTmdb(r.MediaType == "tv", VotesOf(r), r.Vote, Releases.AgeDays(r.Date, nowUnix), Releases.ConfidentRating));
                // une lecture : les titres qui comptent, jusqu'à `need`, en lisant au plus deux fois plus de pages
                async Task<List<SeerrResult>> Read(string q, int need, string? original = null)
                {
                    var res = new List<SeerrResult>();
                    for (int p = 1; p <= 2 * ((need + 19) / 20) && res.Count < need; p++)
                    {
                        var items = await _seerr.ListAsync(cl, list, q, type, p, ct, original).ConfigureAwait(false);
                        if (items.Count == 0)
                        {
                            break;
                        }

                        raw += items.Count;
                        res.AddRange(items.Where(r => r.MediaType == type && !r.Adult && Counts(r)));
                    }

                    return res;
                }

                List<SeerrResult> found;
                if (era && hs.List == HomeRows.Meilleurs)
                {
                    // les mieux notés, époque par époque : le minimum de votes de chacune abaissé de son facteur, puis toutes
                    // ensemble par note
                    int min = type == "movie" ? th.MinVotesMovies : th.MinVotesSeries;
                    found = new List<SeerrResult>();
                    foreach (var w in Eras.Windows)
                    {
                        double f = Eras.Factor(refs, (int)Math.Round(Eras.MidYear(w, DateTime.UtcNow.Year)), hs.EraCorrection);
                        found.AddRange(await Read("sortBy=vote_average.desc&voteCountGte=" + Math.Max(50, (int)Math.Round(min * f)).ToString(CultureInfo.InvariantCulture)
                            + "&" + EraRange(type, w), (want + 2) / 3).ConfigureAwait(false));
                    }

                    found = found.DistinctBy(r => r.TmdbId).OrderByDescending(r => r.Vote).ThenByDescending(VotesOf).ToList();
                }
                else
                {
                    found = await Read(query, want).ConfigureAwait(false);
                    if (era)
                    {
                        // les plus populaires : la liste générale et les plus votés de chaque époque, par votes corrigés
                        foreach (var w in Eras.Windows)
                        {
                            found.AddRange(await Read(query + "&" + EraRange(type, w), 40).ConfigureAwait(false));
                        }

                        found = found.DistinctBy(r => r.TmdbId).OrderByDescending(VotesOf).ThenByDescending(r => r.VoteCount).Take(want).ToList();
                    }
                }
                // lectures en plus, fusionnées à raison d'un titre de chacune pour deux de la liste générale (fusion équilibrée
                // de l'exploration) : les plus populaires de tous les temps, l'animation et le familial (même tri ; relevé du
                // 6 décembre 2026 : ni La Reine des neiges, ni Le Roi lion, ni Toy Story parmi les 40 plus votés) ; les
                // nouvelles sorties, celles dans la langue des pays des comptes (le cinéma de chaque pays)
                var extra = new List<(string Name, List<SeerrResult> Items)>();
                if (hs.List == HomeRows.Populaires)
                {
                    extra.Add(("family", await Read(query + "&genre=" + (type == "movie" ? "16|10751" : "16|10762|10751"), (want + 1) / 2).ConfigureAwait(false)));
                }
                else if (releases)
                {
                    foreach (var l in localLanguages)
                    {
                        extra.Add(("l:" + l, await Read(query, (want + 1) / 2, l).ConfigureAwait(false)));
                    }
                }

                if (extra.Count > 0)
                {
                    static string K(SeerrResult r) => r.MediaType + ":" + r.TmdbId;
                    var byKey = found.Concat(extra.SelectMany(e => e.Items)).GroupBy(K).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                    found = Exploration.Merge(new[] { new Exploration.Source("all", found.Select(K).ToList(), 2) }
                        .Concat(extra.Select(e => new Exploration.Source(e.Name, e.Items.Select(K).ToList(), 1))).ToList(), want + (extra.Count * want / 2))
                        .Select(m => byKey[m.Key]).ToList();
                }

                // séries sans saison récente (réglage de la section) : elles reculent, sans être retirées ; début de la saison
                // en cours lu dans la fiche (en cache) ; fiche illisible : pas de recul
                if (type == "tv" && hs.SeriesSeasonDays > 0 && found.Count > 0)
                {
                    var seasons = await Task.WhenAll(found.Select(r => _seerr.DetailsAsync(cl, "tv", r.TmdbId, ct))).ConfigureAwait(false);
                    var stale = found.Where((r, i) => seasons[i] is { } d && !Releases.SeasonFresh(d.SeasonStart, nowUnix, hs.SeriesSeasonDays))
                        .Select(r => r.TmdbId).ToHashSet();
                    found = Releases.Demote(found, r => stale.Contains(r.TmdbId));
                }

                // rangs relatifs (réglage de la section) : public et note mêlés, la meilleure part gardée ; à venir n'a ni note
                // ni votes : la popularité seule (l'attente) le classe dans les deux cas
                var ranked = upcoming ? found.Select((r, i) => (r, i)).OrderByDescending(x => x.r.Popularity).ThenBy(x => x.i).Select(x => x.r)
                    : hs.Ranking == ListRanking.Blend
                        ? ListRank.Order(found.Select(r => new ListRank.Item(r.Popularity, r.Vote, r.VoteCount)).ToList(), hs.QualityShare, hs.KeepShare, Releases.ConfidentRating).Select(i => found[i])
                        : found;
                int keep = releases ? want : upcoming ? count : want;
                if (releases)
                {
                    foreach (var f in found)
                    {
                        dates.TryAdd(f.MediaType + ":" + f.TmdbId, f.Date);
                    }
                }

                // nouvelles sorties : tout ce qui a été lu reste, le tri par pays (NewIn) ne vient qu'ensuite, compte par compte
                perKind.Add(ranked.Select(r => r.MediaType + ":" + r.TmdbId).Distinct(StringComparer.Ordinal).Take(keep)
                    .Select(k => lib.ByTmdb.TryGetValue(k, out var lid) ? lid : "tmdb:" + k).ToList());
            }

            var score = Trending.Scores(perKind.ToArray());
            var ids = score.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key).ToList();
            read += ids.Count;
            inLib += ids.Count(id => !id.StartsWith("tmdb:", StringComparison.Ordinal));

            // titres hors bibliothèque : fiches (en cache) seulement si la section en reçoit
            var externalIds = new List<string>();
            if (external)
            {
                var ext = ids.Where(id => id.StartsWith("tmdb:", StringComparison.Ordinal)).ToList();
                var details = await Task.WhenAll(ext.Select(id =>
                {
                    return Exploration.TryTmdbKey(id, out var type, out var tid)
                        ? _seerr.DetailsAsync(cl, type, tid, ct)
                        : Task.FromResult<SeerrDetails?>(null);
                })).ConfigureAwait(false);
                for (int i = 0; i < ext.Count; i++)
                {
                    if (details[i] is { } d)
                    {
                        if (!titles.ContainsKey(ext[i]))
                        {
                            titles[ext[i]] = ExternalTitle(d, ext[i], colls);
                        }

                        externalIds.Add(ext[i]);
                    }
                }
            }

            var tl = new TmdbList(ids, score, externalIds) { Released = releases ? await ReleaseDates(cl, ids, lib, dates, ct).ConfigureAwait(false) : null };
            memo[key] = (tl, raw);
            return (tl, raw);
        }

        _seerr.SaveCache();
        Status.TmdbLists = Texts.Pack("{0} titres lus (tendances, populaires, nouvelles sorties, à venir), {1} dans la bibliothèque", read, inLib);
        Status.TmdbListCounts = counts;
        return (res, trendList?.Score ?? new Dictionary<string, double>(StringComparer.Ordinal));
    }

    /// <summary>
    /// Dates de sortie des titres de la rangée des nouvelles sorties : par pays pour les films (fiche TMDb, en cache, lue
    /// aussi pour ceux de la bibliothèque), date principale sinon (séries, fiche illisible).
    /// </summary>
    private async Task<Dictionary<string, (IReadOnlyDictionary<string, string>? Local, string? Primary)>> ReleaseDates(SeerrClient cl, List<string> ids,
        LibrarySnapshot lib, Dictionary<string, string?> dates, CancellationToken ct)
    {
        var keyOf = lib.ByTmdb.ToLookup(kv => kv.Value, kv => kv.Key, StringComparer.Ordinal);
        var keys = ids.Select(id => (Id: id, Key: id.StartsWith("tmdb:", StringComparison.Ordinal) ? id[5..] : keyOf[id].FirstOrDefault(dates.ContainsKey)))
            .Where(x => x.Key is not null).ToList();
        var details = await Task.WhenAll(keys.Select(x => Exploration.TryTmdbKey(x.Key!, out var type, out var tid) && type == "movie"
            ? _seerr.DetailsAsync(cl, type, tid, ct, requireLocalReleases: true)
            : Task.FromResult<SeerrDetails?>(null))).ConfigureAwait(false);
        var res = new Dictionary<string, (IReadOnlyDictionary<string, string>? Local, string? Primary)>(StringComparer.Ordinal);
        for (int i = 0; i < keys.Count; i++)
        {
            res[keys[i].Id] = (details[i]?.LocalReleases, dates.GetValueOrDefault(keys[i].Key!) ?? details[i]?.ReleaseDate);
        }

        return res;
    }

    /// <summary>
    /// Accord TMDb des titres de la bibliothèque pour chaque compte (<see cref="TmdbSignal"/>) : recommandations et
    /// similaires TMDb de ses titres les plus aimés, lus via Seerr (cache de 3 jours partagé avec le mode étendu, au
    /// rythme borné de Seerr), ramenés aux titres de la bibliothèque. Seerr injoignable : listes vides, rien ne change.
    /// </summary>
    private async Task<Dictionary<string, Dictionary<string, double>>> LibraryAgreement(IReadOnlyList<User> targets, Context ctx,
        LibrarySnapshot lib, Dictionary<string, string> tmdbOf, SeerrClient cl, Configuration.PluginConfiguration cfg, CancellationToken ct)
    {
        int pages = Math.Clamp(cfg.ExtendedPages, 1, 10);
        int n = Math.Clamp(cfg.TmdbLibraryAnchors, 1, 200);
        var anchorsOf = new Dictionary<string, List<(double W, string Key)>>(StringComparer.Ordinal);
        foreach (var u in targets)
        {
            var key = u.Id.ToString("N");
            var sig = ctx.Sig.GetValueOrDefault(key);
            if (sig is null)
            {
                continue;
            }

            anchorsOf[key] = sig.Where(e => e.Value > 0 && ctx.Ds.Titles.TryGetValue(e.Key, out var t) && !t.External && tmdbOf.ContainsKey(e.Key))
                .OrderByDescending(e => e.Value).ThenBy(e => e.Key, StringComparer.Ordinal).Take(n)
                .Select(e => (e.Value, tmdbOf[e.Key])).ToList();
        }

        var keys = anchorsOf.Values.SelectMany(l => l.Select(a => a.Key)).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var fetched = await Task.WhenAll(keys.Select(k =>
        {
            return Related(cl, k, pages, ct);
        })).ConfigureAwait(false);
        _seerr.SaveCache();

        // listes ramenées aux titres de la bibliothèque, dans l'ordre TMDb (recommandations puis similaires), sans doublon
        var lists = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        for (int i = 0; i < keys.Count; i++)
        {
            lists[keys[i]] = fetched[i].Select(r => lib.ByTmdb.GetValueOrDefault(r.MediaType + ":" + r.TmdbId)).OfType<string>()
                .Distinct(StringComparer.Ordinal).ToList();
        }

        var damp = TmdbSignal.Damping(lists.Values);
        var res = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        foreach (var (key, anchors) in anchorsOf)
        {
            res[key] = TmdbSignal.Agreement(anchors.Select(a => (a.W, lists.GetValueOrDefault(a.Key) ?? (IReadOnlyList<string>)Array.Empty<string>())).ToList(), damp);
        }

        int links = lists.Values.Sum(l => l.Count);
        Status.TmdbLibrary = Texts.Pack("{0} titres aimés explorés, {1} liens vers la bibliothèque", keys.Count, links);
        return res;
    }

    /// <summary>
    /// Sagas du calcul (<see cref="Sagas.Refine"/>) : collections TMDb (métadonnées de Jellyfin, sinon fiches Seerr en
    /// cache), collections de Jellyfin cohérentes, suites par le nom ; les collections mélangées deviennent thématiques.
    /// </summary>
    private void ApplySagas(Dataset ds, LibrarySnapshot lib, Dictionary<string, string> tmdbOf)
    {
        var tc = new Dictionary<string, int>(lib.TmdbCollection, StringComparer.Ordinal);
        foreach (var (id, key) in tmdbOf)
        {
            if (!tc.ContainsKey(id) && key.StartsWith("movie:", StringComparison.Ordinal)
                && int.TryParse(key.AsSpan(6), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var tid)
                && _seerr.CachedDetails("movie", tid)?.CollectionId is int c && c > 0)
            {
                tc[id] = c;
            }
        }

        var r = Sagas.Refine(ds.Titles, ds.Collections, tc, Settings.SagaMax);
        ds.Collections.Clear();
        foreach (var (cid, items) in r.Collections)
        {
            ds.Collections[cid] = items;
        }

        ds.Thematic.Clear();
        ds.Thematic.UnionWith(r.Thematic);
        ds.LinkCollections();
    }

    /// <summary>Genres présents dans la bibliothèque (page de configuration).</summary>
    public List<string> Genres()
        => (Library ?? _index.Current)?.Titles.Values.SelectMany(t => t.Genres).Where(g => !string.IsNullOrWhiteSpace(g))
            .GroupBy(ListOptions.Normalize).Select(g => g.First()).OrderBy(g => g, StringComparer.CurrentCultureIgnoreCase).ToList()
           ?? new List<string>();

    /// <summary>
    /// Valeurs de la bibliothèque pour les filtres des sections personnalisées (page de configuration) : bibliothèques
    /// (identifiant, nom), et pour les genres, pays, langues originales, studios et étiquettes, les plus fréquentes d'abord
    /// (300 au plus chacune ; une valeur absente reste saisissable à la main).
    /// </summary>
    public object Facets()
    {
        var lib = Library ?? _index.Current;
        if (lib is null)
        {
            return new { libraries = Array.Empty<object>(), genres = Array.Empty<string>(), countries = Array.Empty<string>(), languages = Array.Empty<string>(), studios = Array.Empty<string>(), tags = Array.Empty<string>(), people = Array.Empty<string>() };
        }

        List<string> Top(Func<Title, IEnumerable<string>> of) => lib.Titles.Values.SelectMany(of).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim())
            .GroupBy(v => v, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Take(300).Select(g => g.First()).ToList();
        return new
        {
            libraries = lib.LibraryNames.OrderBy(kv => kv.Value, StringComparer.CurrentCultureIgnoreCase).Select(kv => new { id = kv.Key, name = kv.Value }),
            genres = Top(t => t.Genres),
            countries = Top(t => t.Countries),
            languages = Top(t => t.Language is null ? Array.Empty<string>() : new[] { t.Language }),
            studios = Top(t => t.Studios),
            tags = Top(t => t.Tags),
            people = Top(t => t.People.Values.SelectMany(x => x)),
        };
    }

    /// <summary>Aperçu lisible des 20 premiers titres d'un compte (page de configuration).</summary>
    public List<string> Preview(Guid user, string lang, int n = 20)
    {
        var r = For(user);
        if (r is null)
        {
            return new List<string>();
        }

        var name = PreviewNamer(lang);
        // la rangée « Pour toi » telle que l'accueil la montre (titres en tête compris) ; à défaut, la liste classée
        var pins = new HashSet<string>(r.Pinned, StringComparer.Ordinal);
        // rangée séparée (films, séries) : les deux moitiés entrelacées
        var halves = new[] { HomeRows.PourToi, HomeRows.PourToi + HomeRows.MoviesSuffix, HomeRows.PourToi + HomeRows.SeriesSuffix }
            .Select(k => r.Rows.GetValueOrDefault(k)).Where(l => l is { Count: > 0 }).Select(l => l!).ToList();
        var row = halves.Count == 0 ? r.Pinned.Concat(r.Ranked).ToList()
            : Enumerable.Range(0, halves.Max(l => l.Count)).SelectMany(i => halves.Where(l => i < l.Count).Select(l => l[i])).Distinct(StringComparer.Ordinal).ToList();
        return row.Take(n).Select(id => (pins.Contains(id) ? "📌 " : string.Empty) + name(id)).ToList();
    }

    /// <summary>
    /// Ce que lit chaque usage pour ce compte (aperçu) : section choisie et ses premiers titres, demandes arrivées en tête
    /// comme le servent les suggestions ; une section pas encore calculée, ou Jellyfin : aucun titre.
    /// </summary>
    public List<PreviewFeed> PreviewFeeds(Guid user, string lang, int n = 15)
    {
        var r = For(user);
        var cfg = Plugin.Instance?.Configuration;
        var res = new List<PreviewFeed>();
        if (r is null || cfg is null)
        {
            return res;
        }

        var name = PreviewNamer(lang);
        foreach (var (usage, section) in new[] { ("Suggestions", cfg.SuggestionsFeed()), ("MovieRecs", cfg.MovieRecsFeed()) })
        {
            var feed = usage == "MovieRecs" && section == Configuration.PluginConfiguration.BecauseFeed ? r.MovieCategories.SelectMany(c => c.Items).ToList()
                : usage == "MovieRecs" && section == Configuration.PluginConfiguration.AnchoredFeed ? r.AnchoredCategories.SelectMany(c => c.Items).ToList()
                : Integration.SuggestionsFilter.Feed(r, section, cfg.ReadsRankedList(section));
            var lib = Library ?? _index.Current;
            // onglet Suggestions des films : Jellyfin n'y sert que des films, l'aperçu aussi
            bool Shown(string id) => usage != "MovieRecs" || lib is null || !lib.Titles.TryGetValue(id, out var ft) || ft.Kind == TitleKind.Movie;
            var ids = feed is null ? new List<string>() : Integration.SuggestionsFilter.PinsFor(r, cfg.PinsWholeList(section), usage == "MovieRecs" ? cfg.MovieRecsArrivedFirst : cfg.SuggestionsArrivedFirst).Concat(feed).Distinct(StringComparer.Ordinal).Where(Shown).Take(n).ToList();
            var title = section switch
            {
                Configuration.PluginConfiguration.JellyfinAnswers => Texts.T("Jellyfin (comportement normal)", lang),
                Configuration.PluginConfiguration.BecauseFeed when usage == "MovieRecs" => Texts.T("« Parce que tu as aimé … » (catégories)", lang),
                Configuration.PluginConfiguration.BecauseFeed => Texts.T("sections ancrées (« Parce que tu as aimé … » à tour de rôle)", lang),
                Configuration.PluginConfiguration.AnchoredFeed => Texts.T("sections ancrées (une catégorie par section)", lang),
                _ => HomeScreenSectionsIntegration.DisplayTitle(cfg, section, null, lang),
            };
            res.Add(new PreviewFeed(usage, section, title, ids.Select(name).ToList()));
        }

        return res;
    }

    /// <summary>Nom lisible d'un titre pour l'aperçu (« (série) » après une série ; l'identifiant s'il est inconnu).</summary>
    private Func<string, string> PreviewNamer(string lang)
    {
        var lib = Library ?? _index.Current;
        string series = " (" + Texts.T("série", lang) + ")";
        return id => lib is not null && lib.Titles.TryGetValue(id, out var t) ? t.Name + (t.Kind == TitleKind.Series ? series : string.Empty) : id;
    }

    /// <summary>Aperçu des rangées d'accueil supplémentaires d'un compte : libellé → titres (page de configuration).</summary>
    public Dictionary<string, List<string>> PreviewRows(Guid user, string lang)
    {
        var r = For(user);
        var cfg = Plugin.Instance?.Configuration;
        var res = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (r is null || cfg is null)
        {
            return res;
        }

        var name = PreviewNamer(lang);
        int size = Math.Clamp(cfg.RowSize, 5, 60);
        foreach (var (row, ids) in r.Rows.Where(kv => HomeRows.KindOfRow(kv.Key) != HomeRows.PourToi && kv.Value.Count > 0))
        {
            string label = HomeScreenSectionsIntegration.DisplayTitle(cfg, row, r.RowAnchors.GetValueOrDefault(row), lang);
            res[label] = ids.Take(size).Select(name).ToList();
        }

        return res;
    }

    /// <summary>Une carte de l'aperçu visuel : titre de la bibliothèque (identifiant Jellyfin) ou hors bibliothèque (affiche TMDb).</summary>
    public sealed record PreviewCard(string? ItemId, string Name, int? Year, bool Series, bool External, string? Poster, string Reason, bool Pinned);

    /// <summary>Une rangée de l'aperçu visuel, telle que l'accueil la compose.</summary>
    public sealed record PreviewRow(string Id, string Title, List<PreviewCard> Cards);

    /// <summary>
    /// Aperçu visuel : chaque rangée dans l'ordre de l'accueil, avec ses titres hors bibliothèque à leur place (même
    /// composition que le script de l'accueil : « » = la carte suivante de la bibliothèque) et la raison de chaque titre.
    /// </summary>
    public List<PreviewRow> PreviewCards(Guid user, string lang)
    {
        var r = For(user);
        var cfg = Plugin.Instance?.Configuration;
        var lib = Library ?? _index.Current;
        var res = new List<PreviewRow>();
        if (r is null || cfg is null || lib is null)
        {
            return res;
        }

        var pins = new HashSet<string>(r.Pinned, StringComparer.Ordinal);
        var ext = r.Extended.GroupBy(e => e.MediaType + ":" + e.TmdbId).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        PreviewCard? Local(string id) => lib.Titles.TryGetValue(id, out var t)
            ? new PreviewCard(id, t.Name, t.Year, t.Kind == TitleKind.Series, false, null, r.Reasons.TryGetValue(id, out var why) ? Texts.Render(why, lang) : string.Empty, pins.Contains(id))
            : null;
        PreviewCard External(ExternalRec e) => new(null, e.Name, e.Year, e.MediaType == "tv", true, e.PosterPath,
            string.IsNullOrEmpty(e.Reason) ? (e.Because.Length > 0 ? Texts.T("Parce que tu as aimé {0}", lang, e.Because) : string.Empty) : Texts.Render(e.Reason, lang), false);
        // aussi une rangée sans titre de la bibliothèque qui a des titres hors bibliothèque (« À venir », nouvelles sorties)
        bool Shows(string row, List<string> ids) => ids.Count > 0 || (r.Layouts.TryGetValue(row, out var l) && l.Any(x => x.Length > 0));
        foreach (var (row, ids) in r.Rows.Where(kv => Shows(kv.Key, kv.Value)))
        {
            var local = ids.Select(Local).Where(c => c is not null).Select(c => c!).ToList();
            var cards = new List<PreviewCard>();
            if (r.Layouts.TryGetValue(row, out var layout))
            {
                int li = 0;
                bool hasLib = false;
                foreach (var slot in layout)
                {
                    if (slot.Length == 0)
                    {
                        hasLib = true;
                        if (li < local.Count)
                        {
                            cards.Add(local[li++]);
                        }
                    }
                    else if (ext.TryGetValue(slot, out var e))
                    {
                        cards.Add(External(e));
                    }
                }

                while (hasLib && cards.Count < cfg.RowSizeOf(row) && li < local.Count)
                {
                    cards.Add(local[li++]);
                }
            }
            else
            {
                cards.AddRange(local);
            }

            res.Add(new PreviewRow(row, HomeScreenSectionsIntegration.DisplayTitle(cfg, row, r.RowAnchors.GetValueOrDefault(row), lang), cards.Take(cfg.RowSizeOf(row)).ToList()));
        }

        return res;
    }

    private ExternalRec? ToExternalRec(string id, Dictionary<string, Title> titles, Dictionary<string, string> because, Dictionary<string, string> reasons)
    {
        // id = "tmdb:movie:123"
        if (!Exploration.TryTmdbKey(id, out var kind, out var tmdb))
        {
            return null;
        }

        var d = _seerr.CachedDetails(kind, tmdb);
        var t = titles[id];
        return new ExternalRec
        {
            MediaType = kind,
            TmdbId = tmdb,
            Name = t.Name,
            Year = t.Year,
            PosterPath = d?.PosterPath,
            BackdropPath = d?.BackdropPath,
            Vote = t.Community ?? 0,
            Because = because.GetValueOrDefault(id, string.Empty),
            Reason = reasons.GetValueOrDefault(id, string.Empty),
        };
    }

    private static Title ExternalTitle(SeerrDetails d, string id, Dictionary<string, List<string>> colls)
    {
        var people = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["Actor"] = d.Actors,
            ["Director"] = d.Directors,
            ["Writer"] = d.Writers,
            ["Creator"] = d.Creators,
        };
        if (d.CollectionId is int c)
        {
            var cid = "tmdbc:" + c;
            if (!colls.TryGetValue(cid, out var l))
            {
                colls[cid] = l = new List<string>();
            }

            if (!l.Contains(id))
            {
                l.Add(id);
            }
        }

        return new Title
        {
            Id = id,
            Kind = d.MediaType == "tv" ? TitleKind.Series : TitleKind.Movie,
            Name = d.Name,
            Year = d.Year,
            Genres = d.Genres,
            Tags = d.Keywords,
            Studios = d.Studios,
            People = people,
            Community = d.Vote > 0 ? d.Vote : null,
            Added = null,
            EpisodeCount = d.EpisodeCount,
            External = true,
            Votes = d.VoteCount,
            Released = DateTime.TryParse(d.ReleaseDate, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var rd) ? Unix(rd) : null,
            Language = d.OriginalLanguage,
            Countries = d.Countries,
        };
    }

    /// <summary>Contrôle parental d'un compte, lu comme Jellyfin (et Jellyfin Enhanced) le lit.</summary>
    private sealed record ParentalPolicy(int? Max, int? MaxSub, bool BlockUnratedMovies, bool BlockUnratedSeries, string[] Blocked, string[] Allowed);

    private static ParentalPolicy PolicyOf(User u)
    {
        var unrated = u.GetPreferenceValues<UnratedItem>(PreferenceKind.BlockUnratedItems) ?? Array.Empty<UnratedItem>();
        return new ParentalPolicy(u.MaxParentalRatingScore, u.MaxParentalRatingSubScore, unrated.Contains(UnratedItem.Movie), unrated.Contains(UnratedItem.Series),
            u.GetPreference(PreferenceKind.BlockedTags) ?? Array.Empty<string>(), u.GetPreference(PreferenceKind.AllowedTags) ?? Array.Empty<string>());
    }

    /// <summary>
    /// Titre hors bibliothèque autorisé pour le compte, avec les mêmes règles que Jellyfin Enhanced (qui refuse sinon la
    /// fiche) : classification du pays choisi seulement, titre non classé autorisé sauf si le compte bloque les non classés
    /// de cette sorte, deux plafonds si le compte a un sous-niveau, étiquettes bloquées / autorisées.
    /// </summary>
    private bool ParentalAllowed(ParentalPolicy p, SeerrDetails d, string country)
    {
        if (d.Adult)
        {
            return false;
        }

        int? score = null, sub = null;
        if (d.Certifications.TryGetValue(country, out var cert) && !string.IsNullOrWhiteSpace(cert) && _loc.GetRatingScore(cert, country) is { } rs)
        {
            (score, sub) = (rs.Score, rs.SubScore);
        }

        return Parental.IsAllowed(score, sub, d.MediaType == "tv" ? p.BlockUnratedSeries : p.BlockUnratedMovies, p.Max, p.MaxSub)
               && Parental.TagsAllowed(d.Keywords, d.Genres, p.Blocked, p.Allowed);
    }

    /// <summary>Candidats hors bibliothèque d'un compte : identifiants, accord TMDb, titre aimé d'origine et raison affichée.</summary>
    private sealed record ExtCandidates(
        List<string> Ids, Dictionary<string, double> Agree, Dictionary<string, string> Because, Dictionary<string, string> Reasons,
        Dictionary<string, string> SourceOf, Dictionary<string, int> Found, Dictionary<string, SeerrDetails> Details);

    /// <summary>
    /// Exploration précédente reprise : ses titres hors bibliothèque sont remis dans le jeu de données, sauf ceux qui ne
    /// sont plus à proposer (arrivés dans la bibliothèque, demandés, vus ou marqués depuis).
    /// </summary>
    private static ExtCandidates Reuse(ExtCandidates c, IReadOnlyDictionary<string, Interaction>? h, LibrarySnapshot lib, SeerrSnapshot seerr,
        HashSet<string> wished, Dictionary<string, Title> titles, Dictionary<string, List<string>> colls, Configuration.PluginConfiguration cfg)
    {
        h ??= new Dictionary<string, Interaction>();
        var ids = new List<string>();
        foreach (var id in c.Ids)
        {
            var k = id[5..];
            if (!c.Details.TryGetValue(id, out var d) || lib.ByTmdb.ContainsKey(k) || seerr.Requested.Contains(k) || wished.Contains(k) || Known(h, id, cfg.ProposeMarked))
            {
                continue;
            }

            if (!titles.ContainsKey(id))
            {
                titles[id] = ExternalTitle(d, id, colls);
            }

            ids.Add(id);
        }

        return c with { Ids = ids };
    }

    /// <summary>
    /// Candidats hors bibliothèque, de plusieurs sources fusionnées à parts équilibrées : recommandations et titres
    /// similaires des titres aimés, volets manquants des sagas, filmographies des auteurs récurrents, et les mieux notés
    /// des thèmes, genres, studios, langues préférés et de tout TMDb. Les listes triées par note sont lues à des pages
    /// tirées au hasard du jour. Seuls les titres retenus ont une fiche détaillée ; le moteur les classe ensuite tous de la
    /// même façon.
    /// </summary>
    private async Task<ExtCandidates> ExtendedCandidates(
        User u, Context ctx, LibrarySnapshot lib, Dictionary<string, string> tmdbOf, SeerrSnapshot seerr, SeerrClient cl,
        Dictionary<string, Title> titles, Dictionary<string, List<string>> colls, Configuration.PluginConfiguration cfg, CancellationToken ct)
    {
        var key = u.Id.ToString("N");
        var day = Exploration.Day(DateTime.UtcNow);
        var sig = ctx.Sig.GetValueOrDefault(key) ?? new Dictionary<string, double>();
        var anchors = sig.Where(e => e.Value > 0).OrderByDescending(e => e.Value)
            .Select(e => (Id: e.Key, Tmdb: tmdbOf.GetValueOrDefault(e.Key) ?? (e.Key.StartsWith("tmdb:", StringComparison.Ordinal) ? e.Key[5..] : null), Weight: e.Value))
            .Where(a => a.Tmdb is not null)
            .Take(Math.Clamp(cfg.ExtendedAnchors, 1, 500))
            .ToList();
        var seen = ctx.Hist.GetValueOrDefault(key) ?? new Dictionary<string, Interaction>();
        string AnchorName(string id) => titles.TryGetValue(id, out var at) ? at.Name : string.Empty;
        // toutes sources : une note TMDb ne veut rien dire avec une poignée de votes (courts métrages, avant-premières,
        // titres pas encore sortis notés par quelques fans)
        int minVotesAll = Math.Clamp(cfg.ExtendedMinVotesAll, 0, 1_000_000);
        int minRuntime = Math.Clamp(cfg.ExtendedMinRuntime, 0, 600);
        string today = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var wished = seerr.Wished(key);   // demandes et liste de suivi : le compte les veut déjà (fiche en cache ou non)
        bool Skip(SeerrResult r, string k)
            => r.Adult || r.MediaStatus is 2 or 3 or 4 or 5 or 6 || lib.ByTmdb.ContainsKey(k) || seerr.Requested.Contains(k) || wished.Contains(k)
               || Known(seen, "tmdb:" + k, cfg.ProposeMarked)
               || (r.VoteCount > 0 && r.VoteCount < minVotesAll);   // peu de votes connus dès la liste : pas la peine d'en demander la fiche

        // pistes par source : titre → (score dans la source, raison) ; on garde la meilleure piste d'un titre dans une source
        var bySource = new Dictionary<string, Dictionary<string, (double Score, string Reason)>>(StringComparer.Ordinal);
        void Add(string source, SeerrResult r, double score, string reason)
        {
            var k = r.MediaType + ":" + r.TmdbId;
            if (Skip(r, k))
            {
                return;
            }

            if (!bySource.TryGetValue(source, out var m))
            {
                bySource[source] = m = new Dictionary<string, (double, string)>(StringComparer.Ordinal);
            }

            if (!m.TryGetValue(k, out var cur) || score > cur.Score)
            {
                m[k] = (score, reason);
            }
        }

        // 1) recommandations et similaires des titres aimés (en parallèle ; Seerr est limité à 4 appels simultanés)
        int pages = Math.Clamp(cfg.ExtendedPages, 1, 10);
        var related = await Task.WhenAll(anchors.Select(a =>
        {
            return Related(cl, a.Tmdb, pages, ct);
        })).ConfigureAwait(false);
        var count = new Dictionary<string, int>(StringComparer.Ordinal);
        var because = new Dictionary<string, string>(StringComparer.Ordinal);
        var becauseTpl = new Dictionary<string, string>(StringComparer.Ordinal);   // « tu as aimé » ou « tu attends »
        for (int ai = 0; ai < anchors.Count; ai++)
        {
            var a = anchors[ai];
            foreach (var r in related[ai].DistinctBy(x => x.MediaType + ":" + x.TmdbId))
            {
                var k = r.MediaType + ":" + r.TmdbId;
                if (Skip(r, k))
                {
                    continue;
                }

                count[k] = count.GetValueOrDefault(k) + 1;
                if (because.TryAdd("tmdb:" + k, AnchorName(a.Id)))
                {
                    becauseTpl["tmdb:" + k] = Exploration.BecauseTemplate(seen.GetValueOrDefault(a.Id));
                }
                // proposé par les titres les plus aimés, par plusieurs titres aimés, puis le mieux noté (départage)
                var cur = bySource.TryGetValue("related", out var rm) && rm.TryGetValue(k, out var c) ? c.Score : 0;
                Add("related", r, cur + a.Weight + (r.Vote * 1e-4), string.Empty);
            }
        }

        // 2) fiches des titres aimés : leurs genres, thèmes, auteurs, studios, langue et saga orientent l'exploration
        bool needLiked = cfg.ExtendedByGenre || cfg.ExtendedByKeyword || cfg.ExtendedCrossings || cfg.ExtendedGems || cfg.ExtendedSagas || cfg.ExtendedByPeople || cfg.ExtendedByStudio || cfg.ExtendedByLanguage;
        var likedDetails = needLiked
            ? await Task.WhenAll(anchors.Select(a =>
            {
                return Exploration.TryTmdbKey(a.Tmdb, out var type, out var tid) ? _seerr.DetailsAsync(cl, type, tid, ct) : Task.FromResult<SeerrDetails?>(null);
            })).ConfigureAwait(false)
            : Array.Empty<SeerrDetails?>();
        var liked = anchors.Zip(likedDetails).Where(x => x.Second is not null).Select(x => (A: x.First, D: x.Second!)).ToList();

        var rated = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sortBy"] = "vote_average.desc",
            ["voteAverageGte"] = Math.Clamp(cfg.ExtendedMinRating, 0, 10).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture),
            ["voteCountGte"] = Math.Clamp(cfg.ExtendedMinVotes, 0, 1_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["language"] = "all",                                  // langue d'ORIGINE : toutes (sauf la source « langues »)
        };
        int dPages = Math.Clamp(cfg.ExtendedDiscoverPages, 1, 10), depth = Math.Clamp(cfg.ExtendedDiscoverDepth, 1, 50);
        var discoverJobs = new List<(string Source, string Type, Dictionary<string, string> Query, int Pages, double Weight, string Reason)>();
        void Discover(string source, string type, Dictionary<string, string> extra, double weight, string reason, int? pagesOverride = null)
        {
            var q = new Dictionary<string, string>(rated, StringComparer.Ordinal);
            foreach (var (k, v) in extra)
            {
                q[k] = v;
            }

            discoverJobs.Add((source, type, q, pagesOverride ?? dPages, weight, reason));
        }

        string[] types = { "movie", "tv" };
        if (cfg.ExtendedTopRated)
        {
            var votes = Math.Clamp(cfg.ExtendedTopRatedMinVotes, 0, 1_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (var t in types)
            {
                Discover("top", t, new Dictionary<string, string> { ["voteCountGte"] = votes }, 1, Texts.Pack("Parmi les mieux notés"), Math.Clamp(cfg.ExtendedTopRatedPages, 1, 10));
            }
        }

        // pistes les plus fortes des titres aimés : genres, thèmes, langues d'origine (partagées par plusieurs sources)
        var genreNames = liked.SelectMany(x => x.D.GenreRefs).GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First().Name.ToLowerInvariant());
        var keywordNames = liked.SelectMany(x => x.D.KeywordRefs).GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First().Name);
        int genreCount = Math.Max(cfg.ExtendedByGenre ? Math.Clamp(cfg.ExtendedGenres, 0, 20) : 0, Math.Max(cfg.ExtendedGems ? Math.Clamp(cfg.ExtendedGemGenres, 0, 20) : 0, cfg.ExtendedCrossings ? 5 : 0));
        var topGenres = Exploration.Top(liked.Select(x => (x.D.GenreRefs.Select(g => g.Id), x.A.Weight, WorkOf(x.D, x.A.Id))), 1, genreCount);
        var topKeywords = Exploration.Top(liked.Select(x => (x.D.KeywordRefs.Where(g => Exploration.IsThemeKeyword(g.Name)).Select(g => g.Id), x.A.Weight, WorkOf(x.D, x.A.Id))), 2, Math.Max(cfg.ExtendedByKeyword ? Math.Clamp(cfg.ExtendedKeywords, 0, 50) : 0, cfg.ExtendedCrossings ? 5 : 0));
        double likedTotal = Math.Max(1e-9, liked.Sum(x => x.A.Weight));
        var topLanguages = liked.Where(x => !string.IsNullOrEmpty(x.D.OriginalLanguage)).GroupBy(x => x.D.OriginalLanguage!.ToLowerInvariant())
            .Select(g => (Item: g.Key, Weight: g.Sum(x => x.A.Weight) / likedTotal))
            .Where(g => g.Weight * 100 >= Math.Clamp(cfg.ExtendedLanguageMinShare, 1, 100))
            .OrderByDescending(g => g.Weight).ThenBy(g => g.Item, StringComparer.Ordinal).ToList();
        string LanguageLabel(string code) => Exploration.LanguageNames.TryGetValue(code, out var ln) ? Texts.Translatable(ln) : code;   // nom traduit au rendu
        string Inv(int v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);

        if (cfg.ExtendedByGenre)
        {
            foreach (var (gid, w) in topGenres.Take(Math.Clamp(cfg.ExtendedGenres, 0, 20)))
            {
                foreach (var t in types)
                {
                    var genreIds = Exploration.GenreFor(gid, t).ToList();
                    if (genreIds.Count > 0)
                    {
                        Discover("genre", t, new Dictionary<string, string> { ["genre"] = string.Join("|", genreIds) }, w, Texts.Pack("Bien noté en {0}", genreNames[gid]));
                    }
                }
            }
        }

        if (cfg.ExtendedByKeyword)
        {
            foreach (var (kid, w) in topKeywords.Take(Math.Clamp(cfg.ExtendedKeywords, 0, 50)))
            {
                foreach (var t in types)
                {
                    Discover("keyword", t, new Dictionary<string, string> { ["keywords"] = Inv(kid) }, w, Texts.Pack("Sur le thème « {0} »", keywordNames[kid]));
                }
            }
        }

        // croisements : genre × thème et genre × langue d'origine (hors anglais, déjà majoritaire partout), listes plus
        // étroites donc moins de votes exigés
        if (cfg.ExtendedCrossings && topGenres.Count > 0)
        {
            static List<(T Item, double Weight)> Norm<T>(IEnumerable<(T Item, double Weight)> l)
            {
                var x = l.ToList();
                double m = x.Count == 0 ? 1 : Math.Max(1e-9, x.Max(e => e.Weight));
                return x.Select(e => (e.Item, e.Weight / m)).ToList();
            }

            int maxCross = Math.Clamp(cfg.ExtendedCrossingsMax, 0, 30);
            var g5 = Norm(topGenres.Take(5));
            var byKeyword = Exploration.Pairs(g5, Norm(topKeywords.Take(5)), maxCross)
                .Select(p => (Genre: p.A, Extra: "keywords", Value: Inv(p.B), p.Weight, Reason: Texts.Pack("Bien noté en {0}, thème « {1} »", genreNames[p.A], keywordNames[p.B])));
            var byLanguage = Exploration.Pairs(g5, Norm(topLanguages.Where(l => l.Item != "en").Take(3)), maxCross)
                .Select(p => (Genre: p.A, Extra: "language", Value: p.B, p.Weight, Reason: Texts.Pack("Bien noté en {0}, en {1} (version originale)", genreNames[p.A], LanguageLabel(p.B))));
            var votes = Inv(Math.Clamp(cfg.ExtendedMinVotes, 0, 1_000_000) / 2);
            foreach (var c in byKeyword.Concat(byLanguage).OrderByDescending(c => c.Weight).Take(maxCross))
            {
                foreach (var t in types)
                {
                    var genreIds = Exploration.GenreFor(c.Genre, t).ToList();
                    if (genreIds.Count > 0)
                    {
                        Discover("cross", t, new Dictionary<string, string> { ["genre"] = string.Join("|", genreIds), [c.Extra] = c.Value, ["voteCountGte"] = votes }, c.Weight, c.Reason);
                    }
                }
            }
        }

        // pépites : très bien notées mais peu connues (peu de votes), tous genres et dans les genres préférés
        if (cfg.ExtendedGems)
        {
            int lo = Math.Clamp(cfg.ExtendedGemMinVotes, 0, 1_000_000), hi = Math.Max(lo, Math.Clamp(cfg.ExtendedGemMaxVotes, 0, 1_000_000));
            var gem = new Dictionary<string, string>
            {
                ["voteAverageGte"] = Math.Clamp(cfg.ExtendedGemMinRating, 0, 10).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture),
                ["voteCountGte"] = Inv(lo),
                ["voteCountLte"] = Inv(hi),
            };
            foreach (var t in types)
            {
                // pépites tous genres : seulement pour un compte dont on connaît déjà des goûts (sans aucun titre aimé,
                // une pépite tirée au hasard dans tout TMDb n'a aucune raison d'être là ; les mieux notés restent)
                if (liked.Count > 0)
                {
                    Discover("gems", t, gem, 1, Texts.Pack("Pépite peu connue"));
                }

                foreach (var (gid, w) in topGenres.Take(Math.Clamp(cfg.ExtendedGemGenres, 0, 20)))
                {
                    var genreIds = Exploration.GenreFor(gid, t).ToList();
                    if (genreIds.Count > 0)
                    {
                        Discover("gems", t, new Dictionary<string, string>(gem) { ["genre"] = string.Join("|", genreIds) }, 1 + w, Texts.Pack("Pépite peu connue en {0}", genreNames[gid]));
                    }
                }
            }
        }

        if (cfg.ExtendedByStudio && liked.Count > 0)
        {
            int min = Math.Clamp(cfg.ExtendedStudioMinTitles, 1, 50), max = Math.Clamp(cfg.ExtendedStudios, 0, 30);
            foreach (var t in types)
            {
                var mine = liked.Where(x => x.D.MediaType == t).ToList();
                var names = mine.SelectMany(x => x.D.StudioRefs).GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First().Name);
                foreach (var (sid, w) in Exploration.Top(mine.Select(x => (x.D.StudioRefs.Select(g => g.Id), x.A.Weight, WorkOf(x.D, x.A.Id))), min, max))
                {
                    var id = sid.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    Discover("studio", t, new Dictionary<string, string> { [t == "tv" ? "network" : "studio"] = id }, w, Texts.Pack(t == "tv" ? "De la chaîne {0}" : "Du studio {0}", names[sid]));
                }
            }
        }

        if (cfg.ExtendedByLanguage)
        {
            foreach (var (code, share) in topLanguages)
            {
                foreach (var t in types)
                {
                    Discover("language", t, new Dictionary<string, string> { ["language"] = code }, share, Texts.Pack("Bien noté en {0} (version originale)", LanguageLabel(code)));
                }
            }
        }

        // listes de découverte : la page 1 et des pages tirées au hasard du jour (propres au compte), en parallèle
        var jobPages = discoverJobs.Select((j, i) => (Job: j, Pages: Exploration.DailyPages($"{key}|{day}|{j.Source}|{j.Type}|{i}", j.Pages, depth))).ToList();
        var lists = await Task.WhenAll(jobPages.Select(jp => Task.WhenAll(jp.Pages.Select(pg => _seerr.DiscoverAsync(cl, jp.Job.Type, jp.Job.Query, pg, ct))))).ConfigureAwait(false);
        for (int ji = 0; ji < jobPages.Count; ji++)
        {
            var job = jobPages[ji].Job;
            int rank = 0;
            foreach (var r in lists[ji].SelectMany(l => l))
            {
                Add(job.Source, r, job.Weight / (1.0 + (0.05 * rank++)), job.Reason);
            }
        }

        // sagas : volets manquants (ordre de sortie), avant les autres d'une même saga
        if (cfg.ExtendedSagas)
        {
            var sagas = liked.Where(x => x.D.CollectionId is not null).GroupBy(x => x.D.CollectionId!.Value)
                .Select(g => (Id: g.Key, Weight: g.Sum(x => x.A.Weight), Anchor: AnchorName(g.OrderByDescending(x => x.A.Weight).First().A.Id))).ToList();
            var parts = await Task.WhenAll(sagas.Select(sg => _seerr.CollectionAsync(cl, sg.Id, ct))).ConfigureAwait(false);
            for (int si = 0; si < sagas.Count; si++)
            {
                int rank = 0;
                foreach (var r in parts[si])
                {
                    Add("saga", r, sagas[si].Weight / (1.0 + (0.1 * rank++)), Texts.Pack("Dans la saga de {0}", sagas[si].Anchor));
                }
            }
        }

        // auteurs : réalisateurs, créateurs, scénaristes récurrents → le reste de leur filmographie
        if (cfg.ExtendedByPeople && liked.Count > 0)
        {
            var names = liked.SelectMany(x => x.D.PeopleRefs).GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First().Name);
            var people = Exploration.Top(liked.Select(x => (x.D.PeopleRefs.Select(g => g.Id), x.A.Weight, WorkOf(x.D, x.A.Id))), Math.Clamp(cfg.ExtendedPeopleMinTitles, 1, 50), Math.Clamp(cfg.ExtendedPeople, 0, 50));
            var works = await Task.WhenAll(people.Select(pp => _seerr.PersonWorksAsync(cl, pp.Item, ct))).ConfigureAwait(false);
            for (int pi = 0; pi < people.Count; pi++)
            {
                // seulement ce qui partage un genre avec les titres aimés qui ont désigné la personne
                var pg = liked.Where(x => x.D.PeopleRefs.Any(g => g.Id == people[pi].Item)).SelectMany(x => x.D.GenreRefs.Select(g => g.Id)).Distinct().ToList();
                foreach (var r in works[pi].Where(r => Exploration.SharesGenre(pg, r.Genres, r.MediaType)))
                {
                    Add("people", r, people[pi].Weight * (0.5 + (r.Vote / 20.0)), Texts.Pack("De {0}", names[people[pi].Item]));
                }
            }
        }

        // fusion à parts équilibrées (aucune source ne prend tout), puis fiches détaillées du budget seulement
        static IReadOnlyList<string> Ordered(Dictionary<string, (double Score, string Reason)>? m)
            => m is null ? Array.Empty<string>() : m.OrderByDescending(kv => kv.Value.Score).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key).ToList();
        var sources = new List<Exploration.Source>
        {
            new("related", Ordered(bySource.GetValueOrDefault("related")), 3),
            new("saga", Ordered(bySource.GetValueOrDefault("saga")), 2),
            new("people", Ordered(bySource.GetValueOrDefault("people")), 2),
            new("cross", Ordered(bySource.GetValueOrDefault("cross")), 1),
            new("keyword", Ordered(bySource.GetValueOrDefault("keyword")), 1),
            new("gems", Ordered(bySource.GetValueOrDefault("gems")), 1),
            new("genre", Ordered(bySource.GetValueOrDefault("genre")), 1),
            new("studio", Ordered(bySource.GetValueOrDefault("studio")), 1),
            new("language", Ordered(bySource.GetValueOrDefault("language")), 1),
            new("top", Ordered(bySource.GetValueOrDefault("top")), 1),
        };
        var merged = Exploration.Merge(sources, Math.Clamp(cfg.ExtendedDetails, 10, 2000));
        var details = await Task.WhenAll(merged.Select(m =>
        {
            return Exploration.TryTmdbKey(m.Key, out var type, out var tid) ? _seerr.DetailsAsync(cl, type, tid, ct) : Task.FromResult<SeerrDetails?>(null);
        })).ConfigureAwait(false);

        var policy = PolicyOf(u);
        var country = cfg.ClassificationCountry();
        var ids = new List<string>();
        var agree = new Dictionary<string, double>(StringComparer.Ordinal);
        var reasons = new Dictionary<string, string>(StringComparer.Ordinal);
        var sourceOf = new Dictionary<string, string>(StringComparer.Ordinal);
        var kept = new Dictionary<string, SeerrDetails>(StringComparer.Ordinal);
        for (int i = 0; i < merged.Count; i++)
        {
            var (k, source) = merged[i];
            var d = details[i];
            if (d is null || d.MediaStatus is 2 or 3 or 4 or 5 or 6 || !ParentalAllowed(policy, d, country)
                || (d.VoteCount ?? 0) < minVotesAll
                || (minRuntime > 0 && d.Runtime is int rt && rt < minRuntime)   // court métrage (durée inconnue : gardé)
                || Exploration.IsReEdit(d.KeywordRefs.Select(x => x.Name))     // remontage de films existants
                || d.ReleaseDate is null || string.CompareOrdinal(d.ReleaseDate, today) > 0)   // pas encore sorti
            {
                continue;
            }

            var id = "tmdb:" + k;
            if (!titles.ContainsKey(id))
            {
                titles[id] = ExternalTitle(d, id, colls);
            }

            ids.Add(id);
            kept[id] = d;
            sourceOf[id] = source;
            agree[id] = count.GetValueOrDefault(k) / (double)Math.Max(1, anchors.Count);
            reasons[id] = source == "related"
                ? (because.TryGetValue(id, out var b) && b.Length > 0 ? Texts.Pack(becauseTpl.GetValueOrDefault(id, "Parce que tu as aimé {0}"), b) : string.Empty)
                : bySource[source][k].Reason;
        }

        var found = bySource.ToDictionary(kv => kv.Key, kv => kv.Value.Count, StringComparer.Ordinal);
        return new ExtCandidates(ids, agree, because, reasons, sourceOf, found, kept);
    }

    /// <summary>Catégories « Parce que tu as aimé X » : chaque film recommandé va sous le titre aimé dont il est le plus proche.</summary>
    private static List<AnchorCategory> Categories(Context ctx, IReadOnlyDictionary<string, SparseVector> vec, string user, List<string> ranked, Dictionary<string, Title> titles)
    {
        var sig = ctx.Sig.GetValueOrDefault(user) ?? new Dictionary<string, double>();
        var hist = ctx.Hist.GetValueOrDefault(user) ?? new Dictionary<string, Interaction>();
        var anchors = sig.Where(e => e.Value > 0 && titles.TryGetValue(e.Key, out var t) && !t.External && t.Kind == TitleKind.Movie)
            .OrderByDescending(e => e.Value).Take(10).Select(e => e.Key).ToList();
        var cats = anchors.Select(a => new AnchorCategory
        {
            AnchorId = a,
            AnchorName = titles[a].Name,
            Recent = hist.TryGetValue(a, out var x) && ctx.Now - x.Last < 30 * Core.Day,
        }).ToList();
        if (cats.Count == 0)
        {
            return cats;
        }

        foreach (var id in ranked.Where(id => titles[id].Kind == TitleKind.Movie))
        {
            int best = -1;
            double bs = 0.05;
            for (int i = 0; i < cats.Count; i++)
            {
                double sim = vec[cats[i].AnchorId].Dot(vec[id]);
                if (sim > bs)
                {
                    bs = sim;
                    best = i;
                }
            }

            if (best >= 0 && cats[best].Items.Count < 30)
            {
                cats[best].Items.Add(id);
            }
        }

        return cats.Where(c => c.Items.Count > 0).ToList();
    }
}
