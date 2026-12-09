using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Mime;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.RecoPlus.Data;
using Jellyfin.Plugin.RecoPlus.Integration;
using Jellyfin.Plugin.RecoPlus.Seerr;
using Jellyfin.Plugin.RecoPlus.Service;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Filters;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Api;

/// <summary>Request of a title of the extended mode.</summary>
public sealed class RequestBody
{
    public string MediaType { get; set; } = string.Empty;

    public int TmdbId { get; set; }
}

/// <summary>Seerr test with the form's values.</summary>
public sealed class SeerrTestBody
{
    public string? Url { get; set; }

    public string? ApiKey { get; set; }
}

/// <summary>Webhook test with the form's values.</summary>
public sealed class WebhookTestBody
{
    public Configuration.WebhookKind? Kind { get; set; }

    public string? Url { get; set; }

    public string? Token { get; set; }
}

/// <summary>Titles seen on screen / opened by the signed-in account (web interface script).</summary>
public sealed class ImpressionsBody
{
    public List<string>? Shown { get; set; }

    public List<string>? Opened { get; set; }

    /// <summary>Home activity (only when the administrator measures it): seen, opened, requested, with the row and place.</summary>
    public List<HomeActivity.Event>? Events { get; set; }
}

/// <summary>Erasure of data per account, asked by the administrator.</summary>
public sealed class EraseBody
{
    /// <summary>Accounts (identifiers); ignored if <see cref="All"/>.</summary>
    public List<string>? Accounts { get; set; }

    /// <summary>Every account.</summary>
    public bool All { get; set; }

    /// <summary>Kinds of data: « activity », « impressions », « ledger ».</summary>
    public List<string>? Kinds { get; set; }
}

/// <summary>Clues to the country reported by the signed-in account's browser (home script).</summary>
public sealed class ClientBody
{
    public string? TimeZone { get; set; }

    public List<string>? Languages { get; set; }

    /// <summary>Language of the Jellyfin interface (the page's lang attribute).</summary>
    public string? Ui { get; set; }
}

/// <summary>Settings chosen by the signed-in account on its Reco+ page.</summary>
public sealed class MeBody
{
    /// <summary>Country (« FR », « FR,BE », « * » international); empty = detected.</summary>
    public string? Region { get; set; }

    /// <summary>Titles outside the library; null = like the server.</summary>
    public bool? Extended { get; set; }

    /// <summary>Home activity measured; false = the account refuses; null = like the server.</summary>
    public bool? Activity { get; set; }
}

/// <summary>Writing a secret (never read back by the API).</summary>
public sealed class SecretBody
{
    public string Name { get; set; } = string.Empty;

    public string? Value { get; set; }

    /// <summary>Address the secret is typed for (Seerr URL or webhook URL of the form); empty = the stored one.</summary>
    public string? For { get; set; }
}

/// <summary>
/// Refuses (413) a request body announced larger than the limit, before any read; a body without an announced size is
/// cut while reading. An unreadable body (larger than the limit, or cut because the browser closed during the upload:
/// tab closed while sending the titles shown) answers with its own code (413, 400): before, the read's exception ended
/// as a 500 error and an error line in the administrator's log.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class MaxBodyAttribute(long max) : Attribute, IResourceFilter
{
    /// <summary>Largest body size, in bytes.</summary>
    public long Max { get; } = max;

    /// <inheritdoc />
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        if (context.HttpContext.Request.ContentLength > Max)
        {
            context.Result = new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);
        }
        else if (context.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } f)
        {
            f.MaxRequestBodySize = Max;
        }
    }

    /// <inheritdoc />
    public void OnResourceExecuted(ResourceExecutedContext context)
    {
        if (context.Exception is BadHttpRequestException bad && !context.ExceptionHandled)
        {
            context.Result = new StatusCodeResult(bad.StatusCode);
            context.ExceptionHandled = true;
        }
    }
}

/// <summary>The plugin's API. Everything touching the configuration requires an administrator.</summary>
[ApiController]
[Route("RecoPlus")]
public sealed class RecoController : ControllerBase
{
    /// <summary>Largest body size of an account's request (titles shown, settings, request): 64 KiB.</summary>
    private const int UserBodyLimit = 64 * 1024;

    private readonly RecoService _reco;
    private readonly SeerrService _seerr;
    private readonly SecretStore _secrets;
    private readonly Notifier _notifier;
    private readonly CalibrationService _calib;
    private readonly IUserManager _users;
    private readonly System.Net.Http.IHttpClientFactory _httpFactory;
    private readonly ImpressionStore _impressions;
    private readonly IApplicationPaths _paths;
    private readonly UserPrefsStore _prefs;
    private readonly ActivityStore _activity;
    private readonly RecoLedger _ledger;
    private readonly Microsoft.Extensions.Logging.ILogger<RecoController> _log;

    public RecoController(RecoService reco, SeerrService seerr, SecretStore secrets, Notifier notifier, CalibrationService calib, IUserManager users,
        System.Net.Http.IHttpClientFactory httpFactory, ImpressionStore impressions, IApplicationPaths paths, UserPrefsStore prefs, ActivityStore activity, RecoLedger ledger,
        Microsoft.Extensions.Logging.ILogger<RecoController> log)
    {
        _log = log;
        _prefs = prefs;
        _activity = activity;
        _ledger = ledger;
        _paths = paths;
        _impressions = impressions;
        _httpFactory = httpFactory;
        _reco = reco;
        _seerr = seerr;
        _secrets = secrets;
        _notifier = notifier;
        _calib = calib;
        _users = users;
    }

    private Guid? CurrentUser => Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var g) ? g : null;

    private string? _lang;

    /// <summary>
    /// Language of the answer's texts (« fr », « en »): the plugin's setting, otherwise the one the client gives (parameter
    /// <c>lang</c>: language of the Jellyfin interface), otherwise its browser's preferred one (Accept-Language), otherwise
    /// the server's.
    /// </summary>
    private string Lang => _lang ??= I18n.Lang(ClientLanguage(Request));

    internal static string? ClientLanguage(HttpRequest req)
    {
        if (req.Query.TryGetValue("lang", out var q) && !string.IsNullOrWhiteSpace(q.ToString()))
        {
            return q.ToString().Length <= 35 ? q.ToString() : null;
        }

        var accept = req.GetTypedHeaders().AcceptLanguage;
        return accept?.Where(a => (a.Quality ?? 1) > 0 && a.Value.HasValue && a.Value.Value != "*")
            .OrderByDescending(a => a.Quality ?? 1).Select(a => a.Value.Value).FirstOrDefault();
    }

    /// <summary>Text (packed or not) rendered in the answer's language.</summary>
    private string L(string? text) => Texts.Render(text, Lang);

    /// <summary>Error or status message (packed or not), rendered in the answer's language.</summary>
    private object Msg(string text) => new { message = L(text) };

    /// <summary>
    /// Texts of the interface in the chosen language (settings page, user page): the language, and the dictionary English
    /// key → language (empty in English, the source text; the page drops a key's context itself).
    /// </summary>
    [HttpGet("I18n")]
    [Authorize]
    public ActionResult Translations()
    {
        Response.Headers.CacheControl = "no-cache";
        // German, Spanish: their dictionary, completed with English for a text it would lack
        var dict = Lang == "en" ? new Dictionary<string, string>() : Texts.Keys.ToDictionary(k => k, k => Texts.T(k, Lang), StringComparer.Ordinal);
        return Ok(new { lang = Lang, dict });
    }

    /// <summary>Client script (extended mode row). Public, like every file of the web interface.</summary>
    [HttpGet("client.js")]
    [AllowAnonymous]
    [Produces("application/javascript")]
    public ActionResult ClientScript() => EmbeddedScript("client.js");

    /// <summary>
    /// Components shared by the configuration page and the users page (palette, token field): code without data, loaded by
    /// a script tag (without an authentication header), like <c>client.js</c>.
    /// </summary>
    [HttpGet("ui.js")]
    [AllowAnonymous]
    [Produces("application/javascript")]
    public ActionResult UiScript() => EmbeddedScript("ui.js");

    private ActionResult EmbeddedScript(string name)
    {
        var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(typeof(Plugin).Namespace + ".Web." + name);
        if (s is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "no-cache";
        return File(s, "application/javascript; charset=utf-8");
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
            track = cfg.Enabled && cfg.TrackImpressions && (cfg.Engine?.WImpression ?? 0) > 0 && r is not null,
            // home activity (measure off by default): the kinds recorded for this account, empty otherwise
            activity = cfg.Enabled && r is not null && cfg.ActivityFor(me.Value.ToString("N"), _prefs.For(me.Value.ToString("N")).Activity is false)
                ? cfg.ActivityKinds().OrderBy(x => x, StringComparer.Ordinal).ToList() : new List<string>(),
            enabled = on,
            // without Home Screen Sections: separate row, if the administrator turns it on and the main section (« For you »)
            // gets titles outside the library
            homeRow = on && cfg.StandaloneRowOn && cfg.MainSection() is { Content: not RowSource.Local } && CompatibilityGuard.Allowed(Feature.ClientScript),
            hss,
            // with HSS: composition of each row that gets titles outside the library (« » = a library card)
            layouts = on && hss ? (r?.Layouts ?? new Dictionary<string, List<string>>()).Where(kv => cfg.SourceOf(kv.Key) != RowSource.Local)
                .ToDictionary(kv => HomeScreenSectionsIntegration.Prefix + kv.Key, kv => kv.Value, StringComparer.Ordinal) : new Dictionary<string, List<string>>(),
            rowSize = Math.Clamp(cfg.RowSize, 5, 60),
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
            canRequest = on && cfg.ExtendedRequestButton && (r?.SeerrUserId ?? 0) > 0,
            // the browser's time zone and languages to report (detection of the account's country), once per session
            report = cfg.Enabled && !RecoService.IsExcluded(me.Value) && Regions.ParseSpec(cfg.Region) is null,
            // public address only: Seerr's internal address has nothing to do with users
            seerrUrl = string.IsNullOrWhiteSpace(cfg.SeerrPublicUrl) ? string.Empty : cfg.SeerrPublicUrl.TrimEnd('/'),
            // with HSS: all (each row takes its own); without: those of the separate row only, at the main section's size
            items = on ? (hss ? r?.Extended ?? new List<ExternalRec>() : ExternalRec.HomeRow(r?.Extended ?? new List<ExternalRec>(), cfg.MainSection() is { } main ? cfg.RowSizeOf(main.Id) : 0))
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
        var me = CurrentUser;
        if (me is null)
        {
            return Unauthorized();
        }

        if (!cfg.Enabled || RecoService.IsExcluded(me.Value))
        {
            return NoContent();
        }

        if ((body.Shown?.Count ?? 0) > 500 || (body.Opened?.Count ?? 0) > 500 || (body.Events?.Count ?? 0) > ActivityStore.MaxPerCall)
        {
            return BadRequest(Msg("too many titles"));
        }

        var key = me.Value.ToString("N");
        double now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        if (cfg.TrackImpressions)
        {
            _impressions.Record(key, body.Shown, body.Opened, now);
        }

        // activity: only the kinds recorded, the sections measured, an account measured; the account comes from the session token
        var kinds = cfg.ActivityKinds();
        if (body.Events is { Count: > 0 } ev && kinds.Count > 0 && cfg.ActivityFor(key, _prefs.For(key).Activity is false))
        {
            _activity.Record(cfg.ActivityPerAccount ? key : HomeActivity.Anonymous,
                ev.Where(e => e is not null && kinds.Contains(e.Kind)),
                row => (row == "Extended" ? cfg.MainSection()?.Id ?? string.Empty : HomeRows.SectionOf(row)) is var id && cfg.ActivitySection(id) ? cfg.Section(id) : null,
                cfg.ActivityPerAccount, cfg.ActivityKeepDays(), cfg.ActivityMaxPerAccount(), now);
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
        if (r is null || r.SeerrUserId <= 0)
        {
            return BadRequest(Msg("account not linked to Seerr"));
        }

        // only titles actually offered to this account can be requested this way
        if (!r.Extended.Any(e => e.MediaType == body.MediaType && e.TmdbId == body.TmdbId))
        {
            return BadRequest(Msg("title not suggested"));
        }

        try
        {
            var id = await _seerr.Client().RequestAsync(r.SeerrUserId, body.MediaType, body.TmdbId, ct).ConfigureAwait(false);
            _reco.DropExtended(me.Value, body.MediaType, body.TmdbId);
            return Ok(new { requestId = id, message = L("requested") });
        }
        catch (SeerrException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, Msg(ex.Packed));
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
        var me = CurrentUser;
        if (me is null)
        {
            return Unauthorized();
        }

        if (!cfg.Enabled || RecoService.IsExcluded(me.Value))
        {
            return NoContent();
        }

        if ((body.Languages?.Count ?? 0) > 20 || (body.TimeZone?.Length ?? 0) > 64 || (body.Ui?.Length ?? 0) > 35)
        {
            return BadRequest(Msg("invalid values"));
        }

        // new time zone or languages: the account's country may change, its lists too (grouped with its activity)
        if (_prefs.Report(me.Value.ToString("N"), body.TimeZone, body.Languages, body.Ui))
        {
            RecoWorker.Instance?.ScheduleUser(me.Value);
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
        bool open = RecoService.UserPageOpen(cfg) && !RecoService.IsExcluded(me.Value);
        return Ok(new
        {
            open,
            region = new
            {
                canSet = open && RecoService.UserPageOffers(cfg).Region,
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
                canSet = open && RecoService.UserPageOffers(cfg).Extended && _seerr.Configured,
                server = cfg.ExtendedEnabled && _seerr.Configured,
                mine = cfg.UserCanSetExtended ? p.Extended : null,
            },
            activity = new
            {
                canSet = open && RecoService.UserPageOffers(cfg).Activity,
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

        if (!RecoService.UserPageOpen(cfg) || RecoService.IsExcluded(me.Value))
        {
            return StatusCode(StatusCodes.Status403Forbidden, Msg("settings closed by the administrator"));
        }

        if (!_prefs.Set(me.Value.ToString("N"), body.Region, body.Extended, cfg.UserCanSetRegion, cfg.UserCanSetExtended))
        {
            return BadRequest(Msg("unknown country"));
        }

        if (RecoService.UserPageOffers(cfg).Activity)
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

    // ------------------------------------------------------------------ administration

    /// <summary>Full status for the configuration page (without any secret).</summary>
    [HttpGet("Status")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Status()
    {
        var g = CompatibilityGuard.Instance;
        var e = _reco.Status;
        var rep = _calib.Report;
        return Ok(new
        {
            version = typeof(Plugin).Assembly.GetName().Version?.ToString(),
            lang = Lang,
            engine = new
            {
                e.LastFullRun,
                e.LastFullRunSeconds,
                e.LastUserRun,
                e.UsersWithRecs,
                e.LastError,
                PlaybackReporting = L(e.PlaybackReporting),
                Seerr = L(e.Seerr),
                JellyfinEnhanced = L(e.JellyfinEnhanced),
                TmdbLibrary = L(e.TmdbLibrary),
                TmdbLists = L(e.TmdbLists),
                e.TmdbListCounts,
                e.Measure,
                e.Activity,
                e.ExternalTitles,
                e.Running,
            },
            alerts = _notifier.Active.Select(a => new { a.Key, Title = L(a.Title), Message = L(a.Message), a.At }),
            // missing plugins a configured part depends on: at the top of the page, on every tab
            dependencies = Dependencies.Current(Plugin.Instance!.Configuration).Select(w => new { w.Key, Title = L(w.Title), Message = L(w.Message) }),
            checks = g?.Checks.ToList().Select(c => new { check = L(c.Check), ok = c.Ok, detail = L(c.Detail) }),
            disabled = g?.Disabled.ToDictionary(kv => L(CompatibilityGuard.Label(kv.Key)), kv => L(kv.Value)),
            hss = L(HomeScreenSectionsIntegration.State),
            userPage = L(PluginPagesIntegration.State),
            // setup assistant: Home Screen Sections installed, on, Reco+ rows in its table
            hssSetup = HomeScreenSectionsIntegration.Setup(Plugin.Instance!.Configuration),
            seerrEnabled = Plugin.Instance!.Configuration.SeerrEnabled,
            // valid country codes (page: an unknown code typed is reported under its field)
            countries = Regions.Countries,
            seerrOk = _seerr.Configured && _seerr.Last.Ok,
            secrets = new
            {
                seerrApiKey = L(_secrets.BoundElsewhere(SecretStore.SeerrApiKey, Plugin.Instance!.Configuration.SeerrUrl) ? Texts.Pack("set for another address: enter it again") : _secrets.Describe(SecretStore.SeerrApiKey)),
                webhookUrl = L(_secrets.Get(SecretStore.WebhookUrl) is null ? "not set" : "set"),
                webhookToken = L(_secrets.BoundElsewhere(SecretStore.WebhookToken, _secrets.Get(SecretStore.WebhookUrl)) ? Texts.Pack("set for another address: enter it again") : _secrets.Describe(SecretStore.WebhookToken)),
            },
            calibration = new
            {
                running = _calib.Running,
                progress = _calib.Progress,
                error = L(_calib.Error),
                at = _calib.ReportAt,
                report = rep is null ? null : new
                {
                    current = new { hit10 = rep.Current.Hit10, hit20 = rep.Current.Hit20, gain = rep.Current.Gain, events = rep.Current.Events, accounts = rep.Current.Accounts },
                    proposed = new { hit10 = rep.Proposed.Hit10, hit20 = rep.Proposed.Hit20, gain = rep.Proposed.Gain },
                    folds = rep.Folds,
                    minGain = rep.MinGain,
                    cvDelta = rep.CvDelta,
                    ciLow = rep.DeltaCi.Low,
                    ciHigh = rep.DeltaCi.High,
                    recommended = rep.Recommended,
                    verdict = rep.VerdictIn(Lang),
                    steps = rep.Steps.Where(s => s.Kept).Select(s => new { Parameter = L(s.Parameter), Value = L(s.Value), s.Hit10, s.Hit20, s.Kept }),
                    settings = rep.ProposedSettings,
                    method = rep.Method.ToString(),
                    methods = rep.Methods.Select(m => new
                    {
                        method = m.Method.ToString(),
                        name = L(m.Name),
                        gain = m.Result.Gain,
                        cvDelta = m.CvDelta,
                        ciLow = m.Ci.Low,
                        ciHigh = m.Ci.High,
                        sufficiency = L(m.Sufficiency),
                        recommended = m.Recommended,
                        noChange = m.NoChange,
                        fitPath = m.FitPath,
                        cvPath = m.CvPath,
                        picked = m.Picked,
                    }),
                },
            },
            canRollback = Plugin.Instance!.Configuration.PreviousEngine is not null,
            users = _users.GetUsers().Select(u => new { id = u.Id.ToString("N"), name = u.Username, ready = _reco.For(u.Id) is not null }),
        });
    }

    /// <summary>Library genres (choice of the excluded genres).</summary>
    [HttpGet("Genres")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Genres() => Ok(_reco.Genres());

    /// <summary>Library values for the filters of custom sections (libraries, genres, countries…).</summary>
    [HttpGet("Facets")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Facets() => Ok(_reco.Facets());

    /// <summary>
    /// Default sections (rows from before 1.5.0, historical identifiers), in order: templates of « Add a section » and
    /// content of « Reset the sections to default ». A single source of truth: <see cref="HomeSection.Presets"/>.
    /// </summary>
    [HttpGet("Sections/Presets")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult SectionPresets() => Ok(HomeSection.Presets());

    /// <summary>Blank template of « Add a section » (<see cref="HomeSection.Blank"/>).</summary>
    [HttpGet("Sections/Blank")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult SectionBlank() => Ok(HomeSection.Blank());

    /// <summary>Preview of an account's first 20 titles.</summary>
    [HttpGet("Preview")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Preview([FromQuery] Guid userId)
    {
        var r = _reco.For(userId);
        // home row of each title outside the library (its title as configured)
        var cfg = Plugin.Instance!.Configuration;
        string RowOf(ExternalRec e) => e.Row.Length == 0 ? " · " + Texts.T("in no row", Lang)
            : " · " + Texts.T("row “{0}”", Lang, HomeScreenSectionsIntegration.DisplayTitle(cfg, e.Row, r?.RowAnchors.GetValueOrDefault(e.Row), Lang));
        string Why(ExternalRec e) => string.IsNullOrEmpty(e.Reason) ? Texts.T("Because you liked {0}", Lang, e.Because) : L(e.Reason);
        return Ok(new
        {
            items = _reco.Preview(userId, Lang),
            extended = r?.Extended.Take(30).Select(e => $"{e.Name} ({e.Year}) — {Why(e)}{(cfg.AnyExternalRow() ? RowOf(e) : string.Empty)}"),
            rows = _reco.PreviewRows(userId, Lang),
            cards = _reco.PreviewCards(userId, Lang),
            // what the suggestions (banners) and the movie recommendations read for this account
            feeds = _reco.PreviewFeeds(userId, Lang),
            // Reco+ rows Home Screen Sections does not show to this account (its own choice, or missing from the table)
            hiddenRows = HiddenRows(cfg, userId),
            sources = r?.Sources,
            computedAt = r?.ComputedAt,
        });
    }

    /// <summary>Titles of the declared Reco+ rows that Home Screen Sections does not show to the account; empty without HSS.</summary>
    private List<string> HiddenRows(Configuration.PluginConfiguration cfg, Guid userId)
    {
        if (!HomeScreenSectionsIntegration.Registered || HomeScreenSectionsIntegration.EnabledFor(HttpContext.RequestServices, userId) is not { } shown)
        {
            return new List<string>();
        }

        return HomeScreenSectionsIntegration.Sections(cfg, Lang).Where(x => !shown.Contains(x.Row)).Select(x => x.Title).Distinct().ToList();
    }

    /// <summary>
    /// Live log (Log tab, developer mode): entries written since the cursor in Jellyfin's log, Reco+'s only or all, secrets
    /// masked.
    /// </summary>
    [HttpGet("Logs")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Logs([FromQuery] string? cursor, [FromQuery] bool all = false)
    {
        if (cursor is { Length: > 300 })
        {
            return BadRequest(Msg("invalid cursor"));
        }

        try
        {
            var c = LogTail.Read(_paths.LogDirectoryPath, cursor, all);
            return Ok(new { cursor = c.Cursor, file = c.File, entries = c.Entries.Select(e => new { t = e.Time, l = e.Level, c = e.Category, m = e.Message }) });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Ok(new { cursor, file = string.Empty, entries = Array.Empty<object>(), error = Texts.T("log unreadable ({0})", Lang, ex.GetType().Name) });
        }
    }

    /// <summary>Full computation right away (in the background).</summary>
    [HttpPost("Recompute")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Recompute()
    {
        RecoWorker.Instance?.ScheduleAll(TimeSpan.Zero);   // → scheduled task « Compute recommendations »
        return Accepted();
    }

    /// <summary>
    /// Setup assistant: adds the Reco+ rows to the Home Screen Sections table (and turns it on), as the administrator would in
    /// its configuration. Rows already there do not move.
    /// </summary>
    [HttpPost("HomeSections/Setup")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult HomeSectionsSetup()
    {
        try
        {
            int n = HomeScreenSectionsIntegration.AddRowsToAdminTable(Plugin.Instance!.Configuration);
            HomeScreenSectionsIntegration.Instance?.EnableNewRows();   // also for the accounts that have their own choice
            return Ok(new { added = n, message = L(n > 0 ? Texts.Pack("{0} Reco+ rows added to Home Screen Sections", n) : "the Reco+ rows were already in Home Screen Sections") });
        }
        catch (Exception ex) when (ex is InvalidOperationException or TargetInvocationException or InvalidCastException or ArgumentException or MemberAccessException or MissingMethodException)
        {
            return Ok(new { added = -1, message = L(Texts.Pack("Home Screen Sections could not be configured: {0}", (ex.InnerException ?? ex).Message)) });
        }
    }

    /// <summary>Runs the compatibility checks again.</summary>
    [HttpPost("Checks")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Checks()
    {
        CompatibilityGuard.Instance?.RunChecks();
        return NoContent();
    }

    /// <summary>Sets or erases a secret.</summary>
    [HttpPost("Secret")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Secret([FromBody] SecretBody body)
    {
        if (body.Name is not (SecretStore.SeerrApiKey or SecretStore.WebhookUrl or SecretStore.WebhookToken))
        {
            return BadRequest(Msg("unknown secret"));
        }

        if (body.Value is { Length: > 2048 })
        {
            return BadRequest(Msg("value too long"));
        }

        // Seerr key and webhook token: bound to the address they are typed for (never sent to another)
        var forUrl = string.IsNullOrWhiteSpace(body.For) ? null : body.For.Trim();
        string? bound = body.Name switch
        {
            SecretStore.SeerrApiKey => forUrl ?? Plugin.Instance!.Configuration.SeerrUrl,
            SecretStore.WebhookToken => forUrl ?? _secrets.Get(SecretStore.WebhookUrl),
            _ => null,
        };
        _secrets.Set(body.Name, body.Value, bound);
        return Ok(new { state = L(_secrets.Describe(body.Name)) });
    }

    /// <summary>
    /// Tests Seerr with the values typed on the page (without saving them): the form's URL, the key typed or, lacking it,
    /// the key already stored.
    /// </summary>
    [HttpPost("TestSeerr")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult> TestSeerr([FromBody] SeerrTestBody body, CancellationToken ct)
    {
        var saved = Plugin.Instance!.Configuration.SeerrUrl;
        var url = string.IsNullOrWhiteSpace(body.Url) ? saved : body.Url.Trim();
        // the stored key goes only to the URL it was typed for: never to an address typed
        var key = string.IsNullOrWhiteSpace(body.ApiKey) ? _secrets.GetFor(SecretStore.SeerrApiKey, url) : body.ApiKey.Trim();
        if (key is null && _secrets.Get(SecretStore.SeerrApiKey) is not null)
        {
            return Ok(new { ok = false, message = L("new URL: also enter the key (the saved key is only sent to the saved URL)") });
        }

        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(key))
        {
            return Ok(new { ok = false, message = L("Missing URL or key") });
        }

        try
        {
            var http = _httpFactory.CreateClient(SeerrClient.HttpName);
            http.Timeout = TimeSpan.FromSeconds(15);
            http.MaxResponseContentBufferSize = SeerrClient.MaxResponseBytes;
            var cl = new SeerrClient(http, url, key);
            var version = await cl.CheckAsync(ct).ConfigureAwait(false);
            var users = await cl.UsersAsync(ct).ConfigureAwait(false);
            var linked = users.Select(u => u.JellyfinUserId).ToHashSet(StringComparer.Ordinal);
            var unmapped = _users.GetUsers().Where(u => !linked.Contains(u.Id.ToString("N"))).Select(u => u.Username).ToList();
            return Ok(new
            {
                ok = true,
                message = Texts.T("connected to Seerr v{0} — {1} account(s) linked to Jellyfin", Lang, version, linked.Count)
                          + (unmapped.Count > 0 ? Texts.T("; without a Seerr account: {0}", Lang, string.Join(", ", unmapped.Take(10)) + (unmapped.Count > 10 ? "…" : string.Empty)) : string.Empty),
            });
        }
        catch (Exception ex) when (ex is SeerrException or System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return Ok(new { ok = false, message = L(ex is TaskCanceledException ? "no response (URL unreachable from the Jellyfin server?)" : SeerrException.TextOf(ex)) });
        }
    }

    /// <summary>Sends a test notification with the values typed (without saving them).</summary>
    [HttpPost("TestWebhook")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult> TestWebhook([FromBody] WebhookTestBody body)
    {
        // the stored token goes only to the stored URL
        if (string.IsNullOrWhiteSpace(body.Token) && !string.IsNullOrWhiteSpace(body.Url) && _secrets.Get(SecretStore.WebhookToken) is not null
            && _secrets.GetFor(SecretStore.WebhookToken, body.Url) is null)
        {
            return Ok(new { ok = false, message = L("new URL: also enter the token (the saved token is only sent to the saved URL)") });
        }

        var state = await _notifier.SendWebhookAsync("test", Texts.T("Reco+ test notification.", Lang), body.Kind, body.Url, body.Token).ConfigureAwait(false);
        return Ok(new { ok = state == Notifier.Sent, message = L(state) });
    }

    /// <summary>Starts calibration.</summary>
    [HttpPost("Calibration/Start")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult CalibrationStart()
    {
        if (_calib.Running)
        {
            return Conflict(Msg("already running"));
        }

        _calib.Start();
        return Accepted();
    }

    /// <summary>
    /// History available for calibration: number of cases and, for each method, whether it is enough (warning of the
    /// configuration page). Reads the history only, nothing is computed.
    /// </summary>
    [HttpGet("Calibration/Data")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult> CalibrationData(CancellationToken ct)
    {
        int n = await _calib.CaseCountAsync(ct).ConfigureAwait(false);
        return Ok(new
        {
            cases = n,
            methods = Enum.GetValues<CalibrationMethod>().ToDictionary(m => m.ToString(), m =>
            {
                var (level, message) = Calibrator.Sufficiency(m, n);
                return new { level, label = L(level), message = L(message) };
            }),
        });
    }

    /// <summary>
    /// Pseudonymized calibration dataset (accounts u01, u02…), to evaluate it off the server: exactly the calibration's
    /// data. Read-only; Seerr is not queried (last read and cache).
    /// </summary>
    [HttpGet("Calibration/Export")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult> ExportCalibration(CancellationToken ct)
    {
        var ds = await _reco.BuildCalibrationDatasetAsync(ct).ConfigureAwait(false);
        var ms = new MemoryStream();
        Data.CalibrationExport.Write(ds, ms);
        ms.Position = 0;
        Response.Headers.CacheControl = "no-store";
        return File(ms, "application/json", "reco-calibration-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmm", System.Globalization.CultureInfo.InvariantCulture) + ".json");
    }

    /// <summary>
    /// Pseudonymized home activity (accounts u01, u02… in an order unrelated to the names), with each section's settings
    /// by fingerprint, to analyse it off the server.
    /// </summary>
    [HttpGet("Activity/Export")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult ExportActivity()
    {
        var events = _activity.Snapshot();
        var names = events.Keys.Where(k => k != HomeActivity.Anonymous).OrderBy(k => k, StringComparer.Ordinal)
            .Select((k, i) => (k, n: "u" + (i + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture))).ToDictionary(x => x.k, x => x.n, StringComparer.Ordinal);
        var body = new
        {
            format = 1,
            exported = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            settings = _activity.Settings().ToDictionary(kv => kv.Key, kv => new { section = kv.Value.Section, first = kv.Value.First, settings = JsonDocument.Parse(kv.Value.Json).RootElement }, StringComparer.Ordinal),
            accounts = events.ToDictionary(kv => names.GetValueOrDefault(kv.Key, "totals"), kv => kv.Value, StringComparer.Ordinal),
        };
        Response.Headers.CacheControl = "no-store";
        return File(JsonSerializer.SerializeToUtf8Bytes(body), "application/json", "reco-activity-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmm", System.Globalization.CultureInfo.InvariantCulture) + ".json");
    }

    /// <summary>
    /// Erases data kept per account (home activity, titles shown, ledger of offers) for the given accounts or for all; on
    /// disk right away. Jellyfin's history is never touched.
    /// </summary>
    [HttpPost("Activity/Erase")]
    [MaxBody(UserBodyLimit)]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult EraseData([FromBody] EraseBody body)
    {
        var kinds = (body.Kinds ?? new List<string>()).ToHashSet(StringComparer.Ordinal);
        var users = (body.Accounts ?? new List<string>()).Select(a => Guid.TryParse(a, out var g) ? g.ToString("N") : null).OfType<string>().Distinct().ToList();
        if (kinds.Count == 0 || (!body.All && users.Count == 0))
        {
            return BadRequest(Msg("nothing to erase"));
        }

        // totals without an account (« totals only » mode): erased only with « every account »
        int n = 0;
        n += kinds.Contains("activity") ? (body.All ? _activity.ForgetAll() : _activity.ForgetUsers(users)) : 0;
        n += kinds.Contains("impressions") ? (body.All ? _impressions.ForgetAll() : _impressions.ForgetUsers(users)) : 0;
        n += kinds.Contains("ledger") ? (body.All ? _ledger.ForgetAll() : _ledger.ForgetUsers(users)) : 0;
        Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(_log, "Reco+: personal data erased on the administrator's request ({Kinds}, {Accounts})", string.Join(", ", kinds.OrderBy(x => x, StringComparer.Ordinal)), body.All ? "all accounts" : users.Count + " account(s)");
        return Ok(new { erased = n, message = L(Texts.Pack("Erased: {0} data set(s).", n)) });
    }

    /// <summary>Stops calibration.</summary>
    [HttpPost("Calibration/Cancel")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult CalibrationCancel()
    {
        _calib.Cancel();
        return NoContent();
    }

    /// <summary>Applies the proposed setting (the current one is kept to go back).</summary>
    [HttpPost("Calibration/Apply")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult CalibrationApply()
    {
        var rep = _calib.Report;
        if (rep is null)
        {
            return BadRequest(Msg("no calibration"));
        }

        var p = Plugin.Instance!;
        p.Configuration.PreviousEngine = p.Configuration.Engine.Clone();
        p.Configuration.Engine = rep.ProposedSettings.Sanitized();
        p.SaveConfiguration();
        return Ok(Msg("applied; “Recompute” for all accounts now, otherwise each one at its next activity"));
    }

    /// <summary>Goes back to the previous setting.</summary>
    [HttpPost("Calibration/Rollback")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult CalibrationRollback()
    {
        var p = Plugin.Instance!;
        if (p.Configuration.PreviousEngine is null)
        {
            return BadRequest(Msg("nothing to restore"));
        }

        (p.Configuration.Engine, p.Configuration.PreviousEngine) = (p.Configuration.PreviousEngine, p.Configuration.Engine);
        p.SaveConfiguration();
        return Ok(Msg("previous settings restored; “Recompute” for all accounts now"));
    }

    /// <summary>Resets the engine settings to default.</summary>
    [HttpPost("Engine/Reset")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult EngineReset()
    {
        var p = Plugin.Instance!;
        p.Configuration.PreviousEngine = p.Configuration.Engine.Clone();
        p.Configuration.Engine = new EngineSettings();
        p.SaveConfiguration();
        return Ok(Msg("default settings; “Recompute” for all accounts now"));
    }
}
