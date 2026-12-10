using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.RecoPlus.Seerr;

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
