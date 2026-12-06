using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>
/// Expériences sur les réglages (mode « réglages variables », coupé par défaut, déconseillé sur un petit foyer) : chaque
/// compte reçoit une variante d'un réglage (ou reste témoin, sur les réglages actuels), tirée de façon déterministe ; son
/// activité de l'accueil (<see cref="HomeActivity"/>) donne un gain par carte montrée, corrigé de la place ; on estime pour
/// chaque variante la probabilité d'être la meilleure et le temps qu'il reste avant de conclure.
/// </summary>
public static class Experiments
{
    /// <summary>Gain d'une carte ouverte.</summary>
    public const double OpenGain = 1;

    /// <summary>Gain d'une demande.</summary>
    public const double RequestGain = 2;

    /// <summary>Gain en plus d'un titre ouvert puis commencé.</summary>
    public const double StartGain = 3;

    /// <summary>Gain en plus d'un titre ouvert puis fini.</summary>
    public const double FinishGain = 5;

    /// <summary>Variante d'un compte témoin (réglages actuels).</summary>
    public const int Control = -1;

    /// <summary>Unité du tirage : le compte garde sa variante, ou en change à chaque période.</summary>
    public enum Unit
    {
        /// <summary>Une variante par compte, pour toute l'expérience (beaucoup de comptes).</summary>
        Account,

        /// <summary>Variante tirée de nouveau à chaque période (peu de comptes : chacun compare lui-même les variantes).</summary>
        Period,
    }

    /// <summary>Ce qu'il faut pour tirer une variante.</summary>
    /// <param name="Id">Identifiant stable de l'expérience (graine).</param>
    /// <param name="Variants">Nombre de variantes (2 à 4).</param>
    /// <param name="Holdout">Part des comptes témoins (0 à 0,5).</param>
    /// <param name="By">Unité du tirage.</param>
    /// <param name="PeriodDays">Durée d'une période (unité <see cref="Unit.Period"/>).</param>
    public sealed record Spec(string Id, int Variants, double Holdout, Unit By, int PeriodDays);

    /// <summary>
    /// Variante d'un compte à un instant : <see cref="Control"/> pour un témoin, sinon 0 à <c>Variants − 1</c>. Même
    /// expérience, même compte, même période : même variante (aucune mémoire à garder, rien de tiré au hasard du serveur).
    /// </summary>
    public static int Assign(Spec e, string account, double now)
    {
        int k = Math.Clamp(e.Variants, 1, 4);
        if (Uniform(e.Id + "|" + account + "|holdout") < Math.Clamp(e.Holdout, 0, 0.5))
        {
            return Control;
        }

        string slot = e.By == Unit.Period ? Math.Floor(now / (Math.Max(1, e.PeriodDays) * Core.Day)).ToString(CultureInfo.InvariantCulture) : string.Empty;
        return (int)(Exploration.Hash(e.Id + "|" + account + "|" + slot) % (ulong)k);
    }

    /// <summary>Part d'attention d'une place (modèle par position) : la 1re carte est toujours vue, la 10e environ une fois sur 3,5.</summary>
    public static double Exposure(int position) => 1.0 / Math.Log2(1 + Math.Max(1, position));

    /// <summary>Résultat d'une variante.</summary>
    /// <param name="Variant">Variante (<see cref="Control"/> : témoin).</param>
    /// <param name="Accounts">Comptes qui l'ont vue.</param>
    /// <param name="Exposure">Attention reçue (somme de <see cref="Experiments.Exposure(int)"/> des cartes vues).</param>
    /// <param name="Gain">Gain total.</param>
    /// <param name="Rate">Gain par unité d'attention.</param>
    /// <param name="StdError">Erreur type du taux (variabilité entre comptes).</param>
    /// <param name="ProbBest">Probabilité d'être la meilleure.</param>
    public sealed record VariantResult(int Variant, int Accounts, double Exposure, double Gain, double Rate, double StdError, double ProbBest);

    /// <summary>Activité d'un compte sous une variante : attention reçue et gain.</summary>
    public readonly record struct Account(int Variant, double Exposure, double Gain);

    /// <summary>
    /// Attention et gain d'un compte pour ses événements d'une variante : carte vue → attention selon sa place ; ouverte,
    /// demandée → gain ; ouverte puis commencée ou finie (selon l'historique) → gain en plus, une fois par titre.
    /// </summary>
    public static (double Exposure, double Gain) Score(IEnumerable<HomeActivity.Event> events, Func<HomeActivity.Event, (bool Started, bool Finished)> outcome)
    {
        double exposure = 0, gain = 0;
        var credited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in events.Where(HomeActivity.Valid).OrderBy(e => e.T))
        {
            switch (e.Kind)
            {
                case HomeActivity.Shown:
                    exposure += Exposure(e.Pos);
                    break;
                case HomeActivity.Request:
                    gain += RequestGain;
                    break;
                case HomeActivity.Open:
                    gain += OpenGain;
                    if (e.Item.Length > 0 && credited.Add(e.Item))
                    {
                        var (started, finished) = outcome(e);
                        gain += (started ? StartGain : 0) + (finished ? FinishGain : 0);
                    }

                    break;
            }
        }

        return (exposure, gain);
    }

    /// <summary>
    /// Résultat de chaque variante : taux = gain total / attention totale ; erreur type tirée des écarts entre comptes
    /// (un compte très actif ne fait pas à lui seul la conclusion) ; probabilité d'être la meilleure par tirages
    /// reproductibles (graine de l'expérience). Une variante sans attention a un taux nul et aucune chance d'être la meilleure.
    /// </summary>
    public static List<VariantResult> Compare(IReadOnlyList<Account> accounts, string seed, int draws = 4000)
    {
        var groups = accounts.GroupBy(a => a.Variant).OrderBy(g => g.Key).Select(g =>
        {
            var list = g.Where(a => a.Exposure > 0).ToList();
            double exp = list.Sum(a => a.Exposure), gain = list.Sum(a => a.Gain);
            double rate = exp > 0 ? gain / exp : 0;
            // erreur type d'un estimateur par ratio, comptes comme grappes : √(Σ (gᵢ − r·eᵢ)²) / Σ eᵢ, avec un plancher pour
            // un seul compte ou des comptes identiques (sinon une certitude sans fondement)
            double resid = list.Sum(a => Math.Pow(a.Gain - (rate * a.Exposure), 2));
            double se = exp > 0 ? Math.Max(Math.Sqrt(resid) / exp, Math.Sqrt(Math.Max(rate, 0.01) / exp)) : double.PositiveInfinity;
            return (Variant: g.Key, Accounts: list.Count, Exposure: exp, Gain: gain, Rate: rate, Se: se);
        }).ToList();

        var wins = new int[groups.Count];
        var rng = new SplitMix(Exploration.Hash(seed));
        for (int d = 0; d < draws && groups.Count > 0; d++)
        {
            int best = -1;
            double top = double.NegativeInfinity;
            for (int i = 0; i < groups.Count; i++)
            {
                if (groups[i].Exposure <= 0)
                {
                    continue;
                }

                double x = groups[i].Rate + (groups[i].Se * Normal(rng));
                if (x > top)
                {
                    (top, best) = (x, i);
                }
            }

            if (best >= 0)
            {
                wins[best]++;
            }
        }

        return groups.Select((g, i) => new VariantResult(g.Variant, g.Accounts, g.Exposure, g.Gain, g.Rate, g.Se, (double)wins[i] / draws)).ToList();
    }

    /// <summary>
    /// Semaines qu'il faudrait pour voir un écart relatif <paramref name="lift"/> entre variantes (risques de 5 % et 20 %),
    /// d'après l'attention reçue par semaine et le taux de base (sans données : 5 %). Sert à l'avertissement « déconseillé
    /// sur ce serveur » et au temps restant d'une expérience.
    /// </summary>
    public static double WeeksNeeded(double exposurePerWeek, double baseRate, int variants, double lift = 0.2)
    {
        if (exposurePerWeek <= 0)
        {
            return double.PositiveInfinity;
        }

        double r = baseRate > 0 ? baseRate : 0.05;
        double perVariant = 2 * Math.Pow(1.96 + 0.84, 2) / (lift * lift * r);
        return perVariant * Math.Max(2, variants) / exposurePerWeek;
    }

    private static double Uniform(string key) => (Exploration.Hash(key) >> 11) * (1.0 / (1UL << 53));

    // loi normale centrée réduite (Box-Muller), à partir du générateur reproductible
    private static double Normal(SplitMix rng)
    {
        double u1 = Math.Max(rng.NextDouble(), 1e-12), u2 = rng.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
}
