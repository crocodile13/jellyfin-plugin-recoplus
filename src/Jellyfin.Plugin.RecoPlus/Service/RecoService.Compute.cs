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

        // client only if Seerr answers: further down, « cl not null » means « Seerr available »
        var cl = seerr.Ok ? _seerr.Client() : null;
        var (titles, colls, tmdbOf, reviews, hiddenTmdb) = await Assemble(lib, hist, users, seerr, cl, only is null, cfg, ct).ConfigureAwait(false);

        // TMDb lists of the moment (trending, popular, upcoming): dedicated rows, and trends in the popularity
        var (lists, trendScore) = cl is not null
            ? await TmdbListsAsync(cl, lib, titles, colls, cfg, LocalLanguages(users, cfg), ct).ConfigureAwait(false)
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
            Titles = titles, Users = hist, Collections = colls, Now = now, Reviews = reviews, LocalHour = LocalHourFunc(cfg),
            Trending = trendScore,
            HomeOrigins = HomeOriginsOf(users, cfg),
        };
        var ctx = new Context(ds, now, hist, s);
        progress?.Report(40);

        // extended mode: TMDb candidates of the liked titles of each targeted account
        var targets = only is null ? users : users.Where(u => u.Id == only).ToList();
        var extCands = await ExploreAccounts(only, targets, cl, ctx, lib, tmdbOf, seerr, titles, colls, hist, now, cfg, progress, ct).ConfigureAwait(false);

        // TMDb agreement for the library: TMDb recommendations of liked titles (cache shared with the extended mode)
        var libAgree = await AgreementOf(targets, cl, ctx, lib, tmdbOf, seerr, s, cfg, ct).ConfigureAwait(false);

        Status.ExternalTitles = titles.Values.Count(t => t.External);
        ApplySagas(ds, lib, tmdbOf);
        SagaCollections = new Sagas.Result(new Dictionary<string, List<string>>(ds.Collections, StringComparer.Ordinal), new HashSet<string>(ds.Thematic, StringComparer.Ordinal));
        var vec = Core.BuildVectors(titles, s);
        // dot products kept for the computation (ranking with diversity: ~10× faster, same lists); bounded memory budget,
        // direct computation beyond
        var simIdx = new SimilarityIndex(vec, 8_000_000);
        progress?.Report(60);

        int done = 0;
        // access rights and Home Screen Sections rows of each account: read first, one account at a time (Jellyfin's library,
        // another plugin); then the accounts are computed in parallel (setting « Threads »)
        // everything that queries Jellyfin or HSS is done here, before the parallel loop (country: server configuration, account)
        // home sections (bounded), read once for the whole computation
        var sections = cfg.Sections();
        var secs = sections.ToDictionary(x => x.Id, StringComparer.Ordinal);
        // composition of the top of the presented list (« For you » by default); a ranking section of another composition has
        // its own presented list
        var mainTop = cfg.MainTop(sections);
        var prep = Jobs(targets, cfg, s, now);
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

            // deleted accounts: forgotten on disk right away, not at the next timer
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
        return seerr;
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
                h = _history.Build(u.Id, rows.GetValueOrDefault(u.Id), lib, pr?.First, pr?.Last);
            }

            hist[key] = h.ToDictionary(kv => kv.Key, kv => kv.Value.Copy(), StringComparer.Ordinal);
        }

        // working copy: the Seerr requests added below must not pollute the cache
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

                double lastPlay = hist.TryGetValue(k, out var h) && h.Count > 0 ? h.Values.Max(x => Math.Max(x.Last, x.Start)) : 0;
                return Exploration.Due(prev.Extended.Count, prev.Extended.Any(e => e.Row.Length > 0) || !cfg.AnyExternalRow(),
                    prev.ExtendedAt is { } at ? Core.Unix(at) : null, u.LastActivityDate is { } la ? Core.Unix(la) : null, lastPlay, now,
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
                    extCands[uk] = Reuse(memo.C, hist.GetValueOrDefault(uk), lib, seerr, seerr.Wished(uk), titles, colls, cfg);
                    continue;
                }

                var explored = await ExtendedCandidates(extTargets[i], ctx, lib, tmdbOf, seerr, cl, titles, colls, cfg, ct).ConfigureAwait(false);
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
        // home activity: forgotten beyond the age kept, then summed up (plays matched with the history)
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

    /// <summary>
    /// What an account's computation reads from Jellyfin, other plugins and the service before the parallel loop: access
    /// rights, the rows Home Screen Sections shows it (the others reserve no title), its country (release dates of the new
    /// releases row), extended mode for the account, the titles it was shown without opening them (null when not
    /// measured), its previous lists.
    /// </summary>
    private sealed record Job(User User, HashSet<string> Accessible, RowOptions Rows, RegionGuess Region, bool Extended,
        Dictionary<string, Exposure>? Exposure, UserRecs? Previous);
}
