using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Serialization;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Configuration;

/// <summary>
/// Réglages des rangées d'accueil d'avant 1.5.0 : rangées préréglées, sections personnalisées, ordre de priorité, listes du
/// moment, mélange et reprises, tous devenus des réglages de section (<see cref="HomeSections"/>). Chacun est lu une fois
/// dans le XML enregistré (absent d'une nouvelle installation : null = valeur par défaut d'avant), passé à sa section par
/// <see cref="MigrateSections"/>, puis mis à null et plus jamais écrit (ShouldSerialize…). Une mise à jour ne perd aucun
/// réglage : chaque valeur a sa place dans une section.
/// </summary>
public sealed partial class PluginConfiguration
{
    /// <summary>Ancien : titre de la rangée principale.</summary>
    public string? HssSectionTitle { get; set; }

    /// <summary>Ancien : reprises entre rangées, part des meilleurs titres (%).</summary>
    public int? RowRepeatPercent { get; set; }

    /// <summary>Ancien : titres des rangées préréglées.</summary>
    public string? RowMoviesTitle { get; set; }

    /// <summary>Ancien.</summary>
    public string? RowSeriesTitle { get; set; }

    /// <summary>Ancien.</summary>
    public string? RowSuiteTitle { get; set; }

    /// <summary>Ancien.</summary>
    public string? RowNewTitle { get; set; }

    /// <summary>Ancien : nouveautés arrivées depuis (jours).</summary>
    public int? RowNewDays { get; set; }

    /// <summary>Ancien.</summary>
    public string? RowBecauseTitle { get; set; }

    /// <summary>Ancien.</summary>
    public string? RowTrendingTitle { get; set; }

    /// <summary>Ancien.</summary>
    public string? RowPopularTitle { get; set; }

    /// <summary>Ancien.</summary>
    public string? RowReleasesTitle { get; set; }

    /// <summary>Ancien.</summary>
    public string? RowUpcomingTitle { get; set; }

    /// <summary>Anciennes sortes de chaque rangée préréglée.</summary>
    public KindFilter? KindPourToi { get; set; }

    /// <summary>Ancien.</summary>
    public KindFilter? KindTendances { get; set; }

    /// <summary>Ancien.</summary>
    public KindFilter? KindPopulaires { get; set; }

    /// <summary>Ancien.</summary>
    public KindFilter? KindSorties { get; set; }

    /// <summary>Ancien.</summary>
    public KindFilter? KindAVenir { get; set; }

    /// <summary>Ancien.</summary>
    public KindFilter? KindNouveautes { get; set; }

    /// <summary>Ancien.</summary>
    public KindFilter? KindParceQue { get; set; }

    /// <summary>Ancien.</summary>
    public KindFilter? KindSuite { get; set; }

    /// <summary>Anciens titres des moitiés d'une rangée préréglée séparée.</summary>
    public string? TitlePourToiFilms { get; set; }

    /// <summary>Ancien.</summary>
    public string? TitlePourToiSeries { get; set; }

    /// <summary>Ancien.</summary>
    public string? TitleTendancesFilms { get; set; }

    /// <summary>Ancien.</summary>
    public string? TitleTendancesSeries { get; set; }

    /// <summary>Ancien.</summary>
    public string? TitlePopulairesFilms { get; set; }

    /// <summary>Ancien.</summary>
    public string? TitlePopulairesSeries { get; set; }

    /// <summary>Ancien.</summary>
    public string? TitleSortiesFilms { get; set; }

    /// <summary>Ancien.</summary>
    public string? TitleSortiesSeries { get; set; }

    /// <summary>Ancien.</summary>
    public string? TitleAVenirFilms { get; set; }

    /// <summary>Ancien.</summary>
    public string? TitleAVenirSeries { get; set; }

    /// <summary>Ancien.</summary>
    public string? TitleNouveautesFilms { get; set; }

    /// <summary>Ancien.</summary>
    public string? TitleNouveautesSeries { get; set; }

    /// <summary>Ancien.</summary>
    public string? TitleParceQueFilms { get; set; }

    /// <summary>Ancien.</summary>
    public string? TitleParceQueSeries { get; set; }

    /// <summary>Anciens interrupteurs des rangées préréglées.</summary>
    public bool? ShowTendances { get; set; }

    /// <summary>Ancien.</summary>
    public bool? ShowPourToi { get; set; }

    /// <summary>Ancien.</summary>
    public bool? ShowPopulaires { get; set; }

    /// <summary>Ancien.</summary>
    public bool? ShowSorties { get; set; }

    /// <summary>Ancien.</summary>
    public bool? ShowAVenir { get; set; }

    /// <summary>Ancien.</summary>
    public bool? ShowNouveautes { get; set; }

    /// <summary>Ancien.</summary>
    public bool? ShowParceQue { get; set; }

    /// <summary>Ancien.</summary>
    public bool? ShowSuite { get; set; }

    /// <summary>Anciennes sections personnalisées (1.4.0), éléments « CustomSection » du XML.</summary>
    [XmlArrayItem("CustomSection")]
    public List<HomeSection>? CustomSections { get; set; }

    /// <summary>Ancien ordre de priorité (1.4.0).</summary>
    public List<string>? SectionOrder { get; set; }

    /// <summary>Anciennes sections personnalisées déjà ajoutées au tableau de Home Screen Sections (1.4.0).</summary>
    public List<string>? CustomsOffered { get; set; }

    /// <summary>Anciens réglages des listes du moment.</summary>
    public TrendWindow? TrendingWindow { get; set; }

    /// <summary>Ancien.</summary>
    public int? TrendingCount { get; set; }

    /// <summary>Ancien.</summary>
    public double? TrendingTaste { get; set; }

    /// <summary>Ancien.</summary>
    public int? PopularCount { get; set; }

    /// <summary>Ancien.</summary>
    public double? PopularTaste { get; set; }

    /// <summary>Ancien.</summary>
    public int? ReleasesCount { get; set; }

    /// <summary>Ancien.</summary>
    public double? ReleasesTaste { get; set; }

    /// <summary>Ancien.</summary>
    public int? ReleasesDays { get; set; }

    /// <summary>Ancien.</summary>
    public int? UpcomingCount { get; set; }

    /// <summary>Ancien.</summary>
    public double? UpcomingTaste { get; set; }

    /// <summary>Ancien.</summary>
    public double? TrendingRotation { get; set; }

    /// <summary>Ancien.</summary>
    public double? PopularRotation { get; set; }

    /// <summary>Ancien.</summary>
    public double? ReleasesRotation { get; set; }

    /// <summary>Ancien.</summary>
    public double? UpcomingRotation { get; set; }

    /// <summary>Ancien.</summary>
    public double? TrendingMinPopularity { get; set; }

    /// <summary>Ancien.</summary>
    public int? TrendingMinVotes { get; set; }

    /// <summary>Ancien.</summary>
    public double? TrendingMinRating { get; set; }

    /// <summary>Ancien.</summary>
    public double? TrendingTasteFloor { get; set; }

    /// <summary>Ancien.</summary>
    public double? PopularMinPopularity { get; set; }

    /// <summary>Ancien.</summary>
    public int? PopularMinVotes { get; set; }

    /// <summary>Ancien.</summary>
    public double? PopularMinRating { get; set; }

    /// <summary>Ancien.</summary>
    public double? PopularTasteFloor { get; set; }

    /// <summary>Ancien.</summary>
    public double? ReleasesMinPopularity { get; set; }

    /// <summary>Ancien.</summary>
    public int? ReleasesMinVotes { get; set; }

    /// <summary>Ancien.</summary>
    public double? ReleasesMinRating { get; set; }

    /// <summary>Ancien.</summary>
    public double? ReleasesTasteFloor { get; set; }

    /// <summary>Ancien.</summary>
    public double? UpcomingMinPopularity { get; set; }

    /// <summary>Ancien.</summary>
    public double? UpcomingTasteFloor { get; set; }

    /// <summary>Anciens contenus des rangées préréglées.</summary>
    public RowSource? SourcePourToi { get; set; }

    /// <summary>Ancien.</summary>
    public RowSource? SourceNouveautes { get; set; }

    /// <summary>Ancien.</summary>
    public RowSource? SourceParceQue { get; set; }

    /// <summary>Ancien : contenu de la suite du classement.</summary>
    public RowSource? SourceFilms { get; set; }

    /// <summary>Ancien.</summary>
    public RowSource? SourceTendances { get; set; }

    /// <summary>Ancien.</summary>
    public RowSource? SourcePopulaires { get; set; }

    /// <summary>Ancien.</summary>
    public RowSource? SourceSorties { get; set; }

    /// <summary>Ancien.</summary>
    public RowSource? SourceAVenir { get; set; }

    /// <summary>Ancien : nouveautés hors bibliothèque sorties depuis (jours).</summary>
    public int? RowNewReleasedDays { get; set; }

    /// <summary>Anciens réglages du mélange, communs à toutes les rangées.</summary>
    public MixMode? ExtendedMixMode { get; set; }

    /// <summary>Ancien.</summary>
    public int? ExtendedMixEvery { get; set; }

    /// <summary>Ancien.</summary>
    public int? ExtendedMinFree { get; set; }

    /// <summary>Ancien.</summary>
    public int? ExtendedMaxFree { get; set; }

    /// <summary>Ancien.</summary>
    public int? ExtendedDiscoverySlots { get; set; }

    /// <summary>Ancien : où une demande arrivée passe en tête (devenu un réglage de l'accueil et de chaque usage).</summary>
    public ArrivedPlace? RequestArrivedWhere { get; set; }

    // une ancienne propriété n'est écrite que tant qu'elle a une valeur, donc jamais après la migration
#pragma warning disable SA1600, CS1591
    public bool ShouldSerializeHssSectionTitle() => HssSectionTitle is not null;
    public bool ShouldSerializeRowRepeatPercent() => RowRepeatPercent.HasValue;
    public bool ShouldSerializeRowMoviesTitle() => RowMoviesTitle is not null;
    public bool ShouldSerializeRowSeriesTitle() => RowSeriesTitle is not null;
    public bool ShouldSerializeRowSuiteTitle() => RowSuiteTitle is not null;
    public bool ShouldSerializeRowNewTitle() => RowNewTitle is not null;
    public bool ShouldSerializeRowNewDays() => RowNewDays.HasValue;
    public bool ShouldSerializeRowBecauseTitle() => RowBecauseTitle is not null;
    public bool ShouldSerializeRowTrendingTitle() => RowTrendingTitle is not null;
    public bool ShouldSerializeRowPopularTitle() => RowPopularTitle is not null;
    public bool ShouldSerializeRowReleasesTitle() => RowReleasesTitle is not null;
    public bool ShouldSerializeRowUpcomingTitle() => RowUpcomingTitle is not null;
    public bool ShouldSerializeKindPourToi() => KindPourToi.HasValue;
    public bool ShouldSerializeKindTendances() => KindTendances.HasValue;
    public bool ShouldSerializeKindPopulaires() => KindPopulaires.HasValue;
    public bool ShouldSerializeKindSorties() => KindSorties.HasValue;
    public bool ShouldSerializeKindAVenir() => KindAVenir.HasValue;
    public bool ShouldSerializeKindNouveautes() => KindNouveautes.HasValue;
    public bool ShouldSerializeKindParceQue() => KindParceQue.HasValue;
    public bool ShouldSerializeKindSuite() => KindSuite.HasValue;
    public bool ShouldSerializeTitlePourToiFilms() => TitlePourToiFilms is not null;
    public bool ShouldSerializeTitlePourToiSeries() => TitlePourToiSeries is not null;
    public bool ShouldSerializeTitleTendancesFilms() => TitleTendancesFilms is not null;
    public bool ShouldSerializeTitleTendancesSeries() => TitleTendancesSeries is not null;
    public bool ShouldSerializeTitlePopulairesFilms() => TitlePopulairesFilms is not null;
    public bool ShouldSerializeTitlePopulairesSeries() => TitlePopulairesSeries is not null;
    public bool ShouldSerializeTitleSortiesFilms() => TitleSortiesFilms is not null;
    public bool ShouldSerializeTitleSortiesSeries() => TitleSortiesSeries is not null;
    public bool ShouldSerializeTitleAVenirFilms() => TitleAVenirFilms is not null;
    public bool ShouldSerializeTitleAVenirSeries() => TitleAVenirSeries is not null;
    public bool ShouldSerializeTitleNouveautesFilms() => TitleNouveautesFilms is not null;
    public bool ShouldSerializeTitleNouveautesSeries() => TitleNouveautesSeries is not null;
    public bool ShouldSerializeTitleParceQueFilms() => TitleParceQueFilms is not null;
    public bool ShouldSerializeTitleParceQueSeries() => TitleParceQueSeries is not null;
    public bool ShouldSerializeShowTendances() => ShowTendances.HasValue;
    public bool ShouldSerializeShowPourToi() => ShowPourToi.HasValue;
    public bool ShouldSerializeShowPopulaires() => ShowPopulaires.HasValue;
    public bool ShouldSerializeShowSorties() => ShowSorties.HasValue;
    public bool ShouldSerializeShowAVenir() => ShowAVenir.HasValue;
    public bool ShouldSerializeShowNouveautes() => ShowNouveautes.HasValue;
    public bool ShouldSerializeShowParceQue() => ShowParceQue.HasValue;
    public bool ShouldSerializeShowSuite() => ShowSuite.HasValue;
    public bool ShouldSerializeCustomSections() => CustomSections is not null;
    public bool ShouldSerializeSectionOrder() => SectionOrder is not null;
    public bool ShouldSerializeCustomsOffered() => CustomsOffered is not null;
    public bool ShouldSerializeTrendingWindow() => TrendingWindow.HasValue;
    public bool ShouldSerializeTrendingCount() => TrendingCount.HasValue;
    public bool ShouldSerializeTrendingTaste() => TrendingTaste.HasValue;
    public bool ShouldSerializePopularCount() => PopularCount.HasValue;
    public bool ShouldSerializePopularTaste() => PopularTaste.HasValue;
    public bool ShouldSerializeReleasesCount() => ReleasesCount.HasValue;
    public bool ShouldSerializeReleasesTaste() => ReleasesTaste.HasValue;
    public bool ShouldSerializeReleasesDays() => ReleasesDays.HasValue;
    public bool ShouldSerializeUpcomingCount() => UpcomingCount.HasValue;
    public bool ShouldSerializeUpcomingTaste() => UpcomingTaste.HasValue;
    public bool ShouldSerializeTrendingRotation() => TrendingRotation.HasValue;
    public bool ShouldSerializePopularRotation() => PopularRotation.HasValue;
    public bool ShouldSerializeReleasesRotation() => ReleasesRotation.HasValue;
    public bool ShouldSerializeUpcomingRotation() => UpcomingRotation.HasValue;
    public bool ShouldSerializeTrendingMinPopularity() => TrendingMinPopularity.HasValue;
    public bool ShouldSerializeTrendingMinVotes() => TrendingMinVotes.HasValue;
    public bool ShouldSerializeTrendingMinRating() => TrendingMinRating.HasValue;
    public bool ShouldSerializeTrendingTasteFloor() => TrendingTasteFloor.HasValue;
    public bool ShouldSerializePopularMinPopularity() => PopularMinPopularity.HasValue;
    public bool ShouldSerializePopularMinVotes() => PopularMinVotes.HasValue;
    public bool ShouldSerializePopularMinRating() => PopularMinRating.HasValue;
    public bool ShouldSerializePopularTasteFloor() => PopularTasteFloor.HasValue;
    public bool ShouldSerializeReleasesMinPopularity() => ReleasesMinPopularity.HasValue;
    public bool ShouldSerializeReleasesMinVotes() => ReleasesMinVotes.HasValue;
    public bool ShouldSerializeReleasesMinRating() => ReleasesMinRating.HasValue;
    public bool ShouldSerializeReleasesTasteFloor() => ReleasesTasteFloor.HasValue;
    public bool ShouldSerializeUpcomingMinPopularity() => UpcomingMinPopularity.HasValue;
    public bool ShouldSerializeUpcomingTasteFloor() => UpcomingTasteFloor.HasValue;
    public bool ShouldSerializeSourcePourToi() => SourcePourToi.HasValue;
    public bool ShouldSerializeSourceNouveautes() => SourceNouveautes.HasValue;
    public bool ShouldSerializeSourceParceQue() => SourceParceQue.HasValue;
    public bool ShouldSerializeSourceFilms() => SourceFilms.HasValue;
    public bool ShouldSerializeSourceTendances() => SourceTendances.HasValue;
    public bool ShouldSerializeSourcePopulaires() => SourcePopulaires.HasValue;
    public bool ShouldSerializeSourceSorties() => SourceSorties.HasValue;
    public bool ShouldSerializeSourceAVenir() => SourceAVenir.HasValue;
    public bool ShouldSerializeRowNewReleasedDays() => RowNewReleasedDays.HasValue;
    public bool ShouldSerializeExtendedMixMode() => ExtendedMixMode.HasValue;
    public bool ShouldSerializeExtendedMixEvery() => ExtendedMixEvery.HasValue;
    public bool ShouldSerializeExtendedMinFree() => ExtendedMinFree.HasValue;
    public bool ShouldSerializeExtendedMaxFree() => ExtendedMaxFree.HasValue;
    public bool ShouldSerializeExtendedDiscoverySlots() => ExtendedDiscoverySlots.HasValue;
    public bool ShouldSerializeRequestArrivedWhere() => RequestArrivedWhere.HasValue;
#pragma warning restore SA1600, CS1591

    /// <summary>Titre enregistré resté égal au titre français par défaut (avant 1.0.25) : titre par défaut, qui suit la langue.</summary>
    private static string Own(string? stored, string frDefault)
        => string.IsNullOrWhiteSpace(stored) || stored.Trim() == frDefault ? string.Empty : stored.Trim();

    /// <summary>
    /// Une fois (version 0 → 1) : les rangées d'avant 1.5.0 deviennent des sections, avec leurs valeurs et leurs
    /// identifiants (le tableau de Home Screen Sections et le choix de chaque compte ne bougent pas), dans l'ordre de
    /// priorité enregistré. Une nouvelle installation passe par le même chemin et reçoit les sections par défaut. Les
    /// anciennes propriétés sont ensuite mises à null (plus écrites). Vrai si quelque chose a changé.
    /// </summary>
    public bool MigrateSections()
    {
        lock (_sectionsLock)
        {
            if (SectionsVersion >= 1)
            {
                return false;
            }

            var mix = (Mode: ExtendedMixMode ?? MixMode.Interleave, Every: ExtendedMixEvery ?? 3, MinFree: ExtendedMinFree ?? 0, MaxFree: ExtendedMaxFree ?? 0,
                Discovery: ExtendedDiscoverySlots ?? 0);
            int repeat = RowRepeatPercent ?? 0;

            // réglages communs d'avant : mélange et reprises, les mêmes pour toutes les rangées
            HomeSection Common(HomeSection s)
            {
                (s.MixMode, s.MixEvery, s.MinFree, s.MaxFree, s.DiscoverySlots, s.RepeatPercent) = (mix.Mode, mix.Every, mix.MinFree, mix.MaxFree, mix.Discovery, repeat);
                return s;
            }

            // réglages d'une liste du moment : ceux de sa rangée préréglée (une section personnalisée lisait la même liste)
            void ListValues(HomeSection s, string list)
            {
                var d = HomeSection.Preset(list);
                (s.Source, s.List, s.Window) = (SectionSource.List, list, list == HomeRows.Tendances ? TrendingWindow ?? TrendWindow.Week : TrendWindow.Week);
                (s.ListCount, s.TasteShare, s.Rotation, s.MinPopularity, s.TasteFloor, s.LibraryThresholds) = list switch
                {
                    HomeRows.Tendances => (TrendingCount ?? d.ListCount, TrendingTaste ?? d.TasteShare, TrendingRotation ?? d.Rotation, TrendingMinPopularity ?? d.MinPopularity, TrendingTasteFloor ?? d.TasteFloor, false),
                    HomeRows.Populaires => (PopularCount ?? d.ListCount, PopularTaste ?? d.TasteShare, PopularRotation ?? d.Rotation, PopularMinPopularity ?? d.MinPopularity, PopularTasteFloor ?? d.TasteFloor, false),
                    HomeRows.Sorties => (ReleasesCount ?? d.ListCount, ReleasesTaste ?? d.TasteShare, ReleasesRotation ?? d.Rotation, ReleasesMinPopularity ?? d.MinPopularity, ReleasesTasteFloor ?? d.TasteFloor, true),
                    _ => (UpcomingCount ?? d.ListCount, UpcomingTaste ?? d.TasteShare, UpcomingRotation ?? d.Rotation, UpcomingMinPopularity ?? d.MinPopularity, UpcomingTasteFloor ?? d.TasteFloor, false),
                };
                (int votes, double rating) = list switch
                {
                    HomeRows.Tendances => (TrendingMinVotes ?? d.MinVotesMovies, TrendingMinRating ?? d.MinTmdbRating),
                    HomeRows.Populaires => (PopularMinVotes ?? d.MinVotesMovies, PopularMinRating ?? d.MinTmdbRating),
                    HomeRows.Sorties => (ReleasesMinVotes ?? d.MinVotesMovies, ReleasesMinRating ?? d.MinTmdbRating),
                    _ => (0, 0),   // à venir : pas encore de votes ni de note
                };
                (s.MinVotesMovies, s.MinVotesSeries, s.MinTmdbRating) = (votes, HomeSection.SeriesVotes(votes), rating);
                s.ReleasedDays = ReleasesDays ?? d.ReleasedDays;
            }

            HomeSection Preset(string id, bool? on, string? title, string frTitle, KindFilter? kind, RowSource? content)
            {
                var s = Common(HomeSection.Preset(id));
                s.Enabled = on ?? true;
                s.Title = Own(title, frTitle);
                s.Kind = kind ?? s.Kind;
                s.Content = content ?? s.Content;
                return s;
            }

            const string FrPourToi = "Pour toi", FrNew = "Nouveautés pour toi", FrMovies = "Films pour toi", FrSeries = "Séries pour toi",
                FrBecause = "Parce que tu as aimé {titre}";
            var customs = (CustomSections ?? new List<HomeSection>()).Where(c => c is not null && HomeSection.IsCustomId(c.Id))
                .GroupBy(c => c.Id, StringComparer.Ordinal).Select(g => g.First()).ToList();
            var sections = new List<HomeSection>();
            foreach (var b in global::RecoPlus.Engine.SectionOrder.Effective(SectionOrder, global::RecoPlus.Engine.SectionOrder.LegacyRows, customs.Select(c => c.Id).ToList()))
            {
                switch (b)
                {
                    case HomeRows.PourToi:
                        var p = Preset(b, ShowPourToi, HssSectionTitle, FrPourToi, KindPourToi, SourcePourToi);
                        (p.TitleMovies, p.TitleSeries) = (TitlePourToiFilms ?? string.Empty, TitlePourToiSeries ?? string.Empty);
                        sections.Add(p);
                        break;
                    case HomeRows.Tendances or HomeRows.Populaires or HomeRows.Sorties or HomeRows.AVenir:
                        var l = b switch
                        {
                            HomeRows.Tendances => Preset(b, ShowTendances, RowTrendingTitle, "Tendances", KindTendances, SourceTendances),
                            HomeRows.Populaires => Preset(b, ShowPopulaires, RowPopularTitle, "Les plus populaires de tous les temps", KindPopulaires, SourcePopulaires),
                            HomeRows.Sorties => Preset(b, ShowSorties, RowReleasesTitle, "Nouvelles sorties", KindSorties, SourceSorties),
                            _ => Preset(b, ShowAVenir, RowUpcomingTitle, "À venir", KindAVenir, SourceAVenir),
                        };
                        ListValues(l, b);
                        (l.TitleMovies, l.TitleSeries) = b switch
                        {
                            HomeRows.Tendances => (TitleTendancesFilms, TitleTendancesSeries),
                            HomeRows.Populaires => (TitlePopulairesFilms, TitlePopulairesSeries),
                            HomeRows.Sorties => (TitleSortiesFilms, TitleSortiesSeries),
                            _ => (TitleAVenirFilms, TitleAVenirSeries),
                        } is var (m, se) ? (m ?? string.Empty, se ?? string.Empty) : (string.Empty, string.Empty);
                        sections.Add(l);
                        break;
                    case HomeRows.Nouveautes:
                        var n = Preset(b, ShowNouveautes, RowNewTitle, FrNew, KindNouveautes, SourceNouveautes);
                        (n.NewDays, n.NewReleasedDays) = (RowNewDays ?? n.NewDays, RowNewReleasedDays ?? n.NewReleasedDays);
                        (n.TitleMovies, n.TitleSeries) = (TitleNouveautesFilms ?? string.Empty, TitleNouveautesSeries ?? string.Empty);
                        sections.Add(n);
                        break;
                    case HomeRows.ParceQue:
                        // une rangée « Parce que » par titre aimé : trois sections ancrées, mêmes réglages
                        for (int i = 1; i <= 3; i++)
                        {
                            var q = Preset(HomeRows.ParceQue + i, ShowParceQue, RowBecauseTitle, FrBecause, KindParceQue, SourceParceQue);
                            (q.TitleMovies, q.TitleSeries) = (TitleParceQueFilms ?? string.Empty, TitleParceQueSeries ?? string.Empty);
                            sections.Add(q);
                        }

                        break;
                    case HomeRows.Suite:
                        var su = Preset(b, ShowSuite, RowSuiteTitle, "Encore pour toi", KindSuite, SourceFilms);
                        (su.TitleMovies, su.TitleSeries) = (Own(RowMoviesTitle, FrMovies), Own(RowSeriesTitle, FrSeries));
                        sections.Add(su);
                        break;
                    default:
                        // section personnalisée de 1.4.0 : ses valeurs, la liste qu'elle lisait avec les réglages de celle-ci,
                        // ses nouveautés hors bibliothèque depuis son propre nombre de jours, le mélange et les reprises d'avant
                        var c = Common(customs.First(x => x.Id == b).Copy());
                        (c.NewTopPercent, c.NewReleasedDays, c.MinTitles, c.Pins, c.Anchored) = (100, c.NewDays, 0, false, false);
                        if (c.Source == SectionSource.List)
                        {
                            ListValues(c, HomeRows.ListRows.Contains(c.List, StringComparer.Ordinal) ? c.List : HomeRows.Tendances);
                        }

                        sections.Add(c);
                        break;
                }
            }

            // composition du haut de liste d'avant (onglet Listes, commune) : dans chaque section du classement, la même
            // (haut de liste automatique d'avant = la taille des rangées ; gardé automatique si c'est la taille de la section)
            var top = (Lists ?? new ListOptions()).Sanitized(RowSize);
            foreach (var s in sections.Where(x => x.Source == SectionSource.Ranking))
            {
                int size = Math.Clamp(s.Size > 0 ? s.Size : RowSize, 5, 60);
                (s.TopWindow, s.TopRandomPercent, s.TopMinMovies, s.TopMinSeries) = (top.Window == size ? 0 : top.Window, top.RandomPercent, top.MinMovies, top.MinSeries);
            }

            if (Lists is { } lists)
            {
                (lists.Window, lists.RandomPercent, lists.MinMovies, lists.MinSeries) = (0, 0, 0, 0);
            }

            HomeSections = sections;
            // rangées déclarées avant : déjà dans le tableau de Home Screen Sections ou retirées par l'administrateur ; jamais
            // ajoutées d'office (comme avant, le bouton de mise en route s'en charge)
            SectionsOffered = HomeRows.PresetIds.Concat(CustomsOffered ?? new List<string>()).Distinct(StringComparer.Ordinal).ToList();
            NextCustomId = Math.Max(NextCustomId, 1);
            var where = RequestArrivedWhere ?? ArrivedPlace.Both;
            (HomeArrivedFirst, SuggestionsArrivedFirst, MovieRecsArrivedFirst) = (where != ArrivedPlace.Banner, where != ArrivedPlace.Home, where != ArrivedPlace.Home);

            HssSectionTitle = RowMoviesTitle = RowSeriesTitle = RowSuiteTitle = RowNewTitle = RowBecauseTitle = RowTrendingTitle = RowPopularTitle = RowReleasesTitle = RowUpcomingTitle = null;
            TitlePourToiFilms = TitlePourToiSeries = TitleTendancesFilms = TitleTendancesSeries = TitlePopulairesFilms = TitlePopulairesSeries = TitleSortiesFilms
                = TitleSortiesSeries = TitleAVenirFilms = TitleAVenirSeries = TitleNouveautesFilms = TitleNouveautesSeries = TitleParceQueFilms = TitleParceQueSeries = null;
            KindPourToi = KindTendances = KindPopulaires = KindSorties = KindAVenir = KindNouveautes = KindParceQue = KindSuite = null;
            ShowPourToi = ShowTendances = ShowPopulaires = ShowSorties = ShowAVenir = ShowNouveautes = ShowParceQue = ShowSuite = null;
            SourcePourToi = SourceNouveautes = SourceParceQue = SourceFilms = SourceTendances = SourcePopulaires = SourceSorties = SourceAVenir = null;
            RowRepeatPercent = RowNewDays = TrendingCount = PopularCount = ReleasesCount = ReleasesDays = UpcomingCount = TrendingMinVotes = PopularMinVotes
                = ReleasesMinVotes = RowNewReleasedDays = ExtendedMixEvery = ExtendedMinFree = ExtendedMaxFree = ExtendedDiscoverySlots = null;
            TrendingTaste = PopularTaste = ReleasesTaste = UpcomingTaste = TrendingRotation = PopularRotation = ReleasesRotation = UpcomingRotation = TrendingMinPopularity
                = PopularMinPopularity = ReleasesMinPopularity = UpcomingMinPopularity = TrendingMinRating = PopularMinRating = ReleasesMinRating = TrendingTasteFloor
                = PopularTasteFloor = ReleasesTasteFloor = UpcomingTasteFloor = null;
            TrendingWindow = null;
            ExtendedMixMode = null;
            RequestArrivedWhere = null;
            CustomSections = null;
            SectionOrder = null;
            CustomsOffered = null;
            SectionsVersion = 1;
            return true;
        }
    }
}
