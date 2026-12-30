using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Configuration;

/// <summary>
/// The home sections: the stored list (<see cref="HomeSections"/>), read as the single source of truth
/// (<see cref="Sections"/>, <see cref="Section"/>), repaired, and the changes of the default sections over versions.
/// </summary>
public sealed partial class PluginConfiguration
{
    /// <summary>Changes of the default sections after 1.5.0 already applied (migration, each once; 0 = none).</summary>
    public int PresetsVersion { get; set; }

    /// <summary>
    /// Changes of the default sections, each applied once (<see cref="PresetsVersion"/>): 1.7.0 adds « Best rated of all
    /// time » (<see cref="AddBest"/>), 1.8.0 gives a new installation one « Because you liked … » section of three rows
    /// (<see cref="FoldBecause"/>). An update keeps the home screen as it was.
    /// </summary>
    /// <param name="fresh">New installation (no stored configuration).</param>
    /// <returns>The configuration changed.</returns>
    public bool AddNewPresets(bool fresh)
    {
        bool migrated = MigrateSections();   // rows from before 1.5.0 converted first (otherwise they would replace the change)
        if (PresetsVersion >= 2)
        {
            return migrated;
        }

        if (PresetsVersion < 1)
        {
            AddBest(fresh);
        }

        if (fresh)
        {
            FoldBecause();
        }

        PresetsVersion = 2;
        return true;
    }

    // « Best rated of all time » added once, after « Most popular of all time » (otherwise at the end), on for a new
    // installation, off otherwise (the administrator turns it on, and it then enters Home Screen Sections as a new
    // section); deleted afterwards, it does not come back
    private void AddBest(bool fresh)
    {
        if (HomeSections.Any(s => s.Id == HomeRows.Meilleurs))
        {
            return;
        }

        var best = HomeSection.Preset(HomeRows.Meilleurs);
        best.Enabled = fresh;
        int after = HomeSections.FindIndex(s => s.Id == HomeRows.Populaires);
        HomeSections.Insert(after >= 0 ? after + 1 : HomeSections.Count, best);
        if (!fresh)
        {
            SectionsOffered.Remove(HomeRows.Meilleurs);
        }
    }

    // a new installation: the three default « Because you liked … » sections become the first one with three rows (its
    // copies take the place of the two others, offered to Home Screen Sections like them)
    private void FoldBecause()
    {
        var first = HomeSections.FirstOrDefault(s => s.Id == HomeRows.ParceQue + 1);
        var others = HomeSections.Where(s => s.Id == HomeRows.ParceQue + 2 || s.Id == HomeRows.ParceQue + 3).ToList();
        if (first is null || others.Count == 0)
        {
            return;
        }

        HomeSections.RemoveAll(others.Contains);
        first.AnchorRows = others.Count + 1;
        if (SectionsOffered.RemoveAll(id => others.Any(o => o.Id == id)) > 0)
        {
            SectionsOffered.AddRange(Enumerable.Range(2, others.Count).Select(k => HomeSection.CopyId(first.Id, k)));
        }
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

    /// <summary>
    /// Valid sections (bounded), without a duplicate identifier, in priority order, converted first if needed; an anchored
    /// section of several rows gives its copies right after it (<see cref="HomeSection.Expanded"/>).
    /// </summary>
    public List<HomeSection> Sections()
    {
        MigrateSections();
        return ValidSections(HomeSections).SelectMany(x => x.Sanitized().Expanded()).ToList();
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
        if (migrated)
        {
            // sections just made from the old settings: the later corrections of their thresholds have not seen them, even when
            // the number says so (a return to a version before 1.5.0 keeps the number, not the sections)
            ListThresholdsVersion = Math.Min(ListThresholdsVersion, 1);
        }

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
    public int RowSizeOf(string row) => Section(row)?.RowSize(RowSize) ?? HomeSection.BoundRowSize(RowSize);

    /// <summary>Active row: its section exists and is not off.</summary>
    public bool RowOn(string row) => Section(row) is { Enabled: true };

    /// <summary>Kinds of titles chosen for a section (unknown: films and series).</summary>
    public KindFilter KindOf(string baseRow) => Section(baseRow)?.Kind ?? KindFilter.Both;

    /// <summary>Content of a row: library, outside the library or mix (unknown section: library).</summary>
    public RowSource SourceOf(string row) => Section(row)?.Content ?? RowSource.Local;

    /// <summary>
    /// Composition of the top of the account's presented list (<c>UserRecs.Ranked</c>): that of the first active section, in
    /// priority order, the composition concerns (<see cref="HomeSection.ComposesTop"/>: « For you » by default), otherwise
    /// of the first it concerns, otherwise none. It also orders the titles of the sections that follow the ranking without
    /// one of their own (new titles, sections sorted by taste); a ranking section of another composition has its own
    /// presented list.
    /// </summary>
    /// <param name="sections">Bounded sections already read for a computation (null: those of the configuration).</param>
    public ListOptions MainTop(IReadOnlyList<HomeSection>? sections = null)
        => PresentingSection(sections)?.Top(RowSize) ?? new ListOptions().Sanitized(RowSize);

    // the section composing the presented list (see MainTop); null without a section the composition concerns
    private HomeSection? PresentingSection(IReadOnlyList<HomeSection>? sections)
    {
        var all = (sections ?? Sections()).Where(x => x.ComposesTop).ToList();
        return all.FirstOrDefault(x => x.Enabled) ?? all.FirstOrDefault();
    }

    /// <summary>
    /// The engine's settings for a computation or a calibration: those of the page, bounded, with the saga rule of the
    /// section composing the presented list (the ranking, the followed new items, the titles outside the library and the
    /// calibration follow it; each section applies its own in its row).
    /// </summary>
    public EngineSettings ComputationEngine() => Engine.Sanitized().WithSaga(PresentingSection(null)?.Saga ?? true);

    /// <summary>
    /// The section composing the presented list offers the titles the account marked (<see cref="HomeSection.ProposeMarked"/>):
    /// the presented list includes them, and so do the titles outside the library (Seerr, exploration), which have a single
    /// ranking.
    /// </summary>
    /// <param name="sections">Bounded sections already read for a computation (null: those of the configuration).</param>
    public bool PresentedOffersMarked(IReadOnlyList<HomeSection>? sections = null) => PresentingSection(sections)?.ProposeMarked ?? false;

    /// <summary>Marker of the settings moved into each section, each move applied once (<see cref="MigrateSectionRules"/>).</summary>
    public int SectionRulesVersion { get; set; }

    /// <summary>
    /// 1.8.0: common settings that become each section's, every section taking the value from before (the home screen
    /// stays the same): 1, the saga rule (the common one goes back to its default, no longer read: see
    /// <see cref="ComputationEngine"/>); 2, « also offer a title watched a very long time ago » and its years; 3, « also
    /// offer what the account already marked » (no longer written). A new installation only gets the marker. Each step once.
    /// </summary>
    public bool MigrateSectionRules()
    {
        if (SectionRulesVersion >= 3)
        {
            return false;
        }

        Engine ??= new EngineSettings();
        foreach (var s in HomeSections ?? new List<HomeSection>())
        {
            if (SectionRulesVersion < 1)
            {
                s.Saga = Engine.Saga;
            }

            if (SectionRulesVersion < 2)
            {
                s.LongAgoWatched = ListsLongAgoWatched ?? false;
                s.LongAgoYears = Math.Clamp(ListsLongAgoYears ?? 3, 1, 50);
            }

            s.ProposeMarked = ProposeMarked ?? false;
        }

        if (SectionRulesVersion < 1)
        {
            Engine.Saga = true;
        }

        (ListsLongAgoWatched, ListsLongAgoYears, ProposeMarked) = (null, null, null);
        SectionRulesVersion = 3;
        return true;
    }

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
}
