using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// A Playback Reporting row: first start of an item by an account (<paramref name="At"/>) and last
/// (<paramref name="Last"/>, 0 if unknown), with its type and name.
/// </summary>
public readonly record struct PlaybackStart(Guid User, Guid Item, string Type, string Name, double At, double Last = 0);

/// <summary>Conversions of Jellyfin's history into signals (no dependency on Jellyfin: testable alone).</summary>
public static partial class HistoryMath
{
    // a name read from another plugin's database (Playback Reporting): hostile input, so the name is bounded before
    // matching, the quantifiers are bounded and the match has a timeout
    [GeneratedRegex(@"^(?<series>.{1,300}?) - s\d{1,4}e\d{1,5}(?: - .{0,300})?$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex EpisodeName();

    /// <summary>Longest episode name read (« Series - s01e02 - Title »): beyond, it cannot be one.</summary>
    private const int MaxEpisodeName = 640;

    /// <summary>The series of an episode name « Series - s01e02 - Title »; null when it is not one, too long, or too slow to read.</summary>
    internal static string? SeriesOfEpisodeName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxEpisodeName)
        {
            return null;
        }

        try
        {
            var m = EpisodeName().Match(name);
            return m.Success ? m.Groups["series"].Value : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    /// <summary>Comparable name: lowercase, without accents or extra spaces.</summary>
    public static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var d = name.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return string.Join(' ', sb.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// First starts, including those of items no longer in the library (file replaced by Radarr/Sonarr: new Jellyfin
    /// identifier): attached to the current title by their name (film: its name; episode « Series - s01e02 - … »: the
    /// series), only if a single title has that name. Key: (account, item or title).
    /// </summary>
    /// <param name="known">The item still exists (film, series or episode of the library).</param>
    /// <param name="moviesByName">Normalized name → film (null if several films have that name).</param>
    /// <param name="seriesByName">Normalized name → series (null if ambiguous).</param>
    public static Dictionary<(Guid User, Guid Item), double> MapPlaybackStarts(IEnumerable<PlaybackStart> rows, Func<Guid, bool> known,
        IReadOnlyDictionary<string, Guid?> moviesByName, IReadOnlyDictionary<string, Guid?> seriesByName, out int remapped)
        => Map(rows, known, moviesByName, seriesByName, r => r.At, first: true, out remapped);

    /// <summary>
    /// Real last plays (same attachment as <see cref="MapPlaybackStarts"/>): the date of a viewing, which « mark as
    /// watched » does not rewrite (unlike Jellyfin's last play date).
    /// </summary>
    public static Dictionary<(Guid User, Guid Item), double> MapPlaybackLasts(IEnumerable<PlaybackStart> rows, Func<Guid, bool> known,
        IReadOnlyDictionary<string, Guid?> moviesByName, IReadOnlyDictionary<string, Guid?> seriesByName)
        => Map(rows, known, moviesByName, seriesByName, r => Math.Max(r.At, r.Last), first: false, out _);

    private static Dictionary<(Guid User, Guid Item), double> Map(IEnumerable<PlaybackStart> rows, Func<Guid, bool> known,
        IReadOnlyDictionary<string, Guid?> moviesByName, IReadOnlyDictionary<string, Guid?> seriesByName, Func<PlaybackStart, double> date, bool first, out int remapped)
    {
        var res = new Dictionary<(Guid, Guid), double>();
        remapped = 0;
        void Put(Guid u, Guid i, double at)
        {
            if (!res.TryGetValue((u, i), out var cur) || (first ? at < cur : at > cur))
            {
                res[(u, i)] = at;
            }
        }

        foreach (var r in rows)
        {
            if (r.At <= 0)
            {
                continue;
            }

            if (known(r.Item))
            {
                Put(r.User, r.Item, date(r));
                continue;
            }

            Guid? target = null;
            if (string.Equals(r.Type, "Movie", StringComparison.OrdinalIgnoreCase))
            {
                target = moviesByName.GetValueOrDefault(NormalizeName(r.Name));
            }
            else if (string.Equals(r.Type, "Episode", StringComparison.OrdinalIgnoreCase) && SeriesOfEpisodeName(r.Name) is { } series)
            {
                target = seriesByName.GetValueOrDefault(NormalizeName(series));
            }

            if (target is Guid t)
            {
                Put(r.User, t, date(r));
                remapped++;
            }
        }

        return res;
    }

    /// <summary>Index normalized name → identifier; a name carried by several titles is ambiguous (null).</summary>
    public static Dictionary<string, Guid?> NameIndex(IEnumerable<(Guid Id, string Name)> titles)
    {
        var idx = new Dictionary<string, Guid?>(StringComparer.Ordinal);
        foreach (var (id, name) in titles)
        {
            var k = NormalizeName(name);
            if (k.Length == 0)
            {
                continue;
            }

            idx[k] = idx.ContainsKey(k) ? null : id;
        }

        return idx;
    }

    /// <summary>Hours watched of a series: length of each episode watched, otherwise the series' known mean length, otherwise 45 min.</summary>
    public static double WatchedHours(IEnumerable<long?> playedRuntimeTicks, double? seriesMeanHours)
    {
        double h = 0;
        foreach (var t in playedRuntimeTicks)
        {
            h += t is long v && v > 0 ? v / 36_000_000_000.0 : seriesMeanHours ?? global::RecoPlus.Engine.Core.DefaultEpisodeHours;
        }

        return h;
    }

    /// <summary>Film watched again: 2 plays = 0.5; 3 and more = 1.</summary>
    public static double MovieRewatch(int plays) => plays >= 2 ? Math.Min(1.0, (plays - 1) / 2.0) : 0.0;

    /// <summary>Jellyfin explicit rating brought to -1..+1: rating 0-10 (5 = neutral), otherwise thumb. Null if none.</summary>
    public static double? ExplicitRating(double? rating, bool? likes)
        => rating is double r && r > 0 ? Math.Clamp((r - 5.0) / 5.0, -1.0, 1.0) : likes is bool l ? (l ? 1.0 : -1.0) : null;

    /// <summary>Jellyfin Enhanced review (1 to 5 stars, 3 = neutral) brought to -1..+1.</summary>
    public static double ReviewRating(double stars) => Math.Clamp((stars - 3.0) / 2.0, -1.0, 1.0);

    /// <summary>
    /// Episodes arrived after the last viewing, if the series was caught up at that time (at most one episode behind);
    /// otherwise 0. <paramref name="added"/>: sorted dates added.
    /// </summary>
    public static int NewSinceCaughtUp(double[]? added, double last, int played)
    {
        if (added is null || added.Length == 0 || last <= 0)
        {
            return 0;
        }

        int before = 0;
        while (before < added.Length && added[before] <= last)
        {
            before++;
        }

        int after = added.Length - before;
        return after > 0 && before > 0 && played >= before - 1 ? after : 0;
    }

    /// <summary>
    /// Last play (Unix seconds, 0 = unknown): Playback Reporting's comes before Jellyfin's, which « mark as watched » rewrites
    /// without viewing; but a date of Jellyfin after <paramref name="until"/>, up to when Playback Reporting's are complete, is
    /// a play they miss (read a few hours ago, or a plugin uninstalled whose database stayed).
    /// </summary>
    public static double LastPlay(double jellyfin, double reported, double until)
        => reported > 0 && jellyfin <= until ? reported : Math.Max(jellyfin, reported);
}
