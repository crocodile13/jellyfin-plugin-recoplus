using System;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Configuration;

// Settings written by an older version, brought up to date: at each start, and when a page left open since before an update
// saves them.
public partial class PluginConfiguration
{
    /// <summary>
    /// The settings file could not be read (set aside) and the default settings took its place; until the administrator saves
    /// settings, nothing is erased on their account (rows of the home screens, old activity).
    /// </summary>
    public bool SettingsLost { get; set; }

    /// <summary>Written only while it is true.</summary>
    public bool ShouldSerializeSettingsLost() => SettingsLost;

    /// <summary>
    /// Old settings: « On the home screen » off (before 1.0.21) = no row with titles outside the library; row titles left
    /// at the French default values (before 1.0.25) = default titles, which follow the language; rows from before 1.5.0 =
    /// sections (<see cref="MigrateSections"/>).
    /// </summary>
    /// <param name="fresh">New installation: no settings file yet.</param>
    /// <returns>Something changed.</returns>
    internal bool Upgrade(bool fresh)
    {
        bool changed = StoredSettings.RepairNumbers(this);
        if (ExtendedHomeRow is bool home)
        {
            if (!home)
            {
                SourcePourToi = SourceNouveautes = SourceParceQue = SourceFilms = RowSource.Local;
            }

            ExtendedHomeRow = null;
            changed = true;
        }

        // 1.4.0: the old « Suggestions » and « Movie recommendations » switches become the choice of a section
        changed |= MigrateFeeds();

        // 1.2.1: thresholds of the lists of the moment left at the old default values
        changed |= MigrateOldListThresholds();

        // 1.5.0: home rows become sections (once, after the migrations of the old settings they take over); valid and unique
        // identifiers, next number never reused
        changed |= RepairSections();

        // 1.5.1: Trending and Upcoming thresholds left at the old default values: the new ones
        changed |= MigrateListThresholds();

        // 1.7.0: new default sections (on for a new installation, off otherwise)
        changed |= AddNewPresets(fresh);

        // 1.8.0: the saga rule becomes each section's (after the sections above exist: each one takes the value from before)
        changed |= MigrateSectionRules();

        // 1.7.0: separate row without Home Screen Sections, off on a new installation, kept otherwise
        changed |= MigrateStandaloneRow(fresh);

        // top of the list left equal to the row size (before 1.0.40): automatic, it now follows it
        if (Lists is { } lists && lists.Window == RowSize)
        {
            lists.Window = 0;
            changed = true;
        }

        // the French default title stored by an older version (French was the source language): no title, it follows the language
        if ((ExtendedTitle ?? string.Empty).Trim() == Texts.T(Integration.HomeScreenSectionsIntegration.DefaultExtended, "fr"))
        {
            ExtendedTitle = string.Empty;
            changed = true;
        }

        return changed;
    }
}
