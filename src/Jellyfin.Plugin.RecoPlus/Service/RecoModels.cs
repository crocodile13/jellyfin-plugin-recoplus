using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Data;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Service;

/// <summary>A « Because you liked X » category (for /Movies/Recommendations).</summary>
public sealed class AnchorCategory
{
    /// <summary>Starting title (library, « N »).</summary>
    public string AnchorId { get; set; } = string.Empty;

    /// <summary>Name of the starting title.</summary>
    public string AnchorName { get; set; } = string.Empty;

    /// <summary>Watched recently (otherwise: liked).</summary>
    public bool Recent { get; set; }

    /// <summary>Recommended movies, from the closest to the least close.</summary>
    public List<string> Items { get; set; } = new();
}

/// <summary>Title outside the library offered by the extended mode.</summary>
public sealed class ExternalRec
{
    private string? _poster;
    private string? _backdrop;

    // Seerr gives the path, and what was read before is kept in files: checked here, where every title served passes.
    // A TMDb image is one name at the root (« /abc.jpg »), the same rule as the home script's
    private static string? TmdbImage(string? path)
        => path is { Length: > 1 and <= 100 } && path[0] == '/' && path.Skip(1).All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') ? path : null;

    public string MediaType { get; set; } = "movie";

    public int TmdbId { get; set; }

    public string Name { get; set; } = string.Empty;

    public int? Year { get; set; }

    /// <summary>TMDb poster (null: none, or not the name of a TMDb image).</summary>
    public string? PosterPath { get => _poster; set => _poster = TmdbImage(value); }

    /// <summary>TMDb backdrop image (landscape cards in the Home Screen Sections rows).</summary>
    public string? BackdropPath { get => _backdrop; set => _backdrop = TmdbImage(value); }

    public double Vote { get; set; }

    /// <summary>Liked title that brought this one (« because you liked … »).</summary>
    public string Because { get; set; } = string.Empty;

    /// <summary>
    /// Why this title is offered (« Because you liked … », « By Hayao Miyazaki », « Well rated in animation »…), packed
    /// (<see cref="Texts.Pack"/>): see <see cref="In"/>.
    /// </summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>Copy to send to a client: the reason rendered in its language.</summary>
    public ExternalRec In(string lang)
    {
        var c = (ExternalRec)MemberwiseClone();
        c.Reason = Texts.Render(Reason, lang);
        return c;
    }

    /// <summary>
    /// Separate home row without Home Screen Sections (« To discover for you »): the titles found from the account's
    /// tastes, in their order, without those of the lists of the moment (which have no row without HSS), at most <paramref name="size"/>.
    /// </summary>
    public static List<ExternalRec> HomeRow(IEnumerable<ExternalRec> all, int size)
        => all.Where(e => e.Source != ListSource).Take(Math.Max(0, size)).ToList();

    /// <summary>Independent copy (its row and place change from one computation to the next).</summary>
    public ExternalRec Copy() => (ExternalRec)MemberwiseClone();

    /// <summary>Source of a title from a list of the moment (Trending, Popular…), not from the exploration of tastes.</summary>
    public const string ListSource = "list";

    /// <summary>Exploration source that brought it (related, saga, people, keyword, genre, cross, gems, studio, language, top), or <see cref="ListSource"/>.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Home row where it is placed (row identifier, e.g. « PourToi », « Films »); empty = none.</summary>
    public string Row { get; set; } = string.Empty;

    /// <summary>
    /// Number of library titles before it in its row (not counting the requests on top of « For you »);
    /// -1 = not placed.
    /// </summary>
    public int After { get; set; } = -1;
}

/// <summary>An account's lists for a time slot (time of day).</summary>
public sealed class SlotRecs
{
    public List<string> Ranked { get; set; } = new();

    public Dictionary<string, double> Taste { get; set; } = new(StringComparer.Ordinal);

    public Dictionary<string, List<string>> Rows { get; set; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> RowAnchors { get; set; } = new(StringComparer.Ordinal);

    /// <summary>« Because … » rows: identifier of the liked title of each.</summary>
    public Dictionary<string, string> RowAnchorIds { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Composition of the rows with titles outside the library (see <see cref="UserRecs.Layouts"/>).</summary>
    public Dictionary<string, List<string>> Layouts { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Sections read by the uses (see <see cref="UserRecs.Feeds"/>).</summary>
    public Dictionary<string, List<string>> Feeds { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>Precomputed result for an account.</summary>
public sealed class UserRecs
{
    public DateTime ComputedAt { get; set; }

    /// <summary>On top: arrived requests, what is new in what the account follows (new episodes, next instalment).</summary>
    public List<string> Pinned { get; set; } = new();

    /// <summary>
    /// Among <see cref="Pinned"/>, the account's requests that just arrived: the only ones to stay on top of a use that
    /// reads a section other than « For you » (the other pins, new episodes and next instalment, belong to
    /// « For you »). Missing from a cache from before 1.4.0: empty.
    /// </summary>
    public List<string> PinnedArrived { get; set; } = new();

    /// <summary>Ranked list (movies and series, library), without the pins.</summary>
    public List<string> Ranked { get; set; } = new();

    /// <summary>Categories for /Movies/Recommendations.</summary>
    public List<AnchorCategory> MovieCategories { get; set; } = new();

    /// <summary>One category per anchored section (liked title, its movies), computed only if this use reads it.</summary>
    public List<AnchorCategory> AnchoredCategories { get; set; } = new();

    /// <summary>Extended mode.</summary>
    public List<ExternalRec> Extended { get; set; } = new();

    /// <summary>Date of this account's last Seerr exploration (null: never, or before 1.0.36).</summary>
    public DateTime? ExtendedAt { get; set; }

    /// <summary>Summary of the last exploration, per source (configuration preview).</summary>
    public Dictionary<string, SourceStat> Sources { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Linked Jellyseerr account (0 = none: no Request button).</summary>
    public int SeerrUserId { get; set; }

    /// <summary>Address of the Seerr that number comes from (null: before 1.9.0): on another server, it is someone else's.</summary>
    public string? SeerrServer { get; set; }

    /// <summary>The linked account on this server, 0 if it was not read from it.</summary>
    public int SeerrUserOf(string? server) => SeerrServer is null || SecretStore.SameUrl(SeerrServer, server) ? SeerrUserId : 0;

    /// <summary>Additional home rows (identifier → titles), without duplicates between them or with « For you ».</summary>
    public Dictionary<string, List<string>> Rows { get; set; } = new(StringComparer.Ordinal);

    /// <summary>« Because … » rows: liked title of each.</summary>
    public Dictionary<string, string> RowAnchors { get; set; } = new(StringComparer.Ordinal);

    /// <summary>« Because … » rows: identifier of the liked title of each.</summary>
    public Dictionary<string, string> RowAnchorIds { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Why each library title of the rows is offered (packed: <see cref="Texts.Pack"/>), shown discreetly on the title's
    /// page when reached from a Reco+ row (<see cref="Reasons"/>).
    /// </summary>
    public Dictionary<string, string> Reasons { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The account's taste for each title of the list (personalisation of « More like this »).</summary>
    public Dictionary<string, double> Taste { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Home rows with titles outside the library (row identifier → cards in order): « » = the next library card as
    /// Home Screen Sections shows it, « movie:123 » / « tv:123 » = a title outside the library. Row missing = library
    /// only.
    /// </summary>
    public Dictionary<string, List<string>> Layouts { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Sections read by the uses (suggestions, movie recommendations), computed alone: base row identifier → library
    /// titles. « For you » is not there (it is <see cref="Ranked"/>).
    /// </summary>
    public Dictionary<string, List<string>> Feeds { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Time of day: lists per time slot (0 night, 1 morning, 2 afternoon, 3 evening), empty otherwise.</summary>
    public Dictionary<int, SlotRecs> Slots { get; set; } = new();

    /// <summary>Copy serving the lists of a time slot (the rest is shared, nothing is modified).</summary>
    public UserRecs WithSlot(SlotRecs v)
    {
        var c = (UserRecs)MemberwiseClone();
        c.Ranked = v.Ranked;
        c.Taste = v.Taste;
        c.Rows = v.Rows;
        c.RowAnchors = v.RowAnchors;
        c.RowAnchorIds = v.RowAnchorIds;
        c.Layouts = v.Layouts.Count > 0 ? v.Layouts : Layouts;
        c.Feeds = v.Feeds;
        return c;
    }
}

/// <summary>The whole persistent cache.</summary>
public sealed class RecsFile
{
    public int Format { get; set; } = 1;

    public string PluginVersion { get; set; } = string.Empty;

    public Dictionary<string, UserRecs> Users { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>What a use reads (preview): « Suggestions » or « MovieRecs », its section, its displayed title, its first titles.</summary>
public sealed record PreviewFeed(string Usage, string Section, string Title, List<string> Titles);
