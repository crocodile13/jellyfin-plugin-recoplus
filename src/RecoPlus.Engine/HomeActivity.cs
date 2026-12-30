using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace RecoPlus.Engine;

/// <summary>
/// Measure of home activity (setting off by default): what each account sees, opens and requests in the Reco+ sections,
/// then what it starts or finishes afterwards; summed up by section, by range of places and by set of settings (the
/// section's fingerprint at the time of the event), to rework the settings on real data.
/// </summary>
public static partial class HomeActivity
{
    /// <summary>Card that stayed on screen (at most once a day per title).</summary>
    public const string Shown = "shown";

    /// <summary>Carte ouverte.</summary>
    public const string Open = "open";

    /// <summary>Title outside the library requested through Reco+'s button.</summary>
    public const string Request = "request";

    /// <summary>Account key in « totals only » mode: neither account nor title kept.</summary>
    public const string Anonymous = "*";

    /// <summary>One action on the home screen.</summary>
    public sealed class Event
    {
        /// <summary>Moment (secondes Unix).</summary>
        public double T { get; set; }

        /// <summary><see cref="Shown"/>, <see cref="Open"/> or <see cref="Request"/>.</summary>
        public string Kind { get; set; } = string.Empty;

        /// <summary>Title (Jellyfin identifier or « tmdb:movie:123 »); empty in « totals only » mode.</summary>
        public string Item { get; set; } = string.Empty;

        /// <summary>Reco+ row (« PourToi », « Perso3Films », « Extended » for the separate row).</summary>
        public string Row { get; set; } = string.Empty;

        /// <summary>Place in the row (1 = first).</summary>
        public int Pos { get; set; }

        /// <summary>Title outside the library.</summary>
        public bool Ext { get; set; }

        /// <summary>Fingerprint of the section's settings at that time.</summary>
        public string Fp { get; set; } = string.Empty;

        /// <summary>When the account's lists on screen were computed (Unix seconds; 0: unknown): what a settings test gave them then.</summary>
        public double Made { get; set; }
    }

    /// <summary>Counters of a group.</summary>
    public sealed class Counts
    {
        /// <summary>Cartes vues.</summary>
        public int Shown { get; set; }

        /// <summary>Cartes ouvertes.</summary>
        public int Opened { get; set; }

        /// <summary>Demandes.</summary>
        public int Requested { get; set; }

        /// <summary>Titles opened then started within the window.</summary>
        public int Started { get; set; }

        /// <summary>Titles opened then finished within the window.</summary>
        public int Finished { get; set; }

        /// <summary>Share of the cards seen that were opened (null without a card seen).</summary>
        public double? OpenRate => Shown > 0 ? Math.Round((double)Opened / Shown, 4) : null;

        /// <summary>Share of the opened titles that were started (null without an opening).</summary>
        public double? StartRate => Opened > 0 ? Math.Round((double)Started / Opened, 4) : null;
    }

    /// <summary>Summary.</summary>
    public sealed class Summary
    {
        /// <summary>By section.</summary>
        public SortedDictionary<string, Counts> BySection { get; } = new(StringComparer.Ordinal);

        /// <summary>By range of places (<see cref="Measurement.Bucket"/>).</summary>
        public SortedDictionary<string, Counts> ByPosition { get; } = new(StringComparer.Ordinal);

        /// <summary>By section and set of settings (« section · fingerprint »).</summary>
        public SortedDictionary<string, Counts> BySettings { get; } = new(StringComparer.Ordinal);

        /// <summary>Toutes sections.</summary>
        public Counts All { get; } = new();

        /// <summary>Accounts with activity (0 in « totals only » mode).</summary>
        public int Accounts { get; set; }

        /// <summary>Hindsight: days since the oldest event.</summary>
        public double Days { get; set; }
    }

    /// <summary>Acceptable event (known kind, well-formed row, bounded place, finite time).</summary>
    public static bool Valid(Event e)
        => e.Kind is Shown or Open or Request && HomeRows.IsRowId(e.Row) && e.Pos is >= 1 and <= 500 && double.IsFinite(e.T) && e.T > 0
           && e.Item.Length <= 40 && e.Fp.Length <= 16;

    /// <summary>
    /// Summary of every account's activity. An opening counts as « started » if the title's first play follows the opening
    /// by less than <paramref name="startDays"/> days, « finished » if it is watched in full within
    /// <paramref name="finishDays"/> days; an earlier play owes nothing to the home screen. A title opened several times is
    /// credited only once, at its first opening.
    /// </summary>
    public static Summary Summarize(IReadOnlyDictionary<string, List<Event>> byUser, IReadOnlyDictionary<string, Dictionary<string, Interaction>> history,
        IReadOnlyDictionary<string, Title> titles, double now, double startDays, double finishDays)
    {
        var s = new Summary();
        double oldest = now;
        foreach (var (user, events) in byUser)
        {
            s.Accounts += user == Anonymous || events.Count == 0 ? 0 : 1;
            var h = history.GetValueOrDefault(user);
            var credited = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in events.Where(Valid).OrderBy(e => e.T))
            {
                oldest = Math.Min(oldest, e.T);
                var (started, finished) = e.Kind == Open && e.Item.Length > 0 && credited.Add(e.Item)
                    ? Outcome(e, h?.GetValueOrDefault(e.Item), titles.GetValueOrDefault(e.Item), startDays, finishDays)
                    : (false, false);

                var section = HomeRows.StoredSectionOf(e.Row);
                foreach (var c in new[] { s.All, Get(s.BySection, section), Get(s.ByPosition, Measurement.Bucket(e.Pos)), Get(s.BySettings, section + " · " + e.Fp) })
                {
                    c.Shown += e.Kind == Shown ? 1 : 0;
                    c.Opened += e.Kind == Open ? 1 : 0;
                    c.Requested += e.Kind == Request ? 1 : 0;
                    c.Started += started ? 1 : 0;
                    c.Finished += finished ? 1 : 0;
                }
            }
        }

        s.Days = Math.Round(Math.Max(0, now - oldest) / Core.Day, 1);
        return s;
    }

    /// <summary>
    /// What followed an opening, from the title's history: « started » if its first play follows the opening by less than
    /// <paramref name="startDays"/> days, « finished » if it is watched in full within <paramref name="finishDays"/> days.
    /// A play before the opening owes nothing to the home screen.
    /// </summary>
    public static (bool Started, bool Finished) Outcome(Event opening, Interaction? played, Title? title, double startDays, double finishDays)
        => played is { } x && x.Start >= opening.T && Measurement.Began(x)
            ? (x.Start - opening.T <= startDays * Core.Day, Measurement.Finished(x, title) && Math.Max(x.Last, x.Start) - opening.T <= finishDays * Core.Day)
            : (false, false);

    private static Counts Get(SortedDictionary<string, Counts> d, string k)
    {
        if (!d.TryGetValue(k, out var c))
        {
            d[k] = c = new Counts();
        }

        return c;
    }
}
