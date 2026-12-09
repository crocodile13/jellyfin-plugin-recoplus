using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Database.Implementations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>What Jellyfin knows of an account for an item (aggregated if several keys).</summary>
public sealed class UserDataRow
{
    public Guid UserId { get; init; }

    public Guid ItemId { get; init; }

    public bool Played { get; set; }

    public bool Favorite { get; set; }

    public int PlayCount { get; set; }

    public long Position { get; set; }

    public DateTime? LastPlayed { get; set; }

    /// <summary>Rating given in Jellyfin (0-10), if a client recorded one.</summary>
    public double? Rating { get; set; }

    /// <summary>Jellyfin thumb (true = likes, false = dislikes), if a client recorded it.</summary>
    public bool? Likes { get; set; }
}

/// <summary>
/// Reads in ONE light query (projection, read-only) Jellyfin's user data table, for every account. Replaces the
/// per-account « watched / in progress / favorites » queries, whose « favorites » query blows up Jellyfin 12.2's
/// memory (seen: 7 GB).
/// </summary>
public sealed class UserDataReader
{
    private readonly IDbContextFactory<JellyfinDbContext> _db;
    private readonly ILogger<UserDataReader> _log;

    public UserDataReader(IDbContextFactory<JellyfinDbContext> db, ILogger<UserDataReader> log)
    {
        _db = db;
        _log = log;
    }

    /// <summary>
    /// Checks that the user data table reads as expected (one row at most, same columns as <see cref="ReadAll"/>): startup
    /// check. Throws the database's exception if its shape changed.
    /// </summary>
    public void Probe()
    {
        using var ctx = _db.CreateDbContext();
        _ = ctx.UserData.Select(u => new { u.UserId, u.ItemId, u.Played, u.IsFavorite, u.PlayCount, u.PlaybackPositionTicks, u.LastPlayedDate, u.Rating, u.Likes })
            .Take(1).ToList();
    }

    /// <summary>Account → (item → data), only the rows with activity or a favorite.</summary>
    public Dictionary<Guid, Dictionary<Guid, UserDataRow>> ReadAll(Guid? onlyUser = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var ctx = _db.CreateDbContext();
        var q = ctx.UserData.Where(u => u.Played || u.IsFavorite || u.PlaybackPositionTicks > 0 || u.LastPlayedDate != null
            || u.Rating != null || u.Likes != null);
        if (onlyUser is Guid ou)
        {
            q = q.Where(u => u.UserId == ou);
        }

        var rows = q.Select(u => new { u.UserId, u.ItemId, u.Played, u.IsFavorite, u.PlayCount, u.PlaybackPositionTicks, u.LastPlayedDate, u.Rating, u.Likes }).ToList();
        var res = new Dictionary<Guid, Dictionary<Guid, UserDataRow>>();
        foreach (var r in rows)
        {
            if (!res.TryGetValue(r.UserId, out var per))
            {
                res[r.UserId] = per = new Dictionary<Guid, UserDataRow>();
            }

            if (!per.TryGetValue(r.ItemId, out var row))
            {
                per[r.ItemId] = row = new UserDataRow { UserId = r.UserId, ItemId = r.ItemId };
            }

            // several keys for one item: aggregated
            row.Played |= r.Played;
            row.Favorite |= r.IsFavorite;
            row.PlayCount = Math.Max(row.PlayCount, r.PlayCount);
            row.Rating ??= r.Rating;
            row.Likes ??= r.Likes;
            if (r.LastPlayedDate is { } lp && (row.LastPlayed is null || lp > row.LastPlayed))
            {
                row.LastPlayed = lp;
                row.Position = r.PlaybackPositionTicks;
            }
            else if (row.LastPlayed is null)
            {
                row.Position = Math.Max(row.Position, r.PlaybackPositionTicks);
            }
        }

        _log.LogInformation("Reco+: user data read — {Rows} rows, {Users} accounts in {Ms} ms", rows.Count, res.Count, sw.ElapsedMilliseconds);
        return res;
    }
}
