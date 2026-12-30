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
public sealed partial class RecoController : RecoControllerBase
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
    private readonly AccountData _accountData;
    private readonly Microsoft.Extensions.Logging.ILogger<RecoController> _log;

    public RecoController(RecoService reco, SeerrService seerr, SecretStore secrets, Notifier notifier, CalibrationService calib, IUserManager users,
        System.Net.Http.IHttpClientFactory httpFactory, ImpressionStore impressions, IApplicationPaths paths, UserPrefsStore prefs, ActivityStore activity, RecoLedger ledger,
        AccountData accountData, Microsoft.Extensions.Logging.ILogger<RecoController> log)
    {
        _log = log;
        _accountData = accountData;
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
            checks = g?.Current().Select(c => new { check = L(c.Check), ok = c.Ok, detail = L(c.Detail) }),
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
        try
        {
            _secrets.Set(body.Name, body.Value, bound);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // nothing changed (neither on disk nor in memory): said plainly, the previous secret still in use
            Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(_log, "Reco+: could not save a secret ({Type})", ex.GetType().Name);
            return StatusCode(500, Msg("cannot write to the Reco+ data folder"));
        }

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
                message = Texts.T("connected to Seerr v{0} — {1, plural, one {# account linked} other {# accounts linked}} to Jellyfin", Lang, version, linked.Count)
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
    /// Erases data kept per account (home activity, titles shown, ledger of offers, first plays) for the given accounts or for all; on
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
        var (n, written) = _accountData.Erase(kinds, body.All ? null : users);
        Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(_log, "Reco+: personal data erased on the administrator's request ({Kinds}, {Accounts})", string.Join(", ", kinds.OrderBy(x => x, StringComparer.Ordinal)), body.All ? "all accounts" : users.Count + " account(s)");
        if (!written)
        {
            // erased in memory but not on disk: never reported as done (a restart would bring the data back)
            return StatusCode(StatusCodes.Status500InternalServerError, Msg(Texts.Pack("Erased: {0, plural, one {# data set} other {# data sets}}, not yet on disk: cannot write to the Reco+ data folder (tried again every minute).", n)));
        }

        return Ok(new { erased = n, message = L(Texts.Pack("Erased: {0, plural, one {# data set} other {# data sets}}.", n)) });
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
