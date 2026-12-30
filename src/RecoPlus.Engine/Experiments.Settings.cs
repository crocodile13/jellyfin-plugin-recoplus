using System;

namespace RecoPlus.Engine;

/// <summary>What an experiment may vary, and a section under a variant.</summary>
public static partial class Experiments
{
    /// <summary>
    /// The settings an experiment may vary: a closed list of a section's settings, each kept within the section's own
    /// bounds; its filters, its content and everything else never vary (stored values: never renumber).
    /// </summary>
    public enum Setting
    {
        /// <summary>Share of taste against the list's order (<see cref="HomeSection.TasteShare"/>).</summary>
        TasteShare,

        /// <summary>Daily renewal (<see cref="HomeSection.Rotation"/>).</summary>
        Rotation,

        /// <summary>Strength of the section's diversity, in percent (<see cref="HomeSection.DiversityPercent"/>).</summary>
        DiversityPercent,

        /// <summary>One title outside the library every … cards (<see cref="HomeSection.MixEvery"/>).</summary>
        MixEvery,

        /// <summary>Places kept for discoveries (<see cref="HomeSection.DiscoverySlots"/>).</summary>
        DiscoverySlots,
    }

    /// <summary>
    /// The section with <paramref name="setting"/> at <paramref name="value"/>, brought within its bounds: a copy, the
    /// section the accounts share is never touched.
    /// </summary>
    public static HomeSection Apply(HomeSection section, Setting setting, double value)
    {
        var s = section.Sanitized();
        Put(s, setting, value);
        return s.Sanitized();
    }

    /// <summary>
    /// The setting changes something in this section: otherwise every variant would show the same titles and the test
    /// could only conclude by chance. The same conditions as the greying of the section's card (<c>sfWhy</c>).
    /// </summary>
    /// <param name="section">The section.</param>
    /// <param name="setting">The setting.</param>
    /// <param name="engine">Common settings (diversity).</param>
    /// <param name="extended">Titles outside the library offered.</param>
    /// <param name="ownTop">The section composes the top of its list otherwise than the main section: kept without diversity.</param>
    public static bool Matters(HomeSection section, Setting setting, EngineSettings engine, bool extended, bool ownTop = false)
    {
        bool byTaste = !section.Anchored && section.OrderBy == SectionOrderBy.Taste, mixed = extended && section.Content == RowSource.Mix;
        return setting switch
        {
            Setting.TasteShare or Setting.Rotation => section.Source == SectionSource.List && byTaste,
            Setting.DiversityPercent => engine.SectionDiversity && (engine.Diversity == DiversityMode.Calibrated ? engine.CalibrationStrength > 0 : engine.Mmr > 0)
                                        && section.Source != SectionSource.List && !section.Pins && !ownTop && byTaste,
            Setting.MixEvery => mixed && section.MixMode != MixMode.Score,
            Setting.DiscoverySlots => mixed && section.MixMode == MixMode.Score,
            _ => false,
        };
    }

    /// <summary>The setting's value in a section, as stored.</summary>
    public static double ValueOf(HomeSection section, Setting setting) => setting switch
    {
        Setting.TasteShare => section.TasteShare,
        Setting.Rotation => section.Rotation,
        Setting.DiversityPercent => section.DiversityPercent,
        Setting.MixEvery => section.MixEvery,
        Setting.DiscoverySlots => section.DiscoverySlots,
        _ => 0,
    };

    /// <summary>
    /// Writes the setting's value into the section itself, as given (a whole number rounded; bounded by the caller or
    /// when the section is read).
    /// </summary>
    public static void Put(HomeSection section, Setting setting, double value)
    {
        int whole = double.IsFinite(value) ? (int)Math.Clamp(Math.Round(value), int.MinValue, int.MaxValue) : 0;
        switch (setting)
        {
            case Setting.TasteShare:
                section.TasteShare = value;
                break;
            case Setting.Rotation:
                section.Rotation = value;
                break;
            case Setting.DiversityPercent:
                section.DiversityPercent = whole;
                break;
            case Setting.MixEvery:
                section.MixEvery = whole;
                break;
            case Setting.DiscoverySlots:
                section.DiscoverySlots = whole;
                break;
        }
    }
}
