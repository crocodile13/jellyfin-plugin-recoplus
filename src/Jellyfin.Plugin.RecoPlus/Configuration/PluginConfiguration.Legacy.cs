using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Serialization;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Configuration;

/// <summary>
/// Home row settings from before 1.5.0: preset rows, custom sections, priority order, lists of the moment, mix and
/// repeats, all turned into section settings (<see cref="HomeSections"/>). Each is read once from the stored XML (missing
/// from a new installation: null = the default value from before), handed to its section by
/// <see cref="MigrateSections"/>, then set to null and never written again (ShouldSerialize…). An update loses no
/// setting: each value has its place in a section.
/// </summary>
public sealed partial class PluginConfiguration
{
    /// <summary>Old: title of the main row.</summary>
    public string? HssSectionTitle { get; set; }

    /// <summary>Old: repeats between rows, share of the best titles (%).</summary>
    public int? RowRepeatPercent { get; set; }

    /// <summary>Old: title of the films half of the « rest of the ranking » row, now its section's <see cref="HomeSection.TitleMovies"/>.</summary>
    public string? RowMoviesTitle { get; set; }

    /// <summary>Old: title of the series half of the « rest of the ranking » row, now its section's <see cref="HomeSection.TitleSeries"/>.</summary>
    public string? RowSeriesTitle { get; set; }

    /// <summary>Old: title of the « rest of the ranking » row, now its section's <see cref="HomeSection.Title"/>.</summary>
    public string? RowSuiteTitle { get; set; }

    /// <summary>Old: title of the « Recently added » row, now its section's <see cref="HomeSection.Title"/>.</summary>
    public string? RowNewTitle { get; set; }

    /// <summary>Old: new titles arrived in the last (days).</summary>
    public int? RowNewDays { get; set; }

    /// <summary>Old: title of the « Because you liked » row, now its section's <see cref="HomeSection.Title"/>.</summary>
    public string? RowBecauseTitle { get; set; }

    /// <summary>Old: title of the « Trending » row, now its section's <see cref="HomeSection.Title"/>.</summary>
    public string? RowTrendingTitle { get; set; }

    /// <summary>Old: title of the « Most popular » row, now its section's <see cref="HomeSection.Title"/>.</summary>
    public string? RowPopularTitle { get; set; }

    /// <summary>Old: title of the « New releases » row, now its section's <see cref="HomeSection.Title"/>.</summary>
    public string? RowReleasesTitle { get; set; }

    /// <summary>Old: title of the « Upcoming » row, now its section's <see cref="HomeSection.Title"/>.</summary>
    public string? RowUpcomingTitle { get; set; }

    /// <summary>Old: kind of the « For you » row, now its section's <see cref="HomeSection.Kind"/>.</summary>
    public KindFilter? KindPourToi { get; set; }

    /// <summary>Old: kind of the « Trending » row, now its section's <see cref="HomeSection.Kind"/>.</summary>
    public KindFilter? KindTendances { get; set; }

    /// <summary>Old: kind of the « Most popular » row, now its section's <see cref="HomeSection.Kind"/>.</summary>
    public KindFilter? KindPopulaires { get; set; }

    /// <summary>Old: kind of the « New releases » row, now its section's <see cref="HomeSection.Kind"/>.</summary>
    public KindFilter? KindSorties { get; set; }

    /// <summary>Old: kind of the « Upcoming » row, now its section's <see cref="HomeSection.Kind"/>.</summary>
    public KindFilter? KindAVenir { get; set; }

    /// <summary>Old: kind of the « Recently added » row, now its section's <see cref="HomeSection.Kind"/>.</summary>
    public KindFilter? KindNouveautes { get; set; }

    /// <summary>Old: kind of the « Because you liked » row, now its section's <see cref="HomeSection.Kind"/>.</summary>
    public KindFilter? KindParceQue { get; set; }

    /// <summary>Old: kind of the « rest of the ranking » row, now its section's <see cref="HomeSection.Kind"/>.</summary>
    public KindFilter? KindSuite { get; set; }

    /// <summary>Old: title of the films half of the « For you » row, now its section's <see cref="HomeSection.TitleMovies"/>.</summary>
    public string? TitlePourToiFilms { get; set; }

    /// <summary>Old: title of the series half of the « For you » row, now its section's <see cref="HomeSection.TitleSeries"/>.</summary>
    public string? TitlePourToiSeries { get; set; }

    /// <summary>Old: title of the films half of the « Trending » row, now its section's <see cref="HomeSection.TitleMovies"/>.</summary>
    public string? TitleTendancesFilms { get; set; }

    /// <summary>Old: title of the series half of the « Trending » row, now its section's <see cref="HomeSection.TitleSeries"/>.</summary>
    public string? TitleTendancesSeries { get; set; }

    /// <summary>Old: title of the films half of the « Most popular » row, now its section's <see cref="HomeSection.TitleMovies"/>.</summary>
    public string? TitlePopulairesFilms { get; set; }

    /// <summary>Old: title of the series half of the « Most popular » row, now its section's <see cref="HomeSection.TitleSeries"/>.</summary>
    public string? TitlePopulairesSeries { get; set; }

    /// <summary>Old: title of the films half of the « New releases » row, now its section's <see cref="HomeSection.TitleMovies"/>.</summary>
    public string? TitleSortiesFilms { get; set; }

    /// <summary>Old: title of the series half of the « New releases » row, now its section's <see cref="HomeSection.TitleSeries"/>.</summary>
    public string? TitleSortiesSeries { get; set; }

    /// <summary>Old: title of the films half of the « Upcoming » row, now its section's <see cref="HomeSection.TitleMovies"/>.</summary>
    public string? TitleAVenirFilms { get; set; }

    /// <summary>Old: title of the series half of the « Upcoming » row, now its section's <see cref="HomeSection.TitleSeries"/>.</summary>
    public string? TitleAVenirSeries { get; set; }

    /// <summary>Old: title of the films half of the « Recently added » row, now its section's <see cref="HomeSection.TitleMovies"/>.</summary>
    public string? TitleNouveautesFilms { get; set; }

    /// <summary>Old: title of the series half of the « Recently added » row, now its section's <see cref="HomeSection.TitleSeries"/>.</summary>
    public string? TitleNouveautesSeries { get; set; }

    /// <summary>Old: title of the films half of the « Because you liked » row, now its section's <see cref="HomeSection.TitleMovies"/>.</summary>
    public string? TitleParceQueFilms { get; set; }

    /// <summary>Old: title of the series half of the « Because you liked » row, now its section's <see cref="HomeSection.TitleSeries"/>.</summary>
    public string? TitleParceQueSeries { get; set; }

    /// <summary>Old: the « Trending » row shown, now its section's <see cref="HomeSection.Enabled"/>.</summary>
    public bool? ShowTendances { get; set; }

    /// <summary>Old: the « For you » row shown, now its section's <see cref="HomeSection.Enabled"/>.</summary>
    public bool? ShowPourToi { get; set; }

    /// <summary>Old: the « Most popular » row shown, now its section's <see cref="HomeSection.Enabled"/>.</summary>
    public bool? ShowPopulaires { get; set; }

    /// <summary>Old: the « New releases » row shown, now its section's <see cref="HomeSection.Enabled"/>.</summary>
    public bool? ShowSorties { get; set; }

    /// <summary>Old: the « Upcoming » row shown, now its section's <see cref="HomeSection.Enabled"/>.</summary>
    public bool? ShowAVenir { get; set; }

    /// <summary>Old: the « Recently added » row shown, now its section's <see cref="HomeSection.Enabled"/>.</summary>
    public bool? ShowNouveautes { get; set; }

    /// <summary>Old: the « Because you liked » row shown, now its section's <see cref="HomeSection.Enabled"/>.</summary>
    public bool? ShowParceQue { get; set; }

    /// <summary>Old: the « rest of the ranking » row shown, now its section's <see cref="HomeSection.Enabled"/>.</summary>
    public bool? ShowSuite { get; set; }

    /// <summary>Old custom sections (1.4.0), « CustomSection » elements of the XML.</summary>
    [XmlArrayItem("CustomSection")]
    public List<HomeSection>? CustomSections { get; set; }

    /// <summary>Old priority order (1.4.0).</summary>
    public List<string>? SectionOrder { get; set; }

    /// <summary>Old custom sections already added to the Home Screen Sections table (1.4.0).</summary>
    public List<string>? CustomsOffered { get; set; }

    /// <summary>Old: time window of the « Trending » list, now its section's <see cref="HomeSection.Window"/>.</summary>
    public TrendWindow? TrendingWindow { get; set; }

    /// <summary>Old: number of titles of the « Trending » list, now its section's <see cref="HomeSection.ListCount"/>.</summary>
    public int? TrendingCount { get; set; }

    /// <summary>Old: share of taste of the « Trending » list, now its section's <see cref="HomeSection.TasteShare"/>.</summary>
    public double? TrendingTaste { get; set; }

    /// <summary>Old: number of titles of the « Most popular » list, now its section's <see cref="HomeSection.ListCount"/>.</summary>
    public int? PopularCount { get; set; }

    /// <summary>Old: share of taste of the « Most popular » list, now its section's <see cref="HomeSection.TasteShare"/>.</summary>
    public double? PopularTaste { get; set; }

    /// <summary>Old: number of titles of the « New releases » list, now its section's <see cref="HomeSection.ListCount"/>.</summary>
    public int? ReleasesCount { get; set; }

    /// <summary>Old: share of taste of the « New releases » list, now its section's <see cref="HomeSection.TasteShare"/>.</summary>
    public double? ReleasesTaste { get; set; }

    /// <summary>Old: release window (days) of the « New releases » list, now its section's <see cref="HomeSection.ReleasedDays"/>.</summary>
    public int? ReleasesDays { get; set; }

    /// <summary>Old: number of titles of the « Upcoming » list, now its section's <see cref="HomeSection.ListCount"/>.</summary>
    public int? UpcomingCount { get; set; }

    /// <summary>Old: share of taste of the « Upcoming » list, now its section's <see cref="HomeSection.TasteShare"/>.</summary>
    public double? UpcomingTaste { get; set; }

    /// <summary>Old: daily rotation of the « Trending » list, now its section's <see cref="HomeSection.Rotation"/>.</summary>
    public double? TrendingRotation { get; set; }

    /// <summary>Old: daily rotation of the « Most popular » list, now its section's <see cref="HomeSection.Rotation"/>.</summary>
    public double? PopularRotation { get; set; }

    /// <summary>Old: daily rotation of the « New releases » list, now its section's <see cref="HomeSection.Rotation"/>.</summary>
    public double? ReleasesRotation { get; set; }

    /// <summary>Old: daily rotation of the « Upcoming » list, now its section's <see cref="HomeSection.Rotation"/>.</summary>
    public double? UpcomingRotation { get; set; }

    /// <summary>Old: minimum popularity of the « Trending » list, now its section's <see cref="HomeSection.MinPopularity"/>.</summary>
    public double? TrendingMinPopularity { get; set; }

    /// <summary>Old: minimum votes of the « Trending » list, now its section's <see cref="HomeSection.MinVotesMovies"/>.</summary>
    public int? TrendingMinVotes { get; set; }

    /// <summary>Old: minimum TMDb rating of the « Trending » list, now its section's <see cref="HomeSection.MinTmdbRating"/>.</summary>
    public double? TrendingMinRating { get; set; }

    /// <summary>Old: taste floor of the « Trending » list, now its section's <see cref="HomeSection.TasteFloor"/>.</summary>
    public double? TrendingTasteFloor { get; set; }

    /// <summary>Old: minimum popularity of the « Most popular » list, now its section's <see cref="HomeSection.MinPopularity"/>.</summary>
    public double? PopularMinPopularity { get; set; }

    /// <summary>Old: minimum votes of the « Most popular » list, now its section's <see cref="HomeSection.MinVotesMovies"/>.</summary>
    public int? PopularMinVotes { get; set; }

    /// <summary>Old: minimum TMDb rating of the « Most popular » list, now its section's <see cref="HomeSection.MinTmdbRating"/>.</summary>
    public double? PopularMinRating { get; set; }

    /// <summary>Old: taste floor of the « Most popular » list, now its section's <see cref="HomeSection.TasteFloor"/>.</summary>
    public double? PopularTasteFloor { get; set; }

    /// <summary>Old: minimum popularity of the « New releases » list, now its section's <see cref="HomeSection.MinPopularity"/>.</summary>
    public double? ReleasesMinPopularity { get; set; }

    /// <summary>Old: minimum votes of the « New releases » list, now its section's <see cref="HomeSection.MinVotesMovies"/>.</summary>
    public int? ReleasesMinVotes { get; set; }

    /// <summary>Old: minimum TMDb rating of the « New releases » list, now its section's <see cref="HomeSection.MinTmdbRating"/>.</summary>
    public double? ReleasesMinRating { get; set; }

    /// <summary>Old: taste floor of the « New releases » list, now its section's <see cref="HomeSection.TasteFloor"/>.</summary>
    public double? ReleasesTasteFloor { get; set; }

    /// <summary>Old: minimum popularity of the « Upcoming » list, now its section's <see cref="HomeSection.MinPopularity"/>.</summary>
    public double? UpcomingMinPopularity { get; set; }

    /// <summary>Old: taste floor of the « Upcoming » list, now its section's <see cref="HomeSection.TasteFloor"/>.</summary>
    public double? UpcomingTasteFloor { get; set; }

    /// <summary>Old: content of the « For you » row, now its section's <see cref="HomeSection.Content"/>.</summary>
    public RowSource? SourcePourToi { get; set; }

    /// <summary>Old: content of the « Recently added » row, now its section's <see cref="HomeSection.Content"/>.</summary>
    public RowSource? SourceNouveautes { get; set; }

    /// <summary>Old: content of the « Because you liked » row, now its section's <see cref="HomeSection.Content"/>.</summary>
    public RowSource? SourceParceQue { get; set; }

    /// <summary>Old: content of the rest of the ranking.</summary>
    public RowSource? SourceFilms { get; set; }

    /// <summary>Old: content of the « Trending » row, now its section's <see cref="HomeSection.Content"/>.</summary>
    public RowSource? SourceTendances { get; set; }

    /// <summary>Old: content of the « Most popular » row, now its section's <see cref="HomeSection.Content"/>.</summary>
    public RowSource? SourcePopulaires { get; set; }

    /// <summary>Old: content of the « New releases » row, now its section's <see cref="HomeSection.Content"/>.</summary>
    public RowSource? SourceSorties { get; set; }

    /// <summary>Old: content of the « Upcoming » row, now its section's <see cref="HomeSection.Content"/>.</summary>
    public RowSource? SourceAVenir { get; set; }

    /// <summary>Old: new titles outside the library released in the last (days).</summary>
    public int? RowNewReleasedDays { get; set; }

    /// <summary>Old: mix setting common to every row, now each section's <see cref="HomeSection.MixMode"/>.</summary>
    public MixMode? ExtendedMixMode { get; set; }

    /// <summary>Old: mix setting common to every row, now each section's <see cref="HomeSection.MixEvery"/>.</summary>
    public int? ExtendedMixEvery { get; set; }

    /// <summary>Old: mix setting common to every row, now each section's <see cref="HomeSection.MinFree"/>.</summary>
    public int? ExtendedMinFree { get; set; }

    /// <summary>Old: mix setting common to every row, now each section's <see cref="HomeSection.MaxFree"/>.</summary>
    public int? ExtendedMaxFree { get; set; }

    /// <summary>Old: mix setting common to every row, now each section's <see cref="HomeSection.DiscoverySlots"/>.</summary>
    public int? ExtendedDiscoverySlots { get; set; }

    /// <summary>Old: where an arrived request goes in front (now a setting of the home screen and of each use).</summary>
    public ArrivedPlace? RequestArrivedWhere { get; set; }

    /// <summary>Old (before 1.8.0): lists of the moment also offer a title watched very long ago, now each section's <see cref="HomeSection.LongAgoWatched"/>.</summary>
    public bool? ListsLongAgoWatched { get; set; }

    /// <summary>Old (before 1.8.0): « very long ago » in years, now each section's <see cref="HomeSection.LongAgoYears"/>.</summary>
    public int? ListsLongAgoYears { get; set; }

    /// <summary>Old (before 1.8.0): also offer what the account already marked, now each section's <see cref="HomeSection.ProposeMarked"/>.</summary>
    public bool? ProposeMarked { get; set; }

    // an old property is written only while it has a value, hence never after the migration
#pragma warning disable SA1600, CS1591
    public bool ShouldSerializeHssSectionTitle() => HssSectionTitle is not null;
    public bool ShouldSerializeListsLongAgoWatched() => ListsLongAgoWatched.HasValue;
    public bool ShouldSerializeListsLongAgoYears() => ListsLongAgoYears.HasValue;
    public bool ShouldSerializeProposeMarked() => ProposeMarked.HasValue;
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

    /// <summary>Stored title left equal to the French default title (before 1.0.25): default title, which follows the language.</summary>
    private static string Own(string? stored, string frDefault)
        => string.IsNullOrWhiteSpace(stored) || stored.Trim() == frDefault ? string.Empty : stored.Trim();

    /// <summary>
    /// Once (version 0 → 1): the rows from before 1.5.0 become sections, with their values and identifiers (the Home Screen
    /// Sections table and each account's choice do not move), in the stored priority order. A new installation goes the
    /// same way and gets the default sections. The old properties are then set to null (no longer written). True if
    /// something changed.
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

            // common settings from before: mix and repeats, the same for every row
            HomeSection Common(HomeSection s)
            {
                (s.MixMode, s.MixEvery, s.MinFree, s.MaxFree, s.DiscoverySlots, s.RepeatPercent) = (mix.Mode, mix.Every, mix.MinFree, mix.MaxFree, mix.Discovery, repeat);
                return s;
            }

            // settings of a list of the moment: those of its preset row (a custom section read the same list)
            void ListValues(HomeSection s, string list)
            {
                var d = HomeSection.Preset(list);
                (s.Source, s.List, s.Window) = (SectionSource.List, list, list == HomeRows.Tendances ? TrendingWindow ?? TrendWindow.Week : TrendWindow.Week);
                (s.ListCount, s.TasteShare, s.Rotation, s.MinPopularity, s.TasteFloor, s.LibraryThresholds) = list switch
                {
                    HomeRows.Tendances => (TrendingCount ?? d.ListCount, TrendingTaste ?? d.TasteShare, TrendingRotation ?? d.Rotation, TrendingMinPopularity ?? d.MinPopularity, TrendingTasteFloor ?? d.TasteFloor, false),
                    HomeRows.Populaires => (PopularCount is { } n and not 40 ? n : d.ListCount /* 40: the old default */, PopularTaste ?? d.TasteShare, PopularRotation ?? d.Rotation, PopularMinPopularity ?? d.MinPopularity, PopularTasteFloor ?? d.TasteFloor, false),
                    HomeRows.Sorties => (ReleasesCount ?? d.ListCount, ReleasesTaste ?? d.TasteShare, ReleasesRotation ?? d.Rotation, ReleasesMinPopularity ?? d.MinPopularity, ReleasesTasteFloor ?? d.TasteFloor, true),
                    _ => (UpcomingCount ?? d.ListCount, UpcomingTaste ?? d.TasteShare, UpcomingRotation ?? d.Rotation, UpcomingMinPopularity ?? d.MinPopularity, UpcomingTasteFloor ?? d.TasteFloor, false),
                };
                (int votes, double rating) = list switch
                {
                    HomeRows.Tendances => (TrendingMinVotes ?? d.MinVotesMovies, TrendingMinRating ?? d.MinTmdbRating),
                    HomeRows.Populaires => (PopularMinVotes ?? d.MinVotesMovies, PopularMinRating ?? d.MinTmdbRating),
                    HomeRows.Sorties => (ReleasesMinVotes ?? d.MinVotesMovies, ReleasesMinRating ?? d.MinTmdbRating),
                    _ => (0, 0),   // upcoming: no votes or rating yet
                };
                (s.MinVotesMovies, s.MinVotesSeries, s.MinTmdbRating) = (votes, HomeSection.SeriesVotes(votes), rating);
                (s.ReleasedDays, s.EraCorrection) = (ReleasesDays ?? d.ReleasedDays, PopularCount is null or 40 ? d.EraCorrection : s.EraCorrection);   // goes with the new count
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
                        // one « Because » row per liked title: three anchored sections, same settings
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
                        // custom section of 1.4.0: its values, the list it read with that list's settings, its new titles outside the library
                        // from its own number of days, the mix and repeats from before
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

            // composition of the top of the list from before (Lists tab, common): the same in each ranking section (automatic
            // top of the list from before = the row size; kept automatic if it is the section's size)
            var top = (Lists ?? new ListOptions()).Sanitized(RowSize);
            foreach (var s in sections.Where(x => x.Source == SectionSource.Ranking))
            {
                int size = s.RowSize(RowSize);
                (s.TopWindow, s.TopRandomPercent, s.TopMinMovies, s.TopMinSeries) = (top.Window == size ? 0 : top.Window, top.RandomPercent, top.MinMovies, top.MinSeries);
            }

            if (Lists is { } lists)
            {
                (lists.Window, lists.RandomPercent, lists.MinMovies, lists.MinSeries) = (0, 0, 0, 0);
            }

            HomeSections = sections;
            // rows declared before: already in the Home Screen Sections table or removed by the administrator; never added
            // automatically (as before, the setup button does it)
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

    /// <summary>
    /// 1.2.1: thresholds of the lists of the moment left at the old default values (far too lenient: 20 votes say almost
    /// nothing): the new ones, drawn from the TMDb survey; a value set by hand stays. Once.
    /// </summary>
    /// <returns>The configuration changed.</returns>
    public bool MigrateOldListThresholds()
    {
        if (ListThresholdsVersion >= 1)
        {
            return false;
        }

        if (TrendingMinVotes == 50)
        {
            TrendingMinVotes = 300;
        }

        if (PopularMinVotes == 50)
        {
            PopularMinVotes = 1000;
        }

        if (ReleasesMinVotes == 20)
        {
            ReleasesMinVotes = 100;
        }

        if (ReleasesMinRating is double rating && Math.Abs(rating - 6) < 1e-9)   // the old default, stored as written
        {
            ReleasesMinRating = 6.5;
        }

        ListThresholdsVersion = 1;
        return true;
    }
}
