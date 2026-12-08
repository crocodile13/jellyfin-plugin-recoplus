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

/// <summary>Demande d'un titre du mode étendu.</summary>
public sealed class RequestBody
{
    public string MediaType { get; set; } = string.Empty;

    public int TmdbId { get; set; }
}

/// <summary>Test de Seerr avec les valeurs du formulaire.</summary>
public sealed class SeerrTestBody
{
    public string? Url { get; set; }

    public string? ApiKey { get; set; }
}

/// <summary>Test du webhook avec les valeurs du formulaire.</summary>
public sealed class WebhookTestBody
{
    public Configuration.WebhookKind? Kind { get; set; }

    public string? Url { get; set; }

    public string? Token { get; set; }
}

/// <summary>Titres vus à l'écran / ouverts par le compte connecté (script de l'interface web).</summary>
public sealed class ImpressionsBody
{
    public List<string>? Shown { get; set; }

    public List<string>? Opened { get; set; }

    /// <summary>Activité de l'accueil (seulement quand l'administrateur la mesure) : vu, ouvert, demandé, avec la rangée et la place.</summary>
    public List<HomeActivity.Event>? Events { get; set; }
}

/// <summary>Effacement de données par compte, demandé par l'administrateur.</summary>
public sealed class EraseBody
{
    /// <summary>Comptes (identifiants) ; ignoré si <see cref="All"/>.</summary>
    public List<string>? Accounts { get; set; }

    /// <summary>Tous les comptes.</summary>
    public bool All { get; set; }

    /// <summary>Sortes de données : « activity », « impressions », « ledger ».</summary>
    public List<string>? Kinds { get; set; }
}

/// <summary>Indices du pays signalés par le navigateur du compte connecté (script de l'accueil).</summary>
public sealed class ClientBody
{
    public string? TimeZone { get; set; }

    public List<string>? Languages { get; set; }

    /// <summary>Langue de l'interface Jellyfin (attribut lang de la page).</summary>
    public string? Ui { get; set; }
}

/// <summary>Réglages choisis par le compte connecté dans sa page Reco+.</summary>
public sealed class MeBody
{
    /// <summary>Pays (« FR », « FR,BE », « * » international) ; vide = détecté.</summary>
    public string? Region { get; set; }

    /// <summary>Titres hors bibliothèque ; null = comme le serveur.</summary>
    public bool? Extended { get; set; }

    /// <summary>Activité de l'accueil mesurée ; faux = le compte refuse ; null = comme le serveur.</summary>
    public bool? Activity { get; set; }
}

/// <summary>Écriture d'un secret (jamais relu par l'API).</summary>
public sealed class SecretBody
{
    public string Name { get; set; } = string.Empty;

    public string? Value { get; set; }

    /// <summary>Adresse pour laquelle le secret est saisi (URL de Seerr ou du webhook du formulaire) ; vide = celle enregistrée.</summary>
    public string? For { get; set; }
}

/// <summary>
/// Refuse (413) un corps de requête annoncé plus grand que la limite, avant toute lecture ; un corps sans taille annoncée est
/// coupé à la lecture. Un corps illisible (plus grand que la limite, ou coupé parce que le navigateur s'est fermé pendant
/// l'envoi : onglet fermé pendant l'envoi des titres montrés) répond par son propre code (413, 400) : avant, l'exception
/// de la lecture finissait en erreur 500 et en ligne d'erreur dans le journal de l'administrateur.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class MaxBodyAttribute(long max) : Attribute, IResourceFilter
{
    /// <summary>Taille maximale du corps, en octets.</summary>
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

/// <summary>API du plugin. Tout ce qui touche à la configuration exige un administrateur.</summary>
[ApiController]
[Route("RecoPlus")]
public sealed class RecoController : ControllerBase
{
    /// <summary>Taille maximale du corps d'une requête d'un compte (titres montrés, réglages, demande) : 64 Kio.</summary>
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
    /// Langue des textes de la réponse (« fr », « en ») : réglage du plugin, sinon celle que le client indique (paramètre
    /// <c>lang</c> : langue de l'interface Jellyfin), sinon la préférée de son navigateur (Accept-Language), sinon celle
    /// du serveur.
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

    /// <summary>Texte (emballé ou non) rendu dans la langue de la réponse.</summary>
    private string L(string? text) => Texts.Render(text, Lang);

    /// <summary>Message d'erreur ou d'état (emballé ou non), rendu dans la langue de la réponse.</summary>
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

    /// <summary>Script client (rangée du mode étendu). Public, comme tout fichier de l'interface web.</summary>
    [HttpGet("client.js")]
    [AllowAnonymous]
    [Produces("application/javascript")]
    public ActionResult ClientScript() => EmbeddedScript("client.js");

    /// <summary>
    /// Composants communs à la page de configuration et à la page des utilisateurs (palette, champ à jetons) : du code
    /// sans donnée, chargé par une balise script (sans en-tête d'authentification), comme <c>client.js</c>.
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

    /// <summary>Mode étendu du compte connecté.</summary>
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
        // titre de chaque rangée Reco+ tel que configuré, dans la langue du compte (effet immédiat dans le client web),
        // et pour les rangées « Parce que … » le titre aimé de ce compte
        var rowTitles = HomeScreenSectionsIntegration.Sections(cfg, Lang).ToDictionary(x => x.Id, x => x.Title, StringComparer.Ordinal);
        foreach (var (row, anchor) in r?.RowAnchors ?? new Dictionary<string, string>())
        {
            rowTitles[HomeScreenSectionsIntegration.Prefix + row] = HomeScreenSectionsIntegration.DisplayTitle(cfg, row, anchor, Lang);
        }

        return Ok(new
        {
            rowTitles = cfg.Enabled ? rowTitles : new Dictionary<string, string>(),
            // affichages comptés seulement si le compte reçoit des recommandations Reco+
            track = cfg.Enabled && cfg.TrackImpressions && (cfg.Engine?.WImpression ?? 0) > 0 && r is not null,
            // activité de l'accueil (mesure coupée par défaut) : les sortes notées pour ce compte, vide sinon
            activity = cfg.Enabled && r is not null && cfg.ActivityFor(me.Value.ToString("N"), _prefs.For(me.Value.ToString("N")).Activity is false)
                ? cfg.ActivityKinds().OrderBy(x => x, StringComparer.Ordinal).ToList() : new List<string>(),
            enabled = on,
            // sans Home Screen Sections : rangée à part, si l'administrateur l'allume et que la section principale (« Pour
            // toi ») reçoit des titres hors bibliothèque
            homeRow = on && cfg.StandaloneRowOn && cfg.MainSection() is { Content: not RowSource.Local } && CompatibilityGuard.Allowed(Feature.ClientScript),
            hss,
            // avec HSS : composition de chaque rangée qui reçoit des titres hors bibliothèque (« » = carte de la bibliothèque)
            layouts = on && hss ? (r?.Layouts ?? new Dictionary<string, List<string>>()).Where(kv => cfg.SourceOf(kv.Key) != RowSource.Local)
                .ToDictionary(kv => HomeScreenSectionsIntegration.Prefix + kv.Key, kv => kv.Value, StringComparer.Ordinal) : new Dictionary<string, List<string>>(),
            rowSize = Math.Clamp(cfg.RowSize, 5, 60),
            // taille propre de chaque rangée composée (une section personnalisée peut avoir la sienne)
            rowSizes = on && hss ? (r?.Layouts ?? new Dictionary<string, List<string>>()).Keys.Where(k => cfg.SourceOf(k) != RowSource.Local)
                .ToDictionary(k => HomeScreenSectionsIntegration.Prefix + k, cfg.RowSizeOf, StringComparer.Ordinal) : new Dictionary<string, int>(),
            title = HomeScreenSectionsIntegration.ExtendedTitle(cfg, Lang),
            // textes du script de l'accueil
            texts = new
            {
                request = Texts.T("Demander", Lang),
                requested = Texts.T("✓ demandé", Lang),
                failed = Texts.T("Demande impossible", Lang),
                series = Texts.T("série", Lang),
                because = Texts.T("Parce que tu as aimé {0}", Lang),
                title = HomeScreenSectionsIntegration.ExtendedTitle(cfg, Lang),
            },
            canRequest = on && cfg.ExtendedRequestButton && (r?.SeerrUserId ?? 0) > 0,
            // fuseau et langues du navigateur à signaler (détection du pays du compte), une fois par session
            report = cfg.Enabled && !RecoService.IsExcluded(me.Value) && Regions.ParseSpec(cfg.Region) is null,
            // adresse publique seulement : l'adresse interne de Seerr n'a rien à faire chez les utilisateurs
            seerrUrl = string.IsNullOrWhiteSpace(cfg.SeerrPublicUrl) ? string.Empty : cfg.SeerrPublicUrl.TrimEnd('/'),
            // avec HSS : tous (chaque rangée prend les siens) ; sans : ceux de la rangée à part seulement, à la taille de la section principale
            items = on ? (hss ? r?.Extended ?? new List<ExternalRec>() : ExternalRec.HomeRow(r?.Extended ?? new List<ExternalRec>(), cfg.MainSection() is { } main ? cfg.RowSizeOf(main.Id) : 0))
                .Select(e => e.In(Lang)).ToList() : new List<ExternalRec>(),
            // pourquoi chaque titre de la bibliothèque des rangées est proposé (fiche du titre), dans la langue du compte
            reasons = cfg.Enabled && r is not null ? r.Reasons.ToDictionary(kv => kv.Key, kv => L(kv.Value), StringComparer.Ordinal) : new Dictionary<string, string>(),
        });
    }

    /// <summary>
    /// Ce que le compte connecté a vu à l'écran dans une rangée Reco+ (carte visible au moins une seconde) et ce qu'il a
    /// ouvert. Rien n'est compté pour un autre compte : l'identité vient du jeton de session.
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
            return BadRequest(Msg("trop de titres"));
        }

        var key = me.Value.ToString("N");
        double now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        if (cfg.TrackImpressions)
        {
            _impressions.Record(key, body.Shown, body.Opened, now);
        }

        // activité : seulement les sortes notées, les sections mesurées, un compte mesuré ; le compte vient du jeton de session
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

    /// <summary>Demande un titre du mode étendu, au nom du compte connecté (ses droits et quotas Seerr).</summary>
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
            return BadRequest(Msg("demandes désactivées"));
        }

        var r = _reco.For(me.Value);
        if (r is null || r.SeerrUserId <= 0)
        {
            return BadRequest(Msg("compte non lié à Seerr"));
        }

        // seuls les titres effectivement proposés à ce compte peuvent être demandés par cette voie
        if (!r.Extended.Any(e => e.MediaType == body.MediaType && e.TmdbId == body.TmdbId))
        {
            return BadRequest(Msg("titre non proposé"));
        }

        try
        {
            var id = await _seerr.Client().RequestAsync(r.SeerrUserId, body.MediaType, body.TmdbId, ct).ConfigureAwait(false);
            _reco.DropExtended(me.Value, body.MediaType, body.TmdbId);
            return Ok(new { requestId = id, message = L("demandé") });
        }
        catch (SeerrException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, Msg(ex.Packed));
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            return StatusCode(StatusCodes.Status502BadGateway, Msg("Seerr injoignable"));
        }
    }

    /// <summary>
    /// Fuseau horaire et langues du navigateur du compte connecté, pour détecter son pays : rien d'autre (ni adresse, ni
    /// appareil), seulement pour ce compte (identité du jeton de session), valeurs vérifiées.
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
            return BadRequest(Msg("valeurs invalides"));
        }

        // fuseau ou langues nouveaux : le pays du compte peut changer, ses listes aussi (regroupé avec son activité)
        if (_prefs.Report(me.Value.ToString("N"), body.TimeZone, body.Languages, body.Ui))
        {
            RecoWorker.Instance?.ScheduleUser(me.Value);
        }

        return NoContent();
    }

    /// <summary>
    /// Réglages du compte connecté (sa page Reco+) : ceux que l'administrateur lui ouvre, leur valeur, et le pays retenu
    /// avec les indices qui l'ont désigné.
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
                // ce que donnerait « automatique » : pays fixé par l'administrateur, sinon détecté, sinon le repli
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

    /// <summary>Enregistre les réglages du compte connecté (seulement ceux que l'administrateur lui ouvre) ; recalcule ses listes.</summary>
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
            return StatusCode(StatusCodes.Status403Forbidden, Msg("réglages fermés par l'administrateur"));
        }

        if (!_prefs.Set(me.Value.ToString("N"), body.Region, body.Extended, cfg.UserCanSetRegion, cfg.UserCanSetExtended))
        {
            return BadRequest(Msg("pays inconnu"));
        }

        if (RecoService.UserPageOffers(cfg).Activity)
        {
            _prefs.SetActivity(me.Value.ToString("N"), body.Activity);
        }

        RecoWorker.Instance?.ScheduleUser(me.Value);
        return Ok(new { message = L("Enregistré : vos listes se recalculent.") });
    }

    /// <summary>Page Reco+ de l'utilisateur, servie à Plugin Pages (fragment HTML chargé avec la session du compte).</summary>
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

    /// <summary>État complet pour la page de configuration (sans aucun secret).</summary>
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
            // plugins manquants dont une partie réglée dépend : en tête de la page, sur chaque onglet
            dependencies = Dependencies.Current(Plugin.Instance!.Configuration).Select(w => new { w.Key, Title = L(w.Title), Message = L(w.Message) }),
            checks = g?.Checks.ToList().Select(c => new { check = L(c.Check), ok = c.Ok, detail = L(c.Detail) }),
            disabled = g?.Disabled.ToDictionary(kv => L(CompatibilityGuard.Label(kv.Key)), kv => L(kv.Value)),
            hss = L(HomeScreenSectionsIntegration.State),
            userPage = L(PluginPagesIntegration.State),
            // assistant de mise en route : Home Screen Sections installé, activé, rangées Reco+ dans son tableau
            hssSetup = HomeScreenSectionsIntegration.Setup(Plugin.Instance!.Configuration),
            seerrEnabled = Plugin.Instance!.Configuration.SeerrEnabled,
            // codes pays valides (page : un code saisi inconnu est signalé sous son champ)
            countries = Regions.Countries,
            seerrOk = _seerr.Configured && _seerr.Last.Ok,
            secrets = new
            {
                seerrApiKey = L(_secrets.BoundElsewhere(SecretStore.SeerrApiKey, Plugin.Instance!.Configuration.SeerrUrl) ? Texts.Pack("défini pour une autre adresse : à saisir à nouveau") : _secrets.Describe(SecretStore.SeerrApiKey)),
                webhookUrl = L(_secrets.Get(SecretStore.WebhookUrl) is null ? "non défini" : "défini"),
                webhookToken = L(_secrets.BoundElsewhere(SecretStore.WebhookToken, _secrets.Get(SecretStore.WebhookUrl)) ? Texts.Pack("défini pour une autre adresse : à saisir à nouveau") : _secrets.Describe(SecretStore.WebhookToken)),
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

    /// <summary>Genres de la bibliothèque (choix des genres exclus).</summary>
    [HttpGet("Genres")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Genres() => Ok(_reco.Genres());

    /// <summary>Valeurs de la bibliothèque pour les filtres des sections personnalisées (bibliothèques, genres, pays…).</summary>
    [HttpGet("Facets")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Facets() => Ok(_reco.Facets());

    /// <summary>
    /// Sections par défaut (rangées d'avant 1.5.0, identifiants historiques), dans l'ordre : modèles de « Ajouter une
    /// section » et contenu de « Remettre les sections par défaut ». Une seule source de vérité : <see cref="HomeSection.Presets"/>.
    /// </summary>
    [HttpGet("Sections/Presets")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult SectionPresets() => Ok(HomeSection.Presets());

    /// <summary>Modèle vierge de « Ajouter une section » (<see cref="HomeSection.Blank"/>).</summary>
    [HttpGet("Sections/Blank")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult SectionBlank() => Ok(HomeSection.Blank());

    /// <summary>Aperçu des 20 premiers titres d'un compte.</summary>
    [HttpGet("Preview")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Preview([FromQuery] Guid userId)
    {
        var r = _reco.For(userId);
        // rangée d'accueil de chaque titre hors bibliothèque (son titre tel que configuré)
        var cfg = Plugin.Instance!.Configuration;
        string RowOf(ExternalRec e) => e.Row.Length == 0 ? " · " + Texts.T("sur aucune rangée", Lang)
            : " · " + Texts.T("rangée « {0} »", Lang, HomeScreenSectionsIntegration.DisplayTitle(cfg, e.Row, r?.RowAnchors.GetValueOrDefault(e.Row), Lang));
        string Why(ExternalRec e) => string.IsNullOrEmpty(e.Reason) ? Texts.T("Parce que tu as aimé {0}", Lang, e.Because) : L(e.Reason);
        return Ok(new
        {
            items = _reco.Preview(userId, Lang),
            extended = r?.Extended.Take(30).Select(e => $"{e.Name} ({e.Year}) — {Why(e)}{(cfg.AnyExternalRow() ? RowOf(e) : string.Empty)}"),
            rows = _reco.PreviewRows(userId, Lang),
            cards = _reco.PreviewCards(userId, Lang),
            // ce que lisent les suggestions (bandeaux) et les recommandations de films pour ce compte
            feeds = _reco.PreviewFeeds(userId, Lang),
            // rangées Reco+ que Home Screen Sections ne montre pas à ce compte (son propre choix, ou absentes du tableau)
            hiddenRows = HiddenRows(cfg, userId),
            sources = r?.Sources,
            computedAt = r?.ComputedAt,
        });
    }

    /// <summary>Titres des rangées Reco+ déclarées que Home Screen Sections ne montre pas au compte ; vide sans HSS.</summary>
    private List<string> HiddenRows(Configuration.PluginConfiguration cfg, Guid userId)
    {
        if (!HomeScreenSectionsIntegration.Registered || HomeScreenSectionsIntegration.EnabledFor(HttpContext.RequestServices, userId) is not { } shown)
        {
            return new List<string>();
        }

        return HomeScreenSectionsIntegration.Sections(cfg, Lang).Where(x => !shown.Contains(x.Row)).Select(x => x.Title).Distinct().ToList();
    }

    /// <summary>
    /// Journal en temps réel (onglet Journal, mode développeur) : entrées écrites depuis le curseur dans le journal de
    /// Jellyfin, de Reco+ seulement ou toutes, secrets masqués.
    /// </summary>
    [HttpGet("Logs")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Logs([FromQuery] string? cursor, [FromQuery] bool all = false)
    {
        if (cursor is { Length: > 300 })
        {
            return BadRequest(Msg("curseur invalide"));
        }

        try
        {
            var c = LogTail.Read(_paths.LogDirectoryPath, cursor, all);
            return Ok(new { cursor = c.Cursor, file = c.File, entries = c.Entries.Select(e => new { t = e.Time, l = e.Level, c = e.Category, m = e.Message }) });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Ok(new { cursor, file = string.Empty, entries = Array.Empty<object>(), error = Texts.T("journal illisible ({0})", Lang, ex.GetType().Name) });
        }
    }

    /// <summary>Recalcul complet immédiat (en arrière-plan).</summary>
    [HttpPost("Recompute")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Recompute()
    {
        RecoWorker.Instance?.ScheduleAll(TimeSpan.Zero);   // → tâche planifiée « Recalcul des recommandations »
        return Accepted();
    }

    /// <summary>
    /// Assistant de mise en route : ajoute les rangées Reco+ au tableau de Home Screen Sections (et l'active), comme le ferait
    /// l'administrateur dans sa configuration. Les rangées déjà présentes ne bougent pas.
    /// </summary>
    [HttpPost("HomeSections/Setup")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult HomeSectionsSetup()
    {
        try
        {
            int n = HomeScreenSectionsIntegration.AddRowsToAdminTable(Plugin.Instance!.Configuration);
            HomeScreenSectionsIntegration.Instance?.EnableNewRows();   // aussi chez les comptes qui ont leur propre choix
            return Ok(new { added = n, message = L(n > 0 ? Texts.Pack("{0} rangées Reco+ ajoutées à Home Screen Sections", n) : "les rangées Reco+ étaient déjà dans Home Screen Sections") });
        }
        catch (Exception ex) when (ex is InvalidOperationException or TargetInvocationException or InvalidCastException or ArgumentException or MemberAccessException or MissingMethodException)
        {
            return Ok(new { added = -1, message = L(Texts.Pack("Home Screen Sections n'a pas pu être configuré : {0}", (ex.InnerException ?? ex).Message)) });
        }
    }

    /// <summary>Rejoue les vérifications de compatibilité.</summary>
    [HttpPost("Checks")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Checks()
    {
        CompatibilityGuard.Instance?.RunChecks();
        return NoContent();
    }

    /// <summary>Définit ou efface un secret.</summary>
    [HttpPost("Secret")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Secret([FromBody] SecretBody body)
    {
        if (body.Name is not (SecretStore.SeerrApiKey or SecretStore.WebhookUrl or SecretStore.WebhookToken))
        {
            return BadRequest(Msg("secret inconnu"));
        }

        if (body.Value is { Length: > 2048 })
        {
            return BadRequest(Msg("valeur trop longue"));
        }

        // clé de Seerr et jeton du webhook : liés à l'adresse pour laquelle ils sont saisis (jamais envoyés à une autre)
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
    /// Teste Seerr avec les valeurs saisies sur la page (sans les enregistrer) : URL du formulaire, clé saisie ou, à
    /// défaut, clé déjà enregistrée.
    /// </summary>
    [HttpPost("TestSeerr")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult> TestSeerr([FromBody] SeerrTestBody body, CancellationToken ct)
    {
        var saved = Plugin.Instance!.Configuration.SeerrUrl;
        var url = string.IsNullOrWhiteSpace(body.Url) ? saved : body.Url.Trim();
        // la clé enregistrée ne part que vers l'URL pour laquelle elle a été saisie : jamais vers une adresse saisie
        var key = string.IsNullOrWhiteSpace(body.ApiKey) ? _secrets.GetFor(SecretStore.SeerrApiKey, url) : body.ApiKey.Trim();
        if (key is null && _secrets.Get(SecretStore.SeerrApiKey) is not null)
        {
            return Ok(new { ok = false, message = L("nouvelle URL : saisissez aussi la clé (la clé enregistrée n'est envoyée qu'à l'URL enregistrée)") });
        }

        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(key))
        {
            return Ok(new { ok = false, message = L("URL ou clé manquante") });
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
                message = Texts.T("connecté à Seerr v{0} — {1} compte(s) lié(s) à Jellyfin", Lang, version, linked.Count)
                          + (unmapped.Count > 0 ? Texts.T(" ; sans compte Seerr : {0}", Lang, string.Join(", ", unmapped.Take(10)) + (unmapped.Count > 10 ? "…" : string.Empty)) : string.Empty),
            });
        }
        catch (Exception ex) when (ex is SeerrException or System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return Ok(new { ok = false, message = L(ex is TaskCanceledException ? "pas de réponse (URL injoignable depuis le serveur Jellyfin ?)" : SeerrException.TextOf(ex)) });
        }
    }

    /// <summary>Envoie une notification de test avec les valeurs saisies (sans les enregistrer).</summary>
    [HttpPost("TestWebhook")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult> TestWebhook([FromBody] WebhookTestBody body)
    {
        // le jeton enregistré ne part que vers l'URL enregistrée
        if (string.IsNullOrWhiteSpace(body.Token) && !string.IsNullOrWhiteSpace(body.Url) && _secrets.Get(SecretStore.WebhookToken) is not null
            && _secrets.GetFor(SecretStore.WebhookToken, body.Url) is null)
        {
            return Ok(new { ok = false, message = L("nouvelle URL : saisissez aussi le jeton (le jeton enregistré n'est envoyé qu'à l'URL enregistrée)") });
        }

        var state = await _notifier.SendWebhookAsync("test", Texts.T("Notification de test de Reco+.", Lang), body.Kind, body.Url, body.Token).ConfigureAwait(false);
        return Ok(new { ok = state == Notifier.Sent, message = L(state) });
    }

    /// <summary>Lance le calibrage.</summary>
    [HttpPost("Calibration/Start")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult CalibrationStart()
    {
        if (_calib.Running)
        {
            return Conflict(Msg("déjà en cours"));
        }

        _calib.Start();
        return Accepted();
    }

    /// <summary>
    /// Historique disponible pour le calibrage : nombre de cas et, pour chaque méthode, s'il suffit (avertissement de la
    /// page de configuration). Lecture de l'historique seulement, rien n'est calculé.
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
    /// Jeu de calibrage pseudonymisé (comptes u01, u02…), pour l'évaluer hors du serveur : exactement les données du
    /// calibrage. Lecture seule ; Seerr n'est pas interrogé (dernier relevé et cache).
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
    /// Activité de l'accueil pseudonymisée (comptes u01, u02… dans un ordre sans rapport avec les noms), avec les réglages
    /// de chaque section par empreinte, pour l'analyser hors du serveur.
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
    /// Efface des données gardées par compte (activité de l'accueil, titres montrés, registre des propositions) pour les
    /// comptes donnés ou pour tous ; tout de suite sur disque. L'historique de Jellyfin n'est jamais touché.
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
            return BadRequest(Msg("rien à effacer"));
        }

        // totaux sans compte (mode « totaux seulement ») : effacés seulement avec « tous les comptes »
        int n = 0;
        n += kinds.Contains("activity") ? (body.All ? _activity.ForgetAll() : _activity.ForgetUsers(users)) : 0;
        n += kinds.Contains("impressions") ? (body.All ? _impressions.ForgetAll() : _impressions.ForgetUsers(users)) : 0;
        n += kinds.Contains("ledger") ? (body.All ? _ledger.ForgetAll() : _ledger.ForgetUsers(users)) : 0;
        Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(_log, "Reco+: personal data erased on the administrator's request ({Kinds}, {Accounts})", string.Join(", ", kinds.OrderBy(x => x, StringComparer.Ordinal)), body.All ? "all accounts" : users.Count + " account(s)");
        return Ok(new { erased = n, message = L(Texts.Pack("Effacé : {0} ensemble(s) de données.", n)) });
    }

    /// <summary>Interrompt le calibrage.</summary>
    [HttpPost("Calibration/Cancel")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult CalibrationCancel()
    {
        _calib.Cancel();
        return NoContent();
    }

    /// <summary>Applique le réglage proposé (l'actuel est gardé pour revenir en arrière).</summary>
    [HttpPost("Calibration/Apply")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult CalibrationApply()
    {
        var rep = _calib.Report;
        if (rep is null)
        {
            return BadRequest(Msg("aucun calibrage"));
        }

        var p = Plugin.Instance!;
        p.Configuration.PreviousEngine = p.Configuration.Engine.Clone();
        p.Configuration.Engine = rep.ProposedSettings.Sanitized();
        p.SaveConfiguration();
        return Ok(Msg("appliqué ; « Recalculer » pour tous les comptes maintenant, sinon chacun à sa prochaine activité"));
    }

    /// <summary>Revient au réglage précédent.</summary>
    [HttpPost("Calibration/Rollback")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult CalibrationRollback()
    {
        var p = Plugin.Instance!;
        if (p.Configuration.PreviousEngine is null)
        {
            return BadRequest(Msg("rien à restaurer"));
        }

        (p.Configuration.Engine, p.Configuration.PreviousEngine) = (p.Configuration.PreviousEngine, p.Configuration.Engine);
        p.SaveConfiguration();
        return Ok(Msg("réglage précédent restauré ; « Recalculer » pour tous les comptes maintenant"));
    }

    /// <summary>Remet les réglages du moteur par défaut.</summary>
    [HttpPost("Engine/Reset")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult EngineReset()
    {
        var p = Plugin.Instance!;
        p.Configuration.PreviousEngine = p.Configuration.Engine.Clone();
        p.Configuration.Engine = new EngineSettings();
        p.SaveConfiguration();
        return Ok(Msg("réglages par défaut ; « Recalculer » pour tous les comptes maintenant"));
    }
}
