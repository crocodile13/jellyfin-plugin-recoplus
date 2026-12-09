using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;
using HomeSection = RecoPlus.Engine.HomeSection;

namespace Jellyfin.Plugin.RecoPlus.Service;

// Home rows: section specs, row options, feeds and reasons.
public sealed partial class RecoService
{
    /// <summary>
    /// Section prête pour la répartition : ses réglages, et pour un compte ses titres de liste du moment (dans son ordre),
    /// ses filtres et sa graine du jour.
    /// </summary>
    internal static SectionSpec SpecOf(HomeSection h, IReadOnlyList<string>? list = null, Func<string, bool>? accept = null, string seed = "",
        IReadOnlyList<string>? presented = null, IReadOnlyList<string>? ordered = null) => new()
    {
        Presented = presented,
        Ordered = ordered,
        Id = h.Id,
        Source = h.Source,
        Kind = h.Kind,
        Pins = h.Pins,
        List = list ?? Array.Empty<string>(),
        NewDays = h.NewDays,
        NewTopShare = h.NewTopPercent / 100.0,
        Accept = accept,
        OrderBy = h.OrderBy,
        Size = h.Size,
        MinTitles = h.MinTitles,
        RepeatShare = h.RepeatPercent / 100.0,
        Anchored = h.Anchored,
        SimilarityShare = h.SimilarityShare,
        Diversity = h.DiversityPercent / 100.0,
        Seed = seed,
    };

    /// <summary>
    /// Diversité dans chaque section (réglage commun « Diversité dans chaque section ») : le classement du moteur sur les
    /// titres libres de la section, à sa force relative (réglages d'une force gardés, un compte à la fois) ; null = coupée.
    /// </summary>
    internal static Func<IReadOnlyList<string>, double, int, List<string>>? SectionDiversify(Context ctx, IReadOnlyDictionary<string, SparseVector> vec,
        IReadOnlyDictionary<string, double> sc, EngineSettings s, string user, SimilarityIndex sim)
    {
        if (!s.SectionDiversity)
        {
            return null;
        }

        var byForce = new Dictionary<double, EngineSettings>();
        return (ids, factor, n) =>
        {
            if (!byForce.TryGetValue(factor, out var w))
            {
                byForce[factor] = w = s.WithDiversity(factor);
            }

            return Recommender.Rank(ctx, vec, ids, sc, n, w, user, sim);
        };
    }

    /// <summary>
    /// Rangées d'accueil à remplir pour un compte : ses sections actives dans l'ordre de priorité, celles que Home Screen
    /// Sections lui affiche (null = toutes, si HSS ne dit rien). Les usages (suggestions, recommandations de films) ont leur
    /// propre calcul de la section qu'ils lisent (<see cref="FeedOptions"/>). Les titres de liste et les filtres d'un compte
    /// sont ajoutés au calcul (<see cref="SpecOf"/>).
    /// </summary>
    internal static RowOptions RowOptionsOf(Configuration.PluginConfiguration cfg, HashSet<string>? shown, bool switches = true) => new()
    {
        Size = Math.Clamp(cfg.RowSize, 5, 60),
        RepeatMax = Math.Clamp(cfg.RowRepeatMax, 1, 10),
        Shown = shown,
        // section coupée dans Reco+ : ni calculée ni réservant de titre
        Sections = cfg.Sections().Where(h => !switches || h.Enabled).Select(h => SpecOf(h)).ToList(),
    };

    /// <summary>
    /// Sections à calculer seules pour les usages (suggestions, recommandations de films) : celles choisies, sauf la liste
    /// présentée elle-même (« Pour toi ») et les catégories « Parce que » des recommandations de films (calculées à part,
    /// <see cref="Categories"/>).
    /// </summary>
    internal static IEnumerable<string> FeedSections(Configuration.PluginConfiguration cfg)
    {
        var res = new List<string>();
        var sugg = cfg.SuggestionsFeed();
        if (sugg != Configuration.PluginConfiguration.JellyfinAnswers && !cfg.ReadsRankedList(sugg))
        {
            res.Add(sugg);
        }

        var recs = cfg.MovieRecsFeed();
        if (recs is not Configuration.PluginConfiguration.JellyfinAnswers and not Configuration.PluginConfiguration.BecauseFeed && !cfg.ReadsRankedList(recs) && !res.Contains(recs))
        {
            res.Add(recs);
        }

        return res;
    }

    /// <summary>Sections lues par un usage : les sections ancrées (« Parce que », une catégorie par section), sinon la sienne.</summary>
    internal static List<HomeSection> FeedTargets(Configuration.PluginConfiguration cfg, string feed)
        => cfg.Sections().Where(h => feed is Configuration.PluginConfiguration.BecauseFeed or Configuration.PluginConfiguration.AnchoredFeed ? h.Anchored : h.Id == feed).ToList();

    /// <summary>Formes des sections d'un usage (moitiés séparées, sections ancrées), dans l'ordre.</summary>
    internal static IEnumerable<string> FeedForms(Configuration.PluginConfiguration cfg, string feed)
        => FeedTargets(cfg, feed).SelectMany(h => HomeRows.Expand(h.Id, h.Kind));

    /// <summary>
    /// Rangées d'un usage : seulement les sections qu'il lit, même coupées sur l'accueil (l'interrupteur vaut pour la rangée)
    /// et quel que soit ce que HSS montre au compte ; plus larges qu'une rangée (60 titres), sans reprise.
    /// </summary>
    internal static RowOptions FeedOptions(Configuration.PluginConfiguration cfg, string feed)
    {
        var o = RowOptionsOf(cfg, FeedForms(cfg, feed).ToHashSet(StringComparer.Ordinal), switches: false);
        var ids = FeedTargets(cfg, feed).Select(h => h.Id).ToHashSet(StringComparer.Ordinal);
        o.Sections = o.Sections.Where(sp => ids.Contains(sp.Id)).ToList();
        o.Size = 60;
        o.RepeatMax = 1;
        return o;
    }

    /// <summary>Section affichée au compte (l'une de ses moitiés si elle est séparée).</summary>
    /// <summary>
    /// No section with pinned titles (« For you ») shown or computed (off, hidden by Home Screen Sections): the pinned
    /// titles (new episodes, next part, arrived request) go ahead of the others, subject to their filters.
    /// </summary>
    internal static bool PinsAhead(RowOptions o) => !o.Sections.Any(sp => sp.Pins && !sp.Anchored && sp.Source == SectionSource.Ranking && RowShown(o, sp.Id));

    internal static bool RowShown(RowOptions o, string baseRow)
        => o.Shown is null || o.Shown.Contains(baseRow) || HomeRows.Expand(baseRow, o.KindSetting(baseRow)).Any(o.Shown.Contains);

    /// <summary>
    /// Raison propre aux titres d'une section selon sa source (texte français, clé de traduction) : liste du moment,
    /// nouveautés ; null pour une autre source (la raison vient alors du titre aimé le plus proche).
    /// </summary>
    private static string? RowReason(HomeSection hs) => hs.Source switch
    {
        SectionSource.List => hs.List switch
        {
            HomeRows.Tendances => hs.Window == TrendWindow.Day ? "Trending today" : "Trending this week",
            HomeRows.Populaires => "Among the most popular of all time",
            HomeRows.Meilleurs => "Among the best rated of all time",
            HomeRows.Sorties => "Recent release",
            _ => "Coming soon",
        },
        SectionSource.New => "Recently added",
        _ => null,
    };

    /// <summary>
    /// Nouvelles sorties : les N premières de la liste par sorte (films, séries) parmi celles sorties dans le pays du compte
    /// (« titres lus par sorte ») ; les autres listes passent telles quelles.
    /// </summary>
    private static IEnumerable<string> CapPerKind(HomeSection hs, IEnumerable<string> ids, IReadOnlyDictionary<string, Title> titles)
    {
        if (hs.List != HomeRows.Sorties)
        {
            return ids;
        }

        int n = hs.ListCount, movies = 0, series = 0;
        return ids.Where(id => titles.TryGetValue(id, out var t) && (t.Kind == TitleKind.Movie ? movies++ < n : series++ < n)).ToList();
    }
}
