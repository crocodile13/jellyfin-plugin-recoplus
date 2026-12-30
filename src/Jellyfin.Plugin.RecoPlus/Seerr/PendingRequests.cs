using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.RecoPlus.Seerr;

/// <summary>
/// Titles just requested through Reco+: a computation under way, or one that reuses the last reading of Seerr, does not know
/// them and would offer them again. Kept until a reading of the requests that started afterwards.
/// </summary>
public sealed class PendingRequests
{
    private readonly ConcurrentDictionary<string, DateTime> _at = new(StringComparer.Ordinal);

    /// <summary>Remembers a request (« movie:123 »).</summary>
    public void Add(string key) => _at[key] = DateTime.UtcNow;

    /// <summary>Whether the title was requested since the last reading.</summary>
    public bool Contains(string key) => _at.ContainsKey(key);

    /// <summary>A reading of every request, started at <paramref name="started"/>, succeeded: it holds what was requested before.</summary>
    public void ReadSince(DateTime started)
    {
        foreach (var known in _at.Where(kv => kv.Value < started).ToList())
        {
            _at.TryRemove(known);   // this value only: requested again meanwhile, it stays
        }
    }

    /// <summary>The snapshot with these requests, so that no account is offered them.</summary>
    public SeerrSnapshot AddTo(SeerrSnapshot snapshot)
        => _at.IsEmpty ? snapshot : snapshot with { Requested = new HashSet<string>(snapshot.Requested.Concat(_at.Keys), StringComparer.Ordinal) };
}
