using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Plugins;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Configuration;

/// <summary>Where an arrived request goes in front.</summary>
public enum ArrivedPlace
{
    /// <summary>In front of « For you » and of the suggestions (banners like Media Bar Enhanced).</summary>
    Both,

    /// <summary>In front of « For you » only.</summary>
    Home,

    /// <summary>In front of the suggestions only (banners).</summary>
    Banner,
}

/// <summary>Type de webhook de notification.</summary>
public enum WebhookKind
{
    /// <summary>Aucun.</summary>
    None,

    /// <summary>ntfy (plain text, Title/Priority headers).</summary>
    Ntfy,

    /// <summary>Gotify (JSON, token in X-Gotify-Key).</summary>
    Gotify,

    /// <summary>Discord (JSON « content »).</summary>
    Discord,

    /// <summary>Generic JSON {title, message, level}.</summary>
    Json
}

/// <summary>
/// Configuration. The secrets (Seerr key, webhook token) are NOT here: they are in a separate file (mode 600) and are
/// never sent back by the API.
/// </summary>
public sealed partial class PluginConfiguration : BasePluginConfiguration
{
    // ---- general switches

    /// <summary>Plugin on. Off: Jellyfin behaves exactly as without the plugin.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Value of a use (<see cref="SuggestionsSection"/>, <see cref="MovieRecsSection"/>): Jellyfin answers as without the plugin.</summary>
    public const string JellyfinAnswers = "Jellyfin";

    /// <summary>
    /// Section that fills Jellyfin's suggestions (/Items/Suggestions: banners like Media Bar Enhanced, some apps): its base
    /// row identifier (« PourToi », « Tendances »…; library titles only), or <see cref="JellyfinAnswers"/>. « For you » by
    /// default, as before 1.4.0.
    /// </summary>
    public string SuggestionsSection { get; set; } = HomeRows.PourToi;

    /// <summary>
    /// Section that fills /Movies/Recommendations (films « Suggestions » tab, Media Bar Enhanced): « ParceQue » = « Because
    /// you liked X » categories (as before 1.4.0); another section = a single category, its films;
    /// <see cref="JellyfinAnswers"/> = Jellyfin.
    /// </summary>
    public string MovieRecsSection { get; set; } = HomeRows.ParceQue;

    /// <summary>Old switch (before 1.4.0), read once for the migration: off, <see cref="MovieRecsSection"/> = Jellyfin.</summary>
    public bool? OverrideMovieRecommendations { get; set; }

    /// <summary>Does not write the old switch once migrated.</summary>
    public bool ShouldSerializeOverrideMovieRecommendations() => OverrideMovieRecommendations.HasValue;

    /// <summary>Old switch (before 1.4.0), read once for the migration: off, <see cref="SuggestionsSection"/> = Jellyfin.</summary>
    public bool? OverrideSuggestions { get; set; }

    /// <summary>Does not write the old switch once migrated.</summary>
    public bool ShouldSerializeOverrideSuggestions() => OverrideSuggestions.HasValue;

    /// <summary>
    /// Old « Movie recommendations » and « Suggestions » switches (before 1.4.0): off, the use goes back to Jellyfin; on
    /// (or missing), it keeps its default section, the one from before. True if something changed.
    /// </summary>
    public bool MigrateFeeds()
    {
        bool changed = false;
        if (OverrideSuggestions is bool sugg)
        {
            if (!sugg)
            {
                SuggestionsSection = JellyfinAnswers;
            }

            OverrideSuggestions = null;
            changed = true;
        }

        if (OverrideMovieRecommendations is bool recs)
        {
            if (!recs)
            {
                MovieRecsSection = JellyfinAnswers;
            }

            OverrideMovieRecommendations = null;
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Value of a use: the anchored sections (« Because you liked … »). Suggestions: their titles in turn; movie
    /// recommendations: the « Because you liked X » categories drawn from the whole history (as before 1.5.0).
    /// </summary>
    public const string BecauseFeed = HomeRows.ParceQue;

    /// <summary>Value of movie recommendations: one category per anchored section (its liked title, its films).</summary>
    public const string AnchoredFeed = "Ancrees";

    /// <summary>
    /// Cleaned use: Jellyfin, a special value of the use (<paramref name="specials"/>), or a section that exists (even off
    /// on the home screen). Empty: the default value; a section deleted since: Jellyfin (said on the page,
    /// <see cref="FeedMissing"/>).
    /// </summary>
    private string FeedOf(string? value, string fallback, params string[] specials)
    {
        var v = (value ?? string.Empty).Trim();
        if (v.Length == 0)
        {
            return fallback;
        }

        if (string.Equals(v, JellyfinAnswers, StringComparison.OrdinalIgnoreCase))
        {
            return JellyfinAnswers;
        }

        return specials.Contains(v, StringComparer.Ordinal) || Section(v) is not null ? v : JellyfinAnswers;
    }

    /// <summary>Section of the suggestions, cleaned (a method: nothing more in the stored configuration).</summary>
    public string SuggestionsFeed() => FeedOf(SuggestionsSection, HomeRows.PourToi, BecauseFeed);

    /// <summary>Section of /Movies/Recommendations, cleaned.</summary>
    public string MovieRecsFeed() => FeedOf(MovieRecsSection, BecauseFeed, BecauseFeed, AnchoredFeed);

    /// <summary>The use reads a section that no longer exists: Jellyfin answers in its place (the page says so).</summary>
    public bool FeedMissing(string? value) => (value ?? string.Empty).Trim() is { Length: > 0 } v && !string.Equals(v, JellyfinAnswers, StringComparison.OrdinalIgnoreCase)
        && v is not BecauseFeed and not AnchoredFeed && Section(v) is null;

    /// <summary>Arrived request in front of the suggestions (banners like Media Bar Enhanced).</summary>
    public bool SuggestionsArrivedFirst { get; set; } = true;

    /// <summary>Arrived request in front of the movie recommendations.</summary>
    public bool MovieRecsArrivedFirst { get; set; } = true;

    /// <summary>
    /// The use reads the presented list itself (already computed: <c>UserRecs.Ranked</c>): ranking section that carries
    /// the pinned titles, without anchoring, filter or another order, films and series (« For you » by default), with the
    /// composition of the top of the presented list (<see cref="MainTop"/>).
    /// </summary>
    public bool ReadsRankedList(string feed) => Section(feed) is { Source: SectionSource.Ranking, Pins: true, Anchored: false, Filtered: false, OrderBy: SectionOrderBy.Taste } s
        && s.Kind is KindFilter.Both or KindFilter.Split && HomeSection.SameTop(s.Top(RowSize), MainTop());

    /// <summary>
    /// Composition of the top of the account's presented list (<c>UserRecs.Ranked</c>): that of the first active section, in
    /// priority order, the composition concerns (<see cref="HomeSection.ComposesTop"/>: « For you » by default), otherwise
    /// of the first it concerns, otherwise none. It also orders the titles of the sections that follow the ranking without
    /// one of their own (new titles, sections sorted by taste); a ranking section of another composition has its own
    /// presented list.
    /// </summary>
    /// <param name="sections">Bounded sections already read for a computation (null: those of the configuration).</param>
    public ListOptions MainTop(IReadOnlyList<HomeSection>? sections = null)
    {
        var all = (sections ?? Sections()).Where(x => x.ComposesTop).ToList();
        var main = all.FirstOrDefault(x => x.Enabled) ?? all.FirstOrDefault();
        return main?.Top(RowSize) ?? new ListOptions().Sanitized(RowSize);
    }

    /// <summary>Every pinned title in front of the use (section that carries them, liked titles); otherwise arrived requests only.</summary>
    public bool PinsWholeList(string feed) => feed is BecauseFeed or AnchoredFeed || Section(feed) is { Source: SectionSource.Ranking, Pins: true };

    /// <summary>Replaces « More like this » for films and series (today: random series).</summary>
    public bool OverrideSimilar { get; set; } = true;

    /// <summary>Share of personalization in « More like this » (0 = pure likeness).</summary>
    public double SimilarPersonalization { get; set; } = 0.25;

    /// <summary>Titles per home row: size of a section that has none of its own.</summary>
    public int RowSize { get; set; } = 20;

    /// <summary>Repeats between sections: most rows in which one title appears (1 = no repeat).</summary>
    public int RowRepeatMax { get; set; } = 3;

    /// <summary>Lists of the moment: also offer a title watched very long ago (off by default).</summary>
    public bool ListsLongAgoWatched { get; set; }

    /// <summary>Lists of the moment: « very long ago » = at least this many years since the last play.</summary>
    public int ListsLongAgoYears { get; set; } = 3;

    /// <summary>List thresholds moved to the values of the TMDb survey (migration, only once; 0 = not yet).</summary>
    public int ListThresholdsVersion { get; set; }

    /// <summary>
    /// 1.5.1: Trending and Upcoming thresholds left at the old, badly tuned default values (TMDb survey of December 2026:
    /// votes rejected releases from 1 to 3 months old and let through those from the day before; Upcoming kept only 12
    /// films and 2 series): the new ones. A section tuned by hand keeps its values. Once.
    /// </summary>
    /// <returns>The configuration changed.</returns>
    public bool MigrateListThresholds()
    {
        if (ListThresholdsVersion >= 3)
        {
            return false;
        }

        foreach (var s in HomeSections.Where(s => s.Source == SectionSource.List))
        {
            // 1.7.0 (survey of 6 December 2026, compared with real charts): in trending, series without a recent season move back;
            // 80 titles read for the most popular of all time; a value set by hand stays
            if (s.List == HomeRows.Tendances && s.SeriesSeasonDays == 0)
            {
                s.SeriesSeasonDays = 60;
            }
            else if (s.List == HomeRows.Populaires && s.ListCount == 40 && s.EraCorrection <= 0)
            {
                (s.ListCount, s.EraCorrection) = (80, 0.5);
            }

            if (ListThresholdsVersion >= 2)
            {
                continue;
            }

            if (s.List == HomeRows.Tendances && (s.MinVotesMovies, s.MinVotesSeries, s.MinPopularity, s.MinTmdbRating) == (300, 75, 0, 6))
            {
                (s.MinVotesMovies, s.MinVotesSeries, s.MinPopularity) = (0, 0, 25);
            }
            else if (s.List == HomeRows.AVenir && (s.MinVotesMovies, s.MinVotesSeries, s.MinPopularity, s.MinTmdbRating) == (0, 0, 10, 0))
            {
                s.MinPopularity = 5;
            }
        }

        ListThresholdsVersion = 3;
        return true;
    }

    /// <summary>Default sections added after 1.5.0 already handled (migration, only once each; 0 = none).</summary>
    public int PresetsVersion { get; set; }

    /// <summary>
    /// New default sections (1.7.0: « Best rated of all time »): added once, after « Most popular of all time » (otherwise
    /// at the end), on for a new installation, off otherwise (the update keeps the home screen; the administrator turns it
    /// on if wanted, and it then enters Home Screen Sections as a new section).
    /// Deleted afterwards, it does not come back.
    /// </summary>
    /// <param name="fresh">New installation (no stored configuration).</param>
    /// <returns>The configuration changed.</returns>
    public bool AddNewPresets(bool fresh)
    {
        bool migrated = MigrateSections();   // rows from before 1.5.0 converted first (otherwise they would replace the addition)
        if (PresetsVersion >= 1)
        {
            return migrated;
        }

        if (!HomeSections.Any(s => s.Id == HomeRows.Meilleurs))
        {
            var best = HomeSection.Preset(HomeRows.Meilleurs);
            best.Enabled = fresh;
            int after = HomeSections.FindIndex(s => s.Id == HomeRows.Populaires);
            HomeSections.Insert(after >= 0 ? after + 1 : HomeSections.Count, best);
            if (!fresh)
            {
                SectionsOffered.Remove(HomeRows.Meilleurs);
            }
        }

        PresetsVersion = 1;
        return true;
    }

    /// <summary>
    /// Home sections, in priority order (the first takes its titles first). The rows from before 1.5.0 are its default
    /// sections, with their identifiers (<see cref="HomeSection.Presets"/>).
    /// </summary>
    public List<HomeSection> HomeSections { get; set; } = new();

    /// <summary>Version of the sections (0: rows from before 1.5.0 not converted yet, <see cref="MigrateSections"/>).</summary>
    public int SectionsVersion { get; set; }

    /// <summary>
    /// Sections already added once to the Home Screen Sections table (kept by Reco+): removed afterwards by the
    /// administrator, they are not put back; deleted then created again, they count as new.
    /// </summary>
    public List<string> SectionsOffered { get; set; } = new();

    /// <summary>Number of the next section added (« Perso7 »): an identifier is never reused.</summary>
    public int NextCustomId { get; set; } = 1;

    private readonly object _sectionsLock = new();

    /// <summary>Valid sections (bounded), without duplicate identifiers, in priority order; converted first if needed.</summary>
    public List<HomeSection> Sections()
    {
        MigrateSections();
        return ValidSections(HomeSections).Select(x => x.Sanitized()).ToList();
    }

    /// <summary>Section (bounded) of a row (« ParceQue2Films » → « ParceQue2 », « Films » → « Suite »), or null.</summary>
    public HomeSection? Section(string? row)
        => row is null ? null : Sections().FirstOrDefault(c => c.Id == HomeRows.SectionOf(row));

    // sections with a valid identifier, the first of each identifier, as stored
    private static List<HomeSection> ValidSections(List<HomeSection>? src)
        => (src ?? new List<HomeSection>()).Where(c => c is not null && HomeSection.IsId(c.Id)).GroupBy(c => c.Id, StringComparer.Ordinal)
            .Select(g => g.First()).ToList();

    /// <summary>
    /// Sections: valid and unique identifiers, next number beyond the largest (an identifier is never reused). Only the
    /// identifiers are repaired: each section keeps its values as stored (bounded only when read). True if something
    /// changed (saved by the caller).
    /// </summary>
    public bool RepairSections()
    {
        bool migrated = MigrateSections();
        var before = (HomeSections?.Count ?? -1, NextCustomId);
        HomeSections = ValidSections(HomeSections);
        int max = HomeSections.Where(c => HomeSection.IsCustomId(c.Id))
            .Select(c => int.TryParse(c.Id[5..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0).DefaultIfEmpty(0).Max();
        NextCustomId = Math.Max(Math.Max(1, NextCustomId), max + 1);
        SectionsOffered ??= new List<string>();
        // XmlSerializer creates an empty list again for an old property missing from the file: already converted, it stays null
        // (neither written nor shown, as right after the conversion)
        if (SectionsVersion >= 1)
        {
            CustomSections = CustomSections is { Count: > 0 } ? CustomSections : null;
            SectionOrder = SectionOrder is { Count: > 0 } ? SectionOrder : null;
            CustomsOffered = CustomsOffered is { Count: > 0 } ? CustomsOffered : null;
        }

        return migrated || before != (HomeSections.Count, NextCustomId);
    }

    /// <summary>Titles shown in a row: its section's own size, otherwise the rows' size.</summary>
    public int RowSizeOf(string row) => Section(row) is { Size: > 0 } c ? Math.Clamp(c.Size, 5, 60) : Math.Clamp(RowSize, 5, 60);

    /// <summary>Active row: its section exists and is not off.</summary>
    public bool RowOn(string row) => Section(row) is { Enabled: true };

    /// <summary>Kinds of titles chosen for a section (unknown: films and series).</summary>
    public KindFilter KindOf(string baseRow) => Section(baseRow)?.Kind ?? KindFilter.Both;

    /// <summary>Content of a row: library, outside the library or mix (unknown section: library).</summary>
    public RowSource SourceOf(string row) => Section(row)?.Content ?? RowSource.Local;

    /// <summary>
    /// Main section: the first active ranking section that carries the pinned titles, otherwise the first active ranking
    /// section. Without Home Screen Sections, its content decides the separate row of titles outside the library.
    /// </summary>
    public HomeSection? MainSection()
    {
        var on = Sections().Where(s => s.Enabled && s.Source == SectionSource.Ranking && !s.Anchored).ToList();
        return on.FirstOrDefault(s => s.Pins) ?? on.FirstOrDefault();
    }

    /// <summary>At least one active section gets titles outside the library.</summary>
    public bool AnyExternalRow() => Sections().Any(c => c.Enabled && c.Content != RowSource.Local);

    /// <summary>
    /// Count what is shown without being opened (only when a Reco+ row is really on the signed-in account's screen): a title
    /// ignored several days goes down, then comes back up with time.
    /// </summary>
    public bool TrackImpressions { get; set; } = true;

    /// <summary>
    /// Measure of home activity (cards seen, opened, requested, by section, with the settings of the moment), to rework
    /// the settings; off by default. Turning it off erases nothing (separate erase button).
    /// </summary>
    public bool TrackActivity { get; set; }

    /// <summary>Activity: record the cards seen.</summary>
    public bool ActivityShown { get; set; } = true;

    /// <summary>Activity: record the cards opened.</summary>
    public bool ActivityOpens { get; set; } = true;

    /// <summary>Activity: record the requests made through Reco+'s button.</summary>
    public bool ActivityRequests { get; set; } = true;

    /// <summary>Activity: keep each event's account and title (otherwise totals only, without matched plays).</summary>
    public bool ActivityPerAccount { get; set; } = true;

    /// <summary>Activity: days kept.</summary>
    public int ActivityDays { get; set; } = 90;

    /// <summary>Activity: most events kept per account.</summary>
    public int ActivityMaxEvents { get; set; } = 20000;

    /// <summary>Activity: an opening counts as « started » if the play follows within this many days.</summary>
    public int ActivityStartDays { get; set; } = 7;

    /// <summary>Activity: … and « finished » if the title is watched in full within this many days.</summary>
    public int ActivityFinishDays { get; set; } = 30;

    /// <summary>Activity: only these accounts (identifiers; empty = all those not ignored).</summary>
    public List<string> ActivityAccounts { get; set; } = new();

    /// <summary>Activity: only these sections (identifiers; empty = all).</summary>
    public List<string> ActivitySections { get; set; } = new();

    /// <summary>Users page: the user can refuse that their activity is measured.</summary>
    public bool UserCanSetActivity { get; set; } = true;

    /// <summary>Kinds of events recorded (empty: measure off).</summary>
    public HashSet<string> ActivityKinds() => !TrackActivity ? new HashSet<string>()
        : new[] { (ActivityShown, HomeActivity.Shown), (ActivityOpens, HomeActivity.Open), (ActivityRequests, HomeActivity.Request) }.Where(x => x.Item1).Select(x => x.Item2).ToHashSet(StringComparer.Ordinal);

    /// <summary>Days kept, bounded.</summary>
    public int ActivityKeepDays() => Math.Clamp(ActivityDays, 7, 730);

    /// <summary>Events per account, bounded.</summary>
    public int ActivityMaxPerAccount() => Math.Clamp(ActivityMaxEvents, 1000, 200000);

    /// <summary>
    /// The account (« N » key) is in a list of identifiers of the configuration (with or without dashes); a missing or
    /// malformed list or entry does not count (the configuration may arrive as JSON through the API).
    /// </summary>
    public static bool ListsAccount(IEnumerable<string?>? ids, string userKey)
        => ids is not null && ids.Any(e => Guid.TryParse(e, out var g) && g.ToString("N") == userKey);

    /// <summary>The account is measured: measure on, account neither ignored nor outside the chosen list, and it did not refuse.</summary>
    public bool ActivityFor(string userKey, bool refused)
        => TrackActivity && !ListsAccount(ExcludedUsers, userKey)
           && ((ActivityAccounts?.Count ?? 0) == 0 || ListsAccount(ActivityAccounts, userKey))
           && !(UserCanSetActivity && refused);

    /// <summary>Section measured (empty: all).</summary>
    public bool ActivitySection(string sectionId) => (ActivitySections?.Count ?? 0) == 0 || ActivitySections!.Contains(sectionId, StringComparer.Ordinal);

    /// <summary>Time zone of the viewings (IANA identifier, e.g. Europe/Paris); empty = the server's.</summary>
    public string TimeZone { get; set; } = string.Empty;

    /// <summary>Language of the plugin's interface (configuration page, home screen, notifications); system = Jellyfin's.</summary>
    public UiLanguage Language { get; set; } = UiLanguage.System;

    /// <summary>Calibration method.</summary>
    public CalibrationMethod CalibrationMethod { get; set; } = CalibrationMethod.ChoiceModel;   // fast; Auto also runs the long methods

    /// <summary>Calibration: groups of accounts for cross-validation (2-10); 0 = automatic (√accounts).</summary>
    public int CalibrationFolds { get; set; }

    /// <summary>Calibration: groups for the slider search and the network (2-10); 0 = automatic (√(2 × groups)).</summary>
    public int CalibrationSlowFolds { get; set; }

    /// <summary>Calibration: groups of the nested regularization choice (2-10); 0 = automatic (2).</summary>
    public int CalibrationInnerFolds { get; set; }

    /// <summary>Calibration: choice of the step of the path (automatic = cautious).</summary>
    public CalibrationPrudence CalibrationPrudence { get; set; } = CalibrationPrudence.Auto;

    /// <summary>Calibration: passes of the slider search; 0 = automatic (2).</summary>
    public int CalibrationPasses { get; set; }

    /// <summary>Calibration: refinements per setting of the slider search; 0 = automatic (4).</summary>
    public int CalibrationRefine { get; set; }

    /// <summary>Calibration: minimum gain in cross-validation to recommend (%); 0 = automatic (1 %).</summary>
    public double CalibrationMinGain { get; set; }

    /// <summary>Settings of the calibration itself.</summary>
    public CalibrationOptions BuildCalibrationOptions() => new()
    {
        Folds = CalibrationFolds,
        SlowFolds = CalibrationSlowFolds,
        InnerFolds = CalibrationInnerFolds,
        Prudence = CalibrationPrudence,
        Passes = CalibrationPasses,
        Refine = CalibrationRefine,
        MinGainPercent = CalibrationMinGain,
    };

    /// <summary>
    /// Also offer what the account already marked without playing it: rated, favorite, on the watchlist, requested. No by
    /// default: a rating or a favorite is a title watched; a watchlist is already a list.
    /// </summary>
    public bool ProposeMarked { get; set; }

    /// <summary>Size of the list computed per user.</summary>
    public int ListSize { get; set; } = 200;

    /// <summary>Delay before computing an account again after a play (seconds).</summary>
    public int DebounceSeconds { get; set; } = 120;

    /// <summary>Minimum gap between two computations of the same account, in minutes (0 = none).</summary>
    public int UserMinIntervalMinutes { get; set; } = 15;

    /// <summary>Engine settings.</summary>
    public EngineSettings Engine { get; set; } = new();

    /// <summary>
    /// New items of what the account follows placed in front (0 = never): new episodes or a new season of a series it
    /// caught up with, next part of a saga. Never a title it requested itself.
    /// </summary>
    public int NewEpisodesPinned { get; set; } = 3;

    /// <summary>For this many days after the new item arrived.</summary>
    public int NewEpisodesMaxDays { get; set; } = 45;

    /// <summary>
    /// Title requested by the account (Seerr) that just arrived in the library: in front of « For you » (and of the
    /// suggestions read by the banners) for this many days, then ranked like any title (0 = never).
    /// </summary>
    public int RequestArrivedDays { get; set; } = 3;

    /// <summary>Arrived request in front of the home screen, in the ranking sections that carry the pinned titles (« For you »).</summary>
    public bool HomeArrivedFirst { get; set; } = true;

    /// <summary>Read Jellyfin Enhanced's hidden items (« not interested ») and rated reviews.</summary>
    public bool UseJellyfinEnhanced { get; set; } = true;

    /// <summary>Read the number of TMDb votes in Seerr's detail pages (trust in the ratings).</summary>
    public bool UseSeerrVotes { get; set; } = true;

    /// <summary>Read the Seerr watchlists (intention, weaker than a request).</summary>
    public bool UseSeerrWatchlist { get; set; } = true;

    /// <summary>
    /// TMDb recommendations of liked titles (through Seerr, cached) to rank the library titles too: « TMDb agreement »
    /// (Engine tab).
    /// </summary>
    public bool UseTmdbLibrarySignal { get; set; } = true;

    /// <summary>Liked titles per account whose TMDb recommendations are read for the library.</summary>
    public int TmdbLibraryAnchors { get; set; } = 30;

    /// <summary>
    /// Filters common to every section and every use (genres never offered, minimum rating and year). Before 1.5.0, also
    /// the composition of the top of the list: it moved to the ranking sections (<see cref="MigrateSections"/>).
    /// </summary>
    public ListOptions Lists { get; set; } = new();

    /// <summary>Accounts ignored by Reco+ (identifiers): Jellyfin answers them normally and their history does not count for the household.</summary>
    public List<string> ExcludedUsers { get; set; } = new();

    /// <summary>Previous settings (going back after an applied calibration).</summary>
    public EngineSettings? PreviousEngine { get; set; }

    /// <summary>Path of the Playback Reporting database (empty = automatic detection).</summary>
    public string PlaybackReportingDbPath { get; set; } = string.Empty;

    // ---- Seerr

    /// <summary>Use Seerr (requests = signal, requested titles that arrived in front).</summary>
    public bool SeerrEnabled { get; set; }

    /// <summary>Internal URL of Seerr, as seen from the Jellyfin server.</summary>
    public string SeerrUrl { get; set; } = string.Empty;

    /// <summary>Public URL of Seerr for links (empty = internal URL).</summary>
    public string SeerrPublicUrl { get; set; } = string.Empty;

    /// <summary>Language of the TMDb metadata (must match the library's); empty = that of Jellyfin's metadata.</summary>
    public string SeerrLanguage { get; set; } = string.Empty;

    /// <summary>Effective TMDb language: the setting, otherwise the server's preferred metadata language, otherwise English.</summary>
    public string TmdbLanguage() => !string.IsNullOrWhiteSpace(SeerrLanguage) ? SeerrLanguage.Trim() : I18n.Metadata().Language ?? "en";

    /// <summary>Reco+ calls to Seerr per second, at most (2 in progress at most): leaves Seerr room to answer users.</summary>
    public int SeerrRate { get; set; } = 8;

    /// <summary>Reference country of ratings (parental control of titles outside the library); empty = that of Jellyfin's metadata.</summary>
    public string RatingCountry { get; set; } = string.Empty;

    /// <summary>Effective country of ratings: the setting, otherwise the server's metadata country, otherwise the United States.</summary>
    public string ClassificationCountry() => (!string.IsNullOrWhiteSpace(RatingCountry) ? RatingCountry : I18n.Metadata().Country ?? "US").Trim().ToUpperInvariant();

    /// <summary>
    /// Countries of the accounts: empty = detected for each account (<see cref="Regions"/>), unless it chose its own on its
    /// Reco+ page; « FR » or « FR,BE,CH » = these countries for all; « * » = international (no country favored, worldwide
    /// release dates).
    /// </summary>
    public string Region { get; set; } = string.Empty;

    /// <summary>An account's country when nothing allows detecting it; empty = the country of Jellyfin's metadata (otherwise the United States).</summary>
    public string RegionFallback { get; set; } = string.Empty;

    /// <summary>Country detection: weight of the browser's time zone (0 = ignored).</summary>
    public double RegionTimeZoneWeight { get; set; } = RegionWeights.Default.TimeZone;

    /// <summary>Country detection: weight of the browser's language (with a country; without: half).</summary>
    public double RegionBrowserWeight { get; set; } = RegionWeights.Default.Browser;

    /// <summary>Country detection: weight of the language of the account's Jellyfin interface (with a country; without: half).</summary>
    public double RegionInterfaceWeight { get; set; } = RegionWeights.Default.Interface;

    /// <summary>Country detection: weight of the preferred subtitle language.</summary>
    public double RegionSubtitlesWeight { get; set; } = RegionWeights.Default.Subtitles;

    /// <summary>Country detection: weight of the preferred audio language.</summary>
    public double RegionAudioWeight { get; set; } = RegionWeights.Default.Audio;

    /// <summary>Country detection: weight of the server's settings (country, language, time zone).</summary>
    public double RegionServerWeight { get; set; } = RegionWeights.Default.Server;

    /// <summary>Country detection: cap, per country, of the clues drawn from a language.</summary>
    public double RegionLanguageCap { get; set; } = RegionWeights.Default.LanguageCap;

    /// <summary>Weights of the country detection, bounded.</summary>
    public RegionWeights RegionWeightsOf() => new RegionWeights(RegionTimeZoneWeight, RegionBrowserWeight, RegionInterfaceWeight, RegionSubtitlesWeight,
        RegionAudioWeight, RegionServerWeight, RegionLanguageCap).Sanitized();

    // ---- each user's page (Plugin Pages)

    /// <summary>« Reco+ » page in each user's menu (Plugin Pages installed): their own settings.</summary>
    public bool UserPageEnabled { get; set; } = true;

    /// <summary>Users page: the user can choose their country.</summary>
    public bool UserCanSetRegion { get; set; } = true;

    /// <summary>Users page: the user can turn off titles outside the library for themselves.</summary>
    public bool UserCanSetExtended { get; set; } = true;

    // ---- extended mode

    /// <summary>Extended mode: also recommends titles missing from the library (Seerr catalogue).</summary>
    public bool ExtendedEnabled { get; set; }

    /// <summary>Number of titles outside the library offered.</summary>
    public int ExtendedCount { get; set; } = 40;

    /// <summary>
    /// Boldness of discoveries (0 cautious, 50 balanced, 100 adventurous): position of the page's slider, which sets in one
    /// move the exploration's minimum TMDb votes and rating, the genres explored for hidden gems and the chance of the day
    /// (those settings stay the only ones the computation reads; 50 = their default values).
    /// </summary>
    public int ExtendedBoldness { get; set; } = 50;

    /// <summary>Liked titles used as starting points in the catalogue.</summary>
    public int ExtendedAnchors { get; set; } = 30;

    /// <summary>Pages of TMDb recommendations and similar titles read per liked title (about 20 titles per page).</summary>
    public int ExtendedPages { get; set; } = 2;

    /// <summary>Candidates detailed per account (Seerr calls, cached).</summary>
    public int ExtendedDetails { get; set; } = 200;

    // exploration: sources of candidates other than the liked titles' recommendations

    /// <summary>Source: TMDb's best rated, all genres (a list common to every account).</summary>
    public bool ExtendedTopRated { get; set; } = true;

    /// <summary>« Les mieux notés » : nombre minimal de votes TMDb.</summary>
    public int ExtendedTopRatedMinVotes { get; set; } = 1000;

    /// <summary>« Best rated »: pages read per kind (films, series), the first and the others drawn by the chance of the day.</summary>
    public int ExtendedTopRatedPages { get; set; } = 2;

    /// <summary>Source: the best rated of the account's favorite genres.</summary>
    public bool ExtendedByGenre { get; set; } = true;

    /// <summary>Favorite genres explored.</summary>
    public int ExtendedGenres { get; set; } = 5;

    /// <summary>Source: the best rated of the themes (TMDb keywords) recurring in the liked titles.</summary>
    public bool ExtendedByKeyword { get; set; } = true;

    /// <summary>Themes explored (present in at least 2 liked titles).</summary>
    public int ExtendedKeywords { get; set; } = 10;

    /// <summary>Source: missing parts of the sagas with a liked title.</summary>
    public bool ExtendedSagas { get; set; } = true;

    /// <summary>Source: titles of the directors, creators and writers recurring in the liked titles.</summary>
    public bool ExtendedByPeople { get; set; } = true;

    /// <summary>Authors: present in at least this many liked titles.</summary>
    public int ExtendedPeopleMinTitles { get; set; } = 2;

    /// <summary>Authors explored.</summary>
    public int ExtendedPeople { get; set; } = 10;

    /// <summary>Source: the best rated of the studios (films) and networks (series) recurring in the liked titles.</summary>
    public bool ExtendedByStudio { get; set; } = true;

    /// <summary>Studios: present in at least this many liked titles.</summary>
    public int ExtendedStudioMinTitles { get; set; } = 3;

    /// <summary>Studios explored.</summary>
    public int ExtendedStudios { get; set; } = 5;

    /// <summary>Source: the best rated in the original languages that weigh in the liked titles.</summary>
    public bool ExtendedByLanguage { get; set; } = true;

    /// <summary>Languages: minimum share (in %) of the liked titles.</summary>
    public int ExtendedLanguageMinShare { get; set; } = 15;

    /// <summary>Source: crossings of the strongest leads (genre × theme, genre × original language).</summary>
    public bool ExtendedCrossings { get; set; } = true;

    /// <summary>Crossings explored (per kind: films, series).</summary>
    public int ExtendedCrossingsMax { get; set; } = 6;

    /// <summary>Source: hidden gems, very well rated but little known titles (few votes), in the favorite genres.</summary>
    public bool ExtendedGems { get; set; } = true;

    /// <summary>Hidden gems: minimum TMDb rating (higher: few votes, a less sure rating).</summary>
    public double ExtendedGemMinRating { get; set; } = 7.8;

    /// <summary>Titles outside the library, every source: minimum TMDb votes (and titles not released yet set aside).</summary>
    public int ExtendedMinVotesAll { get; set; } = 50;

    /// <summary>Titles outside the library: minimum length of a film in minutes (short films set aside; 0 = none).</summary>
    public int ExtendedMinRuntime { get; set; } = 40;

    /// <summary>Hidden gems: minimum TMDb votes (below, the rating means nothing).</summary>
    public int ExtendedGemMinVotes { get; set; } = 50;

    /// <summary>Hidden gems: maximum TMDb votes (above, the title is already known).</summary>
    public int ExtendedGemMaxVotes { get; set; } = 500;

    /// <summary>Hidden gems: favorite genres explored (on top of a search across all genres).</summary>
    public int ExtendedGemGenres { get; set; } = 3;

    /// <summary>Exploration: minimum TMDb rating (genres, themes, studios, languages, best rated).</summary>
    public double ExtendedMinRating { get; set; } = 7.5;

    /// <summary>Exploration: minimum number of TMDb votes (genres, themes, studios, languages).</summary>
    public int ExtendedMinVotes { get; set; } = 500;

    /// <summary>Exploration: pages read per search (the first, then pages drawn by the chance of the day).</summary>
    public int ExtendedDiscoverPages { get; set; } = 2;

    /// <summary>Exploration: depth of the draw (pages 2 to N), hence how far below the top of the ranking it looks.</summary>
    public int ExtendedDiscoverDepth { get; set; } = 10;

    /// <summary>
    /// Noise of the day on the ranking of titles outside the library (0 = none, 1 = strong): titles of close value change
    /// places from one day to the next.
    /// </summary>
    public double ExtendedNoise { get; set; } = 0.3;

    /// <summary>
    /// Full computation: Seerr exploration is redone only for the accounts active in the last this many days (0 = all);
    /// the others keep their titles outside the library until their next activity.
    /// </summary>
    public int ExtendedActiveDays { get; set; } = 30;

    /// <summary>
    /// Old « On the home screen » switch (before 1.0.21), read once for the migration: off, every row goes to library only.
    /// Replaced by each row's content.
    /// </summary>
    public bool? ExtendedHomeRow { get; set; }

    /// <summary>Does not write the old switch once migrated.</summary>
    public bool ShouldSerializeExtendedHomeRow() => ExtendedHomeRow.HasValue;

    /// <summary>
    /// Without Home Screen Sections: a separate row of titles outside the library on Jellyfin's home screen (titles found
    /// from the tastes, the main section's size; neither the other sections nor their settings). Off on a new installation
    /// (the maintainer's request: HSS is the real form of the home screen, the page warns without it); an installation from
    /// before 1.7.0 keeps it (null in its XML: <see cref="MigrateStandaloneRow"/>).
    /// </summary>
    public bool? StandaloneRow { get; set; }

    /// <summary>The separate row is on.</summary>
    public bool StandaloneRowOn => StandaloneRow == true;

    /// <summary>
    /// Value of the separate row for a configuration that does not have it yet (before 1.7.0 or a new installation): on for
    /// an update (the home screen does not change), off for a new installation.
    /// </summary>
    /// <param name="fresh">New installation (no stored configuration).</param>
    /// <returns>The configuration changed.</returns>
    public bool MigrateStandaloneRow(bool fresh)
    {
        if (StandaloneRow.HasValue)
        {
            return false;
        }

        StandaloneRow = !fresh;
        return true;
    }

    /// <summary>Title of the extended mode's separate row (without Home Screen Sections).</summary>
    public string ExtendedTitle { get; set; } = string.Empty;

    /// <summary>« Request » button (the request is made on behalf of the user, with their Seerr rights and quotas).</summary>
    public bool ExtendedRequestButton { get; set; } = true;

    /// <summary>
    /// Threads of the parallel computations (accounts computed at the same time, calibration); 0 = automatic (half the
    /// cores), at most the number of cores.
    /// </summary>
    public int Threads { get; set; }

    // ---- notifications

    /// <summary>Webhook type (URL and token are secrets, stored apart: an ntfy topic is a secret).</summary>
    public WebhookKind Webhook { get; set; } = WebhookKind.None;
}
