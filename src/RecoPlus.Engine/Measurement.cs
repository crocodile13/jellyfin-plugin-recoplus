using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>
/// Measure of the recommendations' effect, without asking the accounts anything: each computation records, for each
/// account, the library titles offered in its rows (row and place at the first offer, first and last offer); the play
/// history then tells what it did with them.
/// <list type="bullet">
/// <item>« started within 7 d »: first play within the 7 days after the first offer;</item>
/// <item>« finished within 30 d »: watched in full (film watched, series 90 % watched) within 30 days;</item>
/// <item>« share of plays from an offer »: among the titles started in the last 30 days, those that were offered to the
/// account (within the 14 days before the play).</item>
/// </list>
/// A title offered less than 7 (or 30) days ago does not yet count in the matching rate: it has not had the time.
/// Pure functions: the plugin keeps the ledger, the engine computes the summary.
/// </summary>
public static class Measurement
{
    /// <summary>Delay for « started » (days).</summary>
    public const double StartDays = 7;

    /// <summary>Delay for « finished » (days).</summary>
    public const double FinishDays = 30;

    /// <summary>Window of the share of plays from an offer (days).</summary>
    public const double RecentDays = 30;

    /// <summary>An offer counts for a play if it is less than … days before it.</summary>
    public const double CreditDays = 14;

    /// <summary>An offer not seen again for … days is forgotten.</summary>
    public const double ForgetDays = 120;

    /// <summary>Ranges of places (upper bounds included; the last one open).</summary>
    public static readonly int[] Buckets = { 5, 10, 20 };

    /// <summary>An offer: row and place (1 = first) the first time, first and last time (Unix seconds).</summary>
    public sealed class Entry
    {
        /// <summary>Row (« PourToi », « Films », « Series », « Nouveautes », « ParceQue »).</summary>
        public string Row { get; set; } = string.Empty;

        /// <summary>Place in the row (1 = first).</summary>
        public int Position { get; set; }

        /// <summary>First offer.</summary>
        public double First { get; set; }

        /// <summary>Last offer.</summary>
        public double Last { get; set; }
    }

    /// <summary>Counters of a group (row or range of places).</summary>
    public sealed class Counts
    {
        /// <summary>Titles offered at least 7 d ago.</summary>
        public int Proposed7 { get; set; }

        /// <summary>… of which started within 7 d.</summary>
        public int Started7 { get; set; }

        /// <summary>Titles offered at least 30 d ago.</summary>
        public int Proposed30 { get; set; }

        /// <summary>… of which finished within 30 d.</summary>
        public int Finished30 { get; set; }

        /// <summary>Rate of « started within 7 d » (null without hindsight).</summary>
        public double? StartRate => Proposed7 > 0 ? Math.Round((double)Started7 / Proposed7, 4) : null;

        /// <summary>Rate of « finished within 30 d » (null without hindsight).</summary>
        public double? FinishRate => Proposed30 > 0 ? Math.Round((double)Finished30 / Proposed30, 4) : null;
    }

    /// <summary>Bilan.</summary>
    public sealed class Report
    {
        /// <summary>By row.</summary>
        public SortedDictionary<string, Counts> ByRow { get; } = new(StringComparer.Ordinal);

        /// <summary>By range of places (« 1-5 », « 6-10 », « 11-20 », « 21+ »).</summary>
        public SortedDictionary<string, Counts> ByPosition { get; } = new(StringComparer.Ordinal);

        /// <summary>All rows.</summary>
        public Counts All { get; } = new();

        /// <summary>Titles started in the last 30 days (all accounts).</summary>
        public int RecentStarts { get; set; }

        /// <summary>… of which offered to the account shortly before.</summary>
        public int RecentFromReco { get; set; }

        /// <summary>Share of plays from an offer (null without a recent play).</summary>
        public double? RecentShare => RecentStarts > 0 ? Math.Round((double)RecentFromReco / RecentStarts, 4) : null;

        /// <summary>Hindsight: days since the oldest offer recorded.</summary>
        public double Days { get; set; }
    }

    /// <summary>Row brought back to its type (« ParceQue2 » → « ParceQue », « TendancesFilms » → « Tendances »).</summary>
    public static string RowKind(string row) => row is HomeRows.Films or HomeRows.Series ? row : HomeRows.KindOfRow(row);   // films and series counted apart

    /// <summary>Range of places.</summary>
    public static string Bucket(int position)
    {
        int lo = 1;
        foreach (var b in Buckets)
        {
            if (position <= b)
            {
                return lo + "-" + b;
            }

            lo = b + 1;
        }

        return lo + "+";
    }

    /// <summary>
    /// Records the rows of a computation. A title already recorded keeps its first row and first place (the offer that made
    /// it known), its last offer moves forward. Offers too old are forgotten.
    /// </summary>
    /// <param name="ledger">The account's ledger (modified).</param>
    /// <param name="rows">Computed rows (titles in order).</param>
    /// <param name="keep">Titles to record (library); the others are ignored.</param>
    /// <param name="now">Now (Unix seconds).</param>
    /// <param name="max">Largest ledger size (the oldest last offers leave first).</param>
    public static void Record(Dictionary<string, Entry> ledger, IReadOnlyDictionary<string, List<string>> rows, Func<string, bool> keep, double now, int max = 5000)
    {
        // the best place of the computation for each title (on a tie: For you, then the rows in alphabetical order)
        var best = new Dictionary<string, (string Row, int Pos)>(StringComparer.Ordinal);
        foreach (var (row, ids) in rows.OrderBy(kv => kv.Key == HomeRows.PourToi ? 0 : 1).ThenBy(kv => kv.Key, StringComparer.Ordinal))
        {
            for (int i = 0; i < ids.Count; i++)
            {
                if (keep(ids[i]) && (!best.TryGetValue(ids[i], out var b) || i + 1 < b.Pos))
                {
                    best[ids[i]] = (RowKind(row), i + 1);
                }
            }
        }

        foreach (var (id, (row, pos)) in best)
        {
            if (ledger.TryGetValue(id, out var e))
            {
                e.Last = Math.Max(e.Last, now);
            }
            else
            {
                ledger[id] = new Entry { Row = row, Position = pos, First = now, Last = now };
            }
        }

        foreach (var old in ledger.Where(kv => now - kv.Value.Last > ForgetDays * Core.Day).Select(kv => kv.Key).ToList())
        {
            ledger.Remove(old);
        }

        if (ledger.Count > max)
        {
            foreach (var old in ledger.OrderBy(kv => kv.Value.Last).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(ledger.Count - max).Select(kv => kv.Key).ToList())
            {
                ledger.Remove(old);
            }
        }
    }

    /// <summary>Play started (film begun or watched, at least one episode): a « Like » or a watchlist entry do not count.</summary>
    public static bool Began(Interaction x) => x.Played || x.Completion > 0 || x.Episodes > 0;

    /// <summary>Watched in full: film watched or played to 90 %; series 90 % watched.</summary>
    public static bool Finished(Interaction x, Title? t)
        => t?.Kind == TitleKind.Series ? x.Completion >= 0.9 : x.Played || x.Completion >= 0.9;

    /// <summary>Summary of every account.</summary>
    /// <param name="ledgers">Each account's ledger.</param>
    /// <param name="history">Each account's interactions (Start = first play).</param>
    /// <param name="titles">Titles (film / series type), may be incomplete.</param>
    /// <param name="now">Now (Unix seconds).</param>
    public static Report Compute(IReadOnlyDictionary<string, Dictionary<string, Entry>> ledgers,
        IReadOnlyDictionary<string, Dictionary<string, Interaction>> history, IReadOnlyDictionary<string, Title> titles, double now)
    {
        var rep = new Report();
        double oldest = now;
        foreach (var (user, ledger) in ledgers)
        {
            var h = history.GetValueOrDefault(user);
            foreach (var (id, e) in ledger)
            {
                oldest = Math.Min(oldest, e.First);
                var x = h?.GetValueOrDefault(id);
                double start = x is not null && x.Start > 0 && Began(x) ? x.Start : double.NaN;
                // a play before the offer owes it nothing
                bool after = !double.IsNaN(start) && start >= e.First;
                bool started = after && start - e.First <= StartDays * Core.Day;
                bool finished = after && x is not null && Finished(x, titles.GetValueOrDefault(id))
                                && Math.Max(x.Last, start) - e.First <= FinishDays * Core.Day;

                var groups = new[]
                {
                    rep.All,
                    Get(rep.ByRow, e.Row),
                    Get(rep.ByPosition, Bucket(e.Position)),
                };
                foreach (var c in groups)
                {
                    // offers whose window is over only: a recent success counted without the recent failures would raise the share
                    if (now - e.First >= StartDays * Core.Day)
                    {
                        c.Proposed7++;
                        c.Started7 += started ? 1 : 0;
                    }

                    if (now - e.First >= FinishDays * Core.Day)
                    {
                        c.Proposed30++;
                        c.Finished30 += finished ? 1 : 0;
                    }
                }
            }
        }

        foreach (var (user, h) in history)
        {
            var ledger = ledgers.GetValueOrDefault(user);
            foreach (var (id, x) in h)
            {
                if (!Began(x) || x.Start <= 0 || now - x.Start > RecentDays * Core.Day || x.Start > now)
                {
                    continue;
                }

                rep.RecentStarts++;
                if (ledger is not null && ledger.TryGetValue(id, out var e) && e.First <= x.Start && x.Start - e.Last <= CreditDays * Core.Day)
                {
                    rep.RecentFromReco++;
                }
            }
        }

        rep.Days = Math.Round(Math.Max(0, now - oldest) / Core.Day, 1);
        return rep;
    }

    private static Counts Get(SortedDictionary<string, Counts> d, string k)
    {
        if (!d.TryGetValue(k, out var c))
        {
            d[k] = c = new Counts();
        }

        return c;
    }
}
