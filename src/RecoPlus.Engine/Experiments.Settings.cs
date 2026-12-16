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
        int whole = double.IsFinite(value) ? (int)Math.Clamp(Math.Round(value), int.MinValue, int.MaxValue) : 0;
        switch (setting)
        {
            case Setting.TasteShare:
                s.TasteShare = value;
                break;
            case Setting.Rotation:
                s.Rotation = value;
                break;
            case Setting.DiversityPercent:
                s.DiversityPercent = whole;
                break;
            case Setting.MixEvery:
                s.MixEvery = whole;
                break;
            case Setting.DiscoverySlots:
                s.DiscoverySlots = whole;
                break;
        }

        return s.Sanitized();
    }
}
