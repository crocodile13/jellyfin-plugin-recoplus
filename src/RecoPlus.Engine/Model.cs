using System;
using System.Collections.Generic;

namespace RecoPlus.Engine;

/// <summary>Film or series (episodes are aggregated by series).</summary>
public enum TitleKind
{
    /// <summary>Film.</summary>
    Movie,

    /// <summary>Série.</summary>
    Series
}

/// <summary>A title and its content metadata. Dates are in Unix seconds.</summary>
public sealed class Title
{
    /// <summary>Stable identifier (Jellyfin Guid in « N » format, or « tmdb:movie:123 » for a title outside the library).</summary>
    public required string Id { get; init; }

    /// <summary>Film or series.</summary>
    public required TitleKind Kind { get; init; }

    /// <summary>Nom affiché.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Release year.</summary>
    public int? Year { get; init; }

    /// <summary>Genres.</summary>
    public IReadOnlyList<string> Genres { get; init; } = Array.Empty<string>();

    /// <summary>Mots-clés (tags Jellyfin = mots-clés TMDb).</summary>
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();

    /// <summary>Studios (or networks for a series).</summary>
    public IReadOnlyList<string> Studios { get; init; } = Array.Empty<string>();

    /// <summary>People by role (« Actor », « Director », « Writer », « Creator »), in credits order.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> People { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>Community rating (0-10).</summary>
    public double? Community { get; init; }

    /// <summary>Date d'ajout effective (secondes Unix), ou null.</summary>
    public double? Added { get; set; }

    /// <summary>Nombre d'épisodes (séries).</summary>
    public int EpisodeCount { get; init; }

    /// <summary>Collections qui contiennent ce titre.</summary>
    public List<string> Collections { get; } = new();

    /// <summary>True if the title is not in the library (Jellyseerr catalogue).</summary>
    public bool External { get; init; }

    /// <summary>Release date (first airing), Unix seconds, or null. Not to be confused with the addition (Added).</summary>
    public double? Released { get; init; }

    /// <summary>Critics rating (0-100, e.g. Rotten Tomatoes), or null.</summary>
    public double? Critic { get; init; }

    /// <summary>Production countries, in metadata order.</summary>
    public IReadOnlyList<string> Countries { get; init; } = Array.Empty<string>();

    /// <summary>Original language (two-letter ISO code), or null.</summary>
    public string? Language { get; init; }

    /// <summary>Number of votes behind the community rating (TMDb through Seerr), or null if unknown.</summary>
    public int? Votes { get; set; }

    /// <summary>Copy (empty collections, to link with Dataset.LinkCollections): each computation works on its own objects.</summary>
    public Title Copy() => new()
    {
        Id = Id,
        Kind = Kind,
        Name = Name,
        Year = Year,
        Genres = Genres,
        Tags = Tags,
        Studios = Studios,
        People = People,
        Community = Community,
        Added = Added,
        EpisodeCount = EpisodeCount,
        External = External,
        Released = Released,
        Critic = Critic,
        Countries = Countries,
        Language = Language,
        Votes = Votes,
    };
}

/// <summary>Ce qu'un utilisateur a fait d'un titre.</summary>
public sealed class Interaction
{
    /// <summary>Titre concerné.</summary>
    public required string Title { get; init; }

    /// <summary>Premier contact (secondes Unix, 0 si inconnu).</summary>
    public double Start { get; set; }

    /// <summary>Dernière activité (secondes Unix, 0 si inconnue).</summary>
    public double Last { get; set; }

    /// <summary>Progress 0..1 (film: watched = 1 or position; series: share of the episodes watched).</summary>
    public double Completion { get; set; }

    /// <summary>Film watched, or at least one episode watched.</summary>
    public bool Played { get; set; }

    /// <summary>Épisodes vus (séries).</summary>
    public int Episodes { get; set; }

    /// <summary>Nombre de lectures.</summary>
    public int Plays { get; set; }

    /// <summary>Favori.</summary>
    public bool Favorite { get; set; }

    /// <summary>Requested in Jellyseerr (request date, Unix seconds), 0 otherwise.</summary>
    public double Requested { get; set; }

    /// <summary>Added to the Seerr watchlist (date, Unix seconds), 0 otherwise.</summary>
    public double Watchlisted { get; set; }

    /// <summary>Rewatching, 0..1 (film watched again; series: episodes watched again). Computed from the play counts.</summary>
    public double Rewatch { get; set; }

    /// <summary>Seasons of this series marked favorite (series).</summary>
    public int FavSeasons { get; set; }

    /// <summary>Episodes of this series marked favorite (series).</summary>
    public int FavEpisodes { get; set; }

    /// <summary>The account's explicit rating, brought to -1..+1 (review, thumb), or null.</summary>
    public double? Rating { get; set; }

    /// <summary>Hidden by the account (« not interested »): a strong negative signal, never offered again.</summary>
    public bool Hidden { get; set; }

    /// <summary>
    /// Series: episodes arrived in the library after the last viewing of a series caught up (otherwise 0).
    /// Information for featuring new seasons; the engine does not use it.
    /// </summary>
    public int NewEpisodes { get; set; }

    /// <summary>Series: hours watched (sum of the lengths of the episodes watched), 0 if unknown (estimated from the episodes).</summary>
    public double Hours { get; set; }

    /// <summary>
    /// Unknown date: marked « watched » without a date, or marked in bulk (several titles in a few minutes). Counts as an old
    /// taste (minimum weight of an old title), known forever for calibration, never as a choice to predict.
    /// </summary>
    public bool Backfill { get; set; }

    /// <summary>Copie indépendante.</summary>
    public Interaction Copy() => (Interaction)MemberwiseClone();
}

/// <summary>
/// Times a title was shown to an account without it being opened: number of distinct days it was seen on screen (row
/// actually shown to the signed-in account), last showing (Unix seconds). Reset when the title is opened.
/// </summary>
public readonly record struct Exposure(int Days, double Last);

/// <summary>Bibliothèque + historiques, figés à un instant.</summary>
public sealed class Dataset
{
    /// <summary>Titles by identifier (insertion order kept).</summary>
    public required Dictionary<string, Title> Titles { get; init; }

    /// <summary>History per user: title → interaction (insertion order kept).</summary>
    public required Dictionary<string, Dictionary<string, Interaction>> Users { get; init; }

    /// <summary>Collections: identifier → titles (in the collection's order, filtered to known titles).</summary>
    public Dictionary<string, List<string>> Collections { get; init; } = new();

    /// <summary>
    /// Collections that are not sagas (titles from several universes: filmography, theme): at most two entries per list,
    /// never a « first part » (see <see cref="Sagas"/>).
    /// </summary>
    public HashSet<string> Thematic { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Reference time (Unix seconds).</summary>
    public double Now { get; init; }

    /// <summary>
    /// Origins of each account's country, in the format of <see cref="Origin.Keys"/> (« l:fr », « c:france »; empty or
    /// missing: no preference, international mode): the starting preference for the titles' origin.
    /// </summary>
    public Dictionary<string, IReadOnlyList<string>> HomeOrigins { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// TMDb trending of the moment: title → intensity 0..1 (1 = first of the list; see <see cref="Trending"/>). Empty
    /// outside the plugin (calibration, prototype): today's trends say nothing about past choices.
    /// </summary>
    public Dictionary<string, double> Trending { get; init; } = new(StringComparer.Ordinal);

    /// <summary>The household's rated reviews (Jellyfin Enhanced): title → account → stars (1 to 5).</summary>
    public Dictionary<string, Dictionary<string, double>> Reviews { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Heure locale (0-23) d'un instant en secondes Unix ; null = heure UTC.</summary>
    public Func<double, int>? LocalHour { get; set; }

    /// <summary>Heure locale d'un instant.</summary>
    public int HourOf(double t) => LocalHour?.Invoke(t) ?? (int)(((t % 86400) + 86400) % 86400 / 3600);

    /// <summary>Fills Title.Collections from Collections (to call once after construction).</summary>
    public void LinkCollections()
    {
        foreach (var t in Titles.Values)
        {
            t.Collections.Clear();
        }

        foreach (var (cid, items) in Collections)
        {
            foreach (var id in items)
            {
                if (Titles.TryGetValue(id, out var t))
                {
                    t.Collections.Add(cid);
                }
            }
        }
    }
}
