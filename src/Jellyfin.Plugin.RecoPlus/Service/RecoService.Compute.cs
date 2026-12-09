using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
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
            seerr = new SeerrSnapshot { Status = "disabled or not configured" };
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
            Status.TmdbLibrary = !cfg.UseTmdbLibrarySignal ? "disabled" : !seerr.Ok ? "Seerr unavailable" : "zero weight (Engine tab)";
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
        var run = new Run(cfg, s, lib, lo, seerr, hist, rows, titles, hiddenTmdb, lists, now, ds, ctx, extCands, libAgree, vec, simIdx, secs, mainTop);
        Parallel.ForEach(prep, po, job =>
        {
            ComputeAccount(run, job);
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

    /// <summary>One account of a computation: its lists, rows and titles outside the library, stored in the cache.</summary>
    private void ComputeAccount(Run run, (User U, HashSet<string> Accessible, RowOptions Rows, RegionGuess Region) job)
    {
        var (cfg, s, lib, lo, seerr, hist, rows, titles, hiddenTmdb, lists, now, ds, ctx, extCands, libAgree, vec, simIdx, secs, mainTop) = run;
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
    }
}
