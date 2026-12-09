using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>
/// New releases: a film is new in a country when it was released there recently, in theatres, on video on demand or on
/// television (TMDb types 2 limited, 3 theatrical, 4 digital, 6 TV; not the premiere nor the physical release, which
/// follows). Without a date for that country, TMDb's main release date. A series is new when its first air date is
/// recent (TMDb gives no date per country for series).
/// </summary>
public static class Releases
{
    /// <summary>TMDb release types kept: limited, theatrical, digital, TV.</summary>
    public static readonly int[] Types = { 2, 3, 4, 6 };

    /// <summary>Date « aaaa-mm-jj » (ou plus longue, ISO) en secondes Unix UTC ; null si illisible.</summary>
    public static double? Parse(string? date)
        => date is { Length: >= 10 } && DateTime.TryParseExact(date[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? new DateTimeOffset(d, TimeSpan.Zero).ToUnixTimeSeconds()
            : null;

    /// <summary>
    /// A title's release date for an account: in international mode, the main date (first release in the world);
    /// otherwise the earliest of its countries (the soonest release in one of them), and the main date for a country
    /// without a known date.
    /// </summary>
    public static double? For(RegionGuess region, IReadOnlyDictionary<string, string>? local, string? primary)
    {
        if (region.International || region.Countries.Count == 0)
        {
            return Parse(primary);
        }

        double? best = null;
        foreach (var c in region.Countries)
        {
            if (In(c, local, primary) is { } d && (best is null || d < best))
            {
                best = d;
            }
        }

        return best;
    }

    /// <summary>A title's release date in a country: its first kept release there, otherwise the main date.</summary>
    public static double? In(string country, IReadOnlyDictionary<string, string>? local, string? primary)
        => local is not null && local.TryGetValue(country, out var d) && Parse(d) is { } t ? t : Parse(primary);

    /// <summary>A title's age in days at <paramref name="now"/> (negative: not released yet); null without a readable date.</summary>
    public static double? AgeDays(string? date, double now) => Parse(date) is { } t ? (now - t) / Core.Day : null;

    /// <summary>
    /// Enough TMDb votes for the title's age: votes pile up over time (TMDb survey: a film less than a month old has 9 votes
    /// as a median, a recent series 2 to 7). The full minimum applies from <paramref name="rampDays"/> days on,
    /// proportionally less before; a title not released yet needs none. Without a date: the full minimum.
    /// </summary>
    public static bool EnoughVotes(int votes, double? ageDays, int minVotes, double rampDays = 30)
        => minVotes <= 0 || votes >= minVotes * (ageDays is double a ? Math.Clamp(a / rampDays, 0, 1) : 1);

    /// <summary>
    /// A title's minimum rating by age: a title just released may have up to <see cref="RatingGrace"/> less, the gap
    /// shrinking until <paramref name="rampDays"/> days (like the votes, <see cref="EnoughVotes(int, double?, int, double)"/>):
    /// its first ratings are often harsh (survey of 6 December 2026: Trinity, no. 1 of trending series, 5.8 on 52 votes on
    /// the fifth day, dropped by a threshold of 6). Without a date: the full rating; 0 = no minimum.
    /// </summary>
    public static double MinRatingFor(double minRating, double? ageDays, double rampDays = 30)
        => minRating <= 0 ? 0 : minRating - (ageDays is double a ? RatingGrace * (1 - Math.Clamp(a / rampDays, 0, 1)) : 0);

    /// <summary>Rating gap granted to a title on its release day (<see cref="MinRatingFor"/>).</summary>
    public const double RatingGrace = 0.5;

    /// <summary>
    /// Season in the news: a series' current season started at most <paramref name="days"/> days ago (date yyyy-mm-dd;
    /// unreadable: no). A series aired every week for years (The Simpsons, One Piece) is not trending for that; a new
    /// series or a new season is (survey of 6 December 2026: 12 of TMDb's first 25 trending series on no real chart,
    /// almost all of that kind).
    /// </summary>
    public static bool SeasonFresh(string? seasonStart, double now, int days)
        => Parse(seasonStart) is double s && s <= now && now - s <= Math.Max(1, days) * Core.Day;

    /// <summary>
    /// Order of a list where some titles move back: the place of a title « held back » counts double (stable sort); it
    /// stays in the list, lower, behind those that closely followed it (at equal place, the one not moving back first).
    /// </summary>
    public static List<T> Demote<T>(IReadOnlyList<T> items, Func<T, bool> back)
        => items.Select((x, i) => (x, Back: back(x), Key: back(x) ? (2 * i) + 1 : i)).OrderBy(p => p.Key).ThenBy(p => p.Back).Select(p => p.x).ToList();

    /// <summary>
    /// Share of the vote minimum asked of a series: TMDb counts about four times fewer votes for series than for films
    /// (survey of November 2026: recent series 42 votes as a median against 191 for recent films, popular series 2,542
    /// against 9,286 for films over two months old). A single threshold dropped almost every series or filtered almost no
    /// film.
    /// </summary>
    public const double SeriesVoteShare = 0.25;

    /// <summary><see cref="EnoughVotes(int, double?, int, double)"/>, a series only having to reach <see cref="SeriesVoteShare"/> of the minimum.</summary>
    public static bool EnoughVotes(int votes, double? ageDays, int minVotes, bool series)
        => EnoughVotes(votes, ageDays, series ? (int)Math.Round(minVotes * SeriesVoteShare) : minVotes);

    /// <summary>
    /// Reliable TMDb rating of a recent release: pulled toward the median rating of recent releases (6.8 in the survey) as
    /// long as it rests on few votes (weight of 10 virtual votes): 9.0 on 8 votes ≈ 7.8; 5.5 on 25 votes ≈ 5.9.
    /// </summary>
    public static double ConfidentRating(double rating, int votes) => Exploration.ConfidentRating(rating, votes, 6.8, 10);

    /// <summary>Released at most <paramref name="days"/> days ago (and not in the future) at <paramref name="now"/>.</summary>
    public static bool IsNew(double? released, double now, int days)
        => released is { } r && r <= now && r >= now - (Math.Clamp(days, 1, 365) * Core.Day);
}
