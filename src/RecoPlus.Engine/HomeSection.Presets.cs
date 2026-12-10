using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>The sections Reco+ ships: one template per kind of default section, and the default home of a new installation.</summary>
public sealed partial class HomeSection
{
    /// <summary>
    /// Default section of a preset identifier, with the values from before 1.5.0; an unknown identifier gives a section of
    /// the account's ranking.
    /// </summary>
    public static HomeSection Preset(string id)
    {
        var s = new HomeSection { Id = id, Content = RowSource.Mix };
        switch (id)
        {
            case HomeRows.PourToi:
                s.Pins = true;
                break;
            case HomeRows.Tendances:
                // TMDb survey of 3 December 2026: popularity sorts much better than votes (9 box-office titles out of 11 instead of
                // 6, no title without an audience); votes rejected the releases from 1 to 3 months old
                ListPreset(s, id, 0.6, 0.3, 25, 0, 6, 0.3);
                // survey of 6 December 2026: half the trending series are old series still viewed (The Simpsons, One Piece…), on
                // no real chart: they move back behind the seasons less than 60 days old
                s.SeriesSeasonDays = 60;
                break;
            // 80 per kind (survey of 6 December 2026: the first 40 are almost all watched by a big viewer, and the ranking stops
            // at the years 2008-2019; further on come older and family titles)
            case HomeRows.Populaires:
                ListPreset(s, id, 0.6, 0.6, 0, 1000, 6.5, 0.3);
                s.ListCount = 80;
                s.EraCorrection = 0.5;   // halfway: the classics come in without pushing out recent films
                break;
            // the best rated of all time: very selective (5,000 votes for a film, a quarter for a series, rating 8), renewed
            // each day in this pool, a little oriented by tastes; films and series together
            case HomeRows.Meilleurs:
                ListPreset(s, id, 0.4, 0.5, 0, 5000, 8, 0.2);
                s.EraCorrection = 0.5;
                break;
            case HomeRows.Sorties:
                ListPreset(s, id, 0.3, 0.3, 10, 100, 6.5, 0.1);
                s.LibraryThresholds = true;
                break;
            // upcoming: popularity 5 (at 10, only 12 films and 2 series out of 400 upcoming; at 5: 25 and 9, still the most awaited)
            case HomeRows.AVenir:
                ListPreset(s, id, 0.8, 0.3, 5, 0, 0, 0.5);
                s.Content = RowSource.Seerr;
                break;
            case HomeRows.Nouveautes:
                s.Source = SectionSource.New;
                s.NewTopPercent = 25;
                s.MinTitles = 4;
                break;
            case HomeRows.Suite:
                s.Kind = KindFilter.Split;
                break;
            default:
                if (id.StartsWith(HomeRows.ParceQue, StringComparison.Ordinal))
                {
                    s.Anchored = true;
                    s.MinTitles = HomeRows.MinBecause;
                }

                break;
        }

        return s;
    }

    private static void ListPreset(HomeSection s, string list, double taste, double rotation, double popularity, int votes, double rating, double floor)
    {
        (s.Source, s.List, s.TasteShare, s.Rotation, s.MinPopularity, s.MinVotesMovies, s.MinVotesSeries, s.MinTmdbRating, s.TasteFloor)
            = (SectionSource.List, list, taste, rotation, popularity, votes, SeriesVotes(votes), rating, floor);
    }

    /// <summary>
    /// Blank template of « Add a section »: the account's ranking, without pinned titles, without anchoring, without a
    /// filter, with the default value of each setting.
    /// </summary>
    public static HomeSection Blank() => Preset(string.Empty);

    /// <summary>
    /// Sections created by default (and by « Reset the sections to default »), in priority order. Since 1.8.0 a single
    /// « Because you liked … » section of three rows stands for the three sections of before (their identifiers stay
    /// known, <see cref="HomeRows.PresetIds"/>: an installation that has them keeps them).
    /// </summary>
    public static List<HomeSection> Presets() => HomeRows.PresetIds.Where(id => id != HomeRows.ParceQue + 2 && id != HomeRows.ParceQue + 3).Select(id =>
    {
        var s = Preset(id);
        s.AnchorRows = s.Anchored ? 3 : 1;
        return s;
    }).ToList();
}
