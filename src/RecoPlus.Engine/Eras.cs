using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>
/// Correction de l'époque des votes TMDb : TMDb a surtout grandi après 2008, si bien qu'un classique de 1975 a beaucoup
/// moins de votes qu'un film de 2015 d'une renommée comparable (relevé du 6 décembre 2026 : aucun film d'avant 1990 sauf
/// Le Parrain parmi les 40 plus votés). Chaque titre est comparé aux titres de son époque : la référence d'une époque est
/// la médiane des votes de ses titres les plus votés, lue sur TMDb, interpolée en continu d'une époque à l'autre selon
/// l'année de sortie ; les votes d'un titre sont divisés par (référence de son année / plus haute référence) ^ force.
/// </summary>
public static class Eras
{
    /// <summary>Tranches de dates de sortie lues pour les références (années incluses).</summary>
    public static IReadOnlyList<(int From, int To)> Windows { get; } = new[]
    {
        (1900, 1959), (1960, 1979), (1980, 1989), (1990, 1999), (2000, 2009), (2010, 2019), (2020, 2100),
    };

    /// <summary>Titres les plus votés d'une époque dont la médiane fait sa référence.</summary>
    public const int ReferenceTop = 20;

    /// <summary>Référence d'une époque : son année du milieu et la médiane des votes de ses titres les plus votés.</summary>
    /// <param name="MidYear">Année du milieu de la tranche (jusqu'à l'année en cours pour la dernière).</param>
    /// <param name="Votes">Médiane des votes de ses <see cref="ReferenceTop"/> titres les plus votés.</param>
    public sealed record Reference(double MidYear, double Votes);

    /// <summary>Année du milieu d'une tranche, la dernière s'arrêtant à l'année en cours.</summary>
    public static double MidYear((int From, int To) w, int currentYear) => (w.From + Math.Min(w.To, Math.Max(w.From, currentYear))) / 2.0;

    /// <summary>Médiane des votes des <see cref="ReferenceTop"/> titres les plus votés (0 sans titre).</summary>
    public static double ReferenceOf(IEnumerable<int> votes)
    {
        var top = votes.Where(v => v > 0).OrderByDescending(v => v).Take(ReferenceTop).ToList();
        if (top.Count == 0)
        {
            return 0;
        }

        return top.Count % 2 == 1 ? top[top.Count / 2] : (top[(top.Count / 2) - 1] + top[top.Count / 2]) / 2.0;
    }

    /// <summary>
    /// Facteur d'un titre sorti l'année <paramref name="year"/> : (référence de son année / plus haute référence) ^
    /// <paramref name="strength"/>, entre 0 et 1 ; la référence d'une année entre deux milieux d'époque est interpolée
    /// (en logarithme), avant le premier milieu celle de la première époque. Seules les époques antérieures à la plus votée
    /// sont relevées : après elle, peu de votes veut dire « trop récent pour avoir fait ses preuves », pas « avant l'essor
    /// de TMDb » (intégration du 7 décembre 2026 : des séries de 2026 entraient parmi les mieux notées de tous les temps).
    /// 1 (aucune correction) sans année, sans référence, à force nulle, ou à partir de l'époque la plus votée.
    /// </summary>
    public static double Factor(IReadOnlyList<Reference> refs, int? year, double strength)
    {
        var r = refs.Where(x => x.Votes > 0 && double.IsFinite(x.Votes)).OrderBy(x => x.MidYear).ToList();
        if (year is not int y || r.Count == 0 || !double.IsFinite(strength) || strength <= 0)
        {
            return 1;
        }

        var top = r.MaxBy(x => x.Votes)!;
        double max = top.Votes, peak = top.MidYear;
        if (y >= peak)
        {
            return 1;
        }

        double logRef;
        if (y <= r[0].MidYear)
        {
            logRef = Math.Log(r[0].Votes);
        }
        else
        {
            int i = r.FindLastIndex(x => x.MidYear <= y);
            var (a, b) = (r[i], r[i + 1]);
            double t = (y - a.MidYear) / (b.MidYear - a.MidYear);
            logRef = Math.Log(a.Votes) + (t * (Math.Log(b.Votes) - Math.Log(a.Votes)));
        }

        return Math.Exp(Math.Clamp(strength, 0, 1) * (logRef - Math.Log(max)));
    }

    /// <summary>Votes corrigés de l'époque : les votes divisés par le facteur de l'année (arrondis).</summary>
    public static int Adjusted(int votes, double factor) => factor > 0 && factor < 1 ? (int)Math.Min(int.MaxValue, Math.Round(votes / factor)) : votes;
}
