using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RecoPlus.Data;
using Jellyfin.Plugin.RecoPlus.Integration;
using Jellyfin.Plugin.RecoPlus.Seerr;
using MediaBrowser.Model.Entities;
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

        // client only if Seerr answers: further down, « cl not null » means « Seerr available »
        var cl = seerr.Ok ? _seerr.Client() : null;
        var cat = await Assemble(lib, hist, users, seerr, cl, only is null, cfg, ct).ConfigureAwait(false);

        // TMDb lists of the moment (trending, popular, upcoming): dedicated rows, and trends in the popularity
        var (lists, trendScore) = cl is not null
            ? await TmdbListsAsync(cl, lib, cat.Titles, cat.Collections, cfg, LocalLanguages(users, cfg), ct).ConfigureAwait(false)
            : (new Dictionary<string, TmdbList>(StringComparer.Ordinal), new Dictionary<string, double>(StringComparer.Ordinal));
        if (cl is null)
        {
            // Seerr off or not configured: « disabled »; configured but unreachable: « Seerr unavailable »
            Status.TmdbLists = _seerr.Configured ? "Seerr unavailable" : "disabled";
            Status.TmdbListCounts = new Dictionary<string, int[]>(StringComparer.Ordinal);
        }

        double now = Core.Unix(DateTime.UtcNow);
        var ds = new Dataset
        {
            Titles = cat.Titles, Users = hist, Collections = cat.Collections, Now = now, Reviews = cat.Reviews, LocalHour = LocalHourFunc(cfg),
            Trending = trendScore,
            HomeOrigins = HomeOriginsOf(users, cfg),
        };
        var ctx = new Context(ds, now, hist, s);
        var corpus = new Corpus(cfg, s, lib, cat.TmdbOf, seerr, cat.Titles, cat.Collections, hist, ctx, now);
        progress?.Report(40);

        // extended mode: TMDb candidates of the liked titles of each targeted account
        var targets = only is null ? users : users.Where(u => u.Id == only).ToList();
        var extCands = await ExploreAccounts(only, targets, cl, corpus, progress, ct).ConfigureAwait(false);

        PutBackPrevious(targets.Select(u => u.Id.ToString("N")).Where(k => !extCands.ContainsKey(k)), corpus);

        // TMDb agreement for the library: TMDb recommendations of liked titles (cache shared with the extended mode)
        var libAgree = await AgreementOf(targets, cl, corpus, ct).ConfigureAwait(false);

        Status.ExternalTitles = cat.Titles.Values.Count(t => t.External);
        ApplySagas(ds, lib, cat.TmdbOf);
        SagaCollections = new Sagas.Result(new Dictionary<string, List<string>>(ds.Collections, StringComparer.Ordinal), new HashSet<string>(ds.Thematic, StringComparer.Ordinal));
        var vec = Core.BuildVectors(cat.Titles, s);
        // dot products kept for the computation (ranking with diversity: ~10× faster, same lists); bounded memory budget,
        // direct computation beyond
        var simIdx = new SimilarityIndex(vec, 8_000_000);
        progress?.Report(60);

        // access rights and Home Screen Sections rows of each account: read first, one account at a time (Jellyfin's library,
        // another plugin); then the accounts are computed in parallel (setting « Threads »)
        // everything that queries Jellyfin or HSS is done here, before the parallel loop (country: server configuration, account)
        // home sections (bounded), read once for the whole computation
        var sections = cfg.Sections();
        var secs = sections.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var prep = Jobs(targets, cfg, s, now);
        var run = new Run
        {
            Cfg = cfg, Settings = s, Library = lib, ListOptions = lo, Seerr = seerr, Histories = hist, UserData = rows, Titles = cat.Titles,
            HiddenTmdb = cat.HiddenTmdb, Lists = lists, Now = now, Dataset = ds, Context = ctx, ExtendedCandidates = extCands,
            LibraryAgreement = libAgree, Vectors = vec, Similarities = simIdx, Sections = secs, MainTop = cfg.MainTop(sections),
            MarkedOffered = sections.Any(x => x.Enabled && x.ProposeMarked), MarkedPresented = cfg.PresentedOffersMarked(sections), Details = _seerr.CachedDetails, Rating = _loc.GetRatingScore,
            OtherVersionsAsked = sections.Any(x => x.Enabled && x.OtherVersionPercent > 0),
        };
        ComputeAccounts(run, prep, progress, ct);
        Finish(only, cfg, lib, vec, hist, cat.Titles, now);
    }

    /// <summary>Every account computed in parallel (setting « Threads »), the snapshot read only; progress from 60 to 100.</summary>
    private void ComputeAccounts(Run run, List<Job> jobs, IProgress<double>? progress, CancellationToken ct)
    {
        int done = 0;
        var po = new ParallelOptions { MaxDegreeOfParallelism = Cpu.Degree, CancellationToken = ct };
        Parallel.ForEach(jobs, po, job =>
        {
            ComputeAccount(run, job);
            progress?.Report(60 + (40.0 * Interlocked.Increment(ref done) / Math.Max(1, jobs.Count)));
        });
    }

    /// <summary>The accounts to compute (excluded ones left out); excluded and deleted accounts are forgotten.</summary>
    private List<User> Accounts(Guid? only)
    {
        // excluded accounts: neither recommendations nor history counted for the household
        var all = _users.GetUsers().ToList();
        var users = all.Where(u => !Excluded(u.Id.ToString("N"))).ToList();
        foreach (var gone in _recs.Keys.Where(Excluded).ToList())
        {
            _recs.TryRemove(gone, out _);
        }

        // accounts deleted from Jellyfin: their lists, offers and showings are forgotten
        var existing = all.Select(u => u.Id.ToString("N")).ToHashSet(StringComparer.Ordinal);
        if (only is null && existing.Count > 0)
        {
            foreach (var gone in _recs.Keys.Where(k => !existing.Contains(k)).ToList())
            {
                _recs.TryRemove(gone, out _);
            }

            // deleted accounts: everything kept about them forgotten, on disk right away, not at the next timer
            _accountData.Retain(existing);
        }

        return users;
    }

    /// <summary>Seerr's snapshot for this computation (read again, reused, or disabled).</summary>
    private async Task<SeerrSnapshot> SeerrFor(Guid? only, CancellationToken ct)
    {
        // Seerr: read again at each full computation; for one account's computation, reused if less than 30 min old (otherwise
        // the requests made since would be seen only at the next full computation, which no longer happens every night)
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
        return _seerr.Pending.AddTo(seerr);
    }

    /// <summary>Every account's history (a working copy; the cached one stays clean), and the user data rows read.</summary>
    private (Dictionary<string, Dictionary<string, Interaction>> Hist, Dictionary<Guid, Dictionary<Guid, UserDataRow>> Rows) Histories(
        Guid? only, List<User> users, LibrarySnapshot lib, PrDates? pr)
    {
        // histories (every account serves: popularity in the household, « watched together »)
        var hist = new Dictionary<string, Dictionary<string, Interaction>>(StringComparer.Ordinal);
        bool needAll = only is null || users.Any(u => !_lastHist.ContainsKey(u.Id.ToString("N")));
        var rows = _userData.ReadAll(needAll ? null : only);   // a single light query for every account
        foreach (var u in users)
        {
            var key = u.Id.ToString("N");
            if (needAll || only == u.Id || !_lastHist.TryGetValue(key, out var h))
            {
                h = _history.Build(u.Id, rows.GetValueOrDefault(u.Id), lib, pr?.First, pr?.Last, pr?.Until ?? 0);
            }

            hist[key] = h.ToDictionary(kv => kv.Key, kv => kv.Value.Copy(), StringComparer.Ordinal);
        }

        // working copy: the Seerr requests added below must not pollute the cache
        _lastHist = hist.ToDictionary(kv => kv.Key, kv => kv.Value.ToDictionary(e => e.Key, e => e.Value.Copy(), StringComparer.Ordinal), StringComparer.Ordinal);
        return (hist, rows);
    }

    /// <summary>Extended mode: TMDb candidates of each targeted account's liked titles (only accounts due, within a time budget).</summary>
    private async Task<Dictionary<string, ExtCandidates>> ExploreAccounts(Guid? only, List<User> targets, SeerrClient? cl, Corpus corpus,
        IProgress<double>? progress, CancellationToken ct)
    {
        var cfg = corpus.Cfg;
        var extCands = new Dictionary<string, ExtCandidates>(StringComparer.Ordinal);
        if (cfg.ExtendedEnabled && cl is not null)
        {
            // at the full computation, the Seerr exploration (the long part) is redone only for the recently active accounts; the
            // others keep their titles outside the library until their next activity
            int activeDays = Math.Clamp(cfg.ExtendedActiveDays, 0, 3650);
            bool Active(Jellyfin.Database.Implementations.Entities.User u)
            {
                var k = u.Id.ToString("N");
                if (only is not null || !_recs.TryGetValue(k, out var prev))
                {
                    return true;
                }

                double lastPlay = corpus.Histories.TryGetValue(k, out var h) && h.Count > 0 ? h.Values.Max(x => Math.Max(x.Last, x.Start)) : 0;
                return Exploration.Due(prev.Extended.Count, prev.Extended.Any(e => e.Row.Length > 0) || !cfg.AnyExternalRow(),
                    prev.ExtendedAt is { } at ? Core.Unix(at) : null, u.LastActivityDate is { } la ? Core.Unix(la) : null, lastPlay, corpus.Now,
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
                // time budget of a full computation: with exploration settings pushed to their maximums, tens of thousands of Seerr
                // calls (33 min measured on the bench); beyond, the remaining accounts keep their previous titles outside the library
                // and stay due: they are explored at the next computation
                if (only is null && DateTime.UtcNow - exploreStart > ExplorationBudget)
                {
                    _log.LogWarning("Reco+: Seerr exploration stopped after {Min} min; {N} account(s) keep their previous titles outside the library until the next computation",
                        ExplorationBudget.TotalMinutes, extTargets.Count - i);
                    break;
                }

                var uk = extTargets[i].Id.ToString("N");
                if (only is not null && _extMemo.TryGetValue(uk, out var memo) && DateTime.UtcNow - memo.At < ExtMemoTtl)
                {
                    extCands[uk] = Reuse(memo.C, corpus, extTargets[i], _loc.GetRatingScore);
                    continue;
                }

                var explored = await ExtendedCandidates(extTargets[i], corpus, cl, ct).ConfigureAwait(false);
                if (_seerr.Down)
                {
                    _log.LogWarning("Reco+: Seerr went down during exploration; {N} account(s) keep their previous titles outside the library", extTargets.Count - i);
                    break; // Seerr gave out along the way: this account and the next ones keep their previous titles outside the library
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
    private async Task<Dictionary<string, Dictionary<string, double>>> AgreementOf(List<User> targets, SeerrClient? cl, Corpus corpus, CancellationToken ct)
    {
        var cfg = corpus.Cfg;
        var libAgree = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        if (cfg.UseTmdbLibrarySignal && cl is not null && corpus.Settings.WTmdbAgreement > 0)
        {
            libAgree = await LibraryAgreement(targets, corpus, cl, ct).ConfigureAwait(false);
        }
        else
        {
            Status.TmdbLibrary = !cfg.UseTmdbLibrarySignal ? "disabled" : !corpus.Seerr.Ok ? "Seerr unavailable" : "zero weight (Engine tab)";
        }

        return libAgree;
    }

    /// <summary>
    /// Each account's access rights, Home Screen Sections rows and country: read one account at a time (Jellyfin's library,
    /// another plugin), before the parallel loop.
    /// </summary>
    private List<Job> Jobs(List<User> targets, Configuration.PluginConfiguration cfg, EngineSettings s, double now)
    {
        bool measured = cfg.TrackImpressions && s.WImpression > 0;   // shown without being opened (what the account really saw)
        Job JobOf(User u)
        {
            var key = u.Id.ToString("N");
            return new Job(u, _history.Accessible(u), RowOptionsOf(cfg, HomeScreenSectionsIntegration.EnabledFor(_services, u.Id)), RegionOf(u, cfg),
                ExtendedFor(key, cfg), measured ? _impressions.For(key, now) : null, _recs.GetValueOrDefault(key));
        }

        var prep = targets.Select(JobOf).ToList();
        foreach (var p in prep)
        {
            p.Rows.SagaMax = s.SagaMax;
        }

        return prep;
    }

    /// <summary>After every account: vectors kept for « More like this », engine status, home activity and the experiment's results, cache saved.</summary>
    private void Finish(Guid? only, Configuration.PluginConfiguration cfg, LibrarySnapshot lib, Dictionary<string, SparseVector> vec,
        Dictionary<string, Dictionary<string, Interaction>> hist, Dictionary<string, Title> titles, double now)
    {
        lock (_vecLock)
        {
            (_library, _genres, _vectors) = (lib, new GenreAgreement(lib.Titles.Values), vec);
        }

        Status.UsersWithRecs = _recs.Count;
        // too old to count for anything: erased, also for the accounts this computation left out
        _impressions.ForgetBefore(now - (ImpressionStore.ForgetDays * Core.Day));
        _ledger.ForgetBefore(now - (Measurement.ForgetDays * Core.Day));
        // an ignored account has no history here: what it was offered or saw before would count as never watched
        Dictionary<string, T> Measured<T>(IReadOnlyDictionary<string, T> all)
            => all.Where(kv => kv.Key == HomeActivity.Anonymous || hist.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        Status.Measure = Measurement.Compute(Measured(_ledger.Snapshot()), hist, titles, now);
        // home activity: forgotten beyond the age kept, then summed up (plays matched with the history)
        if (!cfg.SettingsLost)
        {
            _activity.Expire(cfg.ActivityKeepDays(), cfg.ActivityMaxPerAccount(), now);
        }

        var activity = Measured(_activity.Snapshot());
        double startDays = Math.Clamp(cfg.ActivityStartDays, 1, 60), finishDays = Math.Clamp(cfg.ActivityFinishDays, 1, 180);
        Status.Activity = activity.Values.Any(l => l.Count > 0) ? HomeActivity.Summarize(activity, hist, titles, now, startDays, finishDays) : null;
        (bool, bool) Outcome(string user, HomeActivity.Event e)
            => HomeActivity.Outcome(e, hist.GetValueOrDefault(user)?.GetValueOrDefault(e.Item), titles.GetValueOrDefault(e.Item), startDays, finishDays);
        Status.Experiment = cfg.Experiment?.Analyse(activity, Outcome, now);
        Status.ExperimentPace = new Experiments.Pace(activity, Outcome, now);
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
    /// What the computation knows of the household before exploring: the library and the TMDb identifier of each title, the
    /// accounts' histories, the titles and sagas (those outside the library added as the exploration reads them), Seerr's
    /// snapshot, the shared context, the configuration, the engine settings and the time. The input of the exploration and
    /// of the library's TMDb agreement.
    /// </summary>
    internal sealed record Corpus(Configuration.PluginConfiguration Cfg, EngineSettings Settings, LibrarySnapshot Library,
        Dictionary<string, string> TmdbOf, SeerrSnapshot Seerr, Dictionary<string, Title> Titles, Dictionary<string, List<string>> Collections,
        Dictionary<string, Dictionary<string, Interaction>> Histories, Context Context, double Now)
    {
        /// <summary>The same time as a date (the exploration's day and « released by today »).</summary>
        public DateTime At => Core.Utc(Now);
    }

    /// <summary>
    /// What one computation shares, read-only, with every account it computes (the steps of
    /// <see cref="ComputeAccount"/> read it; nothing in it is written during the parallel loop).
    /// </summary>
    internal sealed class Run
    {
        /// <summary>The configuration of this computation.</summary>
        public required Configuration.PluginConfiguration Cfg { get; init; }

        /// <summary>Engine settings.</summary>
        public required EngineSettings Settings { get; init; }

        /// <summary>Library snapshot.</summary>
        public required LibrarySnapshot Library { get; init; }

        /// <summary>Common filters of the lists.</summary>
        public required ListOptions ListOptions { get; init; }

        /// <summary>Requests and watchlists read from Seerr.</summary>
        public required SeerrSnapshot Seerr { get; init; }

        /// <summary>Every account's history.</summary>
        public required Dictionary<string, Dictionary<string, Interaction>> Histories { get; init; }

        /// <summary>Every account's user data rows.</summary>
        public required Dictionary<Guid, Dictionary<Guid, UserDataRow>> UserData { get; init; }

        /// <summary>Titles of the library and outside it.</summary>
        public required Dictionary<string, Title> Titles { get; init; }

        /// <summary>Titles each account hid (Jellyfin Enhanced).</summary>
        public required Dictionary<string, HashSet<string>> HiddenTmdb { get; init; }

        /// <summary>TMDb lists read for the sections.</summary>
        public required Dictionary<string, TmdbList> Lists { get; init; }

        /// <summary>Time of the computation (Unix seconds).</summary>
        public required double Now { get; init; }

        /// <summary>The same time as a date: every seed and date of an account's computation comes from it, never from the clock.</summary>
        public DateTime At => Core.Utc(Now);

        /// <summary>The engine's dataset.</summary>
        public required Dataset Dataset { get; init; }

        /// <summary>The engine's shared context (each account forks it).</summary>
        public required Context Context { get; init; }

        /// <summary>Candidates outside the library explored per account.</summary>
        public required Dictionary<string, ExtCandidates> ExtendedCandidates { get; init; }

        /// <summary>TMDb agreement of the library titles per account.</summary>
        public required Dictionary<string, Dictionary<string, double>> LibraryAgreement { get; init; }

        /// <summary>Content vectors.</summary>
        public required Dictionary<string, SparseVector> Vectors { get; init; }

        /// <summary>Likeness index.</summary>
        public required SimilarityIndex Similarities { get; init; }

        /// <summary>Active sections by identifier.</summary>
        public required Dictionary<string, HomeSection> Sections { get; init; }

        /// <summary>
        /// Composition of the top of the presented list: that of the main ranking section (« For you » by default); a ranking
        /// section of another composition has its own presented list.
        /// </summary>
        public required ListOptions MainTop { get; init; }

        /// <summary>Some active section offers the library titles the account marked: candidates, excluded by the other sections.</summary>
        public required bool MarkedOffered { get; init; }

        /// <summary>The presented list (and the titles outside the library) includes them: the main ranking section's choice.</summary>
        public required bool MarkedPresented { get; init; }

        /// <summary>Some active section pushes back another version of a watched title: each account's are looked for.</summary>
        public bool OtherVersionsAsked { get; init; }

        /// <summary>Cached Seerr details of a title (kind, TMDb id), read only.</summary>
        public required Func<string, int, SeerrDetails?> Details { get; init; }

        /// <summary>Score of an age rating in a country (Jellyfin's localisation).</summary>
        public required Func<string, string, ParentalRatingScore?> Rating { get; init; }
    }

    /// <summary>
    /// What an account's computation reads from Jellyfin, other plugins and the service before the parallel loop: access
    /// rights, the rows Home Screen Sections shows it (the others reserve no title), its country (release dates of the new
    /// releases row), extended mode for the account, the titles it was shown without opening them (null when not
    /// measured), its previous lists.
    /// </summary>
    internal sealed record Job(User User, HashSet<string> Accessible, RowOptions Rows, RegionGuess Region, bool Extended,
        Dictionary<string, Exposure>? Exposure, UserRecs? Previous);
}
