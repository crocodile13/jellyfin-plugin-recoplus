using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.RecoPlus.Seerr;

// what Seerr answers, as the plugin keeps it: accounts, requests, watchlists, list results, detail pages, a title's state

/// <summary>Seerr account linked to a Jellyfin account.</summary>
public sealed record SeerrUser(int Id, string JellyfinUserId, string Name);

/// <summary>Demande Seerr.</summary>
public sealed record SeerrRequest(int RequestedBy, string MediaType, int TmdbId, int RequestStatus, int MediaStatus, DateTime CreatedAt);

/// <summary>Seerr's state of a title (« mediaInfo.status »).</summary>
public static class SeerrMedia
{
    /// <summary>
    /// Seerr already has the title: pending (2), processing (3), partially available (4), available (5) or blocklisted
    /// (6). Such a title is never offered outside the library (the home script's stillProposable says the same).
    /// </summary>
    public static bool Handled(int status) => status is >= 2 and <= 6;
}

/// <summary>Title of an account's Seerr watchlist.</summary>
public sealed record SeerrWatch(string MediaType, int TmdbId, DateTime CreatedAt);

/// <summary>Result of a TMDb list (recommendations, similar, discovery, saga, filmography).</summary>
/// <remarks><c>Genres</c>: TMDb genre identifiers of the title's kind; null when the list does not give them (or cache from before 1.0.48).</remarks>
public sealed record SeerrResult(string MediaType, int TmdbId, string Name, bool Adult, int MediaStatus, double Vote, string? PosterPath, string? Date, int VoteCount = 0, double Popularity = 0, IReadOnlyList<int>? Genres = null);

/// <summary>Named TMDb element (genre, keyword, person, studio, network).</summary>
public sealed record SeerrRef(int Id, string Name);

/// <summary>Detail page of a TMDb title (what the engine and parental control need).</summary>
public sealed class SeerrDetails
{
    /// <summary>Version of the detail page format: a page of an older format is read again.</summary>
    public const int CurrentFormat = 5;

    /// <summary>
    /// Minimum format accepted in cache: 3 for a film (length, 1.0.29: short films set aside), 4 for a series (1.7.0:
    /// start of the current season, for the lists of the moment). Before 5 (1.9.3), a name in another script may have an
    /// English one that was never asked: see <see cref="UsableFor"/>.
    /// </summary>
    public static int MinFormat(string mediaType) => mediaType == "movie" ? 3 : 4;

    /// <summary>Format of this page (0: written by a version before 1.0.15).</summary>
    public int Format { get; init; }

    public required string MediaType { get; init; }

    public required int TmdbId { get; init; }

    public string Name { get; init; } = string.Empty;

    public int? Year { get; init; }

    public bool Adult { get; init; }

    public int MediaStatus { get; init; }

    public double Vote { get; init; }

    public string? PosterPath { get; init; }

    /// <summary>TMDb backdrop image (landscape cards).</summary>
    public string? BackdropPath { get; init; }

    public List<string> Genres { get; init; } = new();

    public List<string> Keywords { get; init; } = new();

    public List<string> Studios { get; init; } = new();

    public List<string> Actors { get; init; } = new();

    public List<string> Directors { get; init; } = new();

    public List<string> Writers { get; init; } = new();

    public List<string> Creators { get; init; } = new();

    public int EpisodeCount { get; init; }

    public int? CollectionId { get; init; }

    /// <summary>Genres with their TMDb identifier (exploration by genre).</summary>
    public List<SeerrRef> GenreRefs { get; init; } = new();

    /// <summary>Keywords with their TMDb identifier (exploration by theme).</summary>
    public List<SeerrRef> KeywordRefs { get; init; } = new();

    /// <summary>Directors, creators and writers with their TMDb identifier (exploration by author).</summary>
    public List<SeerrRef> PeopleRefs { get; init; } = new();

    /// <summary>Studios (films) or networks (series) with their TMDb identifier (exploration by studio).</summary>
    public List<SeerrRef> StudioRefs { get; init; } = new();

    /// <summary>Number of TMDb votes (null: page read by an old version, to read again).</summary>
    public int? VoteCount { get; init; }

    /// <summary>A film's length in minutes (null: unknown, or page read by an earlier version).</summary>
    public int? Runtime { get; init; }

    /// <summary>Release or first air date (yyyy-mm-dd).</summary>
    public string? ReleaseDate { get; init; }
    /// <summary>Series: start of the current season, the most recent already started (yyyy-mm-dd; specials excluded), otherwise null.</summary>
    public string? SeasonStart { get; init; }

    /// <summary>Langue originale (ISO 639-1).</summary>
    public string? OriginalLanguage { get; init; }

    /// <summary>Production countries (names, like Jellyfin).</summary>
    public List<string> Countries { get; init; } = new();

    /// <summary>Rating per country (ISO 3166-1): « FR » → « 12 ».</summary>
    public Dictionary<string, string> Certifications { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Films: first release per country (ISO 3166-1 → yyyy-mm-dd; theatrical, digital, TV, see <see cref="Releases"/>);
    /// null: series, or page read by an earlier version.
    /// </summary>
    public Dictionary<string, string>? LocalReleases { get; init; }

    public DateTime FetchedAt { get; init; } = DateTime.UtcNow;

    /// <summary>TMDb language the page was read in (its name and genres are in it); null: read before 1.8.0.</summary>
    public string? Language { get; init; }

    /// <summary>
    /// The cached page can still be used: younger than <paramref name="ttl"/>, of a recent enough format, with what the
    /// caller needs, and read in the TMDb language asked (a page in another language would mix names and genres of two
    /// languages after the setting changes; a page read before 1.8.0 is kept until it expires). A page written before the
    /// English name was asked for an unreadable one (format under 5) is read again, once.
    /// </summary>
    public bool UsableFor(string language, DateTime now, TimeSpan ttl, bool requireVotes, bool requireLocalReleases)
        => now - FetchedAt < ttl && Format >= MinFormat(MediaType) && InLanguage(language) && Has(requireVotes, requireLocalReleases)
            && (Format >= 5 || !SeerrClient.Unreadable(Name, OriginalLanguage, language));

    // read in that language, or before the language was recorded
    private bool InLanguage(string language) => Language is null || Language == language;

    // what the caller needs is there (pages of older versions lack the votes or a film's release dates per country)
    private bool Has(bool votes, bool localReleases) => (!votes || VoteCount is not null) && (!localReleases || MediaType != "movie" || LocalReleases is not null);
}
