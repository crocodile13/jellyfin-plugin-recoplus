using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;
using HomeSection = RecoPlus.Engine.HomeSection;

namespace Jellyfin.Plugin.RecoPlus.Service;

// Home rows: section specs, row options, feeds and reasons.
public sealed partial class RecoService
{
    // no title (an empty set, only read)
    private static readonly IReadOnlySet<string> NoTitles = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// What an account adds to a section for the allocation: its titles of the list of the moment (in its order), its
    /// filters, its seed of the day, its own order of the ranking (<see cref="Feed"/>: that of the uses), the titles watched
    /// long ago its list may show again, the marked ones it does not offer and the other versions of titles it watched.
    /// </summary>
    internal sealed record SectionForAccount(IReadOnlyList<string>? List, Func<string, bool>? Accept, string Seed, OwnOrder? Own, bool Feed,
        IReadOnlySet<string> Revivable, IReadOnlySet<string> Excluded, IReadOnlyDictionary<string, string> OtherVersions);

    /// <summary>Section ready for the allocation: its settings, and what an account adds to it (none: the settings alone).</summary>
    internal static SectionSpec SpecOf(HomeSection h, SectionForAccount? acc = null) => new()
    {
        Presented = acc?.Own?.Presented,
        Ordered = acc is { Feed: true } ? acc.Own?.Feed : acc?.Own?.Ordered,
        OwnTop = acc?.Own?.Composed ?? false,
        Revivable = acc?.Revivable ?? NoTitles,
        Excluded = acc?.Excluded ?? NoTitles,
        OtherVersions = acc?.OtherVersions ?? new Dictionary<string, string>(StringComparer.Ordinal),
        OtherVersionShare = h.OtherVersionPercent / 100.0,
        OtherVersionUnlessBetter = h.OtherVersionUnlessBetter,
        Saga = h.Saga,
        Id = h.Id,
        Source = h.Source,
        Kind = h.Kind,
        Pins = h.Pins,
        List = acc?.List ?? Array.Empty<string>(),
        NewDays = h.NewDays,
        NewTopShare = h.NewTopPercent / 100.0,
        Accept = acc?.Accept,
        OrderBy = h.OrderBy,
        Size = h.Size,
        MinTitles = h.MinTitles,
        RepeatShare = h.RepeatPercent / 100.0,
        Anchored = h.Anchored,
        SimilarityShare = h.SimilarityShare,
        Diversity = h.DiversityPercent / 100.0,
        Seed = acc?.Seed ?? string.Empty,
    };

    /// <summary>
    /// The sections as an account sees them: the shared ones, except those of a running experiment, copied with its
    /// variant's value (<see cref="Experiments.Apply"/>); without an experiment or in its control group, the shared
    /// dictionary itself (nothing copied).
    /// </summary>
    internal static IReadOnlyDictionary<string, HomeSection> SectionsOf(Run run, string account)
    {
        var e = run.Cfg.Experiment;
        if (e?.Draw() is not { } draw || Experiments.Assign(draw, account, run.Now) is var v && v == Experiments.Control)
        {
            return run.Sections;
        }

        var own = new Dictionary<string, HomeSection>(run.Sections, StringComparer.Ordinal);
        foreach (var id in e.Sections)
        {
            if (own.TryGetValue(id, out var hs))
            {
                own[id] = Experiments.Apply(hs, e.Setting, e.Values[v]);
            }
        }

        return own;
    }

    /// <summary>
    /// Diversity in each section (common setting « Diversity in each section »): the engine's ranking on the section's free
    /// titles, at its relative strength and with its saga rule (settings of one strength and rule kept, one account at a
    /// time); null = off.
    /// </summary>
    internal static Func<IReadOnlyList<string>, double, int, bool, List<string>>? SectionDiversify(Context ctx, IReadOnlyDictionary<string, SparseVector> vec,
        IReadOnlyDictionary<string, double> sc, EngineSettings s, string user, SimilarityIndex sim)
    {
        if (!s.SectionDiversity)
        {
            return null;
        }

        var byForce = new Dictionary<(double, bool), EngineSettings>();
        return (ids, factor, n, saga) =>
        {
            if (!byForce.TryGetValue((factor, saga), out var w))
            {
                byForce[(factor, saga)] = w = s.WithDiversity(factor).WithSaga(saga);
            }

            return Recommender.Rank(ctx, vec, ids, sc, n, w, user, sim);
        };
    }

    /// <summary>
    /// Home rows to fill for an account: its active sections in priority order, those Home Screen Sections shows it (null =
    /// all, if HSS says nothing). The uses (suggestions, movie recommendations) have their own computation of the section
    /// they read (<see cref="FeedOptions"/>). An account's list titles and filters are added to the computation
    /// (<see cref="SpecOf"/>).
    /// </summary>
    internal static RowOptions RowOptionsOf(Configuration.PluginConfiguration cfg, HashSet<string>? shown, bool switches = true) => new()
    {
        Size = HomeSection.BoundRowSize(cfg.RowSize),
        RepeatMax = Math.Clamp(cfg.RowRepeatMax, 1, 10),
        Shown = shown,
        // section off in Reco+: neither computed nor holding titles
        Sections = cfg.Sections().Where(h => !switches || h.Enabled).Select(h => SpecOf(h)).ToList(),
    };

    /// <summary>
    /// Sections to compute alone for the uses (suggestions, movie recommendations): those chosen, except the presented list
    /// itself (« For you ») and the « Because » categories of the movie recommendations (computed apart,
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

    /// <summary>Sections read by a use: the anchored sections (« Because », one category per section), otherwise its own.</summary>
    internal static List<HomeSection> FeedTargets(Configuration.PluginConfiguration cfg, string feed)
        => cfg.Sections().Where(h => feed is Configuration.PluginConfiguration.BecauseFeed or Configuration.PluginConfiguration.AnchoredFeed ? h.Anchored : h.Id == feed).ToList();

    /// <summary>Forms of a use's sections (split halves, anchored sections), in order.</summary>
    internal static IEnumerable<string> FeedForms(Configuration.PluginConfiguration cfg, string feed)
        => FeedTargets(cfg, feed).SelectMany(h => HomeRows.Expand(h.Id, h.Kind));

    /// <summary>
    /// Rows of a use: only the sections it reads, even off on the home (the switch holds for the row) and whatever HSS shows
    /// the account; wider than a row (60 titles), without repeats.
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

    /// <summary>
    /// No section with pinned titles (« For you ») shown or computed (off, hidden by Home Screen Sections): the pinned
    /// titles (new episodes, next part, arrived request) go ahead of the others, subject to their filters.
    /// </summary>
    internal static bool PinsAhead(RowOptions o) => !o.Sections.Any(sp => sp.Pins && !sp.Anchored && sp.Source == SectionSource.Ranking && RowShown(o, sp.Id));

    /// <summary>Section shown to the account (one of its halves if it is split).</summary>
    internal static bool RowShown(RowOptions o, string baseRow)
        => o.Shown is null || o.Shown.Contains(baseRow) || HomeRows.Expand(baseRow, o.KindSetting(baseRow)).Any(o.Shown.Contains);

    /// <summary>
    /// Reason specific to a section's titles by its source (a translation key): list of the moment, new titles; null for
    /// another source (the reason then comes from the closest liked title).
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
    /// New releases: the first N of the list per kind (films, series) among those released in the account's country
    /// (« titles read per kind »); the other lists pass as they are.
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
