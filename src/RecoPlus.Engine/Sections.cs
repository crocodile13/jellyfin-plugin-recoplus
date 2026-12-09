using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>Where a home section takes its titles from (stored values: never renumber).</summary>
public enum SectionSource
{
    /// <summary>The account's ranking (all its candidates, from most to least to its taste).</summary>
    Ranking,

    /// <summary>The titles that arrived in the library in the last <see cref="HomeSection.NewDays"/> days.</summary>
    New,

    /// <summary>A TMDb list of the moment (<see cref="HomeSection.List"/>: « Tendances », « Populaires », « Sorties », « AVenir »).</summary>
    List,
}

/// <summary>Order of the titles in a section.</summary>
public enum SectionOrderBy
{
    /// <summary>The account's taste (list of the moment: the list's order, blended with taste by the taste share).</summary>
    Taste,

    /// <summary>Most recently arrived in the library first.</summary>
    Added,

    /// <summary>Most recently released first.</summary>
    Released,

    /// <summary>Best rated first (audience rating).</summary>
    Rating,

    /// <summary>Chance of the day (the same all day long, specific to the account and the section).</summary>
    Random,
}

/// <summary>Period of a TMDb trending list.</summary>
public enum TrendWindow
{
    /// <summary>Trending of the week (steadier).</summary>
    Week,

    /// <summary>Trending of the day.</summary>
    Day
}

/// <summary>Ranking of a list of the moment before the account's tastes.</summary>
public enum ListRanking
{
    /// <summary>TMDb's order, filtered by the section's thresholds (default: behavior before 1.7.0).</summary>
    Tmdb,

    /// <summary>
    /// Relative ranks in the list read: audience (TMDb popularity) and quality (reliable rating) blended by the rating share,
    /// the best share kept (<see cref="ListRank"/>); no fixed threshold needed.
    /// </summary>
    Blend
}

/// <summary>Mix of titles outside the library in a section with « mix » content.</summary>
public enum MixMode
{
    /// <summary>One title outside the library every N cards.</summary>
    Interleave,

    /// <summary>Free: each at the place the engine's common ranking gives it.</summary>
    Score
}

/// <summary>
/// Home section (one Home Screen Sections row, or two if it is split into films and series). Every section has the same
/// possible settings: the rows from before 1.5.0 (« For you », lists of the moment, New titles, « Because you liked … »,
/// rest of the ranking) are only the sections created by default (<see cref="Presets"/>), with their historical
/// identifiers. Stored in the configuration (XML: public class, parameterless constructor, modifiable lists); every value
/// is bounded when read (<see cref="Sanitized"/>). The default values of a new section are those of the « account's
/// ranking » template.
/// </summary>
public sealed class HomeSection
{
    /// <summary>Identifier: a preset row (<see cref="HomeRows.PresetIds"/>) or « Perso1 »… (never reused).</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Section on (off: neither declared to Home Screen Sections nor computed; its settings are kept).</summary>
    public bool Enabled { get; set; } = true;

    // ---- source

    /// <summary>Where its titles come from.</summary>
    public SectionSource Source { get; set; }

    /// <summary>Ranking: arrived requests and new items of what the account follows in front (« For you »).</summary>
    public bool Pins { get; set; }

    /// <summary>List of the moment read (source <see cref="SectionSource.List"/>).</summary>
    public string List { get; set; } = HomeRows.Tendances;

    /// <summary>Trending: of the week or of the day.</summary>
    public TrendWindow Window { get; set; }

    /// <summary>List of the moment: titles read per kind (films, series), in TMDb's order.</summary>
    public int ListCount { get; set; } = 40;

    /// <summary>List of the moment: TMDb's order, or relative ranks of audience and rating (<see cref="ListRanking"/>).</summary>
    public ListRanking Ranking { get; set; }

    /// <summary>Relative ranks: share of the reliable rating against the audience (TMDb popularity) in the list rank.</summary>
    public double QualityShare { get; set; } = 0.4;

    /// <summary>Relative ranks: share of the list read that is kept, the best ranked first.</summary>
    public double KeepShare { get; set; } = 0.7;

    /// <summary>New releases: released in the last this many days (films: in the account's country).</summary>
    public int ReleasedDays { get; set; } = 60;

    /// <summary>
    /// List of the moment: a series whose current season started more than this many days ago moves back in the list
    /// (<see cref="Releases.SeasonFresh"/>, <see cref="Releases.Demote{T}"/>), without being removed; 0 = no moving back.
    /// </summary>
    public int SeriesSeasonDays { get; set; }

    /// <summary>
    /// « All-time » lists (the most popular, the best rated): strength of the era correction of TMDb votes
    /// (<see cref="Eras"/>), 0 = raw votes, 1 = each era counts as much.
    /// </summary>
    public double EraCorrection { get; set; }

    /// <summary>List of the moment: its TMDb thresholds (popularity, votes, rating) also hold for library titles.</summary>
    public bool LibraryThresholds { get; set; }

    /// <summary>New titles: arrived in the last this many days.</summary>
    public int NewDays { get; set; } = 30;

    /// <summary>
    /// New titles: only the arrivals that are in this share of the top of the account's ranking (100 = all; the « New titles »
    /// row before 1.5.0: the first quarter, otherwise everything that arrives fills it).
    /// </summary>
    public int NewTopPercent { get; set; } = 100;

    /// <summary>New titles outside the library: released in the last this many days.</summary>
    public int NewReleasedDays { get; set; } = 365;

    // ---- sortes

    /// <summary>Films, series, both, or two separate rows.</summary>
    public KindFilter Kind { get; set; } = KindFilter.Both;

    /// <summary>Title of the films row when the section is split (empty: default).</summary>
    public string TitleMovies { get; set; } = string.Empty;

    /// <summary>Title of the series row when the section is split (empty: default).</summary>
    public string TitleSeries { get; set; } = string.Empty;

    // ---- filters (every title of the section)

    /// <summary>At least one of these genres (empty: all).</summary>
    public List<string> Genres { get; set; } = new();

    /// <summary>None of these genres.</summary>
    public List<string> ExcludeGenres { get; set; } = new();

    /// <summary>At least one of these people (direction, cast, writing…).</summary>
    public List<string> People { get; set; } = new();

    /// <summary>At least one of these studios or networks.</summary>
    public List<string> Studios { get; set; } = new();

    /// <summary>At least one of these tags (Jellyfin) or keywords (TMDb).</summary>
    public List<string> Tags { get; set; } = new();

    /// <summary>At least one of these production countries.</summary>
    public List<string> Countries { get; set; } = new();

    /// <summary>Langue originale parmi celles-ci (codes : « fr », « ja »…).</summary>
    public List<string> Languages { get; set; } = new();

    /// <summary>In one of these Jellyfin libraries (identifiers); a title outside the library is never in one.</summary>
    public List<string> Libraries { get; set; } = new();

    /// <summary>None of these people.</summary>
    public List<string> ExcludePeople { get; set; } = new();

    /// <summary>None of these studios or networks.</summary>
    public List<string> ExcludeStudios { get; set; } = new();

    /// <summary>None of these tags or keywords.</summary>
    public List<string> ExcludeTags { get; set; } = new();

    /// <summary>None of these production countries.</summary>
    public List<string> ExcludeCountries { get; set; } = new();

    /// <summary>Original language other than these (a title of unknown language passes).</summary>
    public List<string> ExcludeLanguages { get; set; } = new();

    /// <summary>In none of these Jellyfin libraries (a title outside the library passes).</summary>
    public List<string> ExcludeLibraries { get; set; } = new();

    /// <summary>Minimum year (0 = none).</summary>
    public int YearMin { get; set; }

    /// <summary>Maximum year (0 = none).</summary>
    public int YearMax { get; set; }

    /// <summary>Minimum audience rating out of 10 (0 = none).</summary>
    public double MinRating { get; set; }

    // ---- filters of titles outside the library (list of the moment: library titles too if LibraryThresholds)

    /// <summary>Minimum TMDb popularity (list of the moment only: 0 = none).</summary>
    public double MinPopularity { get; set; }

    /// <summary>Minimum TMDb votes of a film (at least a month old; proportionally fewer before).</summary>
    public int MinVotesMovies { get; set; }

    /// <summary>Minimum TMDb votes for a series (TMDb counts about four times fewer than for films).</summary>
    public int MinVotesSeries { get; set; }

    /// <summary>Minimum reliable TMDb rating (few votes: pulled toward the mean; 0 = none).</summary>
    public double MinTmdbRating { get; set; }

    /// <summary>Minimum taste: quantile of the account's library ranking a title outside the library must reach.</summary>
    public double TasteFloor { get; set; }

    // ---- ordre

    /// <summary>Order of the titles.</summary>
    public SectionOrderBy OrderBy { get; set; }

    /// <summary>List of the moment: share of the account's taste against TMDb's order (0 = TMDb's order, 1 = taste only).</summary>
    public double TasteShare { get; set; } = 0.6;

    /// <summary>Daily renewal of a list of the moment (0 = fixed order; <see cref="Trending.Daily"/>).</summary>
    public double Rotation { get; set; }

    /// <summary>
    /// Strength of diversity in the section, as a percentage of that of the common settings (100 = the same, 0 = pure taste
    /// order); only with diversity applied in each section (<see cref="RowOptions.Diversify"/>).
    /// </summary>
    public int DiversityPercent { get; set; } = 100;

    // ---- composition of the top of the list (source « account's ranking », in ranking order)

    /// <summary>Top of the list subject to chance and minimums (0 = automatic: the section's size).</summary>
    public int TopWindow { get; set; }

    /// <summary>Share of the top of the list drawn by the chance of the day among everything that can be offered (0-50 %).</summary>
    public double TopRandomPercent { get; set; }

    /// <summary>Minimum films in the top of the list.</summary>
    public int TopMinMovies { get; set; }

    /// <summary>Minimum series in the top of the list.</summary>
    public int TopMinSeries { get; set; }

    /// <summary>
    /// Anchoring: the section is built around a title the account liked (« Because you liked … »); anchored sections take
    /// the liked titles in priority order, never the same one nor two from the same saga.
    /// </summary>
    public bool Anchored { get; set; }

    /// <summary>Anchored section: share of likeness to the liked title in the order (the rest: the account's taste).</summary>
    public double SimilarityShare { get; set; } = 0.7;

    // ---- titles outside the library

    /// <summary>Library only, outside the library only, or both mixed.</summary>
    public RowSource Content { get; set; } = RowSource.Local;

    /// <summary>Mix: at a fixed interval, or free (the engine's common ranking).</summary>
    public MixMode MixMode { get; set; }

    /// <summary>Fixed-interval mix: one title outside the library every N cards.</summary>
    public int MixEvery { get; set; } = 3;

    /// <summary>Free mix: minimum titles outside the library.</summary>
    public int MinFree { get; set; }

    /// <summary>Free mix: most titles outside the library (0 = no limit).</summary>
    public int MaxFree { get; set; }

    /// <summary>Free mix: discovery places (the best rated that found no place).</summary>
    public int DiscoverySlots { get; set; }

    // ---- affichage

    /// <summary>Title shown (empty: the default title, in the reader's language; {titre} = the liked title of an anchored section).</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Titles of the section (0 = the default size of the rows).</summary>
    public int Size { get; set; }

    /// <summary>Minimum titles: below, the row stays empty, hence hidden (anchored section: the next liked title).</summary>
    public int MinTitles { get; set; }

    /// <summary>Shows again a title already shown higher up if it is among this percentage of its best titles (0 = never).</summary>
    public int RepeatPercent { get; set; }

    /// <summary>Acceptable identifier: a preset row, or « Perso » followed by a number of 1 to 9 digits (always an <c>int</c>).</summary>
    public static bool IsId(string? id)
        => id is not null && (Array.IndexOf(HomeRows.PresetIds, id) >= 0 || IsCustomId(id));

    /// <summary>Identifier of an added section (« Perso12 »).</summary>
    public static bool IsCustomId(string? id)
        => id is { Length: > 5 and <= 14 } && id.StartsWith("Perso", StringComparison.Ordinal) && id[5..].All(char.IsAsciiDigit) && id[5] != '0';

    private static List<string> Clean(IEnumerable<string>? values)
        => (values ?? Array.Empty<string>()).Select(v => (v ?? string.Empty).Trim()).Where(v => v.Length is > 0 and <= 200)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToList();

    private static string Text(string? s) => (s ?? string.Empty).Trim() is { Length: > 200 } t ? t[..200] : (s ?? string.Empty).Trim();

    private static double Unit(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;

    /// <summary>Bounded copy (out-of-bounds values brought back, lists cleaned, unknown list of the moment → Tendances).</summary>
    public HomeSection Sanitized() => new()
    {
        Id = Id,
        Enabled = Enabled,
        Source = Enum.IsDefined(Source) ? Source : SectionSource.Ranking,
        Pins = Pins,
        List = HomeRows.ListRows.Contains(List, StringComparer.Ordinal) ? List : HomeRows.Tendances,
        Window = Enum.IsDefined(Window) ? Window : TrendWindow.Week,
        Ranking = Enum.IsDefined(Ranking) ? Ranking : ListRanking.Tmdb,
        QualityShare = Unit(QualityShare),
        KeepShare = Math.Clamp(double.IsFinite(KeepShare) ? KeepShare : 0.7, 0.1, 1),
        ListCount = Math.Clamp(ListCount, 5, 100),
        ReleasedDays = Math.Clamp(ReleasedDays, 1, 365),
        SeriesSeasonDays = Math.Clamp(SeriesSeasonDays, 0, 365),
        EraCorrection = Unit(EraCorrection),
        LibraryThresholds = LibraryThresholds,
        NewDays = Math.Clamp(NewDays, 1, 3650),
        NewTopPercent = Math.Clamp(NewTopPercent, 1, 100),
        NewReleasedDays = Math.Clamp(NewReleasedDays, 1, 3650),
        Kind = Enum.IsDefined(Kind) ? Kind : KindFilter.Both,
        TitleMovies = Text(TitleMovies),
        TitleSeries = Text(TitleSeries),
        Genres = Clean(Genres),
        ExcludeGenres = Clean(ExcludeGenres),
        People = Clean(People),
        Studios = Clean(Studios),
        Tags = Clean(Tags),
        Countries = Clean(Countries),
        Languages = Clean(Languages),
        Libraries = Clean(Libraries),
        ExcludePeople = Clean(ExcludePeople),
        ExcludeStudios = Clean(ExcludeStudios),
        ExcludeTags = Clean(ExcludeTags),
        ExcludeCountries = Clean(ExcludeCountries),
        ExcludeLanguages = Clean(ExcludeLanguages),
        ExcludeLibraries = Clean(ExcludeLibraries),
        YearMin = YearMin is >= 1800 and <= 2200 ? YearMin : 0,
        YearMax = YearMax is >= 1800 and <= 2200 ? YearMax : 0,
        MinRating = double.IsFinite(MinRating) ? Math.Clamp(MinRating, 0, 10) : 0,
        MinPopularity = double.IsFinite(MinPopularity) ? Math.Clamp(MinPopularity, 0, 100_000) : 0,
        MinVotesMovies = Math.Clamp(MinVotesMovies, 0, 1_000_000),
        MinVotesSeries = Math.Clamp(MinVotesSeries, 0, 1_000_000),
        MinTmdbRating = double.IsFinite(MinTmdbRating) ? Math.Clamp(MinTmdbRating, 0, 10) : 0,
        TasteFloor = Unit(TasteFloor),
        OrderBy = Enum.IsDefined(OrderBy) ? OrderBy : SectionOrderBy.Taste,
        TasteShare = Unit(TasteShare),
        Rotation = Unit(Rotation),
        Anchored = Anchored,
        SimilarityShare = Unit(SimilarityShare),
        TopWindow = Math.Clamp(TopWindow, 0, 100),
        TopRandomPercent = double.IsFinite(TopRandomPercent) ? Math.Clamp(TopRandomPercent, 0, 50) : 0,
        TopMinMovies = Math.Clamp(TopMinMovies, 0, 100),
        TopMinSeries = Math.Clamp(TopMinSeries, 0, 100),
        Content = Enum.IsDefined(Content) ? Content : RowSource.Local,
        MixMode = Enum.IsDefined(MixMode) ? MixMode : MixMode.Interleave,
        MixEvery = Math.Clamp(MixEvery, 2, 20),
        MinFree = Math.Clamp(MinFree, 0, 20),
        MaxFree = Math.Clamp(MaxFree, 0, 60),
        DiscoverySlots = Math.Clamp(DiscoverySlots, 0, 10),
        Title = Text(Title),
        Size = Math.Clamp(Size, 0, 60),
        MinTitles = Math.Clamp(MinTitles, 0, 60),
        RepeatPercent = Math.Clamp(RepeatPercent, 0, 100),
        DiversityPercent = Math.Clamp(DiversityPercent, 0, 300),
    };

    /// <summary>Copy (lists included), for a template or a duplicated section.</summary>
    public HomeSection Copy()
    {
        var c = (HomeSection)MemberwiseClone();
        c.Genres = new(Genres);
        c.ExcludeGenres = new(ExcludeGenres);
        c.People = new(People);
        c.Studios = new(Studios);
        c.Tags = new(Tags);
        c.Countries = new(Countries);
        c.Languages = new(Languages);
        c.Libraries = new(Libraries);
        c.ExcludePeople = new(ExcludePeople);
        c.ExcludeStudios = new(ExcludeStudios);
        c.ExcludeTags = new(ExcludeTags);
        c.ExcludeCountries = new(ExcludeCountries);
        c.ExcludeLanguages = new(ExcludeLanguages);
        c.ExcludeLibraries = new(ExcludeLibraries);
        return c;
    }

    /// <summary>Copy without the libraries filter (Jellyfin libraries unreadable: that filter has no effect).</summary>
    public HomeSection WithoutLibraries()
    {
        var c = Sanitized();
        c.Libraries = new List<string>();
        c.ExcludeLibraries = new List<string>();
        return c;
    }

    /// <summary>
    /// The composition of the top of the list has an effect: source « account's ranking », neither anchored nor sorted in
    /// another order (an anchored section or one sorted otherwise reorders all its titles: its top of the list changes nothing).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ComposesTop => Source == SectionSource.Ranking && !Anchored && OrderBy == SectionOrderBy.Taste;

    /// <summary>
    /// Composition of the section's top of the list, bounded (<see cref="ListOptions.Sanitized"/>); automatic top of the
    /// list = the section's size. Without the filters of <see cref="ListOptions"/>, common to every section.
    /// </summary>
    /// <param name="rowSize">Default size of the rows (section of size 0).</param>
    public ListOptions Top(int rowSize)
    {
        int size = Math.Clamp(Size > 0 ? Size : rowSize, 5, 60);
        return new ListOptions
        {
            Window = TopWindow > 0 ? TopWindow : size,
            RandomPercent = TopRandomPercent,
            MinMovies = TopMinMovies,
            MinSeries = TopMinSeries,
        }.Sanitized(size);
    }

    /// <summary>Same composition of the top of the list (after bounds): same presented list.</summary>
    public static bool SameTop(ListOptions a, ListOptions b)
        => a.Window == b.Window && a.RandomPercent.Equals(b.RandomPercent) && a.MinMovies == b.MinMovies && a.MinSeries == b.MinSeries;

    /// <summary>The section has a content filter (genres, people…; not the TMDb thresholds of titles outside the library).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Filtered => Genres.Count + ExcludeGenres.Count + People.Count + Studios.Count + Tags.Count + Countries.Count + Languages.Count
        + Libraries.Count + ExcludePeople.Count + ExcludeStudios.Count + ExcludeTags.Count + ExcludeCountries.Count + ExcludeLanguages.Count
        + ExcludeLibraries.Count > 0 || YearMin > 0 || YearMax > 0 || MinRating > 0;

    private static bool None(IReadOnlyList<string> unwanted, IEnumerable<string> have)
        => unwanted.Count == 0 || !have.Any(h => unwanted.Contains(h, StringComparer.OrdinalIgnoreCase));

    private static bool Any(IReadOnlyList<string> wanted, IEnumerable<string> have)
        => wanted.Count == 0 || have.Any(h => wanted.Contains(h, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// The title passes the content filters (section already bounded by <see cref="Sanitized"/>); <paramref name="libraries"/>
    /// = its Jellyfin libraries (null: outside the library). An empty filter holds nothing back; an unknown value (year,
    /// rating) does not pass a filter that asks for it.
    /// </summary>
    public bool Accepts(Title t, IReadOnlyCollection<string>? libraries)
    {
        // each list filter: at least one of the values to include (empty: all), none of the values to exclude
        if (!Any(Genres, t.Genres) || !None(ExcludeGenres, t.Genres))
        {
            return false;
        }

        var people = t.People.Values.SelectMany(x => x);
        if (!Any(People, people) || !Any(Studios, t.Studios) || !Any(Tags, t.Tags) || !Any(Countries, t.Countries)
            || !None(ExcludePeople, people) || !None(ExcludeStudios, t.Studios) || !None(ExcludeTags, t.Tags) || !None(ExcludeCountries, t.Countries))
        {
            return false;
        }

        if (Languages.Count > 0 && (t.Language is null || !Languages.Contains(t.Language, StringComparer.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (t.Language is not null && ExcludeLanguages.Contains(t.Language, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (Libraries.Count > 0 && (libraries is null || !libraries.Any(l => Libraries.Contains(l, StringComparer.OrdinalIgnoreCase))))
        {
            return false;
        }

        if (libraries is not null && !None(ExcludeLibraries, libraries))
        {
            return false;
        }

        if ((YearMin > 0 && !(t.Year >= YearMin)) || (YearMax > 0 && !(t.Year <= YearMax)))
        {
            return false;
        }

        return MinRating <= 0 || t.Community >= MinRating;
    }

    /// <summary>
    /// A title's TMDb thresholds (votes by age and kind, reliable rating); a title without known votes does not pass a
    /// minimum of votes. A title not released yet only enters a section of the « Upcoming » list (thresholds it is then
    /// spared): without votes or rating, it passed the thresholds of Trending and the other lists (a 2027 release at the
    /// top of trending, 1.5.1). Popularity is known only in a list of the moment (read with it).
    /// </summary>
    /// <param name="series">The title is a series.</param>
    /// <param name="votes">TMDb votes.</param>
    /// <param name="rating">TMDb rating (mean of the votes).</param>
    /// <param name="ageDays">The title's age in days (null: unknown, the full minimum).</param>
    /// <param name="confident">Reliable rating to compare: that of recent releases (lists) or that of the exploration.</param>
    public bool PassesTmdb(bool series, int? votes, double? rating, double? ageDays, Func<double, int, double> confident)
    {
        if (ageDays < 0 && !(Source == SectionSource.List && List == HomeRows.AVenir))
        {
            return false;
        }

        int min = series ? MinVotesSeries : MinVotesMovies;
        if (min > 0 && !Releases.EnoughVotes(votes ?? 0, ageDays, min))
        {
            return false;
        }

        // leniency for a new title: not in an « all-time » list, where a title must have proven itself
        bool allTime = Source == SectionSource.List && List is HomeRows.Populaires or HomeRows.Meilleurs;
        return MinTmdbRating <= 0 || confident(rating ?? 0, votes ?? 0) >= (allTime ? MinTmdbRating : Releases.MinRatingFor(MinTmdbRating, ageDays));
    }

    /// <summary>Minimum votes of a series drawn from those of a film (rule from before 1.5.0, hidden: a quarter, rounded).</summary>
    public static int SeriesVotes(int movieVotes) => (int)Math.Round(movieVotes * Releases.SeriesVoteShare);

    /// <summary>
    /// Default section of a preset identifier, with the values from before 1.5.0; an unknown identifier gives a section of
    /// the account's ranking.
    /// </summary>
    public static HomeSection Preset(string id)
    {
        var s = new HomeSection { Id = id, Content = RowSource.Mix };
        switch (id)
        {
            case HomeRows.PourToi:
                s.Pins = true;
                break;
            case HomeRows.Tendances:
                // TMDb survey of 3 December 2026: popularity sorts much better than votes (9 box-office titles out of 11 instead of
                // 6, no title without an audience); votes rejected the releases from 1 to 3 months old
                ListPreset(s, id, 0.6, 0.3, 25, 0, 6, 0.3);
                // survey of 6 December 2026: half the trending series are old series still viewed (The Simpsons, One Piece…), on
                // no real chart: they move back behind the seasons less than 60 days old
                s.SeriesSeasonDays = 60;
                break;
            // 80 per kind (survey of 6 December 2026: the first 40 are almost all watched by a big viewer, and the ranking stops
            // at the years 2008-2019; further on come older and family titles)
            case HomeRows.Populaires:
                ListPreset(s, id, 0.6, 0.6, 0, 1000, 6.5, 0.3);
                s.ListCount = 80;
                s.EraCorrection = 0.5;   // halfway: the classics come in without pushing out recent films
                break;
            // the best rated of all time: very selective (5,000 votes for a film, a quarter for a series, rating 8), renewed
            // each day in this pool, a little oriented by tastes; films and series together
            case HomeRows.Meilleurs:
                ListPreset(s, id, 0.4, 0.5, 0, 5000, 8, 0.2);
                s.EraCorrection = 0.5;
                break;
            case HomeRows.Sorties:
                ListPreset(s, id, 0.3, 0.3, 10, 100, 6.5, 0.1);
                s.LibraryThresholds = true;
                break;
            // upcoming: popularity 5 (at 10, only 12 films and 2 series out of 400 upcoming; at 5: 25 and 9, still the most awaited)
            case HomeRows.AVenir:
                ListPreset(s, id, 0.8, 0.3, 5, 0, 0, 0.5);
                s.Content = RowSource.Seerr;
                break;
            case HomeRows.Nouveautes:
                s.Source = SectionSource.New;
                s.NewTopPercent = 25;
                s.MinTitles = 4;
                break;
            case HomeRows.Suite:
                s.Kind = KindFilter.Split;
                break;
            default:
                if (id.StartsWith(HomeRows.ParceQue, StringComparison.Ordinal))
                {
                    s.Anchored = true;
                    s.MinTitles = HomeRows.MinBecause;
                }

                break;
        }

        return s;
    }

    private static void ListPreset(HomeSection s, string list, double taste, double rotation, double popularity, int votes, double rating, double floor)
    {
        (s.Source, s.List, s.TasteShare, s.Rotation, s.MinPopularity, s.MinVotesMovies, s.MinVotesSeries, s.MinTmdbRating, s.TasteFloor)
            = (SectionSource.List, list, taste, rotation, popularity, votes, SeriesVotes(votes), rating, floor);
    }

    /// <summary>
    /// Blank template of « Add a section »: the account's ranking, without pinned titles, without anchoring, without a
    /// filter, with the default value of each setting.
    /// </summary>
    public static HomeSection Blank() => Preset(string.Empty);

    /// <summary>Sections created by default (and by « Reset the sections to default »), in priority order.</summary>
    public static List<HomeSection> Presets() => HomeRows.PresetIds.Select(Preset).ToList();
}

/// <summary>A section ready for an account's allocation (<see cref="HomeRows.Allocate"/>).</summary>
public sealed class SectionSpec
{
    /// <summary>Base row identifier (« PourToi », « Perso1 »).</summary>
    public required string Id { get; init; }

    /// <summary>Where its titles come from.</summary>
    public SectionSource Source { get; init; }

    /// <summary>Films, series, both, or split.</summary>
    public KindFilter Kind { get; init; } = KindFilter.Both;

    /// <summary>Ranking: arrived requests and followed new items in front (the presented list as is).</summary>
    public bool Pins { get; init; }

    /// <summary>Titles of the list of the moment, already in the section's order for this account (source <see cref="SectionSource.List"/>).</summary>
    public IReadOnlyList<string> List { get; init; } = Array.Empty<string>();

    /// <summary>Arrived in the last this many days (source <see cref="SectionSource.New"/>).</summary>
    public int NewDays { get; init; } = 30;

    /// <summary>New titles: share of the top of the account's ranking where they must be (1 = all).</summary>
    public double NewTopShare { get; init; } = 1;

    /// <summary>Filters (library title); null = none.</summary>
    public Func<string, bool>? Accept { get; init; }

    /// <summary>Order of the titles.</summary>
    public SectionOrderBy OrderBy { get; init; }

    /// <summary>Strength of diversity in the section, relative to that of the common settings (1 = the same).</summary>
    public double Diversity { get; init; } = 1;

    /// <summary>Titles of the section (0 = the size of the rows).</summary>
    public int Size { get; init; }

    /// <summary>Minimum titles, otherwise an empty row (anchored: the next liked title).</summary>
    public int MinTitles { get; init; }

    /// <summary>Repeats: share of its best titles where a title already shown may come back (0 = never).</summary>
    public double RepeatShare { get; init; }

    /// <summary>Built around a title the account liked.</summary>
    public bool Anchored { get; init; }

    /// <summary>Anchored section: share of likeness to the liked title in the order.</summary>
    public double SimilarityShare { get; init; } = 0.7;

    /// <summary>Seed of the chance of the day (account and day).</summary>
    public string Seed { get; init; } = string.Empty;

    /// <summary>
    /// Ranking section with its own composition of the top of the list: its presented list (pinned titles first); null = the
    /// account's, received by <see cref="HomeRows.Allocate"/>.
    /// </summary>
    public IReadOnlyList<string>? Presented { get; init; }

    /// <summary>Same case: its order of the library titles (its presented list then the rest by score); null = the account's.</summary>
    public IReadOnlyList<string>? Ordered { get; init; }
}

/// <summary>Priority order stored before 1.5.0 (preset and custom sections), read once for the migration.</summary>
public static class SectionOrder
{
    /// <summary>Base rows adjustable before 1.5.0, in default order (« ParceQue » held for all three).</summary>
    public static readonly string[] LegacyRows = { HomeRows.PourToi, HomeRows.Tendances, HomeRows.Populaires, HomeRows.Sorties, HomeRows.AVenir, HomeRows.Nouveautes, HomeRows.ParceQue, HomeRows.Suite };

    /// <summary>
    /// Allocation order: the one stored, repaired. An unknown identifier (deleted section) is ignored; a missing preset row
    /// takes back its default place, right after the one before it in the default order; a missing custom section goes
    /// before the rest of the ranking (the rest stays what comes after everything else).
    /// </summary>
    /// <param name="saved">Order stored (empty or null: the default order).</param>
    /// <param name="presets">Preset rows in default order (<see cref="LegacyRows"/>).</param>
    /// <param name="customs">Existing custom sections, in their creation order.</param>
    public static List<string> Effective(IEnumerable<string>? saved, IReadOnlyList<string> presets, IReadOnlyList<string> customs)
    {
        var known = new HashSet<string>(presets.Concat(customs), StringComparer.Ordinal);
        var res = (saved ?? Array.Empty<string>()).Where(known.Contains).Distinct(StringComparer.Ordinal).ToList();
        for (int i = 0; i < presets.Count; i++)
        {
            if (res.Contains(presets[i]))
            {
                continue;
            }

            // after the last preset row that precedes it and is already placed; otherwise first
            int at = 0;
            for (int j = i - 1; j >= 0; j--)
            {
                int k = res.IndexOf(presets[j]);
                if (k >= 0)
                {
                    at = k + 1;
                    break;
                }
            }

            res.Insert(at, presets[i]);
        }

        foreach (var c in customs.Where(c => !res.Contains(c)))
        {
            int suite = res.IndexOf(HomeRows.Suite);
            res.Insert(suite >= 0 ? suite : res.Count, c);
        }

        return res;
    }
}
