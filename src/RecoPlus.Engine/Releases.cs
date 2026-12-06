using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>
/// Nouvelles sorties : un film est nouveau dans un pays quand il y est sorti récemment, en salle, en vidéo à la demande ou
/// à la télévision (types TMDb 2 limitée, 3 salles, 4 numérique, 6 télévision ; pas l'avant-première ni le support
/// physique, qui suit). Sans date pour ce pays, la date de sortie principale de TMDb. Une série est nouvelle quand sa
/// première diffusion est récente (TMDb ne donne pas de date par pays pour les séries).
/// </summary>
public static class Releases
{
    /// <summary>Types de sortie TMDb retenus : limitée, salles, numérique, télévision.</summary>
    public static readonly int[] Types = { 2, 3, 4, 6 };

    /// <summary>Date « aaaa-mm-jj » (ou plus longue, ISO) en secondes Unix UTC ; null si illisible.</summary>
    public static double? Parse(string? date)
        => date is { Length: >= 10 } && DateTime.TryParseExact(date[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? new DateTimeOffset(d, TimeSpan.Zero).ToUnixTimeSeconds()
            : null;

    /// <summary>
    /// Date de sortie d'un titre pour un compte : en mode international, la date principale (première sortie dans le
    /// monde) ; sinon la plus ancienne de ses pays (la sortie la plus tôt chez l'un d'eux), et la date principale pour
    /// un pays sans date connue.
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

    /// <summary>Date de sortie d'un titre dans un pays : sa première sortie retenue là-bas, sinon la date principale.</summary>
    public static double? In(string country, IReadOnlyDictionary<string, string>? local, string? primary)
        => local is not null && local.TryGetValue(country, out var d) && Parse(d) is { } t ? t : Parse(primary);

    /// <summary>Âge d'un titre en jours à la date <paramref name="now"/> (négatif : pas encore sorti) ; null sans date lisible.</summary>
    public static double? AgeDays(string? date, double now) => Parse(date) is { } t ? (now - t) / Core.Day : null;

    /// <summary>
    /// Assez de votes TMDb pour l'âge du titre : les votes s'accumulent avec le temps (relevé TMDb : un film de moins d'un
    /// mois a 9 votes en médiane, une série récente 2 à 7). Le minimum complet vaut à partir de <paramref name="rampDays"/>
    /// jours, proportionnellement moins avant ; un titre pas encore sorti n'en a pas besoin. Sans date : le minimum complet.
    /// </summary>
    public static bool EnoughVotes(int votes, double? ageDays, int minVotes, double rampDays = 30)
        => minVotes <= 0 || votes >= minVotes * (ageDays is double a ? Math.Clamp(a / rampDays, 0, 1) : 1);

    /// <summary>
    /// Note minimale d'un titre selon son âge : un titre tout juste sorti peut avoir jusqu'à <see cref="RatingGrace"/> de
    /// moins, l'écart se réduisant jusqu'à <paramref name="rampDays"/> jours (comme les votes, <see cref="EnoughVotes(int, double?, int, double)"/>) :
    /// ses premières notes sont souvent sévères (relevé du 6 décembre 2026 : Trinity, n° 1 des tendances séries, 5,8 sur 52
    /// votes le cinquième jour, écarté par un seuil de 6). Sans date : la note complète ; 0 = aucun minimum.
    /// </summary>
    public static double MinRatingFor(double minRating, double? ageDays, double rampDays = 30)
        => minRating <= 0 ? 0 : minRating - (ageDays is double a ? RatingGrace * (1 - Math.Clamp(a / rampDays, 0, 1)) : 0);

    /// <summary>Écart de note accordé à un titre le jour de sa sortie (<see cref="MinRatingFor"/>).</summary>
    public const double RatingGrace = 0.5;

    /// <summary>
    /// Saison d'actualité : la saison en cours d'une série a commencé depuis au plus <paramref name="days"/> jours (date
    /// aaaa-mm-jj ; illisible : non). Une série diffusée chaque semaine depuis des années (Les Simpson, One Piece) n'est pas
    /// une tendance pour autant ; une nouvelle série ou une nouvelle saison l'est (relevé du 6 décembre 2026 : 12 des 25
    /// premières tendances séries de TMDb sur aucun classement réel, presque toutes de ce genre).
    /// </summary>
    public static bool SeasonFresh(string? seasonStart, double now, int days)
        => Parse(seasonStart) is double s && s <= now && now - s <= Math.Max(1, days) * Core.Day;

    /// <summary>
    /// Ordre d'une liste où certains titres reculent : la place d'un titre « en retrait » compte double (tri stable) ;
    /// il reste dans la liste, plus bas, derrière ceux qui le suivaient de près (à place égale, celui qui ne recule pas d'abord).
    /// </summary>
    public static List<T> Demote<T>(IReadOnlyList<T> items, Func<T, bool> back)
        => items.Select((x, i) => (x, Back: back(x), Key: back(x) ? (2 * i) + 1 : i)).OrderBy(p => p.Key).ThenBy(p => p.Back).Select(p => p.x).ToList();

    /// <summary>
    /// Part du minimum de votes demandée à une série : TMDb compte environ quatre fois moins de votes pour les séries que
    /// pour les films (relevé de novembre 2026 : séries récentes 42 votes en médiane contre 191 pour les films récents,
    /// séries populaires 2 542 contre 9 286 pour les films de plus de deux mois). Un seul seuil écartait presque toutes
    /// les séries ou ne filtrait presque aucun film.
    /// </summary>
    public const double SeriesVoteShare = 0.25;

    /// <summary><see cref="EnoughVotes(int, double?, int, double)"/>, une série ne devant atteindre que <see cref="SeriesVoteShare"/> du minimum.</summary>
    public static bool EnoughVotes(int votes, double? ageDays, int minVotes, bool series)
        => EnoughVotes(votes, ageDays, series ? (int)Math.Round(minVotes * SeriesVoteShare) : minVotes);

    /// <summary>
    /// Note TMDb fiable d'une sortie récente : ramenée vers la note médiane des sorties récentes (6,8 au relevé) tant
    /// qu'elle repose sur peu de votes (poids de 10 votes fictifs) : 9,0 sur 8 votes ≈ 7,8 ; 5,5 sur 25 votes ≈ 5,9.
    /// </summary>
    public static double ConfidentRating(double rating, int votes) => Exploration.ConfidentRating(rating, votes, 6.8, 10);

    /// <summary>Sorti depuis au plus <paramref name="days"/> jours (et pas dans le futur) à la date <paramref name="now"/>.</summary>
    public static bool IsNew(double? released, double now, int days)
        => released is { } r && r <= now && r >= now - (Math.Clamp(days, 1, 365) * Core.Day);
}
