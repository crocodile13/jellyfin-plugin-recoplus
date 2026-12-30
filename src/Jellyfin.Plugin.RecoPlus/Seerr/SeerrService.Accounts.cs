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

        // the whole reading in a bounded time: page after page just under the timeout, the computation would wait for hours
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(RefreshBudget);
        var stop = budget.Token;
        try
        {
            var cl = Client();
            var version = await cl.CheckAsync(stop).ConfigureAwait(false);
            var users = await cl.UsersAsync(stop).ConfigureAwait(false);
            var reqs = await cl.RequestsAsync(stop).ConfigureAwait(false);
            var map = users.GroupBy(u => u.JellyfinUserId).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
            var rev = map.GroupBy(kv => kv.Value).ToDictionary(g => g.Key, g => g.First().Key);   // one identifier for two accounts: never Seerr's, never a failure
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

            var (watch, watchErrors) = await WatchlistsAsync(cl, map, ct, stop).ConfigureAwait(false);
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
        catch (Exception ex) when (ex is SeerrException or HttpRequestException or OperationCanceledException or JsonException)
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

    /// <summary>
    /// Watchlists of the linked accounts, and how many could not be read. Optional (Seerr version without this route,
    /// rights): a failure cuts nothing else.
    /// </summary>
    /// <param name="cl">Client.</param>
    /// <param name="map">Jellyfin account → Seerr account.</param>
    /// <param name="ct">Cancellation of the computation: goes up.</param>
    /// <param name="stop">The same, or the time allowed for the reading: what is read so far is kept.</param>
    private static async Task<(Dictionary<string, List<SeerrWatch>> Watch, int Errors)> WatchlistsAsync(SeerrClient cl, Dictionary<string, int> map, CancellationToken ct, CancellationToken stop)
    {
        var watch = new Dictionary<string, List<SeerrWatch>>(StringComparer.Ordinal);
        int errors = 0;
        foreach (var (jf, sid) in map)
        {
            try
            {
                var w = await cl.WatchlistAsync(sid, stop).ConfigureAwait(false);
                if (w.Count > 0)
                {
                    watch[jf] = w;
                }
            }
            catch (Exception ex) when (Transient(ex, ct))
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
