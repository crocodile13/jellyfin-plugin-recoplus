using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;

namespace RecoPlus.Tests;

#pragma warning disable SA1402, SA1649
/// <summary>
/// Répartition des rangées de 1.4.0, gardée telle quelle comme référence : la répartition par sections de 1.5.0 doit donner
/// exactement les mêmes rangées pour les sections par défaut (identité de l'accueil après la mise à jour,
/// <see cref="LegacyAllocationTests"/>). Les tests écrits avec les options d'avant s'en servent aussi (conversion implicite).
/// </summary>
public sealed class LegacyRowOptions
{
    /// <summary>Titres par rangée.</summary>
    public int Size { get; set; } = 20;

    /// <summary>« Films pour toi ».</summary>
    public bool Movies { get; set; }

    /// <summary>« Séries pour toi ».</summary>
    public bool Series { get; set; }

    /// <summary>« Nouveautés pour toi ».</summary>
    public bool New { get; set; }

    /// <summary>« Nouveautés » : arrivés depuis ce nombre de jours.</summary>
    public int NewDays { get; set; } = 30;

    /// <summary>Rangées « Parce que tu as aimé … » (0 à 3).</summary>
    public int Because { get; set; }

    /// <summary>Règle de saga dans chaque rangée (un volet par saga, le premier pas encore vu).</summary>
    public bool Saga { get; set; } = true;

    /// <summary>Au-delà de cette taille, une collection est un regroupement thématique (voir EngineSettings.SagaMax).</summary>
    public int SagaMax { get; set; } = 12;

    /// <summary>
    /// Rangées tirées d'une liste TMDb (« Tendances », « Populaires », « Sorties », « AVenir ») : titres de la bibliothèque de la liste,
    /// dans l'ordre de la rangée pour ce compte (Trending.Order). Rangée absente = pas de rangée.
    /// </summary>
    public Dictionary<string, IReadOnlyList<string>> Lists { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Sortes de titres par rangée (« PourToi », « Tendances », « Populaires », « Sorties », « AVenir », « Nouveautes », « ParceQue ») ;
    /// absente = films et séries ensemble. KindFilter.Split : deux rangées, suffixes « Films » et « Series ».
    /// </summary>
    public Dictionary<string, KindFilter> Kinds { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Reprises entre rangées : un titre déjà montré dans une rangée peut revenir dans une autre s'il fait partie de cette
    /// part des meilleurs titres de celle-ci, selon sa propre question (ressemblance au titre aimé, place dans la liste,
    /// goût…), jamais dans la rangée juste au-dessus. 0 = aucun titre dans deux rangées.
    /// </summary>
    public double RepeatShare { get; set; }

    /// <summary>Reprises entre rangées : nombre maximal de rangées où un même titre apparaît (1 = aucune reprise).</summary>
    public int RepeatMax { get; set; } = 1;

    /// <summary>Rangées que Home Screen Sections montre au compte (identifiants complets) ; null = toutes.</summary>
    public HashSet<string>? Shown { get; set; }

    /// <summary>
    /// Ordre de priorité des sections (rangées de base, préréglées et personnalisées) ; null ou incomplet : réparé par
    /// SectionOrder.Effective (par défaut, celui d'avant 1.4.0, sections personnalisées avant la suite).
    /// </summary>
    public List<string>? Order { get; set; }

    /// <summary>Sections personnalisées (réglées par Kinds comme les autres pour leurs sortes).</summary>
    /// <summary>
    /// Titres vus il y a très longtemps qui peuvent revenir dans les listes du moment (réglage « vus il y a longtemps ») :
    /// acceptés dans les rangées des listes et les sections qui lisent une liste, bien qu'ils ne soient plus candidats.
    /// </summary>
    public HashSet<string> Revivable { get; set; } = new(StringComparer.Ordinal);

    public List<SectionSpec> Custom { get; set; } = new();

    /// <summary>Réglage de sortes d'une rangée de base (« ParceQue2 » → celui de « ParceQue »).</summary>
    public KindFilter KindSetting(string baseRow)
    {
        var b = baseRow.StartsWith(HomeRows.ParceQue, StringComparison.Ordinal) ? HomeRows.ParceQue : baseRow;
        return Kinds.TryGetValue(b, out var k) ? k : (b == HomeRows.Suite ? KindFilter.Split : KindFilter.Both);
    }

    /// <summary>Sortes de titres effectivement admises dans une rangée (« TendancesFilms » : films ; « Films » : films).</summary>
    public KindFilter KindOf(string row)
    {
        var (b, sfx) = HomeRows.SplitOf(row);
        return sfx ?? (KindSetting(b) == KindFilter.Split ? KindFilter.Both : KindSetting(b));
    }

    /// <summary>Copie (les listes et sortes sont partagées, à remplacer et non à modifier).</summary>
    public LegacyRowOptions Clone() => (LegacyRowOptions)MemberwiseClone();

    /// <summary>Mêmes rangées avec les sections de 1.5.0 (sections par défaut, dans l'ordre de priorité réparé).</summary>
    public RowOptions ToNew()
    {
        var specs = new List<SectionSpec>();
        SectionSpec Spec(string id, SectionSource src, KindFilter kind, IReadOnlyList<string>? list = null, bool pins = false, bool anchored = false,
            double top = 1, int min = 0) => new()
        {
            Id = id, Source = src, Kind = kind, List = list ?? Array.Empty<string>(), Pins = pins, Anchored = anchored, NewDays = NewDays,
            NewTopShare = top, MinTitles = min, RepeatShare = RepeatShare,
        };
        foreach (var b in SectionOrder.Effective(Order, SectionOrder.LegacyRows, Custom.Select(c => c.Id).ToList()))
        {
            switch (b)
            {
                case HomeRows.PourToi: specs.Add(Spec(b, SectionSource.Ranking, KindSetting(b), pins: true)); break;
                case HomeRows.Tendances or HomeRows.Populaires or HomeRows.Sorties or HomeRows.AVenir:
                    if (Lists.TryGetValue(b, out var l))
                    {
                        specs.Add(Spec(b, SectionSource.List, KindSetting(b), l));
                    }

                    break;
                case HomeRows.Nouveautes:
                    if (New)
                    {
                        specs.Add(Spec(b, SectionSource.New, KindSetting(b), top: HomeRows140.NewTopShare, min: 4));
                    }

                    break;
                case HomeRows.ParceQue:
                    for (int i = 1; i <= Math.Clamp(Because, 0, 3); i++)
                    {
                        specs.Add(Spec(HomeRows.ParceQue + i, SectionSource.Ranking, KindSetting(HomeRows.ParceQue), anchored: true, min: HomeRows.MinBecause));
                    }

                    break;
                case HomeRows.Suite:
                    if (Movies || Series)
                    {
                        specs.Add(Spec(b, SectionSource.Ranking, KindSetting(b)));
                    }

                    break;
                default:
                    var c = Custom.First(x => x.Id == b);
                    specs.Add(new SectionSpec
                    {
                        Id = c.Id, Source = c.Source, List = c.List, NewDays = c.NewDays, Accept = c.Accept, OrderBy = c.OrderBy, Size = c.Size, Seed = c.Seed,
                        Kind = Kinds.TryGetValue(c.Id, out var ck) ? ck : KindFilter.Both, RepeatShare = RepeatShare,
                    });
                    break;
            }
        }

        // une seule moitié de la suite du classement demandée : l'autre n'est pas montrée
        var shown = Shown;
        if ((Movies || Series) && !(Movies && Series))
        {
            shown = (shown ?? specs.SelectMany(s => HomeRows.Expand(s.Id, s.Kind)).ToHashSet(StringComparer.Ordinal))
                .Where(x => x != (Movies ? HomeRows.Series : HomeRows.Films)).ToHashSet(StringComparer.Ordinal);
        }

        return new RowOptions { Size = Size, Saga = Saga, SagaMax = SagaMax, RepeatMax = RepeatMax, Shown = shown, Revivable = Revivable, Sections = specs };
    }

    /// <summary>Les tests écrits avec les options d'avant passent tels quels.</summary>
    public static implicit operator RowOptions(LegacyRowOptions o) => o.ToNew();
}

/// <summary>Répartition de 1.4.0 (copie de référence).</summary>
public static class HomeRows140
{
    /// <summary>Part du haut du classement des nouveautés de 1.4.0.</summary>
    public const double NewTopShare = 0.25;

    /// <summary>Répartit les titres entre les rangées, une section après l'autre dans l'ordre de priorité, sans doublon.</summary>
    /// <param name="ctx">Contexte du calcul.</param>
    /// <param name="vec">Vecteurs de contenu.</param>
    /// <param name="user">Compte.</param>
    /// <param name="pourToi">« Pour toi » tel qu'il sera affiché (demandes en tête, puis la liste présentée).</param>
    /// <param name="ordered">Ordre de présentation des titres de la bibliothèque (liste présentée puis le reste par score).</param>
    /// <param name="sc">Score de chaque candidat.</param>
    /// <param name="o">Rangées demandées.</param>
    /// <param name="fit">
    /// Titres hors bibliothèque : appelé pour chaque rangée, même sans titre de la bibliothèque (identifiant, titre aimé
    /// des rangées « Parce que … », ses titres de la bibliothèque dans la limite de sa taille), renvoie combien de ces titres restent (les premiers) ;
    /// une valeur négative ou ≥ au nombre reçu ne change rien. Les titres qui sortent redeviennent libres pour les rangées
    /// suivantes ; quelques-uns restent en réserve à la fin de la rangée, sans y être réservés (secours de l'affichage).
    /// </param>
    public static HomeRows.Result Allocate(Context ctx, IReadOnlyDictionary<string, SparseVector> vec, string user, IReadOnlyList<string> pourToi,
        IReadOnlyList<string> ordered, IReadOnlyDictionary<string, double> sc, LegacyRowOptions o, Func<string, string?, IReadOnlyList<string>, int>? fit = null)
    {
        var T = ctx.Ds.Titles;
        int size = Math.Clamp(o.Size, 5, 60);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var rows = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var anchors = new Dictionary<string, string>(StringComparer.Ordinal);
        var anchorIds = new Dictionary<string, string>(StringComparer.Ordinal);

        // reprises : rangées où chaque titre apparaît déjà ; un titre déjà pris revient dans une rangée s'il est parmi ses
        // `strong` premiers (dans l'ordre propre de la rangée, titres déjà pris compris), jamais dans la rangée juste au-dessus
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        int maxRows = Math.Clamp(o.RepeatMax, 1, 10);
        int strong = maxRows > 1 ? (int)Math.Round(size * Math.Clamp(o.RepeatShare, 0.0, 1.0), MidpointRounding.AwayFromZero) : 0;
        IReadOnlyCollection<string> above = Array.Empty<string>();
        IReadOnlyCollection<string> forbid = Array.Empty<string>();   // jamais repris dans la rangée en cours

        List<string> Take(IEnumerable<string> src, int n, int visible, HashSet<string> repeats)
        {
            var l = new List<string>();
            int pos = 0;
            foreach (var id in src)
            {
                if (l.Count >= n)
                {
                    break;
                }

                if (used.Add(id))
                {
                    l.Add(id);
                }
                else if (pos < strong && l.Count < visible && seen.GetValueOrDefault(id) < maxRows && !above.Contains(id) && !forbid.Contains(id) && !l.Contains(id))
                {
                    l.Add(id);
                    repeats.Add(id);
                }

                pos++;
            }

            return l;
        }

        // une rangée : ses titres (taille propre d'une section personnalisée, sinon celle des rangées)
        List<string> Row(string id, string? anchor, IEnumerable<string> src, int rowSize = 0)
        {
            int rs = rowSize > 0 ? Math.Clamp(rowSize, 5, 60) : size;
            var repeats = new HashSet<string>(StringComparer.Ordinal);
            var l = Take(src, rs + HomeRows.Spare, rs, repeats);
            // aussi une rangée sans titre de la bibliothèque : « À venir » ne vit presque que hors bibliothèque, une liste du
            // moment dont le compte a déjà vu les titres de la bibliothèque aussi (sans cet appel, elles restaient vides)
            if (fit is not null)
            {
                var shown = l.Take(rs).ToList();
                int k = fit(id, anchor, shown);
                if (k >= 0 && k < shown.Count)
                {
                    foreach (var x in l.Skip(k).Where(x => !repeats.Contains(x)))
                    {
                        used.Remove(x);
                    }

                    l = l.Take(k).Concat(l.Skip(k).Where(x => !repeats.Contains(x)).Take(HomeRows.Spare)).ToList();
                }
            }

            if (repeats.Count > 0)
            {
                l = HomeRows.Interleave(l, repeats);
            }

            foreach (var x in l)
            {
                seen[x] = seen.GetValueOrDefault(x) + 1;
            }

            if (l.Count > 0)
            {
                above = l;
            }

            return l;
        }

        // règle de saga d'une rangée : un seul volet par saga, et jamais un volet dont un précédent n'est pas encore vu —
        // le premier volet non vu le remplace s'il est libre et va dans la rangée (substitute), sinon le titre est écarté ;
        // une suite dont le début manque à la bibliothèque passe après le reste
        var candidates = new HashSet<string>(ordered, StringComparer.Ordinal);
        IEnumerable<string> Sagaed(IEnumerable<string> src, Func<string, bool>? substitute)
        {
            if (!o.Saga)
            {
                foreach (var id in src)
                {
                    yield return id;
                }

                yield break;
            }

            var sagas = new HashSet<string>(StringComparer.Ordinal);
            var later = new List<string>();
            foreach (var id in src)
            {
                if (Sagas.IsOrphanSequel(ctx.Ds, id))
                {
                    later.Add(id);
                    continue;
                }

                if (Recommender.Franchise(ctx.Ds, id) is { } f && Sagas.IsSaga(ctx.Ds, f, o.SagaMax))
                {
                    if (sagas.Contains(f.Id))
                    {
                        continue;
                    }

                    string? first = null;
                    foreach (var p in ctx.Ds.Collections[f.Id])
                    {
                        if (candidates.Contains(p) && (first is null || Sagas.Order(T[p], T[first]) < 0))
                        {
                            first = p;
                        }
                    }

                    if (first is not null && first != id)
                    {
                        // volet plus loin : remplacé par le premier non vu s'il peut aller ici, écarté sinon (le premier
                        // pourra encore venir plus bas dans la rangée)
                        if (substitute is not null && !used.Contains(first) && substitute(first))
                        {
                            sagas.Add(f.Id);
                            yield return first;
                        }

                        continue;
                    }

                    sagas.Add(f.Id);
                }

                yield return id;
            }

            foreach (var id in later)
            {
                yield return id;
            }
        }

        bool Kind(KindFilter k, string id) => T.TryGetValue(id, out var t) && Trending.Allows(k, t.Kind);
        bool Visible(string id) => o.Shown is null || o.Shown.Contains(id);

        // une rangée de base donne une rangée, ou deux (films, séries) si elle est séparée ; src(sorte) = ses titres possibles
        void Emit(string baseRow, string? anchor, Func<KindFilter, IEnumerable<string>> src, bool always = false, int rowSize = 0)
        {
            foreach (var id in HomeRows.Expand(baseRow, o.KindSetting(baseRow)))
            {
                if (always || Visible(id))
                {
                    rows[id] = Row(id, anchor, src(o.KindOf(id)), rowSize);
                }
            }
        }

        // « Pour toi » : ce que HSS affichera, réserves comprises (aucune rangée ne les reprend). Pas montrée au compte (HSS,
        // rangée coupée) : rien de réservé, la suite du classement commence à son premier titre (avant 1.4.0, ses titres
        // restaient réservés : masquer « Pour toi » faisait disparaître de l'accueil les meilleurs titres du compte)
        void DoPourToi() => Emit(HomeRows.PourToi, null, k => pourToi.Where(id => Kind(k, id)));

        // rangées des listes TMDb (tendances, populaires, nouvelles sorties, à venir) : par défaut juste après « Pour toi »,
        // pour garder leur identité
        void DoList(string lr)
        {
            if (o.Lists.TryGetValue(lr, out var list))
            {
                Emit(lr, null, k => Sagaed(list.Where(id => (candidates.Contains(id) || o.Revivable.Contains(id)) && Kind(k, id)), id => Kind(k, id)));
            }
        }

        void DoNew()
        {
            if (!o.New)
            {
                return;
            }

            double cut = ctx.Now - (Math.Clamp(o.NewDays, 1, 365) * Core.Day);
            var desc = sc.Values.OrderByDescending(v => v).ToList();
            double bar = desc.Count > 0 ? desc[Math.Min(desc.Count - 1, (int)(NewTopShare * desc.Count))] : double.NegativeInfinity;
            foreach (var id in HomeRows.Expand(HomeRows.Nouveautes, o.KindSetting(HomeRows.Nouveautes)).Where(Visible))
            {
                var k = o.KindOf(id);
                var fresh = ordered.Where(x => Kind(k, x) && (T[x].Added ?? 0) >= cut && sc.GetValueOrDefault(x, double.NegativeInfinity) >= bar).ToList();
                var freshRow = Sagaed(fresh, null).ToList();
                rows[id] = freshRow.Count(x => !used.Contains(x)) >= 4 ? Row(id, null, freshRow) : new List<string>();
            }
        }

        void DoBecause()
        {
            int nb = Math.Clamp(o.Because, 0, 3);
            if (nb <= 0)
            {
                return;
            }

            double min = sc.Count > 0 ? sc.Values.Min() : 0, span = sc.Count > 0 ? sc.Values.Max() - min : 0;
            var sig = ctx.Sig.TryGetValue(user, out var su) ? su : new Dictionary<string, double>();
            var hist = ctx.Hist.TryGetValue(user, out var hu) ? hu : new Dictionary<string, Interaction>();
            var sagas = new HashSet<string>(StringComparer.Ordinal);
            var kb = o.KindSetting(HomeRows.ParceQue) == KindFilter.Split ? KindFilter.Both : o.KindSetting(HomeRows.ParceQue);
            int k = 0;
            // point de départ : un titre réellement regardé (pas seulement mis en favori, liké ou demandé)
            foreach (var (a, _) in sig.Where(e => e.Value > 0 && T.TryGetValue(e.Key, out var t) && !t.External && vec.ContainsKey(e.Key)
                                                   && hist.TryGetValue(e.Key, out var ax) && HomeRows.Watched(ax, t))
                         .OrderByDescending(e => e.Value).ThenBy(e => e.Key, StringComparer.Ordinal).Take(HomeRows.AnchorCandidates))
            {
                if (k >= nb)
                {
                    break;
                }

                var fr = Recommender.Franchise(ctx.Ds, a);
                if (fr is { } f && sagas.Contains(f.Id))
                {
                    continue; // un seul titre de départ par saga
                }

                var av = vec[a];
                var free = ordered.Where(id => id != a && Kind(kb, id))     // jamais le titre aimé dans sa propre rangée
                    .Select(id => (Id: id, Sim: av.Dot(vec[id]))).ToList();
                double best = free.Where(x => !used.Contains(x.Id)).Select(x => x.Sim).DefaultIfEmpty(0).Max();
                double floor = Math.Max(HomeRows.MinSimilarity, HomeRows.RelativeSimilarity * best);
                var near = Sagaed(free
                    .Where(x => x.Sim >= floor)
                    .OrderByDescending(x => (0.7 * x.Sim) + (0.3 * (span > 0 ? (sc[x.Id] - min) / span : 0)))
                    .ThenBy(x => x.Id, StringComparer.Ordinal)
                    .Select(x => x.Id), null).ToList();
                // titres que la rangée montrerait : libres, ou repris (parmi ses premiers, pas dans la rangée au-dessus)
                if (near.Where((x, i) => !used.Contains(x) || (i < strong && seen.GetValueOrDefault(x) < maxRows && !above.Contains(x))).Count() < HomeRows.MinBecause)
                {
                    continue;
                }

                k++;
                if (fr is { } f2)
                {
                    sagas.Add(f2.Id); // la saga n'est prise que si la rangée existe : un autre volet peut servir sinon
                }

                Emit(HomeRows.ParceQue + k, a, kk => near.Where(id => Kind(kk, id)), always: true);
                foreach (var id in HomeRows.Expand(HomeRows.ParceQue + k, o.KindSetting(HomeRows.ParceQue)))
                {
                    anchors[id] = T[a].Name;
                    anchorIds[id] = a;
                }
            }

            for (int i = k + 1; i <= nb; i++)
            {
                foreach (var id in HomeRows.Expand(HomeRows.ParceQue + i, o.KindSetting(HomeRows.ParceQue)))
                {
                    rows[id] = new List<string>();
                }
            }
        }

        // suite du classement : « HomeRows.Films » et « Séries » (séparée), une seule sorte, ou les deux réunies. C'est la suite de
        // « Pour toi » : ses meilleurs titres sont ceux de « Pour toi », qu'elle ne reprend donc jamais
        void DoSuite()
        {
            forbid = HomeRows.Expand(HomeRows.PourToi, o.KindSetting(HomeRows.PourToi)).SelectMany(r => rows.GetValueOrDefault(r) ?? new List<string>()).ToHashSet(StringComparer.Ordinal);
            foreach (var id in HomeRows.Expand(HomeRows.Suite, o.KindSetting(HomeRows.Suite)).Where(Visible))
            {
                if (id == HomeRows.Films ? o.Movies : id == HomeRows.Series ? o.Series : o.Movies || o.Series)
                {
                    var k = o.KindOf(id);
                    rows[id] = Row(id, null, Sagaed(ordered.Where(x => Kind(k, x)), x => Kind(k, x)));
                }
            }

            forbid = Array.Empty<string>();
        }

        // section personnalisée : sa source, ses filtres, son ordre, sa taille ; règle de saga comme les autres rangées
        void DoCustom(SectionSpec c)
        {
            if (!HomeRows.Expand(c.Id, o.KindSetting(c.Id)).Any(Visible))
            {
                return;   // aucune de ses formes montrée à ce compte : rien à filtrer ni à trier
            }

            IEnumerable<string> pool = c.Source switch
            {
                SectionSource.List => c.List.Where(id => candidates.Contains(id) || o.Revivable.Contains(id)),
                SectionSource.New => ordered.Where(x => (T[x].Added ?? 0) >= ctx.Now - (Math.Clamp(c.NewDays, 1, 3650) * Core.Day)),
                _ => ordered,
            };
            if (c.Accept is { } accept)
            {
                pool = pool.Where(accept);
            }

            var list = pool.ToList();
            list = c.OrderBy switch
            {
                SectionOrderBy.Added => list.OrderByDescending(x => T[x].Added ?? double.MinValue).ThenBy(x => x, StringComparer.Ordinal).ToList(),
                SectionOrderBy.Released => list.OrderByDescending(x => T[x].Released ?? (T[x].Year is int y ? (y - 1970) * 365.25 * Core.Day : double.MinValue))
                    .ThenBy(x => x, StringComparer.Ordinal).ToList(),
                SectionOrderBy.Rating => list.OrderByDescending(x => T[x].Community ?? double.MinValue).ThenBy(x => x, StringComparer.Ordinal).ToList(),
                SectionOrderBy.Random => list.OrderByDescending(x => Exploration.Gumbel(c.Seed + "|" + c.Id + "|" + x)).ThenBy(x => x, StringComparer.Ordinal).ToList(),
                _ => list,
            };
            Emit(c.Id, null, k => Sagaed(list.Where(id => Kind(k, id)), c.Source == SectionSource.New ? null : id => Kind(k, id)), rowSize: c.Size);
        }

        // dans l'ordre de priorité (par défaut : « Pour toi », listes du moment, nouveautés, « Parce que », sections
        // personnalisées, suite du classement) : chaque section prend ses titres parmi ceux que les précédentes ont laissés
        var customs = o.Custom.ToDictionary(c => c.Id, StringComparer.Ordinal);
        foreach (var b in SectionOrder.Effective(o.Order, SectionOrder.LegacyRows, o.Custom.Select(c => c.Id).ToList()))
        {
            switch (b)
            {
                case HomeRows.PourToi: DoPourToi(); break;
                case HomeRows.Tendances or HomeRows.Populaires or HomeRows.Sorties or HomeRows.AVenir: DoList(b); break;
                case HomeRows.Nouveautes: DoNew(); break;
                case HomeRows.ParceQue: DoBecause(); break;
                case HomeRows.Suite: DoSuite(); break;
                default:
                    if (customs.TryGetValue(b, out var c))
                    {
                        DoCustom(c);
                    }

                    break;
            }
        }

        return new HomeRows.Result(rows, anchors) { AnchorIds = anchorIds };
    }

}
#pragma warning restore SA1402, SA1649
