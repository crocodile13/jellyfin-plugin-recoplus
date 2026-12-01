using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>Sortes de titres d'une rangée d'accueil.</summary>
public enum KindFilter
{
    /// <summary>Films et séries.</summary>
    Both,

    /// <summary>Films seulement.</summary>
    Movies,

    /// <summary>Séries seulement.</summary>
    Series,

    /// <summary>Films et séries, en deux rangées séparées.</summary>
    Split
}

/// <summary>
/// Tendances TMDb du moment (listes « trending » de TMDb, lues via Seerr) : intensité de chaque titre, et ordre de la
/// rangée « Tendances » d'un compte. Fonctions pures.
/// </summary>
public static class Trending
{
    /// <summary>Le titre convient à la sorte demandée.</summary>
    public static bool Allows(KindFilter k, TitleKind kind) => k switch
    {
        KindFilter.Movies => kind == TitleKind.Movie,
        KindFilter.Series => kind == TitleKind.Series,
        _ => true,
    };

    /// <summary>
    /// Intensité de chaque titre des listes de tendances (chaque liste dans l'ordre de TMDb) : 1 / √(1 + place), la place
    /// comptée dans sa liste (films et séries ont chacun leur premier). Un titre présent dans deux listes garde la plus
    /// forte. Décroissance continue : le 1er vaut 1, le 4e 0,5, le 25e 0,2.
    /// </summary>
    public static Dictionary<string, double> Scores(params IReadOnlyList<string>[] lists)
    {
        var res = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var l in lists)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int place = 0;
            foreach (var id in l)
            {
                if (!seen.Add(id))
                {
                    continue;
                }

                double v = 1.0 / Math.Sqrt(1.0 + place++);
                if (!res.TryGetValue(id, out var cur) || v > cur)
                {
                    res[id] = v;
                }
            }
        }

        return res;
    }

    /// <summary>
    /// Renouvellement du jour d'une liste du moment : la clé d'ordre d'un titre (place TMDb mêlée au goût, ≥ 0) passe en
    /// logarithme et reçoit un tirage de Gumbel propre au titre et à la graine (compte, jour, rangée), multiplié par
    /// <paramref name="rotation"/>. Revient à tirer chaque jour la liste titre par titre avec une probabilité proportionnelle
    /// à clé^(1/rotation) : les premiers restent les plus fréquents, ceux du fond passent de temps en temps ; même jour,
    /// même liste. 0 = la clé telle quelle (ordre fixe).
    /// </summary>
    public static double Daily(double key, double rotation, string seed)
        => rotation > 0 && double.IsFinite(rotation) ? Math.Log(Math.Max(key, 1e-6)) + (Math.Min(rotation, 1.0) * Exploration.Gumbel(seed)) : key;

    /// <summary>
    /// Ordre de la rangée « Tendances » pour un compte : mélange de la tendance et du goût du compte, tous deux ramenés à
    /// 0..1 parmi les titres de la rangée. <paramref name="tasteShare"/> = 0 : l'ordre de TMDb ; 1 : le goût seul (parmi les
    /// tendances). À égalité, la tendance la plus forte, puis l'identifiant (ordre stable).
    /// </summary>
    /// <param name="ids">Titres en tendance proposables au compte.</param>
    /// <param name="trend">Intensité de chaque titre (<see cref="Scores"/>).</param>
    /// <param name="taste">Score du compte pour chaque titre (absent = le plus bas).</param>
    /// <param name="tasteShare">Part du goût, 0..1.</param>
    /// <param name="rotation">Renouvellement du jour (<see cref="Daily"/>) ; 0 = ordre fixe.</param>
    /// <param name="seed">Graine du tirage (compte, jour, rangée).</param>
    public static List<string> Order(IEnumerable<string> ids, IReadOnlyDictionary<string, double> trend,
        IReadOnlyDictionary<string, double> taste, double tasteShare, double rotation = 0, string seed = "")
    {
        var l = ids.Distinct(StringComparer.Ordinal).ToList();
        double a = double.IsFinite(tasteShare) ? Math.Clamp(tasteShare, 0.0, 1.0) : 0.0;
        var tv = l.Select(id => taste.TryGetValue(id, out var v) && double.IsFinite(v) ? v : double.NaN).ToList();
        var known = tv.Where(double.IsFinite).ToList();
        double lo = known.Count > 0 ? known.Min() : 0, span = known.Count > 0 ? known.Max() - lo : 0;
        double Norm(double v) => double.IsNaN(v) ? 0.0 : span > 0 ? (v - lo) / span : 1.0;
        return l.Select((id, i) => (Id: id, Tr: trend.GetValueOrDefault(id), Key: Daily(((1.0 - a) * trend.GetValueOrDefault(id)) + (a * Norm(tv[i])), rotation, seed + "|" + id)))
            .OrderByDescending(x => x.Key).ThenByDescending(x => x.Tr).ThenBy(x => x.Id, StringComparer.Ordinal)
            .Select(x => x.Id).ToList();
    }
}

/// <summary>
/// Accueil d'un compte (liste ordonnée des sections de Home Screen Sections) quand une rangée est séparée en deux
/// (films, séries) ou réunie : la nouvelle forme prend la place de l'ancienne. Fonction pure.
/// </summary>
public static class SplitLayout
{
    /// <summary>
    /// Met <paramref name="sections"/> en accord avec le réglage de <paramref name="baseRow"/> :
    /// <list type="bullet">
    /// <item>le compte n'affiche aucune forme de la rangée : rien ne change (il ne l'a pas voulue) ;</item>
    /// <item>il n'affiche que des formes à jour (par exemple une seule moitié) : rien ne change (choix du compte) ;</item>
    /// <item>il affiche une forme périmée seule : remplacée, à sa place, par la forme actuelle (une rangée ou ses deux
    /// moitiés) ;</item>
    /// <item>il affiche les deux : les formes périmées sont retirées.</item>
    /// </list>
    /// </summary>
    /// <returns>La liste a changé.</returns>
    public static bool Apply(List<string> sections, string prefix, string baseRow, KindFilter kind)
    {
        var all = HomeRows.Forms(baseRow).Select(x => prefix + x).ToHashSet(StringComparer.Ordinal);
        var want = HomeRows.Expand(baseRow, kind).Select(x => prefix + x).ToList();
        bool Stale(string s) => all.Contains(s) && !want.Contains(s, StringComparer.Ordinal);
        if (!sections.Any(Stale))
        {
            return false;
        }

        if (sections.Any(s => want.Contains(s, StringComparer.Ordinal)))
        {
            sections.RemoveAll(Stale);
            return true;
        }

        int at = sections.FindIndex(Stale);
        sections.RemoveAll(Stale);
        sections.InsertRange(at, want);
        return true;
    }

    /// <summary>
    /// Même mise en accord pour un tableau de réglages par section (celui de l'administrateur dans Home Screen Sections) :
    /// les formes périmées sont retirées ; chaque forme voulue absente est créée sur le modèle de la première forme
    /// périmée (ordre, affichage, droits), à sa place. Rien à faire si aucune forme périmée n'y figure.
    /// </summary>
    /// <param name="ids">Identifiants des réglages, dans l'ordre du tableau.</param>
    /// <returns>Identifiants à retirer ; identifiants à créer, avec celui dont copier les réglages.</returns>
    public static (List<string> Remove, List<(string Id, string From)> Add) Replace(IReadOnlyList<string> ids, string prefix, string baseRow, KindFilter kind)
    {
        var all = HomeRows.Forms(baseRow).Select(x => prefix + x).ToHashSet(StringComparer.Ordinal);
        var want = HomeRows.Expand(baseRow, kind).Select(x => prefix + x).ToList();
        var stale = ids.Where(s => all.Contains(s) && !want.Contains(s, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
        if (stale.Count == 0)
        {
            return (new List<string>(), new List<(string, string)>());
        }

        return (stale, want.Where(w => !ids.Contains(w, StringComparer.Ordinal)).Select(w => (w, stale[0])).ToList());
    }
}

/// <summary>
/// Rangées Reco+ ajoutées au tableau de Home Screen Sections après qu'un compte a enregistré son propre choix de
/// sections : HSS ne les lui a jamais proposées, elles ne sont pas cochées chez lui, il ne les voit jamais (ticket #80).
/// Reco+ retient, par compte, les rangées déjà proposées (rangées de base : les moitiés d'une rangée séparée comptent
/// comme elle) ; une rangée active du tableau jamais proposée à ce compte est cochée chez lui, une fois. Décochée
/// ensuite, elle le reste. Fonction pure.
/// </summary>
public static class OfferedRows
{
    /// <summary>
    /// Places (OrderIndex) du tableau de Home Screen Sections après le retrait d'entrées : une place que plus aucune entrée
    /// n'occupe est refermée (les suivantes reculent d'un cran), les autres écarts du tableau restent tels quels. Home Screen
    /// Sections 3.0 ne sert plus aucune section quand un écart suit la place 0 (vérifié dans ses sources : seul un écart
    /// après une place supérieure à 0 est reconnu), et le retrait d'une section placée juste après la première en créait un.
    /// </summary>
    /// <param name="remaining">Places des entrées gardées, dans l'ordre du tableau.</param>
    /// <param name="removed">Places des entrées retirées.</param>
    /// <returns>Nouvelles places des entrées gardées, dans le même ordre.</returns>
    public static int[] CloseGaps(IReadOnlyList<int> remaining, IEnumerable<int> removed)
    {
        var res = remaining.ToArray();
        foreach (var k in removed.Distinct().OrderByDescending(x => x))
        {
            if (res.Contains(k))
            {
                continue;   // place encore occupée par une autre entrée : rien à refermer
            }

            for (int i = 0; i < res.Length; i++)
            {
                if (res[i] > k)
                {
                    res[i]--;
                }
            }
        }

        return res;
    }

    /// <summary>Une rangée du tableau de l'administrateur : identifiant HSS, active, modifiable par chaque compte.</summary>
    public sealed record AdminRow(string Id, bool Enabled, bool AllowUserOverride);

    /// <summary>
    /// Sections à cocher chez ce compte (dans l'ordre du tableau) et rangées de base désormais proposées.
    /// </summary>
    /// <param name="enabled">Sections cochées par le compte (identifiants HSS).</param>
    /// <param name="table">Tableau de l'administrateur.</param>
    /// <param name="offered">Rangées de base déjà proposées à ce compte ; null = rien de retenu (première fois).</param>
    /// <param name="prefix">Préfixe des sections Reco+ (« RecoPlus »).</param>
    /// <param name="alive">Sections qui existent : une section supprimée est oubliée (recréée, elle compte comme nouvelle) ; null = toutes.</param>
    public static (List<string> Add, HashSet<string> Offered) Apply(IReadOnlyCollection<string> enabled, IEnumerable<AdminRow> table,
        IReadOnlySet<string>? offered, string prefix, IReadOnlySet<string>? alive = null)
    {
        var before = (offered ?? new HashSet<string>()).Where(b => alive is null || alive.Contains(b)).ToHashSet(StringComparer.Ordinal);
        var now = new HashSet<string>(before, StringComparer.Ordinal);
        var add = new List<string>();
        var on = new HashSet<string>(enabled, StringComparer.Ordinal);
        foreach (var r in table)
        {
            if (!r.Id.StartsWith(prefix, StringComparison.Ordinal) || r.Id.Length == prefix.Length)
            {
                continue;
            }

            var b = HomeRows.SectionOf(r.Id[prefix.Length..]);
            // inactive au tableau : pas proposée ; imposée (sans choix des comptes) : HSS décide lui-même
            if (r.Enabled && r.AllowUserOverride && !on.Contains(r.Id) && !before.Contains(b))
            {
                add.Add(r.Id);
            }

            if (r.Enabled)
            {
                now.Add(b);
            }
        }

        return (add, now);
    }
}
