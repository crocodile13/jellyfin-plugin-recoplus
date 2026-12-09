using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RecoPlus.Data;
using Jellyfin.Plugin.RecoPlus.Integration;
using Jellyfin.Plugin.RecoPlus.Seerr;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;
using HomeSection = RecoPlus.Engine.HomeSection;

namespace Jellyfin.Plugin.RecoPlus.Service;

// One computation: every account, from history to stored rows.
public sealed partial class RecoService
{
    private async Task ComputeCore(Guid? only, CancellationToken ct, IProgress<double>? progress)
    {
        EnsureLoaded();
        var cfg = Plugin.Instance!.Configuration;
        Cpu.Threads = cfg.Threads;
        var s = Settings;
        var lib = _index.Get(metadata: only is null);
        var pr = PlaybackReporting(only is null);
        var users = Accounts(only);

        var lo = cfg.Lists.Sanitized(cfg.RowSize);
        progress?.Report(5);

        var seerr = await SeerrFor(only, ct).ConfigureAwait(false);

        var (hist, rows) = Histories(only, users, lib, pr);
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
            Status.TmdbLists = _seerr.Configured ? "Seerr unavailable" : "disabled";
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
        var extCands = await ExploreAccounts(only, targets, cl, ctx, lib, tmdbOf, seerr, titles, colls, hist, now, cfg, progress, ct).ConfigureAwait(false);

        // accord TMDb pour la bibliothèque : recommandations TMDb des titres aimés (cache partagé avec le mode étendu)
        var libAgree = await AgreementOf(targets, cl, ctx, lib, tmdbOf, seerr, s, cfg, ct).ConfigureAwait(false);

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
        var prep = Jobs(targets, cfg, s);
        var po = new ParallelOptions { MaxDegreeOfParallelism = Cpu.Degree, CancellationToken = ct };
        var run = new Run(cfg, s, lib, lo, seerr, hist, rows, titles, hiddenTmdb, lists, now, ds, ctx, extCands, libAgree, vec, simIdx, secs, mainTop);
        Parallel.ForEach(prep, po, job =>
        {
            ComputeAccount(run, job);
            progress?.Report(60 + (40.0 * Interlocked.Increment(ref done) / Math.Max(1, targets.Count)));
        });

        Finish(only, cfg, lib, vec, hist, titles, now);
    }

    /// <summary>The accounts to compute (excluded ones left out); excluded and deleted accounts are forgotten.</summary>
    private List<User> Accounts(Guid? only)
    {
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

        return users;
    }

    /// <summary>Seerr's snapshot for this computation (read again, reused, or disabled).</summary>
    private async Task<SeerrSnapshot> SeerrFor(Guid? only, CancellationToken ct)
    {
        // Seerr : relu à chaque calcul complet ; pour un calcul d'un seul compte, réutilisé s'il a moins de 30 min (sinon
        // les demandes faites depuis ne seraient vues qu'au prochain calcul complet, qui n'a plus lieu chaque nuit)
        SeerrSnapshot seerr = _seerr.Last;
        if (_seerr.Configured && (only is null || !seerr.Ok || DateTime.UtcNow - seerr.At > TimeSpan.FromMinutes(30)))
        {
            seerr = await _seerr.RefreshAsync(ct).ConfigureAwait(false);
        }
        else if (!_seerr.Configured)
        {
            seerr = new SeerrSnapshot { Status = "disabled or not configured" };
        }

        Status.Seerr = seerr.Status;
        return seerr;
    }

    /// <summary>Every account's history (a working copy; the cached one stays clean), and the user data rows read.</summary>
    private (Dictionary<string, Dictionary<string, Interaction>> Hist, Dictionary<Guid, Dictionary<Guid, UserDataRow>> Rows) Histories(
        Guid? only, List<User> users, LibrarySnapshot lib, PrDates? pr)
    {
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
        return (hist, rows);
    }

    /// <summary>Extended mode: TMDb candidates of each targeted account's liked titles (only accounts due, within a time budget).</summary>
    private async Task<Dictionary<string, ExtCandidates>> ExploreAccounts(Guid? only, List<User> targets, SeerrClient? cl, Context ctx,
        LibrarySnapshot lib, Dictionary<string, string> tmdbOf, SeerrSnapshot seerr, Dictionary<string, Title> titles,
        Dictionary<string, List<string>> colls, Dictionary<string, Dictionary<string, Interaction>> hist, double now,
        Configuration.PluginConfiguration cfg, IProgress<double>? progress, CancellationToken ct)
    {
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

        return extCands;
    }

    /// <summary>TMDb agreement for the library: TMDb recommendations of liked titles (cache shared with the extended mode).</summary>
    private async Task<Dictionary<string, Dictionary<string, double>>> AgreementOf(List<User> targets, SeerrClient? cl, Context ctx,
        LibrarySnapshot lib, Dictionary<string, string> tmdbOf, SeerrSnapshot seerr, EngineSettings s, Configuration.PluginConfiguration cfg,
        CancellationToken ct)
    {
        var libAgree = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        if (cfg.UseTmdbLibrarySignal && cl is not null && s.WTmdbAgreement > 0)
        {
            libAgree = await LibraryAgreement(targets, ctx, lib, tmdbOf, cl, cfg, ct).ConfigureAwait(false);
        }
        else
        {
            Status.TmdbLibrary = !cfg.UseTmdbLibrarySignal ? "disabled" : !seerr.Ok ? "Seerr unavailable" : "zero weight (Engine tab)";
        }

        return libAgree;
    }

    /// <summary>
    /// Each account's access rights, Home Screen Sections rows and country: read one account at a time (Jellyfin's library,
    /// another plugin), before the parallel loop.
    /// </summary>
    private List<(User U, HashSet<string> Accessible, RowOptions Rows, RegionGuess Region)> Jobs(List<User> targets,
        Configuration.PluginConfiguration cfg, EngineSettings s)
    {
        var prep = targets.Select(u => (U: u, Accessible: _history.Accessible(u), Rows: RowOptionsOf(cfg, HomeScreenSectionsIntegration.EnabledFor(_services, u.Id)),
            Region: RegionOf(u, cfg))).ToList();
        foreach (var p in prep)
        {
            (p.Rows.Saga, p.Rows.SagaMax) = (s.Saga, s.SagaMax);
        }

        return prep;
    }

    /// <summary>After every account: vectors kept for « More like this », engine status, home activity, cache saved.</summary>
    private void Finish(Guid? only, Configuration.PluginConfiguration cfg, LibrarySnapshot lib, Dictionary<string, SparseVector> vec,
        Dictionary<string, Dictionary<string, Interaction>> hist, Dictionary<string, Title> titles, double now)
    {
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

    /// <summary>
    /// What one computation shares, read-only, with every account it computes (the steps of
    /// <see cref="ComputeAccount"/> read it; nothing in it is written during the parallel loop).
    /// </summary>
    private sealed record Run(
        Configuration.PluginConfiguration Cfg, EngineSettings Settings, LibrarySnapshot Library, ListOptions ListOptions, SeerrSnapshot Seerr,
        Dictionary<string, Dictionary<string, Interaction>> Histories, Dictionary<Guid, Dictionary<Guid, UserDataRow>> UserData,
        Dictionary<string, Title> Titles, Dictionary<string, HashSet<string>> HiddenTmdb, Dictionary<string, TmdbList> Lists,
        double Now, Dataset Dataset, Context Context, Dictionary<string, ExtCandidates> ExtendedCandidates,
        Dictionary<string, Dictionary<string, double>> LibraryAgreement, Dictionary<string, SparseVector> Vectors,
        SimilarityIndex Similarities, Dictionary<string, HomeSection> Sections, ListOptions MainTop);
}
