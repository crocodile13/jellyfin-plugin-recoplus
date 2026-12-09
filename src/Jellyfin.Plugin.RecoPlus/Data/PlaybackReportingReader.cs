using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using MediaBrowser.Common.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Optional, read-only reading of the Playback Reporting plugin's database: date of the first start of each item by
/// each account. Missing or unreadable: the plugin does without it (calibration is less precise).
/// </summary>
public sealed class PlaybackReportingReader
{
    private readonly IApplicationPaths _paths;
    private readonly ILogger<PlaybackReportingReader> _log;

    public PlaybackReportingReader(IApplicationPaths paths, ILogger<PlaybackReportingReader> log)
    {
        _paths = paths;
        _log = log;
    }

    /// <summary>Path used (configured or detected), null if not found.</summary>
    public string? ResolvePath()
    {
        var configured = Plugin.Instance?.Configuration.PlaybackReportingDbPath;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return File.Exists(configured) ? configured : null;
        }

        var guess = Path.Join(_paths.DataPath, "playback_reporting.db");
        return File.Exists(guess) ? guess : null;
    }

    /// <summary>First start of each item by each account, with the item's type and name. Empty if unavailable.</summary>
    public List<PlaybackStart> FirstStarts(out string status)
    {
        var res = new List<PlaybackStart>();
        var path = ResolvePath();
        if (path is null)
        {
            status = Texts.Pack("missing|feminine");
            return res;
        }

        try
        {
            var cs = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Cache = SqliteCacheMode.Private }.ToString();
            using var db = new SqliteConnection(cs);
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT UserId, ItemId, MAX(ItemType), MAX(ItemName), MIN(DateCreated), MAX(DateCreated) FROM PlaybackActivity GROUP BY UserId, ItemId";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (r.IsDBNull(0) || r.IsDBNull(1) || r.IsDBNull(4)
                    || !Guid.TryParse(r.GetString(0), out var u) || !Guid.TryParse(r.GetString(1), out var i))
                {
                    continue;
                }

                static double When(string raw)
                    => DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt)
                        ? new DateTimeOffset(dt, TimeSpan.Zero).ToUnixTimeSeconds() : 0;
                double first = When(r.GetString(4));
                if (first > 0)
                {
                    res.Add(new PlaybackStart(u, i, r.IsDBNull(2) ? string.Empty : r.GetString(2), r.IsDBNull(3) ? string.Empty : r.GetString(3),
                        first, r.IsDBNull(5) ? 0 : When(r.GetString(5))));
                }
            }

            status = Texts.Pack("read ({0} entries)", res.Count);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or TypeLoadException or InvalidOperationException or DllNotFoundException)
        {
            _log.LogWarning("Reco+: unreadable Playback Reporting database ({Type}: {Msg}), ignored", ex.GetType().Name, ex.Message);
            status = Texts.Pack("unreadable: {0}", ex.GetType().Name);
            res.Clear();
        }

        return res;
    }
}
