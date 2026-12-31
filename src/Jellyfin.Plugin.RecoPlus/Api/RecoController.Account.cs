using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.RecoPlus.Configuration;
using Jellyfin.Plugin.RecoPlus.Data;
using Jellyfin.Plugin.RecoPlus.Integration;
using Jellyfin.Plugin.RecoPlus.Seerr;
using Jellyfin.Plugin.RecoPlus.Service;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Api;

// What every signed-in account may call, always about itself (its identity comes from the session token): its home screen,
// its requests, its own page.
public sealed partial class RecoController
{
    /// <summary>
    /// Answer to a report from an account nothing is recorded for (not signed in, Reco+ off, account excluded); null, with the
    /// account, when its report counts.
    /// </summary>
    private ActionResult? NothingToRecord(PluginConfiguration cfg, out Guid me)
    {
        me = CurrentUser ?? Guid.Empty;
        return CurrentUser is null ? Unauthorized()
            : !cfg.Enabled || RecoService.IsExcluded(me) ? NoContent()
            : null;
    }

    /// <summary>Extended mode of the signed-in account.</summary>
    [HttpGet("Extended")]
    [Authorize]
    public ActionResult Extended()
    {
        var cfg = Plugin.Instance!.Configuration;
        var me = CurrentUser;
        if (me is null)
        {
            return Unauthorized();
        }

        var r = _reco.For(me.Value);
        bool on = cfg.Enabled && _reco.ExtendedFor(me.Value.ToString("N"), cfg) && _seerr.Configured;
        bool refused = _prefs.For(me.Value.ToString("N")).Activity is false;
        bool hss = HomeScreenSectionsIntegration.Registered && CompatibilityGuard.Allowed(Feature.HomeScreenSection);
        // title of each Reco+ row as configured, in the account's language (immediate effect in the web client), and for the
        // « Because … » rows this account's liked title
        var rowTitles = HomeScreenSectionsIntegration.Sections(cfg, Lang).ToDictionary(x => x.Id, x => x.Title, StringComparer.Ordinal);
        foreach (var (row, anchor) in r?.RowAnchors ?? new Dictionary<string, string>())
        {
            rowTitles[HomeScreenSectionsIntegration.Prefix + row] = HomeScreenSectionsIntegration.DisplayTitle(cfg, row, anchor, Lang);
        }

        return Ok(new
        {
            rowTitles = cfg.Enabled ? rowTitles : new Dictionary<string, string>(),
            // showings counted only if the account receives Reco+ recommendations
            track = cfg.ImpressionsFor(refused) && (cfg.Engine?.WImpression ?? 0) > 0 && r is not null,
            // home activity (measure off by default): the kinds recorded for this account, empty otherwise
            activity = cfg.Enabled && r is not null && cfg.ActivityFor(me.Value.ToString("N"), refused)
                ? cfg.ActivityKinds().OrderBy(x => x, StringComparer.Ordinal).ToList() : new List<string>(),
            enabled = on,
            // without Home Screen Sections: separate row, if the administrator turns it on and the main section (« For you »)
            // gets titles outside the library
            homeRow = on && cfg.StandaloneRowOn && cfg.MainSection() is { Content: not RowSource.Local } && CompatibilityGuard.Allowed(Feature.ClientScript),
            hss,
            // with HSS: composition of each row that gets titles outside the library (« » = a library card)
            layouts = on && hss ? (r?.Layouts ?? new Dictionary<string, List<string>>()).Where(kv => cfg.SourceOf(kv.Key) != RowSource.Local)
                .ToDictionary(kv => HomeScreenSectionsIntegration.Prefix + kv.Key, kv => kv.Value, StringComparer.Ordinal) : new Dictionary<string, List<string>>(),
            rowSize = HomeSection.BoundRowSize(cfg.RowSize),
            // own size of each composed row (a custom section can have its own)
            rowSizes = on && hss ? (r?.Layouts ?? new Dictionary<string, List<string>>()).Keys.Where(k => cfg.SourceOf(k) != RowSource.Local)
                .ToDictionary(k => HomeScreenSectionsIntegration.Prefix + k, cfg.RowSizeOf, StringComparer.Ordinal) : new Dictionary<string, int>(),
            title = HomeScreenSectionsIntegration.ExtendedTitle(cfg, Lang),
            // texts of the home script
            texts = new
            {
                request = Texts.T("Request", Lang),
                requested = Texts.T("✓ requested", Lang),
                failed = Texts.T("Request failed", Lang),
                series = Texts.T("series", Lang),
                because = Texts.T("Because you liked {0}", Lang),
                title = HomeScreenSectionsIntegration.ExtendedTitle(cfg, Lang),
            },
            canRequest = on && cfg.ExtendedRequestButton && (r?.SeerrUserOf(cfg.SeerrUrl) ?? 0) > 0,
            // the browser's time zone and languages to report (detection of the account's country), once per session
            report = cfg.Enabled && !RecoService.IsExcluded(me.Value) && Regions.ParseSpec(cfg.Region) is null,
            // public address only: Seerr's internal address has nothing to do with users
            seerrUrl = string.IsNullOrWhiteSpace(cfg.SeerrPublicUrl) ? string.Empty : cfg.SeerrPublicUrl.TrimEnd('/'),
            // with HSS: all (each row takes its own); without: those of the separate row only, at the main section's size
            items = on ? (hss ? _reco.ExtendedOf(me.Value, r) : ExternalRec.HomeRow(_reco.ExtendedOf(me.Value, r), cfg.MainSection() is { } main ? cfg.RowSizeOf(main.Id) : 0))
                .Select(e => e.In(Lang)).ToList() : new List<ExternalRec>(),
            // why each library title of the rows is offered (the title's page), in the account's language
            reasons = cfg.Enabled && r is not null ? r.Reasons.ToDictionary(kv => kv.Key, kv => L(kv.Value), StringComparer.Ordinal) : new Dictionary<string, string>(),
        });
    }

    /// <summary>
    /// What the signed-in account saw on screen in a Reco+ row (card visible at least one second) and what it opened.
    /// Nothing is counted for another account: the identity comes from the session token.
    /// </summary>
    [HttpPost("Impressions")]
    [MaxBody(UserBodyLimit)]
    [Authorize]
    public ActionResult Impressions([FromBody] ImpressionsBody body)
    {
        var cfg = Plugin.Instance!.Configuration;
        if (NothingToRecord(cfg, out var me) is { } answer)
        {
            return answer;
        }

        if ((body.Shown?.Count ?? 0) > 500 || (body.Opened?.Count ?? 0) > 500 || (body.Events?.Count ?? 0) > ActivityStore.MaxPerCall)
        {
            return BadRequest(Msg("too many titles"));
        }

        var key = me.ToString("N");
        double now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        bool refused = _prefs.For(key).Activity is false;
        if (cfg.ImpressionsFor(refused))
        {
            _impressions.Record(key, body.Shown, body.Opened, now);
        }

        // activity: only the kinds recorded, the sections measured, an account measured; the account comes from the session token
        var kinds = cfg.ActivityKinds();
        if (body.Events is { Count: > 0 } ev && kinds.Count > 0 && cfg.ActivityFor(key, refused))
        {
            _activity.Record(key,
                ev.Where(e => e is not null && kinds.Contains(e.Kind)),
                row => (row == "Extended" ? cfg.MainSection()?.Id ?? string.Empty : HomeRows.SectionOf(row)) is var id && cfg.ActivitySection(id) ? cfg.Section(id) : null,
                cfg.ActivityPerAccount, cfg.ActivityKeepDays(), cfg.ActivityMaxPerAccount(), now, _reco.MadeAt(me));
        }

        return NoContent();
    }

    /// <summary>Requests a title of the extended mode, on behalf of the signed-in account (its Seerr rights and quotas).</summary>
    [HttpPost("Request")]
    [MaxBody(UserBodyLimit)]
    [Authorize]
    public async Task<ActionResult> RequestTitle([FromBody] RequestBody body, CancellationToken ct)
    {
        var cfg = Plugin.Instance!.Configuration;
        var me = CurrentUser;
        if (me is null)
        {
            return Unauthorized();
        }

        if (!cfg.Enabled || !_reco.ExtendedFor(me.Value.ToString("N"), cfg) || !cfg.ExtendedRequestButton || !_seerr.Configured)
        {
            return BadRequest(Msg("requests disabled"));
        }

        var r = _reco.For(me.Value);
        if (r?.SeerrUserOf(cfg.SeerrUrl) is not (> 0 and var seerrUser))
        {
            return BadRequest(Msg("account not linked to Seerr"));
        }

        // only titles actually offered to this account can be requested this way
        if (!_reco.ExtendedOf(me.Value, r).Any(e => e.MediaType == body.MediaType && e.TmdbId == body.TmdbId))
        {
            return BadRequest(Msg("title not suggested"));
        }

        try
        {
            var id = await _seerr.Client().RequestAsync(seerrUser, body.MediaType, body.TmdbId, ct).ConfigureAwait(false);
            _reco.DropExtended(me.Value, body.MediaType, body.TmdbId);
            return Ok(new { requestId = id, message = L("requested") });
        }
        catch (SeerrException ex) when (ex.Outcome)
        {
            return StatusCode(StatusCodes.Status502BadGateway, Msg(ex.Packed));
        }
        catch (SeerrException ex)
        {
            // the administrator's problem (address, key, Seerr down): its detail in the log, never to the account
            Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(_log, "Reco+: a request to Seerr failed: {Msg}", ex.Message);
            return StatusCode(StatusCodes.Status502BadGateway, Msg("Seerr unavailable (the detail is in the server log)"));
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            return StatusCode(StatusCodes.Status502BadGateway, Msg("Seerr unreachable"));
        }
    }

    /// <summary>
    /// Time zone and languages of the signed-in account's browser, to detect its country: nothing else (neither address nor
    /// device), only for this account (identity from the session token), values checked.
    /// </summary>
    [HttpPost("Client")]
    [MaxBody(UserBodyLimit)]
    [Authorize]
    public ActionResult Client([FromBody] ClientBody body)
    {
        var cfg = Plugin.Instance!.Configuration;
        if (NothingToRecord(cfg, out var me) is { } answer)
        {
            return answer;
        }

        if ((body.Languages?.Count ?? 0) > 20 || (body.TimeZone?.Length ?? 0) > 64 || (body.Ui?.Length ?? 0) > 35)
        {
            return BadRequest(Msg("invalid values"));
        }

        // new time zone or languages: the account's country may change, its lists too (grouped with its activity)
        if (_prefs.Report(me.ToString("N"), body.TimeZone, body.Languages, body.Ui))
        {
            RecoWorker.Instance?.ScheduleUser(me);
        }

        return NoContent();
    }

    /// <summary>
    /// Settings of the signed-in account (its Reco+ page): those the administrator opens to it, their value, and the country
    /// kept with the clues that pointed to it.
    /// </summary>
    [HttpGet("Me")]
    [Authorize]
    public ActionResult Me()
    {
        var cfg = Plugin.Instance!.Configuration;
        var me = CurrentUser;
        if (me is null)
        {
            return Unauthorized();
        }

        var u = _users.GetUserById(me.Value);
        if (u is null)
        {
            return Unauthorized();
        }

        var key = me.Value.ToString("N");
        var p = _prefs.For(key);
        var guess = _reco.RegionOf(u, cfg);
        var auto = _reco.RegionOf(u, cfg, withChoice: false);
        bool open = UserPagePolicy.Open(cfg) && !RecoService.IsExcluded(me.Value);
        return Ok(new
        {
            open,
            region = new
            {
                canSet = open && UserPagePolicy.Offers(cfg).Region,
                chosen = cfg.UserCanSetRegion ? p.Region : null,
                current = guess.Spec,
                // what « automatic » would give: country set by the administrator, otherwise detected, otherwise the fallback
                auto = auto.Spec,
                detected = auto.Detected,
                server = Regions.NormalizeSpec(cfg.Region),
                clues = auto.Clues.Select(c => new { source = c.Source, country = c.Country }).ToList(),
            },
            extended = new
            {
                canSet = open && UserPagePolicy.Offers(cfg).Extended && _seerr.Configured,
                server = cfg.ExtendedEnabled && _seerr.Configured,
                mine = cfg.UserCanSetExtended ? p.Extended : null,
            },
            activity = new
            {
                canSet = open && UserPagePolicy.Offers(cfg).Activity,
                mine = p.Activity is not false,
            },
            countries = Regions.Countries,
        });
    }

    /// <summary>Saves the signed-in account's settings (only those the administrator opens to it); computes its lists again.</summary>
    [HttpPost("Me")]
    [MaxBody(UserBodyLimit)]
    [Authorize]
    public ActionResult SetMe([FromBody] MeBody body)
    {
        var cfg = Plugin.Instance!.Configuration;
        var me = CurrentUser;
        if (me is null)
        {
            return Unauthorized();
        }

        if (!UserPagePolicy.Open(cfg) || RecoService.IsExcluded(me.Value))
        {
            return StatusCode(StatusCodes.Status403Forbidden, Msg("settings closed by the administrator"));
        }

        if (!_prefs.Set(me.Value.ToString("N"), body.Region, body.Extended, cfg.UserCanSetRegion, cfg.UserCanSetExtended))
        {
            return BadRequest(Msg("unknown country"));
        }

        if (UserPagePolicy.Offers(cfg).Activity)
        {
            _prefs.SetActivity(me.Value.ToString("N"), body.Activity);
        }

        RecoWorker.Instance?.ScheduleUser(me.Value);
        return Ok(new { message = L("Saved: your lists are being recomputed.") });
    }

    /// <summary>The user's Reco+ page, served to Plugin Pages (HTML fragment loaded with the account's session).</summary>
    [HttpGet("UserPage")]
    [Authorize]
    [Produces("text/html")]
    public ActionResult UserPage()
    {
        var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(typeof(Plugin).Namespace + ".Web.userPage.html");
        if (s is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "no-cache";
        return File(s, "text/html; charset=utf-8");
    }
}
