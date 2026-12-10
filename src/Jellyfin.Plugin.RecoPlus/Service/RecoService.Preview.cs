using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Integration;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Service;

// Previews of the settings page: genres, facets, rows and cards an account would see.
public sealed partial class RecoService
{
    /// <summary>Genres present in the library (configuration page).</summary>
    public List<string> Genres()
        => (Library ?? _index.Current)?.Titles.Values.SelectMany(t => t.Genres).Where(g => !string.IsNullOrWhiteSpace(g))
            .GroupBy(ListOptions.Normalize).Select(g => g.First()).OrderBy(g => g, StringComparer.CurrentCultureIgnoreCase).ToList()
           ?? new List<string>();

    /// <summary>
    /// Library values for the filters of custom sections (configuration page): libraries (identifier, name), and for genres,
    /// countries, original languages, studios and tags, the most frequent first (300 at most each; a missing value can still
    /// be typed by hand).
    /// </summary>
    public object Facets()
    {
        var lib = Library ?? _index.Current;
        if (lib is null)
        {
            return new { libraries = Array.Empty<object>(), genres = Array.Empty<string>(), countries = Array.Empty<string>(), languages = Array.Empty<string>(), studios = Array.Empty<string>(), tags = Array.Empty<string>(), people = Array.Empty<string>() };
        }

        List<string> Top(Func<Title, IEnumerable<string>> of) => lib.Titles.Values.SelectMany(of).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim())
            .GroupBy(v => v, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Take(300).Select(g => g.First()).ToList();
        return new
        {
            libraries = lib.LibraryNames.OrderBy(kv => kv.Value, StringComparer.CurrentCultureIgnoreCase).Select(kv => new { id = kv.Key, name = kv.Value }),
            genres = Top(t => t.Genres),
            countries = Top(t => t.Countries),
            languages = Top(t => t.Language is null ? Array.Empty<string>() : new[] { t.Language }),
            studios = Top(t => t.Studios),
            tags = Top(t => t.Tags),
            people = Top(t => t.People.Values.SelectMany(x => x)),
        };
    }

    /// <summary>Readable preview of an account's first 20 titles (configuration page).</summary>
    public List<string> Preview(Guid user, string lang, int n = 20)
    {
        var r = For(user);
        if (r is null)
        {
            return new List<string>();
        }

        var name = PreviewNamer(lang);
        // the « For you » row as the home shows it (titles in front included); lacking it, the ranked list
        var pins = new HashSet<string>(r.Pinned, StringComparer.Ordinal);
        // split row (films, series): both halves interleaved
        var halves = new[] { HomeRows.PourToi, HomeRows.PourToi + HomeRows.MoviesSuffix, HomeRows.PourToi + HomeRows.SeriesSuffix }
            .Select(k => r.Rows.GetValueOrDefault(k)).Where(l => l is { Count: > 0 }).Select(l => l!).ToList();
        var row = halves.Count == 0 ? r.Pinned.Concat(r.Ranked).ToList()
            : Enumerable.Range(0, halves.Max(l => l.Count)).SelectMany(i => halves.Where(l => i < l.Count).Select(l => l[i])).Distinct(StringComparer.Ordinal).ToList();
        return row.Take(n).Select(id => (pins.Contains(id) ? "📌 " : string.Empty) + name(id)).ToList();
    }

    /// <summary>
    /// What each use reads for this account (preview): the chosen section and its first titles, arrived requests in front as
    /// the suggestions serve them; a section not computed yet, or Jellyfin: no title.
    /// </summary>
    public List<PreviewFeed> PreviewFeeds(Guid user, string lang, int n = 15)
    {
        var r = For(user);
        var cfg = Plugin.Instance?.Configuration;
        var res = new List<PreviewFeed>();
        if (r is null || cfg is null)
        {
            return res;
        }

        var name = PreviewNamer(lang);
        foreach (var (usage, section) in new[] { ("Suggestions", cfg.SuggestionsFeed()), ("MovieRecs", cfg.MovieRecsFeed()) })
        {
            var feed = usage == "MovieRecs" && section == Configuration.PluginConfiguration.BecauseFeed ? r.MovieCategories.SelectMany(c => c.Items).ToList()
                : usage == "MovieRecs" && section == Configuration.PluginConfiguration.AnchoredFeed ? r.AnchoredCategories.SelectMany(c => c.Items).ToList()
                : Integration.SuggestionsFilter.Feed(r, section, cfg.ReadsRankedList(section));
            var lib = Library ?? _index.Current;
            // films Suggestions tab: Jellyfin serves only films there, the preview too
            bool Shown(string id) => usage != "MovieRecs" || lib is null || !lib.Titles.TryGetValue(id, out var ft) || ft.Kind == TitleKind.Movie;
            var ids = feed is null ? new List<string>() : Integration.SuggestionsFilter.PinsFor(r, cfg.PinsWholeList(section), usage == "MovieRecs" ? cfg.MovieRecsArrivedFirst : cfg.SuggestionsArrivedFirst).Concat(feed).Distinct(StringComparer.Ordinal).Where(Shown).Take(n).ToList();
            var title = section switch
            {
                Configuration.PluginConfiguration.JellyfinAnswers => Texts.T("Jellyfin (normal behaviour)", lang),
                Configuration.PluginConfiguration.BecauseFeed when usage == "MovieRecs" => Texts.T("“Because you liked …” (categories)", lang),
                Configuration.PluginConfiguration.BecauseFeed => Texts.T("anchored sections (“Because you liked …” in turn)", lang),
                Configuration.PluginConfiguration.AnchoredFeed => Texts.T("anchored sections (one category per section)", lang),
                _ => HomeScreenSectionsIntegration.DisplayTitle(cfg, section, null, lang),
            };
            res.Add(new PreviewFeed(usage, section, title, ids.Select(name).ToList()));
        }

        return res;
    }

    /// <summary>A title's readable name for the preview (« (series) » after a series; the identifier if unknown).</summary>
    private Func<string, string> PreviewNamer(string lang)
    {
        var lib = Library ?? _index.Current;
        string series = " (" + Texts.T("series", lang) + ")";
        return id => lib is not null && lib.Titles.TryGetValue(id, out var t) ? t.Name + (t.Kind == TitleKind.Series ? series : string.Empty) : id;
    }

    /// <summary>Preview of an account's extra home rows: label → titles (configuration page).</summary>
    public Dictionary<string, List<string>> PreviewRows(Guid user, string lang)
    {
        var r = For(user);
        var cfg = Plugin.Instance?.Configuration;
        var res = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (r is null || cfg is null)
        {
            return res;
        }

        var name = PreviewNamer(lang);
        foreach (var (row, ids) in r.Rows.Where(kv => HomeRows.KindOfRow(kv.Key) != HomeRows.PourToi && kv.Value.Count > 0))
        {
            string label = HomeScreenSectionsIntegration.DisplayTitle(cfg, row, r.RowAnchors.GetValueOrDefault(row), lang);
            res[label] = ids.Take(cfg.RowSizeOf(row)).Select(name).ToList();   // the section's own size, as on the home screen
        }

        return res;
    }

    /// <summary>A card of the visual preview: library title (Jellyfin identifier) or outside the library (TMDb poster).</summary>
    public sealed record PreviewCard(string? ItemId, string Name, int? Year, bool Series, bool External, string? Poster, string Reason, bool Pinned);

    /// <summary>A row of the visual preview, as the home composes it.</summary>
    public sealed record PreviewRow(string Id, string Title, List<PreviewCard> Cards);

    /// <summary>
    /// Visual preview: each row in the home's order, with its titles outside the library at their place (same composition as
    /// the home script: « » = the next library card) and each title's reason.
    /// </summary>
    public List<PreviewRow> PreviewCards(Guid user, string lang)
    {
        var r = For(user);
        var cfg = Plugin.Instance?.Configuration;
        var lib = Library ?? _index.Current;
        var res = new List<PreviewRow>();
        if (r is null || cfg is null || lib is null)
        {
            return res;
        }

        var pins = new HashSet<string>(r.Pinned, StringComparer.Ordinal);
        var ext = r.Extended.GroupBy(e => e.MediaType + ":" + e.TmdbId).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        PreviewCard? Local(string id) => lib.Titles.TryGetValue(id, out var t)
            ? new PreviewCard(id, t.Name, t.Year, t.Kind == TitleKind.Series, false, null, r.Reasons.TryGetValue(id, out var why) ? Texts.Render(why, lang) : string.Empty, pins.Contains(id))
            : null;
        PreviewCard External(ExternalRec e) => new(null, e.Name, e.Year, e.MediaType == "tv", true, e.PosterPath,
            string.IsNullOrEmpty(e.Reason) ? (e.Because.Length > 0 ? Texts.T("Because you liked {0}", lang, e.Because) : string.Empty) : Texts.Render(e.Reason, lang), false);
        // also a row without a library title that has titles outside the library (« Upcoming », new releases)
        bool Shows(string row, List<string> ids) => ids.Count > 0 || (r.Layouts.TryGetValue(row, out var l) && l.Any(x => x.Length > 0));
        foreach (var (row, ids) in r.Rows.Where(kv => Shows(kv.Key, kv.Value)))
        {
            var local = ids.Select(Local).Where(c => c is not null).Select(c => c!).ToList();
            var cards = new List<PreviewCard>();
            if (r.Layouts.TryGetValue(row, out var layout))
            {
                int li = 0;
                bool hasLib = false;
                foreach (var slot in layout)
                {
                    if (slot.Length == 0)
                    {
                        hasLib = true;
                        if (li < local.Count)
                        {
                            cards.Add(local[li++]);
                        }
                    }
                    else if (ext.TryGetValue(slot, out var e))
                    {
                        cards.Add(External(e));
                    }
                }

                while (hasLib && cards.Count < cfg.RowSizeOf(row) && li < local.Count)
                {
                    cards.Add(local[li++]);
                }
            }
            else
            {
                cards.AddRange(local);
            }

            res.Add(new PreviewRow(row, HomeScreenSectionsIntegration.DisplayTitle(cfg, row, r.RowAnchors.GetValueOrDefault(row), lang), cards.Take(cfg.RowSizeOf(row)).ToList()));
        }

        return res;
    }
}
