using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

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
