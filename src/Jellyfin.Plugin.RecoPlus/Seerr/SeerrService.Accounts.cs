using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Seerr;

/// <summary>Accounts, requests and watchlists of Seerr (the detail pages and lists of TMDb: the other part).</summary>
public sealed partial class SeerrService
{
    /// <summary>Longest reading of the accounts, requests and watchlists together (a large Seerr: a few seconds).</summary>
    private static readonly TimeSpan RefreshBudget = TimeSpan.FromMinutes(5);

    /// <summary>Titles requested through Reco+ that <see cref="Last"/> may not hold yet.</summary>
    public PendingRequests Pending { get; } = new();

    /// <summary>
    /// Reads accounts and requests. Never fails: on a problem, what the last successful reading of this server gave, marked
    /// as not available.
    /// </summary>
    public async Task<SeerrSnapshot> RefreshAsync(CancellationToken ct)
    {
        if (!Configured)
        {
            return Last = new SeerrSnapshot { Status = "disabled or not configured" };
        }

        var server = Plugin.Instance!.Configuration.SeerrUrl;
        var before = Last.Server == server ? Last : new SeerrSnapshot { Server = server };
        // circuit breaker open: no waiting, the last successful read stays served
        if (Down)
        {
            return Last = before.Ok ? before : before with { Status = "not responding (new attempt in a few minutes)" };
        }

        // the whole reading in a bounded time: page after page just under the timeout, the computation would wait for hours
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(RefreshBudget);
        var stop = budget.Token;
        var started = DateTime.UtcNow;
        try
        {
            var cl = Client();
            var version = await cl.CheckAsync(stop).ConfigureAwait(false);
            var users = await cl.UsersAsync(stop).ConfigureAwait(false);
            var reqs = await cl.RequestsAsync(stop).ConfigureAwait(false);
            var map = users.GroupBy(u => u.JellyfinUserId).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
            var rev = map.GroupBy(kv => kv.Value).ToDictionary(g => g.Key, g => g.First().Key);   // one identifier for two accounts: never Seerr's, never a failure
            var byUser = reqs.Where(r => rev.ContainsKey(r.RequestedBy)).GroupBy(r => rev[r.RequestedBy], StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

            var (watch, watchErrors) = await WatchlistsAsync(cl, map, before.WatchlistByUser, ct, stop).ConfigureAwait(false);
            Pending.ReadSince(started);
            return Last = new SeerrSnapshot
            {
                Server = server,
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
        catch (Exception ex) when (ex is SeerrException or HttpRequestException or OperationCanceledException or JsonException)
        {
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            Failed(ex, ct);
            _log.LogWarning("Reco+: Seerr unavailable ({Msg}) — recommendations computed without it", ex.Message);
            return Last = before with { Ok = false, Status = Texts.Pack("unavailable: {0}", SeerrException.TextOf(ex)) };
        }
    }

    /// <summary>
    /// Watchlists of the linked accounts, and how many could not be read. Optional (Seerr version without this route,
    /// rights): a failure cuts nothing else, and the list read before stays.
    /// </summary>
    /// <param name="cl">Client.</param>
    /// <param name="map">Jellyfin account → Seerr account.</param>
    /// <param name="before">Lists of the last reading.</param>
    /// <param name="ct">Cancellation of the computation: goes up.</param>
    /// <param name="stop">The same, or the time allowed for the reading: what is read so far is kept.</param>
    private static async Task<(Dictionary<string, List<SeerrWatch>> Watch, int Errors)> WatchlistsAsync(SeerrClient cl, Dictionary<string, int> map,
        Dictionary<string, List<SeerrWatch>> before, CancellationToken ct, CancellationToken stop)
    {
        var watch = before.Where(kv => map.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        int errors = 0;
        foreach (var (jf, sid) in map)
        {
            try
            {
                var w = await cl.WatchlistAsync(sid, stop).ConfigureAwait(false);
                watch[jf] = w;
            }
            catch (Exception ex) when (SeerrClient.Transient(ex, ct))
            {
                errors++;
                if (stop.IsCancellationRequested || Unreachable(ex, ct))
                {
                    break; // Seerr no longer answers: no point waiting 20 s per account
                }
            }
        }

        return (watch, errors);
    }
}
