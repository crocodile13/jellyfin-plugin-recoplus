using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using RecoPlus.Engine;
using HomeSection = RecoPlus.Engine.HomeSection;

namespace Jellyfin.Plugin.RecoPlus.Service;

// One account of a computation, step by step: candidates and pins, ranking per time slot, titles outside the library.
public sealed partial class RecoService
{
    /// <summary>
    /// One account being computed (one thread): its inputs, then what each step of <see cref="ComputeAccount"/> adds, in
    /// order. Never shared between threads.
    /// </summary>
    private sealed class Account(User u, Context uc, string key, Dictionary<string, Interaction> h, HashSet<string> accessible, UserRecs r,
        List<string> cands, List<string> pinned, List<string> homePins, RowOptions rowOpts, RegionGuess region, Dictionary<string, Exposure>? expo)
    {
        public User U { get; } = u;

        public Context Uc { get; } = uc;

        public string Key { get; } = key;

        public Dictionary<string, Interaction> H { get; } = h;

        public HashSet<string> Accessible { get; } = accessible;

        public UserRecs R { get; } = r;

        public List<string> Cands { get; } = cands;

        public List<string> Pinned { get; } = pinned;

        public List<string> HomePins { get; } = homePins;

        public RowOptions RowOpts { get; } = rowOpts;

        public RegionGuess Region { get; } = region;

        public Dictionary<string, Exposure>? Expo { get; } = expo;

        /// <summary>One view per time slot (set by <see cref="Rank"/>).</summary>
        public List<HomeView> Views { get; } = new();

        // set by Explore
        public HashSet<string>? Hid { get; set; }

        public HashSet<string> Wished { get; set; } = new(StringComparer.Ordinal);

        public Func<string, bool> NextPart { get; set; } = _ => true;

        public ExtCandidates? Ex { get; set; }

        public List<string> ExtIds { get; set; } = new();
    }

    /// <summary>One account of a computation: its lists, rows and titles outside the library, stored in the cache.</summary>
    private void ComputeAccount(Run run, (User U, HashSet<string> Accessible, RowOptions Rows, RegionGuess Region) job)
    {
        var a = StartAccount(run, job);
        Rank(run, a);
        Explore(run, a);
        KeepPrevious(run, a);
        PlaceListsOnly(run, a);
        var (_, _, _, _, _, _, _, titles, _, _, now, _, _, _, _, vec, _, secs, _) = run;
        var uc = a.Uc;
        var key = a.Key;
        var r = a.R;
        var pinned = a.Pinned;
        // pourquoi chaque titre est là (fiche du titre, quand on y arrive depuis une rangée Reco+)
        r.Reasons = Reasons.For(uc, vec, key, r.Rows, r.RowAnchorIds, pinned, row => secs.TryGetValue(HomeRows.SectionOf(row), out var rs) && RowReason(rs) is { } why ? Texts.Pack(why) : null);
        _recs[key] = r;
        // mesure : ce qui a été proposé à ce compte (titres de la bibliothèque), pour le bilan de l'état du moteur
        _ledger.Record(key, r.Rows, id => titles.TryGetValue(id, out var lt) && !lt.External, now);
    }

    /// <summary>An account's candidates, pinned titles, rows and country: what every next step reads.</summary>
    private Account StartAccount(Run run, (User U, HashSet<string> Accessible, RowOptions Rows, RegionGuess Region) job)
    {
        var (cfg, s, lib, lo, seerr, hist, rows, titles, _, _, now, ds, ctx, _, _, _, _, _, _) = run;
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
        return new Account(u, uc, key, h, accessible, r, cands, pinned, homePins, rowOpts, region, expo);
    }

    /// <summary>The account's lists for each time slot: ranked, shaped, its home rows and the rows its uses read.</summary>
    private void Rank(Run run, Account a)
    {
        var s = run.Settings;
        var uc = a.Uc;
        var cands = a.Cands;
        if (cands.Count > 0)
        {
            // heure de la journée : une liste par tranche horaire, servie selon l'heure de la demande
            var slots = s.WTimeOfDay > 0 ? new int?[] { 0, 1, 2, 3 } : new int?[] { null };
            foreach (var slot in slots)
            {
                uc.Slot = slot;
                SlotView(run, a, slot);
            }

            uc.Slot = null;
        }
    }

    /// <summary>The account's list for one time slot: scored, ranked, shaped; its home rows; the rows its uses read.</summary>
    private void SlotView(Run run, Account a, int? slot)
    {
        var (cfg, s, lib, _, _, _, _, titles, _, lists, now, _, _, _, libAgree, vec, simIdx, secs, mainTop) = run;
        var uc = a.Uc;
        var key = a.Key;
        var cands = a.Cands;
        var pinned = a.Pinned;
        var homePins = a.HomePins;
        var rowOpts = a.RowOpts;
        var region = a.Region;
        var expo = a.Expo;
        var sc = Recommender.ScoreAll(uc, vec, key, cands, s, tmdbAgreement: libAgree.GetValueOrDefault(key), exposure: expo);
        var ranked = Recommender.Rank(uc, vec, cands, sc, Math.Clamp(cfg.ListSize, 20, 1000), s, key, simIdx).Where(id => !pinned.Contains(id)).ToList();

        // présentation : hasard du jour et minimums films/séries (le classement par goût reste intact pour les catégories)
        var pool = cands.Where(id => !pinned.Contains(id)).ToList();
        var topSeed = ListPolicy.Seed(key, DateTime.UtcNow);
        List<string> Shaped(ListOptions top) => ListPolicy.Shape(ranked, pool, id => titles.TryGetValue(id, out var kt) ? (TitleKind?)kt.Kind : null, top, topSeed);
        var shaped = Shaped(mainTop);

        bool pinsAhead = PinsAhead(rowOpts);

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
        var longAgo = LongAgoOf(run, a);
        string daySeed = key + "|" + Exploration.Day(DateTime.UtcNow);
        // même tirage du jour pour toutes les sections qui lisent une même liste (graine : la liste, pas la section)
        IReadOnlyList<string> ListOrder(HomeSection hs, TmdbList tl) => Trending.Order(CapPerKind(hs, tl.Ids.Where(id => (candSet.Contains(id) || longAgo(id)) && tl.NewIn(id, region, now, hs.ReleasedDays)), titles),
            tl.Score, sc, hs.TasteShare, hs.Rotation, daySeed + "|" + hs.List);
        ro.Revivable = cfg.ListsLongAgoWatched ? lists.Values.SelectMany(tl => tl.Ids).Where(longAgo).ToHashSet(StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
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
        var (feeds, anchoredCategories) = Feeds(run, a, ro, shaped, feedOrdered, sc, Complete);
        AddView(run, a, slot, ranked, shaped, ordered, sc, ro, home, feeds, anchoredCategories);
    }

    /// <summary>
    /// Whether a title watched very long ago may come back in the account's lists (setting, off by default): watched to
    /// the end, never abandoned nor hidden, last play old enough, still allowed.
    /// </summary>
    private static Func<string, bool> LongAgoOf(Run run, Account a)
    {
        var (cfg, lo, titles, now) = (run.Cfg, run.ListOptions, run.Titles, run.Now);
        var (uc, key, h, accessible) = (a.Uc, a.Key, a.H, a.Accessible);
        double oldCut = now - (Math.Clamp(cfg.ListsLongAgoYears, 1, 50) * 365.25 * Core.Day);
        return id => cfg.ListsLongAgoWatched && h.TryGetValue(id, out var ox) && !ox.Hidden && ox.Played && ox.Last > 0 && ox.Last < oldCut
            && uc.Sig.GetValueOrDefault(key)?.GetValueOrDefault(id) >= 0 && accessible.Contains(id) && titles.TryGetValue(id, out var otl) && ListPolicy.Allows(otl, lo);
    }

    /// <summary>The rows each use (suggestions, movies by liked title) reads, computed alone; the anchored categories.</summary>
    private (Dictionary<string, List<string>> Feeds, List<AnchorCategory> Anchored) Feeds(Run run, Account a, RowOptions ro,
        List<string> shaped, List<string> feedOrdered, Dictionary<string, double> sc, Func<RowOptions, bool, List<SectionSpec>> complete)
    {
        var (cfg, _, _, _, _, _, _, titles, _, _, _, _, _, _, _, vec, _, _, _) = run;
        var uc = a.Uc;
        var key = a.Key;
        var homePins = a.HomePins;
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
            fo.Sections = complete(fo, true);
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

        return (feeds, anchoredCategories);
    }

    /// <summary>The view of one time slot kept for the account; the slot of the hour is also its default view.</summary>
    private void AddView(Run run, Account a, int? slot, List<string> ranked, List<string> shaped, List<string> ordered,
        Dictionary<string, double> sc, RowOptions ro, HomeRows.Result home, Dictionary<string, List<string>> feeds,
        List<AnchorCategory> anchoredCategories)
    {
        var (_, _, _, _, _, _, _, titles, _, _, now, _, _, _, _, vec, _, _, _) = run;
        var uc = a.Uc;
        var key = a.Key;
        var r = a.R;
        var views = a.Views;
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

    // accueil : titres hors bibliothèque dans les rangées qui en reçoivent, pour chaque vue (tranche horaire) ;
    // renvoie la source de chaque titre placé dans la vue par défaut (bilan de l'aperçu)
    private List<string>? PlaceAll(Run run, Account a, List<(string Id, ExternalRec Rec)> general, Dictionary<string, ListPool> pools, double noise, string noiseSeed)
    {
        var (cfg, s, _, _, _, _, _, titles, _, _, now, _, _, _, _, vec, _, secs, _) = run;
        var uc = a.Uc;
        var key = a.Key;
        var r = a.R;
        var homePins = a.HomePins;
        var expo = a.Expo;
        var views = a.Views;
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


    /// <summary>Titles outside the library explored for the account: ranked, placed in the rows, sources counted.</summary>
    private void Explore(Run run, Account a)
    {
        var (cfg, s, lib, lo, seerr, _, _, titles, hiddenTmdb, lists, _, ds, _, extCands, _, vec, simIdx, secs, _) = run;
        var u = a.U;
        var uc = a.Uc;
        var key = a.Key;
        var h = a.H;
        var r = a.R;
        var rowOpts = a.RowOpts;
        var region = a.Region;
        var expo = a.Expo;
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
            var placedFrom = PlaceAll(run, a, recs.Select(p => (p.Id, p.Rec!)).ToList(), pools, noise, noiseSeed);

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
        (a.Hid, a.Wished, a.NextPart, a.Ex, a.ExtIds) = (hid, wished, NextPart, ex, extIds);
    }

    /// <summary>No exploration for the account this time: its previous titles outside the library stay, minus what changed.</summary>
    private void KeepPrevious(Run run, Account a)
    {
        var (cfg, _, lib, _, seerr, _, _, _, _, _, _, _, _, extCands, _, _, _, _, _) = run;
        var u = a.U;
        var key = a.Key;
        var h = a.H;
        var r = a.R;
        var hid = a.Hid;
        var wished = a.Wished;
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
    }

    /// <summary>No exploration: the lists of the moment still get their titles outside the library, kept ones placed again.</summary>
    private void PlaceListsOnly(Run run, Account a)
    {
        var (cfg, _, lib, lo, seerr, _, _, titles, _, lists, _, _, _, _, _, _, _, secs, _) = run;
        var u = a.U;
        var key = a.Key;
        var h = a.H;
        var r = a.R;
        var rowOpts = a.RowOpts;
        var region = a.Region;
        var hid = a.Hid;
        var NextPart = a.NextPart;
        var ex = a.Ex;
        var extIds = a.ExtIds;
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
                PlaceAll(run, a, kept, pools, noise, key + "|" + Exploration.Day(DateTime.UtcNow));
            }
        }
    }
}
