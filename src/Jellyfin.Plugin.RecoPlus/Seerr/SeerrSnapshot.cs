using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Seerr;

/// <summary>Seerr snapshot useful to the engine: account matching and requests.</summary>
public sealed record SeerrSnapshot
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
        // a declined request (status 3) does not count
        var requested = (RequestsByUser.GetValueOrDefault(jellyfinUser) ?? new List<SeerrRequest>()).Where(r => r.RequestStatus != 3).Select(r => r.MediaType + ":" + r.TmdbId);
        var watched = (WatchlistByUser.GetValueOrDefault(jellyfinUser) ?? new List<SeerrWatch>()).Select(w => w.MediaType + ":" + w.TmdbId);
        return requested.Concat(watched).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Version of Seerr.</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>Read succeeded.</summary>
    public bool Ok { get; init; }

    /// <summary>
    /// Something was read, now or before a failure (<see cref="Ok"/> false): what the accounts asked for stays true while
    /// Seerr does not answer.
    /// </summary>
    public bool Known => Ok || UserMap.Count > 0;

    /// <summary>Whether Seerr answered; null = not asked yet (server just started, only a computation reads Seerr).</summary>
    public bool? Answered => Server.Length == 0 ? null : Ok;

    /// <summary>Address it was read from: another server's accounts and requests say nothing about this one.</summary>
    public string Server { get; init; } = string.Empty;

    /// <summary>Readable status (packed: <see cref="Texts.Pack"/>).</summary>
    public string Status { get; init; } = "disabled";

    /// <summary>Time of the read.</summary>
    public DateTime At { get; init; } = DateTime.UtcNow;
}
