using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.RecoPlus.Data;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Seerr;

/// <summary>Seerr snapshot useful to the engine: account matching and requests.</summary>
public sealed class SeerrSnapshot
{
    /// <summary>Compte Jellyfin (« N ») → compte Seerr.</summary>
    public Dictionary<string, int> UserMap { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Jellyfin account (« N ») → the requests of this account.</summary>
    public Dictionary<string, List<SeerrRequest>> RequestsByUser { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Jellyfin account (« N ») → the Seerr watchlist of this account.</summary>
    public Dictionary<string, List<SeerrWatch>> WatchlistByUser { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Requested « movie:123 » keys (all accounts), to exclude from the extended mode what is already under way.</summary>
    public HashSet<string> Requested { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Titles this account already wants (« movie:123 »): its requests not declined and its watchlist. Never to offer it
    /// outside the library, whether their detail page is cached or not.
    /// </summary>
    public HashSet<string> Wished(string jellyfinUser)
    {
        var res = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in RequestsByUser.GetValueOrDefault(jellyfinUser) ?? new List<SeerrRequest>())
        {
            if (r.RequestStatus != 3)
            {
                res.Add(r.MediaType + ":" + r.TmdbId);
            }
        }

        foreach (var w in WatchlistByUser.GetValueOrDefault(jellyfinUser) ?? new List<SeerrWatch>())
        {
            res.Add(w.MediaType + ":" + w.TmdbId);
        }

        return res;
    }

    /// <summary>Version of Seerr.</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>Read succeeded.</summary>
    public bool Ok { get; init; }

    /// <summary>Readable status (packed: <see cref="Texts.Pack"/>).</summary>
    public string Status { get; init; } = "disabled";

    /// <summary>Time of the read.</summary>
    public DateTime At { get; init; } = DateTime.UtcNow;
}

/// <summary>TMDb list in cache (on disk between two starts).</summary>
public sealed class CachedList
{
    public DateTime At { get; set; }

    public List<SeerrResult> Items { get; set; } = new();
}

/// <summary>File of the cached lists.</summary>
public sealed class ListCacheFile
{
    public Dictionary<string, CachedList> Related { get; set; } = new(StringComparer.Ordinal);

    public Dictionary<string, CachedList> Lists { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>Access to Seerr: configuration, cache of detail pages (disk, 14 days), TMDb recommendations (3 days).</summary>
public sealed class SeerrService
{
    private static readonly TimeSpan DetailsTtl = TimeSpan.FromDays(14);
    private static readonly TimeSpan RelatedTtl = TimeSpan.FromDays(3);

    // detail page not found (404): not asked again for 7 days; other failure (timeout, Seerr error): for 1 hour
    private static readonly TimeSpan MissingTtl = TimeSpan.FromDays(7);
    private static readonly TimeSpan FailedTtl = TimeSpan.FromHours(1);

    // exploration lists: discovery 3 days, sagas and filmographies 7 days (they change little)
    private static readonly TimeSpan DiscoverTtl = TimeSpan.FromDays(3);
    private static readonly TimeSpan StableListTtl = TimeSpan.FromDays(7);
    private static readonly TimeSpan ListTtl = TimeSpan.FromHours(6);   // trending, popular, upcoming
    private readonly IHttpClientFactory _http;
    private readonly SecretStore _secrets;
    private readonly ILogger<SeerrService> _log;
    private readonly ConcurrentDictionary<string, SeerrDetails> _details = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (DateTime At, List<SeerrResult> Items)> _related = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTime> _failed = new(StringComparer.Ordinal);   // detail page or list → retry possible after
    private readonly ConcurrentDictionary<string, (DateTime At, List<SeerrResult> Items)> _lists = new(StringComparer.Ordinal);
    // Seerr also serves the users (Jellyfin Enhanced): Reco+ never has more than 2 calls in progress, and no more than N
    // per second (adjustable), so as not to clog its queue toward TMDb
    private readonly SemaphoreSlim _throttle = new(2);
    private long _nextCall;
    private readonly object _loadLock = new();
    private volatile bool _loaded;
    private int _dirty;
    private int _listsDirty;

    // circuit breaker: after a few failures in a row « Seerr does not answer » (timeout, connection refused, 5xx error),
    // no call at all for a few minutes, instead of waiting 20 s per detail page or list (hundreds per computation)
    private const int MaxStrikes = 3;
    private static readonly TimeSpan DownFor = TimeSpan.FromMinutes(5);
    private int _strikes;
    private long _downUntil;

    public SeerrService(IHttpClientFactory http, SecretStore secrets, ILogger<SeerrService> log)
    {
        _http = http;
        _secrets = secrets;
        _log = log;
    }

    /// <summary>Last snapshot.</summary>
    public SeerrSnapshot Last { get; private set; } = new();

    /// <summary>True if Seerr is on and configured.</summary>
    public bool Configured
    {
        get
        {
            var c = Plugin.Instance?.Configuration;
            return c is not null && c.SeerrEnabled && !string.IsNullOrWhiteSpace(c.SeerrUrl) && _secrets.GetFor(SecretStore.SeerrApiKey, c.SeerrUrl) is not null;
        }
    }

    private static string CacheDir => Path.Join(Plugin.Instance!.DataFolderPath, "jellyseerr");

    /// <summary>Client ready to use (clear exception if misconfigured).</summary>
    public SeerrClient Client()
    {
        var c = Plugin.Instance!.Configuration;
        var http = _http.CreateClient(SeerrClient.HttpName);
        http.Timeout = TimeSpan.FromSeconds(20);
        http.MaxResponseContentBufferSize = SeerrClient.MaxResponseBytes;
        // the key goes only to the address it was typed for
        return new SeerrClient(http, c.SeerrUrl, _secrets.GetFor(SecretStore.SeerrApiKey, c.SeerrUrl) ?? string.Empty);
    }

    /// <summary>Reads accounts and requests. Never fails: returns a « not available » snapshot on a problem.</summary>
    public async Task<SeerrSnapshot> RefreshAsync(CancellationToken ct)
    {
        if (!Configured)
        {
            return Last = new SeerrSnapshot { Status = "disabled or not configured" };
        }

        // circuit breaker open: no waiting, the last successful read stays served
        if (Down)
        {
            return Last.Ok ? Last : Last = new SeerrSnapshot { Status = "not responding (new attempt in a few minutes)" };
        }

        try
        {
            var cl = Client();
            var version = await cl.CheckAsync(ct).ConfigureAwait(false);
            var users = await cl.UsersAsync(ct).ConfigureAwait(false);
            var reqs = await cl.RequestsAsync(ct).ConfigureAwait(false);
            var map = users.GroupBy(u => u.JellyfinUserId).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
            var rev = map.ToDictionary(kv => kv.Value, kv => kv.Key);
            var byUser = new Dictionary<string, List<SeerrRequest>>(StringComparer.Ordinal);
            foreach (var r in reqs)
            {
                if (rev.TryGetValue(r.RequestedBy, out var jf))
                {
                    if (!byUser.TryGetValue(jf, out var l))
                    {
                        byUser[jf] = l = new();
                    }

                    l.Add(r);
                }
            }

            // watchlists: optional (Seerr version without this route, rights) — a failure cuts nothing else
            var watch = new Dictionary<string, List<SeerrWatch>>(StringComparer.Ordinal);
            int watchErrors = 0;
            foreach (var (jf, sid) in map)
            {
                try
                {
                    var w = await cl.WatchlistAsync(sid, ct).ConfigureAwait(false);
                    if (w.Count > 0)
                    {
                        watch[jf] = w;
                    }
                }
                catch (Exception ex) when (ex is SeerrException or HttpRequestException or JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
                {
                    watchErrors++;
                    if (Unreachable(ex, ct))
                    {
                        break; // Seerr no longer answers: no point waiting 20 s per account
                    }
                }
            }

            return Last = new SeerrSnapshot
            {
                UserMap = map,
                RequestsByUser = byUser,
                WatchlistByUser = watch,
                Requested = reqs.Where(r => r.RequestStatus is 1 or 2).Select(r => r.MediaType + ":" + r.TmdbId).ToHashSet(StringComparer.Ordinal),
                Version = version,
                Ok = true,
                Status = watchErrors > 0
                    ? Texts.Pack("connected (v{0}) — {1} linked accounts, {2} requests, {3} watchlisted titles ({4} unreadable lists)", version, map.Count, reqs.Count, watch.Values.Sum(l => l.Count), watchErrors)
                    : Texts.Pack("connected (v{0}) — {1} linked accounts, {2} requests, {3} watchlisted titles", version, map.Count, reqs.Count, watch.Values.Sum(l => l.Count)),
            };
        }
        catch (Exception ex) when (ex is SeerrException or HttpRequestException or TaskCanceledException or JsonException)
        {
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            Failed(ex, ct);
            _log.LogWarning("Reco+: Seerr unavailable ({Msg}) — recommendations computed without it", ex.Message);
            return Last = new SeerrSnapshot { Status = Texts.Pack("unavailable: {0}", SeerrException.TextOf(ex)) };
        }
    }

    private void EnsureLoaded()
    {
        if (_loaded)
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
                var fresh = (Data.JsonFile.Read<List<SeerrDetails>>(Path.Join(CacheDir, "fiches.json"), 256L * 1024 * 1024) ?? new())
                    .Where(d => DateTime.UtcNow - d.FetchedAt < DetailsTtl);
                foreach (var d in fresh)
                {
                    _details[d.MediaType + ":" + d.TmdbId] = d;
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _log.LogWarning("Reco+: unreadable Seerr details cache, kept as .unreadable, starting from scratch");
            }

            // TMDb lists: kept between two starts (otherwise the whole exploration is read again after a restart)
            try
            {
                if (Data.JsonFile.Read<ListCacheFile>(Path.Join(CacheDir, "listes.json"), 256L * 1024 * 1024) is { } lc)
                {
                    var now = DateTime.UtcNow;
                    foreach (var (k, l) in lc.Related)
                    {
                        if (l?.Items is not null && now - l.At < RelatedTtl)
                        {
                            _related[k] = (l.At, l.Items);
                        }
                    }

                    foreach (var (k, l) in lc.Lists)
                    {
                        if (l?.Items is not null && now - l.At < StableListTtl)
                        {
                            _lists[k] = (l.At, l.Items);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
            {
                _log.LogWarning("Reco+: unreadable Seerr lists cache ({Type}), kept as .unreadable, starting from scratch", ex.GetType().Name);
            }

            _loaded = true;
        }
    }

    /// <summary>Saves the cache of detail pages, only if it changed (expired pages removed along the way).</summary>
    public void SaveCache()
    {
        // one save at a time: full computation, one-account computation and calibration dataset may overlap
        lock (_saveLock)
        {
            SaveCacheLocked();
        }
    }

    private readonly object _saveLock = new();

    private void SaveCacheLocked()
    {
        EnsureLoaded(); // never overwrite on disk caches not read back yet
        var now = DateTime.UtcNow;
        foreach (var (k, d) in _details)
        {
            if (now - d.FetchedAt >= DetailsTtl && _details.TryRemove(k, out _))
            {
                Interlocked.Exchange(ref _dirty, 1);
            }
        }

        foreach (var (k, until) in _failed)
        {
            if (until <= now)
            {
                _failed.TryRemove(k, out _);
            }
        }

        foreach (var (k, l) in _lists)
        {
            if (now - l.At > StableListTtl && _lists.TryRemove(k, out _))
            {
                Interlocked.Exchange(ref _listsDirty, 1);
            }
        }

        foreach (var (k, l) in _related)
        {
            if (now - l.At > RelatedTtl && _related.TryRemove(k, out _))
            {
                Interlocked.Exchange(ref _listsDirty, 1);
            }
        }

        if (Interlocked.Exchange(ref _listsDirty, 0) == 1)
        {
            try
            {
                var lf = Path.Join(CacheDir, "listes.json");
                var file = new ListCacheFile
                {
                    Related = _related.ToDictionary(kv => kv.Key, kv => new CachedList { At = kv.Value.At, Items = kv.Value.Items }, StringComparer.Ordinal),
                    Lists = _lists.ToDictionary(kv => kv.Key, kv => new CachedList { At = kv.Value.At, Items = kv.Value.Items }, StringComparer.Ordinal),
                };
                JsonFile.Write(lf, file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Interlocked.Exchange(ref _listsDirty, 1);
                _log.LogWarning(ex, "Reco+: could not write the Seerr lists cache");
            }
        }

        if (Interlocked.Exchange(ref _dirty, 0) == 0)
        {
            return;
        }

        try
        {
            JsonFile.Write(Path.Join(CacheDir, "fiches.json"), _details.Values.ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Interlocked.Exchange(ref _dirty, 1);
            _log.LogWarning(ex, "Reco+: could not write the Seerr cache");
        }
    }

    // a slot (2 calls at most in progress) then the pace (calls spaced 1/N s apart); the slot is given back by the caller
    private async Task SlotAsync(CancellationToken ct)
    {
        await _throttle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            int rate = Math.Clamp(Plugin.Instance?.Configuration.SeerrRate ?? 8, 1, 50);
            long gap = TimeSpan.TicksPerSecond / rate, now = DateTime.UtcNow.Ticks, slot;
            while (true)
            {
                long next = Interlocked.Read(ref _nextCall);
                slot = Math.Max(now, next);
                if (Interlocked.CompareExchange(ref _nextCall, slot + gap, next) == next)
                {
                    break;
                }
            }

            if (slot > now)
            {
                await Task.Delay(TimeSpan.FromTicks(slot - now), ct).ConfigureAwait(false);
            }
        }
        catch
        {
            _throttle.Release(); // cancelled while waiting its turn: the slot is given back here
            throw;
        }
    }

    /// <summary>Seerr no longer answers (circuit breaker open): calls are skipped until the delay ends.</summary>
    public bool Down => DateTime.UtcNow.Ticks < Interlocked.Read(ref _downUntil);

    // Seerr unreachable or down (not a detail page not found nor an unreadable answer)
    private static bool Unreachable(Exception ex, CancellationToken ct)
        => ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested)
            || ex is SeerrException { Status: >= System.Net.HttpStatusCode.InternalServerError };

    private void Answered() => Interlocked.Exchange(ref _strikes, 0);

    private void Failed(Exception ex, CancellationToken ct)
    {
        if (!Unreachable(ex, ct))
        {
            Answered(); // Seerr answered (404, unexpected JSON…): it is reachable
            return;
        }

        if (Interlocked.Increment(ref _strikes) >= MaxStrikes && !Down)
        {
            Interlocked.Exchange(ref _downUntil, (DateTime.UtcNow + DownFor).Ticks);
            Interlocked.Exchange(ref _strikes, 0);
            _log.LogWarning("Reco+: Seerr is not responding ({Msg}); calls suspended for {Min} min, computation continues without it", ex.Message, DownFor.TotalMinutes);
        }
    }

    // timeout at Seerr (HttpClient): a failure like any other, unless it is the computation that is cancelled
    private static bool Transient(Exception ex, CancellationToken ct)
        => ex is SeerrException or HttpRequestException or JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested);

    /// <summary>Detail page already in cache (no network call), or null.</summary>
    public SeerrDetails? CachedDetails(string mediaType, int tmdbId)
    {
        EnsureLoaded();
        return _details.TryGetValue(mediaType + ":" + tmdbId, out var d) ? d : null;
    }

    /// <summary>Detail page (cache 14 days). Null if unavailable.</summary>
    /// <param name="requireVotes">Read again a cached detail page that does not have the number of votes yet (old version).</param>
    /// <param name="requireLocalReleases">Read again a cached film page that does not have release dates per country yet (old version).</param>
    public async Task<SeerrDetails?> DetailsAsync(SeerrClient cl, string mediaType, int tmdbId, CancellationToken ct, bool requireVotes = false, bool requireLocalReleases = false)
    {
        EnsureLoaded();
        var key = mediaType + ":" + tmdbId;
        if (_details.TryGetValue(key, out var d) && DateTime.UtcNow - d.FetchedAt < DetailsTtl && d.Format >= SeerrDetails.MinFormat(mediaType)
            && (!requireVotes || d.VoteCount is not null) && (!requireLocalReleases || mediaType != "movie" || d.LocalReleases is not null))
        {
            return d;
        }

        if (_failed.TryGetValue(key, out var until) && until > DateTime.UtcNow)
        {
            return d; // recent failure: no new call (cached detail page without votes, or nothing)
        }

        if (Down)
        {
            return d;
        }

        await SlotAsync(ct).ConfigureAwait(false);
        try
        {
            if (Down)
            {
                return d;
            }

            d = await cl.DetailsAsync(mediaType, tmdbId, Plugin.Instance!.Configuration.TmdbLanguage(), ct).ConfigureAwait(false);
            Answered();
            _details[key] = d;
            _failed.TryRemove(key, out _);
            Interlocked.Exchange(ref _dirty, 1);
            return d;
        }
        catch (Exception ex) when (Transient(ex, ct))
        {
            Failed(ex, ct);
            _failed[key] = DateTime.UtcNow + (ex is SeerrException { Status: System.Net.HttpStatusCode.NotFound } ? MissingTtl : FailedTtl);
            _log.LogDebug("Reco+: details {Key} unavailable ({Msg})", key, ex.Message);
            return null;
        }
        finally
        {
            _throttle.Release();
        }
    }

    /// <summary>TMDb recommendations + similar titles of a title, on <paramref name="pages"/> pages each (cache 3 days).</summary>
    public async Task<List<SeerrResult>> RelatedAsync(SeerrClient cl, string mediaType, int tmdbId, int pages, CancellationToken ct)
    {
        EnsureLoaded();
        pages = Math.Clamp(pages, 1, 10);
        var key = mediaType + ":" + tmdbId + ":" + pages;
        if (_related.TryGetValue(key, out var r) && DateTime.UtcNow - r.At < RelatedTtl)
        {
            return r.Items;
        }

        var all = new List<SeerrResult>();
        bool anyOk = false;
        foreach (var rel in new[] { "recommendations", "similar" })
        {
            for (int page = 1; page <= pages; page++)
            {
                int got = 0;
                if (Down)
                {
                    break;
                }

                await SlotAsync(ct).ConfigureAwait(false);
                try
                {
                    if (Down)
                    {
                        break;
                    }

                    var items = await cl.RelatedAsync(mediaType, tmdbId, rel, Plugin.Instance!.Configuration.TmdbLanguage(), page, ct).ConfigureAwait(false);
                    Answered();
                    got = items.Count;
                    anyOk = true;
                    all.AddRange(items);
                }
                catch (Exception ex) when (Transient(ex, ct))
                {
                    Failed(ex, ct);
                    _log.LogDebug("Reco+: {Rel} of {Key} (page {Page}) unavailable ({Msg})", rel, key, page, ex.Message);
                }
                finally
                {
                    _throttle.Release();
                }

                if (got == 0)
                {
                    break; // empty or failed page: no next page
                }
            }
        }

        // everything failed (Seerr unreachable): nothing in cache, retried at the next computation
        if (anyOk)
        {
            _related[key] = (DateTime.UtcNow, all);
            Interlocked.Exchange(ref _listsDirty, 1);
        }

        return all;
    }

    /// <summary>A TMDb discovery page (cache 3 days, shared between accounts).</summary>
    public Task<List<SeerrResult>> DiscoverAsync(SeerrClient cl, string mediaType, IReadOnlyDictionary<string, string> query, int page, CancellationToken ct)
        => CachedListAsync(
            "d:" + mediaType + ":" + page + ":" + string.Join("&", query.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value)),
            DiscoverTtl, c => cl.DiscoverAsync(mediaType, query, page, c), ct);

    /// <summary>A page of a TMDb list (trending, popular, upcoming); cache 6 hours, shared between accounts.</summary>
    public Task<List<SeerrResult>> ListAsync(SeerrClient cl, string list, string query, string defaultType, int page, CancellationToken ct, string? original = null)
    {
        var lang = Plugin.Instance?.Configuration.TmdbLanguage() ?? "en";
        // discovery: every original language (SeerrClient.ListAsync), or the one asked; a key distinct from the old one,
        // filtered by the server's language, so as not to take it from the disk cache
        var key = list is "movies" or "tv" ? "L" + (original ?? "all") + ":" : "L:";
        return CachedListAsync(key + list + "?" + query + ":" + page + ":" + lang, ListTtl, c => cl.ListAsync(list, query, defaultType, lang, page, c, original), ct);
    }

    /// <summary>Films of a TMDb saga (cache 7 days).</summary>
    public Task<List<SeerrResult>> CollectionAsync(SeerrClient cl, int collectionId, CancellationToken ct)
        => CachedListAsync("c:" + collectionId, StableListTtl, c => cl.CollectionAsync(collectionId, c), ct);

    /// <summary>
    /// Titles directed, created or written by a person (cache 7 days; key « pw: » since 1.0.48, the lists from before did
    /// not have each work's genres).
    /// </summary>
    public Task<List<SeerrResult>> PersonWorksAsync(SeerrClient cl, int personId, CancellationToken ct)
        => CachedListAsync("pw:" + personId, StableListTtl, c => cl.PersonWorksAsync(personId, c), ct);

    // list in cache, otherwise a call (at most 4 at once); a failure is remembered (404: 7 days, otherwise 1 h) and gives an empty list
    private async Task<List<SeerrResult>> CachedListAsync(string key, TimeSpan ttl, Func<CancellationToken, Task<List<SeerrResult>>> fetch, CancellationToken ct)
    {
        EnsureLoaded();
        var now = DateTime.UtcNow;
        if (_lists.TryGetValue(key, out var hit) && now - hit.At < ttl)
        {
            return hit.Items;
        }

        if (_failed.TryGetValue("l:" + key, out var until) && until > now)
        {
            return new List<SeerrResult>();
        }

        if (Down)
        {
            return new List<SeerrResult>();
        }

        await SlotAsync(ct).ConfigureAwait(false);
        try
        {
            if (Down)
            {
                return new List<SeerrResult>();
            }

            var items = await fetch(ct).ConfigureAwait(false);
            Answered();
            _lists[key] = (DateTime.UtcNow, items);
            Interlocked.Exchange(ref _listsDirty, 1);
            return items;
        }
        catch (Exception ex) when (Transient(ex, ct))
        {
            Failed(ex, ct);
            _failed["l:" + key] = DateTime.UtcNow + (ex is SeerrException { Status: System.Net.HttpStatusCode.NotFound } ? MissingTtl : FailedTtl);
            _log.LogDebug("Reco+: list {Key} unavailable ({Msg})", key, ex.Message);
            return new List<SeerrResult>();
        }
        finally
        {
            _throttle.Release();
        }
    }
}
