using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.RecoPlus.Data;
using Jellyfin.Plugin.RecoPlus.Integration;
using Jellyfin.Plugin.RecoPlus.Seerr;
using MediaBrowser.Model.Entities;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Service;

// Titles outside the library (extended mode): exploration through Seerr, kept candidates, parental rules.
public sealed partial class RecoService
{
    /// <summary>Titles outside the library for this account: extended mode on, and not turned off by the account on its page (if the page lets it).</summary>
    public bool ExtendedFor(string userKey, Configuration.PluginConfiguration cfg)
        => cfg.ExtendedEnabled && !(UserPagePolicy.Available(cfg) && cfg.UserCanSetExtended && _prefs.For(userKey).Extended == false);

    /// <summary>
    /// Removes a title outside the library from an account's offers (it was just requested): in the kept list, not only
    /// in the view of the time slot served.
    /// </summary>
    public void DropExtended(Guid user, string mediaType, int tmdbId)
    {
        _seerr.Pending.Add(mediaType + ":" + tmdbId);   // before: a computation under way must not offer it again
        if (_recs.TryGetValue(user.ToString("N"), out var r))
        {
            r.Extended = r.Extended.Where(e => !(e.MediaType == mediaType && e.TmdbId == tmdbId)).ToList();
            Interlocked.Exchange(ref _dirty, 1);
        }
    }

    /// <summary>
    /// Titles outside the library the account may be shown now: its parental control may have been tightened since they were
    /// computed (Jellyfin applies it to the library titles, nobody else does to these).
    /// </summary>
    public List<ExternalRec> ExtendedOf(Guid user, UserRecs? r)
    {
        if (r is null || r.Extended.Count == 0 || _users.GetUserById(user) is not { } u || Plugin.Instance is not { } pl)
        {
            return new List<ExternalRec>();
        }

        var (policy, country) = (PolicyOf(u), pl.Configuration.ClassificationCountry());
        return r.Extended.Where(e => StillAllowed(_loc.GetRatingScore, policy, _seerr.CachedDetails(e.MediaType, e.TmdbId), country)).ToList();
    }

    /// <summary>TMDb recommendations and similar titles of a title (key « movie:123 »); empty list for a malformed key.</summary>
    private Task<List<SeerrResult>> Related(SeerrClient cl, string? key, int pages, CancellationToken ct)
        => Exploration.TryTmdbKey(key, out var type, out var tid) ? _seerr.RelatedAsync(cl, type, tid, pages, ct) : Task.FromResult(new List<SeerrResult>());

    /// <summary>Chance of the day on the ranking of the titles outside the library (setting bounded between 0 and 1).</summary>
    private static double NoiseOf(Configuration.PluginConfiguration cfg) => double.IsFinite(cfg.ExtendedNoise) ? Math.Clamp(cfg.ExtendedNoise, 0, 1) : 0;

    /// <summary>Work of a liked title for the exploration leads: its TMDb saga, otherwise the title itself.</summary>
    private static string WorkOf(SeerrDetails d, string id) => d.CollectionId is int c ? "c:" + c : "t:" + id;

    private static ExternalRec? ToExternalRec(Func<string, int, SeerrDetails?> details, string id, Dictionary<string, Title> titles, Dictionary<string, string> because, Dictionary<string, string> reasons)
    {
        // id = "tmdb:movie:123"
        if (!Exploration.TryTmdbKey(id, out var kind, out var tmdb))
        {
            return null;
        }

        var d = details(kind, tmdb);
        var t = titles[id];
        return new ExternalRec
        {
            MediaType = kind,
            TmdbId = tmdb,
            Name = t.Name,
            Year = t.Year,
            PosterPath = d?.PosterPath,
            BackdropPath = d?.BackdropPath,
            Vote = t.Community ?? 0,
            Because = because.GetValueOrDefault(id, string.Empty),
            Reason = reasons.GetValueOrDefault(id, string.Empty),
        };
    }

    private static Title ExternalTitle(SeerrDetails d, string id, Dictionary<string, List<string>> colls)
    {
        var people = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["Actor"] = d.Actors,
            ["Director"] = d.Directors,
            ["Writer"] = d.Writers,
            ["Creator"] = d.Creators,
        };
        if (d.CollectionId is int c)
        {
            var cid = "tmdbc:" + c;
            if (!colls.TryGetValue(cid, out var l))
            {
                colls[cid] = l = new List<string>();
            }

            if (!l.Contains(id))
            {
                l.Add(id);
            }
        }

        return new Title
        {
            Id = id,
            Kind = d.MediaType == "tv" ? TitleKind.Series : TitleKind.Movie,
            Name = d.Name,
            Year = d.Year,
            Genres = d.Genres,
            Tags = d.Keywords,
            Studios = d.Studios,
            People = people,
            Community = d.Vote > 0 ? d.Vote : null,
            Added = null,
            EpisodeCount = d.EpisodeCount,
            External = true,
            Votes = d.VoteCount,
            Released = DateTime.TryParse(d.ReleaseDate, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var rd) ? Core.Unix(rd) : null,
            Language = d.OriginalLanguage,
            Countries = d.Countries,
        };
    }

    /// <summary>An account's parental control, read as Jellyfin (and Jellyfin Enhanced) reads it.</summary>
    private sealed record ParentalPolicy(int? Max, int? MaxSub, bool BlockUnratedMovies, bool BlockUnratedSeries, string[] Blocked, string[] Allowed)
    {
        /// <summary>The account has a limit of some kind.</summary>
        public bool Restricts => Max is not null || BlockUnratedMovies || BlockUnratedSeries || Blocked.Length > 0 || Allowed.Length > 0;
    }

    private static ParentalPolicy PolicyOf(User u)
    {
        var unrated = u.GetPreferenceValues<UnratedItem>(PreferenceKind.BlockUnratedItems) ?? Array.Empty<UnratedItem>();
        return new ParentalPolicy(u.MaxParentalRatingScore, u.MaxParentalRatingSubScore, unrated.Contains(UnratedItem.Movie), unrated.Contains(UnratedItem.Series),
            u.GetPreference(PreferenceKind.BlockedTags) ?? Array.Empty<string>(), u.GetPreference(PreferenceKind.AllowedTags) ?? Array.Empty<string>());
    }

    /// <summary>
    /// Title outside the library allowed for the account, with the same rules as Jellyfin Enhanced (which refuses the page
    /// otherwise): rating of the chosen country only, an unrated title allowed unless the account blocks unrated titles of
    /// that kind, two ceilings if the account has a sub-level, blocked / allowed tags.
    /// </summary>
    private static bool ParentalAllowed(Func<string, string, ParentalRatingScore?> rating, ParentalPolicy p, SeerrDetails d, string country)
    {
        if (d.Adult)
        {
            return false;
        }

        int? score = null, sub = null;
        if (d.Certifications.TryGetValue(country, out var cert) && !string.IsNullOrWhiteSpace(cert) && rating(cert, country) is { } rs)
        {
            (score, sub) = (rs.Score, rs.SubScore);
        }

        return Parental.IsAllowed(score, sub, d.MediaType == "tv" ? p.BlockUnratedSeries : p.BlockUnratedMovies, p.Max, p.MaxSub)
               && Parental.TagsAllowed(d.Keywords, d.Genres, p.Blocked, p.Allowed);
    }

    /// <summary>The same for a title offered earlier: without its detail page any more, only an account without any limit keeps it.</summary>
    private static bool StillAllowed(Func<string, string, ParentalRatingScore?> rating, ParentalPolicy p, SeerrDetails? d, string country)
        => d is null ? !p.Restricts : ParentalAllowed(rating, p, d, country);

    /// <summary>An account's candidates outside the library: identifiers, TMDb agreement, liked title of origin and displayed reason.</summary>
    internal sealed record ExtCandidates(
        List<string> Ids, Dictionary<string, double> Agree, Dictionary<string, string> Because, Dictionary<string, string> Reasons,
        Dictionary<string, string> SourceOf, Dictionary<string, int> Found, Dictionary<string, SeerrDetails> Details);

    /// <summary>
    /// Accounts without an exploration this time: their previous titles outside the library go back into the dataset, before
    /// the vectors are built, otherwise the lists of the moment placed again would push them all out of the rows.
    /// </summary>
    private void PutBackPrevious(IEnumerable<string> keys, Corpus corpus)
    {
        foreach (var e in keys.SelectMany(k => _recs.GetValueOrDefault(k)?.Extended ?? new List<ExternalRec>()))
        {
            var id = "tmdb:" + e.MediaType + ":" + e.TmdbId;
            if (!corpus.Titles.ContainsKey(id) && !corpus.Library.ByTmdb.ContainsKey(e.MediaType + ":" + e.TmdbId) && _seerr.CachedDetails(e.MediaType, e.TmdbId) is { } d)
            {
                corpus.Titles[id] = ExternalTitle(d, id, corpus.Collections);
            }
        }
    }

    /// <summary>
    /// Previous exploration reused: its titles outside the library are put back in the dataset, except those no longer to
    /// offer (arrived in the library, requested, watched or marked since, or forbidden to the account by a parental control tightened since).
    /// </summary>
    internal static ExtCandidates Reuse(ExtCandidates c, Corpus corpus, User user, Func<string, string, ParentalRatingScore?> rating)
    {
        var key = user.Id.ToString("N");
        var (policy, country) = (PolicyOf(user), corpus.Cfg.ClassificationCountry());
        var h = corpus.Histories.GetValueOrDefault(key) ?? new Dictionary<string, Interaction>();
        var wished = corpus.Seerr.Wished(key);
        var ids = new List<string>();
        foreach (var id in c.Ids)
        {
            var k = id[5..];
            if (!c.Details.TryGetValue(id, out var d) || corpus.Library.ByTmdb.ContainsKey(k) || corpus.Seerr.Requested.Contains(k) || wished.Contains(k) || HistoryRules.Known(h, id, corpus.Cfg.PresentedOffersMarked())
                || !ParentalAllowed(rating, policy, d, country))
            {
                continue;
            }

            if (!corpus.Titles.ContainsKey(id))
            {
                corpus.Titles[id] = ExternalTitle(d, id, corpus.Collections);
            }

            ids.Add(id);
        }

        return c with { Ids = ids };
    }

}
