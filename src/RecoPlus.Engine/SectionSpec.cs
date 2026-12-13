using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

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

    /// <summary>Titles of this section's row: its own size, otherwise the shared one, bounded (as <see cref="HomeSection.RowSize"/>).</summary>
    public int RowSize(int shared) => HomeSection.BoundRowSize(Size > 0 ? Size : shared);

    /// <summary>Minimum titles, otherwise an empty row (anchored: the next liked title).</summary>
    public int MinTitles { get; init; }

    /// <summary>Repeats: share of its best titles where a title already shown may come back (0 = never).</summary>
    public double RepeatShare { get; init; }

    /// <summary>Built around a title the account liked.</summary>
    public bool Anchored { get; init; }

    /// <summary>Anchored section: share of likeness to the liked title in the order.</summary>
    public double SimilarityShare { get; init; } = 0.7;

    /// <summary>
    /// Titles watched a very long time ago its list of the moment may show although they are no longer candidates
    /// (<see cref="HomeSection.LongAgoWatched"/>); empty = none.
    /// </summary>
    public IReadOnlySet<string> Revivable { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// Candidates it never shows: those the account already marked, when it does not offer them
    /// (<see cref="HomeSection.ProposeMarked"/>) while another section does; empty = none.
    /// </summary>
    public IReadOnlySet<string> Excluded { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Other versions of titles the account watched: candidate → the version watched (<see cref="OtherVersions.Of"/>); empty = none.</summary>
    public IReadOnlyDictionary<string, string> OtherVersions { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>How far such a version is pushed back in the row (<see cref="HomeSection.OtherVersionPercent"/>): 0 not at all, 1 set aside.</summary>
    public double OtherVersionShare { get; init; }

    /// <summary>Unless it is better rated or more popular than the version watched (<see cref="HomeSection.OtherVersionUnlessBetter"/>).</summary>
    public bool OtherVersionUnlessBetter { get; init; } = true;

    /// <summary>Saga rule in the section (<see cref="HomeSection.Saga"/>).</summary>
    public bool Saga { get; init; } = true;

    /// <summary>Seed of the chance of the day (account and day).</summary>
    public string Seed { get; init; } = string.Empty;

    /// <summary>
    /// Section following the ranking with a composition of the top of the list or a saga rule of its own: its presented list
    /// (pinned titles first); null = the account's, received by <see cref="HomeRows.Allocate"/>.
    /// </summary>
    public IReadOnlyList<string>? Presented { get; init; }

    /// <summary>Same case: its order of the library titles (its presented list then the rest by score); null = the account's.</summary>
    public IReadOnlyList<string>? Ordered { get; init; }

    /// <summary>Its presented list composes the top of the list otherwise than the account's: kept as composed, without the section's diversity.</summary>
    public bool OwnTop { get; init; }
}
