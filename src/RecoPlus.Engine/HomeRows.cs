using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>Rangées d'accueil demandées pour un compte : ses sections, dans l'ordre de priorité.</summary>
public sealed class RowOptions
{
    /// <summary>Titres par rangée (taille par défaut d'une section).</summary>
    public int Size { get; set; } = 20;

    /// <summary>Règle de saga dans chaque rangée (un volet par saga, le premier pas encore vu).</summary>
    public bool Saga { get; set; } = true;

    /// <summary>Au-delà de cette taille, une collection est un regroupement thématique (voir EngineSettings.SagaMax).</summary>
    public int SagaMax { get; set; } = 12;

    /// <summary>Reprises entre rangées : nombre maximal de rangées où un même titre apparaît (1 = aucune reprise).</summary>
    public int RepeatMax { get; set; } = 1;

    /// <summary>Rangées que Home Screen Sections montre au compte (identifiants complets) ; null = toutes.</summary>
    public HashSet<string>? Shown { get; set; }

    /// <summary>
    /// Titres vus il y a très longtemps qui peuvent revenir dans les listes du moment (réglage « vus il y a longtemps ») :
    /// acceptés dans les sections qui lisent une liste, bien qu'ils ne soient plus candidats.
    /// </summary>
    public HashSet<string> Revivable { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Sections actives, dans l'ordre de priorité : chacune prend ses titres parmi ceux que les précédentes ont laissés.</summary>
    public List<SectionSpec> Sections { get; set; } = new();

    /// <summary>
    /// Diversité appliquée dans chaque section, après ses filtres (null = seulement celle de la liste du compte, comme avant
    /// 1.7.0) : (titres libres de la section, force relative, nombre à classer) → ces titres classés avec la diversité.
    /// </summary>
    public Func<IReadOnlyList<string>, double, int, List<string>>? Diversify { get; set; }

    /// <summary>Section d'une rangée de base, ou null.</summary>
    public SectionSpec? Section(string baseRow) => Sections.FirstOrDefault(s => s.Id == baseRow);

    /// <summary>Réglage de sortes d'une rangée de base (section inconnue : films et séries).</summary>
    public KindFilter KindSetting(string baseRow) => Section(baseRow)?.Kind ?? KindFilter.Both;

    /// <summary>Sortes de titres effectivement admises dans une rangée (« TendancesFilms » : films ; « Films » : films).</summary>
    public KindFilter KindOf(string row)
    {
        var (b, sfx) = HomeRows.SplitOf(row);
        return sfx ?? (KindSetting(b) == KindFilter.Split ? KindFilter.Both : KindSetting(b));
    }

    /// <summary>Copie (les sections et listes sont partagées, à remplacer et non à modifier).</summary>
    public RowOptions Clone() => (RowOptions)MemberwiseClone();
}

/// <summary>Contenu d'une rangée d'accueil.</summary>
public enum RowSource
{
    /// <summary>Titres de la bibliothèque seulement.</summary>
    Local,

    /// <summary>Titres hors bibliothèque (Seerr) seulement.</summary>
    Seerr,

    /// <summary>Les deux, mélangés.</summary>
    Mix
}

/// <summary>Façon de mélanger bibliothèque et hors bibliothèque dans une rangée.</summary>
public sealed class MixOptions
{
    /// <summary>Libre (classement commun du moteur) ; sinon à intervalle fixe.</summary>
    public bool Free { get; set; }

    /// <summary>Intervalle fixe : un titre hors bibliothèque toutes les N cartes.</summary>
    public int Every { get; set; } = 3;

    /// <summary>Libre : nombre minimal de titres hors bibliothèque montrés.</summary>
    public int MinFree { get; set; }

    /// <summary>Libre : nombre maximal de titres hors bibliothèque placés d'eux-mêmes (0 = aucune limite).</summary>
    public int MaxFree { get; set; }

    /// <summary>Libre : places « découverte » (les mieux notés qui n'ont pas trouvé de place).</summary>
    public int Discovery { get; set; }

    /// <summary>Façon de mélanger d'une section (bornée).</summary>
    public static MixOptions Of(HomeSection s) => new()
    {
        Free = s.MixMode == MixMode.Score,
        Every = Math.Clamp(s.MixEvery, 2, 20),
        MinFree = Math.Clamp(s.MinFree, 0, 20),
        MaxFree = Math.Clamp(s.MaxFree, 0, 60),
        Discovery = Math.Clamp(s.DiscoverySlots, 0, 10),
    };
}

/// <summary>
/// Répartit les recommandations d'un compte entre ses sections d'accueil, une après l'autre dans l'ordre de priorité,
/// sans qu'un titre apparaisse deux fois (sauf reprise permise par une section). Chaque section a la même mécanique : sa
/// source (classement du compte, nouveautés, liste du moment), ses filtres, son ordre, son ancrage éventuel autour d'un
/// titre aimé, ses sortes (films, séries, séparée). Les autres rangées de l'accueil (celles de Jellyfin ou d'autres
/// plugins) ne sont pas concernées.
/// </summary>
public static class HomeRows
{
    /// <summary>Identifiants des sections préréglées (suffixes des sections Home Screen Sections).</summary>
    public const string PourToi = "PourToi", Films = "Films", Series = "Series", Nouveautes = "Nouveautes", ParceQue = "ParceQue", Tendances = "Tendances",
        Populaires = "Populaires", Meilleurs = "Meilleurs", Sorties = "Sorties", AVenir = "AVenir";

    /// <summary>
    /// Suite du classement après les autres rangées. Séparée par défaut, ses deux moitiés gardent leurs identifiants
    /// historiques : « Films » et « Series » ; réunie, c'est la rangée « Suite » (films et séries).
    /// </summary>
    public const string Suite = "Suite";

    /// <summary>Listes TMDb du moment qu'une section peut lire.</summary>
    public static readonly string[] ListRows = { Tendances, Populaires, Meilleurs, Sorties, AVenir };

    /// <summary>Sections créées par défaut, dans leur ordre de priorité (identifiants historiques, gardés pour Home Screen Sections).</summary>
    public static readonly string[] PresetIds = { PourToi, Tendances, Populaires, Meilleurs, Sorties, AVenir, Nouveautes, ParceQue + 1, ParceQue + 2, ParceQue + 3, Suite };

    /// <summary>Suffixes des deux rangées d'une rangée séparée (films, séries).</summary>
    public const string MoviesSuffix = "Films", SeriesSuffix = "Series";

    /// <summary>
    /// Rangée de base et sorte imposée par le suffixe : « TendancesFilms » → (« Tendances », films) ; « ParceQue2Series » →
    /// (« ParceQue2 », séries) ; « Films » et « Series » restent elles-mêmes, de leur sorte ; sinon (rangée, null).
    /// </summary>
    public static (string Base, KindFilter? Kind) SplitOf(string row)
    {
        if (row == Films)
        {
            return (Suite, KindFilter.Movies);
        }

        if (row == Series)
        {
            return (Suite, KindFilter.Series);
        }

        if (row.Length > MoviesSuffix.Length && row.EndsWith(MoviesSuffix, StringComparison.Ordinal))
        {
            return (row[..^MoviesSuffix.Length], KindFilter.Movies);
        }

        if (row.Length > SeriesSuffix.Length && row.EndsWith(SeriesSuffix, StringComparison.Ordinal))
        {
            return (row[..^SeriesSuffix.Length], KindFilter.Series);
        }

        return (row, null);
    }

    /// <summary>Section d'une rangée : « ParceQue2Films » → « ParceQue2 », « Films » → « Suite ».</summary>
    public static string SectionOf(string row) => SplitOf(row).Base;

    /// <summary>Type de rangée, pour les bilans : « ParceQue2Films » → « ParceQue », « TendancesSeries » → « Tendances ».</summary>
    public static string KindOfRow(string row)
    {
        var b = SplitOf(row).Base;
        return b.StartsWith(ParceQue, StringComparison.Ordinal) ? ParceQue : b;
    }

    /// <summary>Identifiants des rangées produites par une section selon son réglage de sortes.</summary>
    public static IEnumerable<string> Expand(string baseRow, KindFilter k) => baseRow == Suite
        ? k switch
        {
            KindFilter.Split => new[] { Films, Series },
            KindFilter.Movies => new[] { Films },
            KindFilter.Series => new[] { Series },
            _ => new[] { Suite },
        }
        : k == KindFilter.Split ? new[] { baseRow + MoviesSuffix, baseRow + SeriesSuffix } : new[] { baseRow };

    /// <summary>Toutes les formes possibles d'une section (réunie, ses moitiés), pour reconnaître celles d'un accueil.</summary>
    public static IEnumerable<string> Forms(string baseRow)
        => Expand(baseRow, KindFilter.Split).Append(baseRow == Suite ? Suite : baseRow).Distinct(StringComparer.Ordinal);

    /// <summary>Titres de réserve par rangée (droits d'accès revérifiés à l'affichage).</summary>
    public const int Spare = 6;

    /// <summary>Ressemblance minimale absolue avec le titre aimé d'une section ancrée (plancher).</summary>
    public const double MinSimilarity = 0.05;

    /// <summary>
    /// Ressemblance minimale relative : part de la ressemblance du voisin le plus proche encore libre. Les ressemblances
    /// dépendent de la bibliothèque (nombre et finesse des métadonnées) : un seuil fixe vide les rangées des unes et
    /// remplit celles des autres de titres sans rapport.
    /// </summary>
    public const double RelativeSimilarity = 0.4;

    /// <summary>Titres aimés examinés comme points de départ des sections ancrées (les plus forts d'abord).</summary>
    public const int AnchorCandidates = 40;

    /// <summary>Titres au minimum d'une section « Parce que tu as aimé … » préréglée (sinon, titre aimé suivant).</summary>
    public const int MinBecause = 6;

    /// <summary>Résultat : titres par rangée, et titre aimé (nom, identifiant) de chaque rangée ancrée.</summary>
    public sealed record Result(Dictionary<string, List<string>> Rows, Dictionary<string, string> Anchors)
    {
        /// <summary>Identifiant du titre aimé de chaque rangée ancrée.</summary>
        public Dictionary<string, string> AnchorIds { get; init; } = new(StringComparer.Ordinal);
    }

    /// <summary>Poids d'un dosage arrondi à la précision des curseurs : 1 − 0,7 vaut exactement 0,3.</summary>
    public static double Complement(double share) => Math.Round(1.0 - Math.Clamp(share, 0, 1), 6);

    /// <summary>Répartit les titres entre les rangées, une section après l'autre dans l'ordre de priorité, sans doublon.</summary>
    /// <param name="ctx">Contexte du calcul.</param>
    /// <param name="vec">Vecteurs de contenu.</param>
    /// <param name="user">Compte.</param>
    /// <param name="pourToi">Liste présentée telle qu'elle sera affichée (épinglés en tête, puis la liste présentée).</param>
    /// <param name="ordered">Ordre de présentation des titres de la bibliothèque (liste présentée puis le reste par score).</param>
    /// <param name="sc">Score de chaque candidat.</param>
    /// <param name="o">Sections du compte.</param>
    /// <param name="fit">
    /// Titres hors bibliothèque : appelé pour chaque rangée, même sans titre de la bibliothèque (identifiant, titre aimé
    /// d'une rangée ancrée, ses titres de la bibliothèque dans la limite de sa taille), renvoie combien de ces titres restent
    /// (les premiers) ; une valeur négative ou ≥ au nombre reçu ne change rien. Les titres qui sortent redeviennent libres
    /// pour les rangées suivantes ; quelques-uns restent en réserve à la fin de la rangée, sans y être réservés.
    /// </param>
    public static Result Allocate(Context ctx, IReadOnlyDictionary<string, SparseVector> vec, string user, IReadOnlyList<string> pourToi,
        IReadOnlyList<string> ordered, IReadOnlyDictionary<string, double> sc, RowOptions o, Func<string, string?, IReadOnlyList<string>, int>? fit = null)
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
        IReadOnlyCollection<string> above = Array.Empty<string>();
        IReadOnlyCollection<string> forbid = Array.Empty<string>();   // jamais repris dans la rangée en cours

        int RowSize(SectionSpec s) => s.Size > 0 ? Math.Clamp(s.Size, 5, 60) : size;
        int Strong(SectionSpec s) => maxRows > 1 ? (int)Math.Round(RowSize(s) * Math.Clamp(s.RepeatShare, 0.0, 1.0), MidpointRounding.AwayFromZero) : 0;

        List<string> Take(IEnumerable<string> src, int n, int visible, int strong, HashSet<string> repeats)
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

        // une rangée : ses titres, dans la limite de la taille de sa section
        List<string> Row(string id, string? anchor, IEnumerable<string> src, SectionSpec s)
        {
            int rs = RowSize(s);
            var repeats = new HashSet<string>(StringComparer.Ordinal);
            var l = Take(src, rs + Spare, rs, Strong(s), repeats);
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

                    l = l.Take(k).Concat(l.Skip(k).Where(x => !repeats.Contains(x)).Take(Spare)).ToList();
                }
            }

            if (repeats.Count > 0)
            {
                l = Interleave(l, repeats);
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
        bool Accepted(SectionSpec s, string id) => s.Accept is null || s.Accept(id);

        // titres possibles d'une section selon sa source, filtrés, avant l'ordre : le classement (liste présentée puis le
        // reste), les arrivées récentes (dans le haut du classement si demandé), la liste du moment dans l'ordre du compte
        IEnumerable<string> Pool(SectionSpec s)
        {
            IEnumerable<string> pool = s.Source switch
            {
                SectionSource.List => s.List.Where(id => candidates.Contains(id) || o.Revivable.Contains(id)),
                SectionSource.New => Arrivals(s),
                _ => s.Ordered ?? ordered,
            };
            return s.Accept is null ? pool : pool.Where(s.Accept);
        }

        IEnumerable<string> Arrivals(SectionSpec s)
        {
            double cut = ctx.Now - (Math.Clamp(s.NewDays, 1, 3650) * Core.Day);
            if (s.NewTopShare >= 1)
            {
                return ordered.Where(x => (T[x].Added ?? 0) >= cut);
            }

            // seulement celles du haut du classement par goût : sans cela, tout ce qui arrive remplit la rangée, même sans
            // aucun rapport avec le compte (peu de titres arrivent en un mois)
            var desc = sc.Values.OrderByDescending(v => v).ToList();
            double bar = desc.Count > 0 ? desc[Math.Min(desc.Count - 1, (int)(Math.Clamp(s.NewTopShare, 0, 1) * desc.Count))] : double.NegativeInfinity;
            return ordered.Where(x => (T[x].Added ?? 0) >= cut && sc.GetValueOrDefault(x, double.NegativeInfinity) >= bar);
        }

        List<string> Ordered(SectionSpec s, IEnumerable<string> pool) => s.OrderBy switch
        {
            SectionOrderBy.Added => pool.OrderByDescending(x => T[x].Added ?? double.MinValue).ThenBy(x => x, StringComparer.Ordinal).ToList(),
            SectionOrderBy.Released => pool.OrderByDescending(x => T[x].Released ?? (T[x].Year is int y ? (y - 1970) * 365.25 * Core.Day : double.MinValue))
                .ThenBy(x => x, StringComparer.Ordinal).ToList(),
            SectionOrderBy.Rating => pool.OrderByDescending(x => T[x].Community ?? double.MinValue).ThenBy(x => x, StringComparer.Ordinal).ToList(),
            SectionOrderBy.Random => pool.OrderByDescending(x => Exploration.Gumbel(s.Seed + "|" + s.Id + "|" + x)).ThenBy(x => x, StringComparer.Ordinal).ToList(),
            _ => pool.ToList(),
        };

        // diversité dans la section (réglage commun) : ses titres encore libres, après ses filtres, classés avec la diversité à
        // sa force ; ceux déjà pris ou interdits suivent dans leur ordre. Seulement là où le goût fait l'ordre et où la section
        // n'a pas sa propre liste présentée (composition du haut de liste) : ni une liste du moment (ordre tendance × goût),
        // ni une section ancrée (la ressemblance au titre aimé est voulue). Mémorisé par sorte : Emit lit deux fois.
        var diverse = new Dictionary<(string, KindFilter), List<string>>();
        IEnumerable<string> Diverse(SectionSpec s, KindFilter k, IEnumerable<string> src)
        {
            if (o.Diversify is null || s.OrderBy != SectionOrderBy.Taste || s.Anchored || s.Source == SectionSource.List || s.Ordered is not null)
            {
                return src;
            }

            if (!diverse.TryGetValue((s.Id, k), out var res))
            {
                var all = src.ToList();
                var free = all.Where(id => !used.Contains(id) && !forbid.Contains(id)).ToList();
                int n = Math.Clamp((s.Size > 0 ? s.Size : o.Size) * 2, 10, 120);
                var head = free.Count == 0 ? new List<string>() : o.Diversify(free, s.Diversity, Math.Min(n, free.Count));
                var inHead = new HashSet<string>(head, StringComparer.Ordinal);
                diverse[(s.Id, k)] = res = head.Concat(all.Where(id => !inHead.Contains(id))).ToList();
            }

            return res;
        }

        // une section donne une rangée, ou deux (films, séries) si elle est séparée ; src(sorte) = ses titres possibles ; au
        // moins MinTitles titres libres, sinon la rangée reste vide (donc masquée), sans rien réserver
        void Emit(SectionSpec s, string? anchor, Func<KindFilter, IEnumerable<string>> src, bool always = false)
        {
            foreach (var id in Expand(s.Id, s.Kind))
            {
                if (!always && !Visible(id))
                {
                    continue;
                }

                var k = o.KindOf(id);
                if (s.MinTitles > 0 && !s.Anchored && src(k).Where(x => !used.Contains(x)).Take(s.MinTitles).Count() < s.MinTitles)
                {
                    rows[id] = new List<string>();
                    continue;
                }

                rows[id] = Row(id, anchor, src(k), s);
            }
        }

        // rangées des sections du classement qui portent les épinglés : la suite du classement ne reprend jamais leurs titres
        var pinRows = new List<string>();

        // section du classement avec les épinglés (« Pour toi ») : la liste présentée telle quelle, épinglés en tête (déjà
        // classée, diversifiée et soumise à la règle de saga) ; filtrée, elle continue avec le reste du classement pour se
        // remplir. Pas montrée au compte (HSS, section coupée) : rien de réservé (avant 1.4.0, masquer « Pour toi » faisait
        // disparaître ses titres de l'accueil)
        void DoPins(SectionSpec s)
        {
            var presented = s.Presented ?? pourToi;
            var list = s.Accept is null ? presented : presented.Concat(s.Ordered ?? ordered).Distinct(StringComparer.Ordinal).Where(s.Accept);
            if (s.OrderBy != SectionOrderBy.Taste)
            {
                list = Ordered(s, list);
            }

            Emit(s, null, k => list.Where(id => Kind(k, id)));
            pinRows.AddRange(Expand(s.Id, s.Kind).Where(rows.ContainsKey));
        }

        // autre section : sa source, ses filtres, son ordre, la règle de saga. Une section du classement sans filtre ni autre
        // ordre continue les sections à épinglés : elle ne reprend jamais leurs titres (ce sont ses meilleurs)
        void DoPlain(SectionSpec s)
        {
            var list = Ordered(s, Pool(s));
            bool continuation = s.Source == SectionSource.Ranking && s.Accept is null && s.OrderBy == SectionOrderBy.Taste;
            if (continuation)
            {
                forbid = pinRows.SelectMany(r => rows.GetValueOrDefault(r) ?? new List<string>()).ToHashSet(StringComparer.Ordinal);
            }

            // nouveautés : un volet arrivé récemment n'est pas remplacé par un ancien (il n'est pas une nouveauté)
            Func<KindFilter, Func<string, bool>?> substitute = k => s.Source == SectionSource.New ? null : id => Kind(k, id) && Accepted(s, id);
            Emit(s, null, k => Sagaed(Diverse(s, k, list.Where(id => Kind(k, id))), substitute(k)));
            forbid = Array.Empty<string>();
        }

        // sections ancrées : chacune autour du titre aimé suivant (les plus aimés d'abord, jamais deux d'une même saga), avec
        // les titres de sa source qui lui ressemblent le plus ; un titre aimé qui n'en a pas assez passe son tour
        double scMin = sc.Count > 0 ? sc.Values.Min() : 0, scSpan = sc.Count > 0 ? sc.Values.Max() - scMin : 0;
        List<string>? anchorList = null;
        int anchorAt = 0;
        var anchorSagas = new HashSet<string>(StringComparer.Ordinal);
        List<string> AnchorList()
        {
            var sig = ctx.Sig.TryGetValue(user, out var su) ? su : new Dictionary<string, double>();
            var hist = ctx.Hist.TryGetValue(user, out var hu) ? hu : new Dictionary<string, Interaction>();
            // point de départ : un titre réellement regardé (pas seulement mis en favori, liké ou demandé)
            return sig.Where(e => e.Value > 0 && T.TryGetValue(e.Key, out var t) && !t.External && vec.ContainsKey(e.Key)
                                  && hist.TryGetValue(e.Key, out var ax) && Watched(ax, t))
                .OrderByDescending(e => e.Value).ThenBy(e => e.Key, StringComparer.Ordinal).Take(AnchorCandidates).Select(e => e.Key).ToList();
        }

        void DoAnchored(SectionSpec s)
        {
            anchorList ??= AnchorList();
            var kb = s.Kind == KindFilter.Split ? KindFilter.Both : s.Kind;
            double ws = Math.Clamp(s.SimilarityShare, 0, 1), wt = Complement(ws);
            int strong = Strong(s);
            var pool = Pool(s).ToList();
            while (anchorAt < anchorList.Count)
            {
                var a = anchorList[anchorAt++];
                var fr = Recommender.Franchise(ctx.Ds, a);
                if (fr is { } f && anchorSagas.Contains(f.Id))
                {
                    continue; // un seul titre de départ par saga
                }

                var av = vec[a];
                var free = pool.Where(id => id != a && Kind(kb, id))     // jamais le titre aimé dans sa propre rangée
                    .Select(id => (Id: id, Sim: vec.TryGetValue(id, out var iv) ? av.Dot(iv) : 0)).ToList();
                double best = free.Where(x => !used.Contains(x.Id)).Select(x => x.Sim).DefaultIfEmpty(0).Max();
                double floor = Math.Max(MinSimilarity, RelativeSimilarity * best);
                var near = Sagaed(free
                    .Where(x => x.Sim >= floor)
                    .OrderByDescending(x => (ws * x.Sim) + (wt * (scSpan > 0 ? (sc.GetValueOrDefault(x.Id, scMin) - scMin) / scSpan : 0)))
                    .ThenBy(x => x.Id, StringComparer.Ordinal)
                    .Select(x => x.Id), null).ToList();
                // titres que la rangée montrerait : libres, ou repris (parmi ses premiers, pas dans la rangée au-dessus)
                if (near.Where((x, i) => !used.Contains(x) || (i < strong && seen.GetValueOrDefault(x) < maxRows && !above.Contains(x))).Count() < s.MinTitles)
                {
                    continue;
                }

                if (fr is { } f2)
                {
                    anchorSagas.Add(f2.Id); // la saga n'est prise que si la rangée existe : un autre volet peut servir sinon
                }

                Emit(s, a, kk => near.Where(id => Kind(kk, id)), always: true);
                foreach (var id in Expand(s.Id, s.Kind))
                {
                    anchors[id] = T[a].Name;
                    anchorIds[id] = a;
                }

                return;
            }

            foreach (var id in Expand(s.Id, s.Kind))
            {
                rows[id] = new List<string>();   // plus de titre aimé qui convienne
            }
        }

        // dans l'ordre de priorité : chaque section prend ses titres parmi ceux que les précédentes ont laissés ; une section
        // dont aucune forme n'est montrée au compte n'est ni calculée ni ne réserve de titre
        foreach (var s in o.Sections)
        {
            if (!Expand(s.Id, s.Kind).Any(Visible))
            {
                continue;
            }

            if (s.Anchored)
            {
                DoAnchored(s);
            }
            else if (s.Pins && s.Source == SectionSource.Ranking)
            {
                DoPins(s);
            }
            else
            {
                DoPlain(s);
            }
        }

        return new Result(rows, anchors) { AnchorIds = anchorIds };
    }


    /// <summary>Listes alternées (une de chaque à tour de rôle), sans doublon : les moitiés d'une rangée séparée, les rangées « Parce que ».</summary>
    public static List<string> RoundRobin(IReadOnlyList<IReadOnlyList<string>> lists)
    {
        var res = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int longest = lists.Count == 0 ? 0 : lists.Max(l => l.Count);
        for (int i = 0; i < longest; i++)
        {
            foreach (var l in lists)
            {
                if (i < l.Count && seen.Add(l[i]))
                {
                    res.Add(l[i]);
                }
            }
        }

        return res;
    }

    /// <summary>
    /// Reprises intercalées : jamais en première carte ni deux de suite (sinon les meilleurs titres de la rangée, souvent
    /// des reprises, ouvrent la rangée avec ce qu'une rangée précédente vient de montrer) ; l'ordre est gardé autrement.
    /// Une reprise sans titre neuf après elle reste en fin de rangée.
    /// </summary>
    public static List<string> Interleave(IReadOnlyList<string> row, IReadOnlySet<string> repeats)
    {
        var res = new List<string>(row.Count);
        var wait = new Queue<string>();
        foreach (var id in row)
        {
            if (!repeats.Contains(id))
            {
                res.Add(id);
                if (wait.Count > 0)
                {
                    res.Add(wait.Dequeue());
                }
            }
            else if (res.Count > 0 && !repeats.Contains(res[^1]) && wait.Count == 0)
            {
                res.Add(id);
            }
            else
            {
                wait.Enqueue(id);
            }
        }

        res.AddRange(wait);
        return res;
    }

    /// <summary>
    /// Regardé pour de bon, de quoi dire « tu as aimé » : film vu ou regardé au moins à moitié, série dont au moins un
    /// épisode a été vu.
    /// </summary>
    public static bool Watched(Interaction x, Title t)
        => t.Kind == TitleKind.Movie ? x.Played || x.Completion >= 0.5 : x.Episodes > 0 || x.Played || x.Completion > 0;

    /// <summary>
    /// Mélange libre : place de chaque titre hors bibliothèque dans la rangée « Pour toi » = nombre de titres de la
    /// bibliothèque mieux notés que lui (une place égale au nombre de titres montrés = derrière toute la rangée, non montré).
    /// Si moins de <paramref name="minShown"/> titres hors bibliothèque trouvent une place, les mieux classés de ceux qui
    /// n'en ont pas sont ajoutés quand même, répartis régulièrement dans la rangée (jamais plus loin que leur propre place).
    /// </summary>
    /// <param name="lib">Score commun de chaque titre de la bibliothèque montré, dans l'ordre de la rangée.</param>
    /// <param name="ext">Score commun de chaque titre hors bibliothèque, du mieux au moins bien classé.</param>
    /// <param name="minShown">Nombre minimal de titres hors bibliothèque montrés (0 = classement seul).</param>
    public static int[] FreePlaces(IReadOnlyList<double> lib, IReadOnlyList<double> ext, int minShown)
    {
        int n = lib.Count;
        var after = ext.Select(e => lib.Count(x => x > e)).ToArray();
        if (n == 0)
        {
            return after;
        }

        int missing = Math.Min(Math.Max(0, minShown), ext.Count) - after.Count(a => a < n);
        if (missing <= 0)
        {
            return after;
        }

        return ForcePlaces(after, n, Enumerable.Range(0, ext.Count), missing);
    }

    /// <summary>
    /// Rangée finale d'un mélange libre, qui garde sa taille (<paramref name="libCount"/> cartes) : chaque titre hors
    /// bibliothèque placé (place &lt; libCount) s'insère après ses <c>after</c> premiers titres de la bibliothèque, puis la
    /// rangée est coupée à sa taille. Les titres hors bibliothèque coupés repassent à « non placé » (libCount) ; renvoie
    /// aussi le nombre de titres de la bibliothèque qui restent (les premiers, dans l'ordre).
    /// </summary>
    public static (int[] After, int KeptLibrary) FitRow(int[] after, int libCount) => FitRow(after, libCount, libCount);

    /// <summary>Comme <see cref="FitRow(int[], int)"/>, pour une rangée de <paramref name="size"/> cartes.</summary>
    public static (int[] After, int KeptLibrary) FitRow(int[] after, int libCount, int size)
    {
        var res = (int[])after.Clone();
        var order = Enumerable.Range(0, after.Length).Where(i => after[i] >= 0 && after[i] < libCount)
            .OrderBy(i => after[i]).ThenBy(i => i).ToList();
        var kept = new HashSet<int>();
        int total = 0, lib = 0, k = 0;
        for (int l = 0; l <= libCount && total < size; l++)
        {
            while (k < order.Count && after[order[k]] == l && total < size)
            {
                kept.Add(order[k++]);
                total++;
            }

            if (l < libCount && total < size)
            {
                lib++;
                total++;
            }
        }

        for (int i = 0; i < res.Length; i++)
        {
            if (res[i] >= libCount || (res[i] >= 0 && !kept.Contains(i)))
            {
                res[i] = libCount;
            }
        }

        return (res, lib);
    }

    /// <summary>
    /// Place les titres hors bibliothèque d'une rangée. Renvoie, pour chacun, le nombre de titres de la bibliothèque qui le
    /// précèdent (≥ <c>lib.Count</c> = pas dans la rangée), et le nombre de titres de la bibliothèque qui restent (les
    /// premiers) ; la rangée garde sa taille (<paramref name="size"/> cartes au plus).
    /// Seerr : les titres hors bibliothèque seuls, dans l'ordre. Mélange à intervalle fixe : un toutes les N cartes. Mélange
    /// libre : chacun après les titres de la bibliothèque mieux classés que lui (<see cref="FreePlaces"/>), minimum,
    /// maximum et places découverte compris.
    /// </summary>
    /// <param name="lib">Clé de classement de chaque titre de la bibliothèque de la rangée, dans l'ordre.</param>
    /// <param name="ext">Clé de classement de chaque titre hors bibliothèque, du mieux au moins bien classé.</param>
    /// <param name="source">Contenu de la rangée (Local : rien n'est placé).</param>
    /// <param name="o">Façon de mélanger.</param>
    /// <param name="discovery">Mélange libre : ordre de préférence pour les places découverte (indices de <paramref name="ext"/>).</param>
    /// <param name="size">Cartes de la rangée.</param>
    public static (int[] After, int KeptLibrary) PlaceRow(IReadOnlyList<double> lib, IReadOnlyList<double> ext, RowSource source,
        MixOptions o, IEnumerable<int>? discovery, int size)
    {
        int n = lib.Count;
        size = Math.Max(0, size);
        if (source == RowSource.Local || ext.Count == 0 || size == 0)
        {
            return (Enumerable.Repeat(n, ext.Count).ToArray(), Math.Min(n, size));
        }

        if (source == RowSource.Seerr)
        {
            // les titres hors bibliothèque seuls (aucun titre de la bibliothèque devant eux)
            return (Enumerable.Range(0, ext.Count).Select(i => i < size ? 0 : n).ToArray(), 0);
        }

        int[] after;
        if (o.Free)
        {
            after = FreePlaces(lib, ext, Math.Clamp(o.MinFree, 0, 60));
            if (o.MaxFree > 0)
            {
                after = CapPlaces(after, n, Math.Min(o.MaxFree, 60));
            }

            after = ForcePlaces(after, n, discovery ?? Enumerable.Empty<int>(), Math.Clamp(o.Discovery, 0, 10));
        }
        else
        {
            // intervalle fixe : la carte p (1, 2, …) est hors bibliothèque si p est un multiple de N
            int every = Math.Clamp(o.Every, 2, 20), libSeen = 0, e = 0;
            after = Enumerable.Repeat(n, ext.Count).ToArray();
            for (int p = 1; p <= size && libSeen < n; p++)
            {
                if (p % every == 0 && e < ext.Count)
                {
                    after[e++] = libSeen;
                }
                else
                {
                    libSeen++;
                }
            }
        }

        return FitRow(after, n, size);
    }

    /// <summary>
    /// Rangée mélangée trop courte (peu de titres de la bibliothèque, comme une liste du moment) : les titres hors
    /// bibliothèque non placés la complètent, à la suite, dans leur ordre de classement, jusqu'à sa taille. Rien si la
    /// bibliothèque a été coupée (la rangée est déjà pleine).
    /// </summary>
    /// <param name="after">Places issues de <see cref="PlaceRow"/> (≥ <paramref name="libCount"/> = non placé).</param>
    /// <param name="libCount">Titres de la bibliothèque de la rangée.</param>
    /// <param name="kept">Titres de la bibliothèque gardés.</param>
    /// <param name="size">Cartes de la rangée.</param>
    /// <returns>Indices des titres à ajouter en fin de rangée, dans l'ordre.</returns>
    public static List<int> FillTail(IReadOnlyList<int> after, int libCount, int kept, int size)
    {
        int placed = after.Count(a => a >= 0 && a < libCount);
        int room = size - kept - placed;
        if (kept < libCount || room <= 0)
        {
            return new List<int>();
        }

        return Enumerable.Range(0, after.Count).Where(i => after[i] >= libCount).Take(room).ToList();
    }

    /// <summary>
    /// Au plus <paramref name="max"/> titres hors bibliothèque dans la rangée : les mieux classés (ordre des indices)
    /// gardent leur place, les autres passent derrière la rangée. Garde la bibliothèque présente même quand
    /// l'exploration trouve beaucoup de titres mieux classés.
    /// </summary>
    public static int[] CapPlaces(int[] after, int libCount, int max)
    {
        int kept = 0;
        for (int i = 0; i < after.Length; i++)
        {
            if (after[i] >= 0 && after[i] < libCount && kept++ >= Math.Max(0, max))
            {
                after[i] = libCount;
            }
        }

        return after;
    }

    /// <summary>
    /// Place de force jusqu'à <paramref name="count"/> titres hors bibliothèque qui n'ont pas de place (place ≥
    /// <paramref name="libCount"/>), pris dans l'ordre <paramref name="order"/>, répartis régulièrement dans la rangée.
    /// </summary>
    public static int[] ForcePlaces(int[] after, int libCount, IEnumerable<int> order, int count)
    {
        if (libCount <= 0 || count <= 0)
        {
            return after;
        }

        var forced = order.Where(i => i >= 0 && i < after.Length && after[i] >= libCount).Distinct().Take(count).ToList();
        for (int j = 0; j < forced.Count; j++)
        {
            after[forced[j]] = Math.Clamp((int)Math.Round((j + 1.0) * libCount / (forced.Count + 1), MidpointRounding.AwayFromZero), 0, libCount - 1);
        }

        return after;
    }
}
