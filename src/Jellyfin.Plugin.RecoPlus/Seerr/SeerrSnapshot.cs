using System;
using System.Collections.Generic;
using System.Linq;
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
