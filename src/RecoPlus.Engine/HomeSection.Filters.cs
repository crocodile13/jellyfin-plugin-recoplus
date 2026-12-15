using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>The filters of a section: what it accepts of a title (content, years, rating), the thresholds outside the library.</summary>
public sealed partial class HomeSection
{
    // within the section's year bounds (0 = none); a bound sets aside a title whose year is unknown (a null year satisfies no
    // comparison)
    private bool InYears(int? year) => (YearMin <= 0 || year >= YearMin) && (YearMax <= 0 || year <= YearMax);

    /// <summary>The section has a content filter (genres, people…; not the TMDb thresholds of titles outside the library).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Filtered => Genres.Count + ExcludeGenres.Count + People.Count + Studios.Count + Tags.Count + Countries.Count + Languages.Count
        + Libraries.Count + ExcludePeople.Count + ExcludeStudios.Count + ExcludeTags.Count + ExcludeCountries.Count + ExcludeLanguages.Count
        + ExcludeLibraries.Count > 0 || YearMin > 0 || YearMax > 0 || MinRating > 0;

    private static bool None(IReadOnlyList<string> unwanted, IEnumerable<string> have)
        => unwanted.Count == 0 || !have.Any(h => unwanted.Contains(h, StringComparer.OrdinalIgnoreCase));

    private static bool Any(IReadOnlyList<string> wanted, IEnumerable<string> have)
        => wanted.Count == 0 || have.Any(h => wanted.Contains(h, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// The title passes the content filters (section already bounded by <see cref="Sanitized"/>); <paramref name="libraries"/>
    /// = its Jellyfin libraries (null: outside the library). An empty filter holds nothing back; an unknown value (year,
    /// rating) does not pass a filter that asks for it.
    /// </summary>
    public bool Accepts(Title t, IReadOnlyCollection<string>? libraries)
    {
        // each list filter: at least one of the values to include (empty: all), none of the values to exclude
        if (!Any(Genres, t.Genres) || !None(ExcludeGenres, t.Genres))
        {
            return false;
        }

        var people = t.People.Values.SelectMany(x => x);
        if (!Any(People, people) || !Any(Studios, t.Studios) || !Any(Tags, t.Tags) || !Any(Countries, t.Countries)
            || !None(ExcludePeople, people) || !None(ExcludeStudios, t.Studios) || !None(ExcludeTags, t.Tags) || !None(ExcludeCountries, t.Countries))
        {
            return false;
        }

        if (Languages.Count > 0 && (t.Language is null || !Languages.Contains(t.Language, StringComparer.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (t.Language is not null && ExcludeLanguages.Contains(t.Language, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (Libraries.Count > 0 && (libraries is null || !libraries.Any(l => Libraries.Contains(l, StringComparer.OrdinalIgnoreCase))))
        {
            return false;
        }

        if (libraries is not null && !None(ExcludeLibraries, libraries))
        {
            return false;
        }

        if (!InYears(t.Year))
        {
            return false;
        }

        return MinRating <= 0 || t.Community >= MinRating;
    }

    /// <summary>
    /// A title's TMDb thresholds (votes by age and kind, reliable rating); a title without known votes does not pass a
    /// minimum of votes. A title not released yet only enters a section of the « Upcoming » list (thresholds it is then
    /// spared): without votes or rating, it passed the thresholds of Trending and the other lists (a 2027 release at the
    /// top of trending, 1.5.1). Popularity is known only in a list of the moment (read with it).
    /// </summary>
    /// <param name="series">The title is a series.</param>
    /// <param name="votes">TMDb votes.</param>
    /// <param name="rating">TMDb rating (mean of the votes).</param>
    /// <param name="ageDays">The title's age in days (null: unknown, the full minimum).</param>
    /// <param name="confident">Reliable rating to compare: that of recent releases (lists) or that of the exploration.</param>
    public bool PassesTmdb(bool series, int? votes, double? rating, double? ageDays, Func<double, int, double> confident)
    {
        if (ageDays < 0 && !(Source == SectionSource.List && List == HomeRows.AVenir))
        {
            return false;
        }

        int min = series ? MinVotesSeries : MinVotesMovies;
        if (min > 0 && !Releases.EnoughVotes(votes ?? 0, ageDays, min))
        {
            return false;
        }

        // leniency for a new title: not in an « all-time » list, where a title must have proven itself
        bool allTime = Source == SectionSource.List && List is HomeRows.Populaires or HomeRows.Meilleurs;
        return MinTmdbRating <= 0 || confident(rating ?? 0, votes ?? 0) >= (allTime ? MinTmdbRating : Releases.MinRatingFor(MinTmdbRating, ageDays));
    }

    /// <summary>Minimum votes of a series drawn from those of a film (rule from before 1.5.0, hidden: a quarter, rounded).</summary>
    public static int SeriesVotes(int movieVotes) => (int)Math.Round(movieVotes * Releases.SeriesVoteShare);
}
