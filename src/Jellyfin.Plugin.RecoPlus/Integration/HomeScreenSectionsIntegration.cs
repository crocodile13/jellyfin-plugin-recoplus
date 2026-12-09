using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.RecoPlus.Service;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Integration;

/// <summary>Charge utile envoyée par Home Screen Sections (désérialisée par lui, par nom de propriété).</summary>
public sealed class HssPayload
{
    public Guid UserId { get; set; }

    public string? AdditionalData { get; set; }
}

/// <summary>Contenu des rangées Reco+ (appelé par Home Screen Sections, instancié par son injecteur).</summary>
public sealed class HssSectionHandler
{
    private readonly RecoService _reco;
    private readonly ILibraryManager _lib;
    private readonly IUserManager _users;
    private readonly IDtoService _dto;

    public HssSectionHandler(RecoService reco, ILibraryManager lib, IUserManager users, IDtoService dto)
    {
        _reco = reco;
        _lib = lib;
        _users = users;
        _dto = dto;
    }

    /// <summary>« Pour toi » : épinglés puis liste classée, droits du compte appliqués.</summary>
    private static readonly ItemFields[] CardFields = { ItemFields.PrimaryImageAspectRatio, ItemFields.MediaSourceCount };

    public QueryResult<BaseItemDto> GetResults(HssPayload payload) => Row(payload, HomeRows.PourToi);

    /// <summary>« Films pour toi ».</summary>
    public QueryResult<BaseItemDto> GetMovies(HssPayload payload) => Row(payload, HomeRows.Films);

    /// <summary>« Séries pour toi ».</summary>
    public QueryResult<BaseItemDto> GetSeries(HssPayload payload) => Row(payload, HomeRows.Series);

    /// <summary>« Nouveautés pour toi ».</summary>
    public QueryResult<BaseItemDto> GetNew(HssPayload payload) => Row(payload, HomeRows.Nouveautes);

    /// <summary>Première rangée « Parce que tu as aimé … ».</summary>
    public QueryResult<BaseItemDto> GetBecause1(HssPayload payload) => Row(payload, HomeRows.ParceQue + 1);

    /// <summary>Deuxième rangée « Parce que tu as aimé … ».</summary>
    public QueryResult<BaseItemDto> GetBecause2(HssPayload payload) => Row(payload, HomeRows.ParceQue + 2);

    /// <summary>Troisième rangée « Parce que tu as aimé … ».</summary>
    public QueryResult<BaseItemDto> GetBecause3(HssPayload payload) => Row(payload, HomeRows.ParceQue + 3);

    /// <summary>
    /// Toute autre rangée (tendances, populaires, à venir, moitiés « films » et « séries » d'une rangée séparée) :
    /// l'identifiant de la rangée arrive dans la donnée attachée à la section lors de sa déclaration.
    /// </summary>
    public QueryResult<BaseItemDto> GetRow(HssPayload payload)
        => HomeScreenSectionsIntegration.IsRowId(payload.AdditionalData) ? Row(payload, payload.AdditionalData!) : new QueryResult<BaseItemDto>();

    private QueryResult<BaseItemDto> Row(HssPayload payload, string row)
    {
        try
        {
            if (!CompatibilityGuard.Allowed(Feature.HomeScreenSection))
            {
                return new QueryResult<BaseItemDto>();
            }

            var cfg = Plugin.Instance?.Configuration;
            if (cfg is null || !cfg.Enabled || !cfg.RowOn(row))
            {
                return new QueryResult<BaseItemDto>();   // rangée coupée : vide, donc masquée par HSS
            }

            var user = _users.GetUserById(payload.UserId);
            var r = user is null ? null : _reco.For(user.Id);
            if (user is null || r is null)
            {
                return new QueryResult<BaseItemDto>();
            }

            int size = cfg.RowSizeOf(row);
            IEnumerable<string> src = r.Rows.GetValueOrDefault(row) ?? new List<string>();
            if (!r.Rows.ContainsKey(row) && cfg.Section(row) is { Source: SectionSource.Ranking, Pins: true, Anchored: false })
            {
                // section à épinglés (« Pour toi ») pas calculée : cache d'une version précédente, ou rangée que le compte
                // masquait dans HSS et vient de réafficher. Son classement sans les titres que ses autres rangées ont pris
                // (aucun doublon), et un recalcul du compte pour la remettre en place
                var taken = r.Rows.Where(kv => kv.Key != row).SelectMany(kv => kv.Value).ToHashSet(StringComparer.Ordinal);
                src = r.Pinned.Concat(r.Ranked).Where(id => !taken.Contains(id));
                if (r.Rows.Count > 0)
                {
                    Service.RecoWorker.Instance?.ScheduleUser(user.Id);
                }
            }
            var ids = src.Distinct().Take(size * 3).Select(x => Guid.ParseExact(x, "N")).ToArray();
            if (ids.Length == 0)
            {
                return new QueryResult<BaseItemDto>();
            }

            var allowed = _lib.GetItemList(new InternalItemsQuery(user)
            {
                ItemIds = ids,
                IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Series },
                Recursive = true,
                IsVirtualItem = false,
            }).ToDictionary(i => i.Id);
            var items = ids.Where(allowed.ContainsKey).Select(x => allowed[x]).Take(size).ToList();
            // champs utiles aux cartes seulement (comme les rangées de HSS) : pas d'acteurs, chapitres ni sources par titre
            var dtos = _dto.GetBaseItemDtos(items, new DtoOptions { Fields = CardFields }, user);
            return new QueryResult<BaseItemDto>(0, dtos.Count, dtos);
        }
        catch (Exception ex)
        {
            CompatibilityGuard.Instance?.ReportError(Feature.HomeScreenSection, ex);
            return new QueryResult<BaseItemDto>();
        }
    }
}

/// <summary>
/// Déclare la rangée auprès de Home Screen Sections s'il est installé (par réflexion : aucune dépendance de
/// compilation ; absent ou d'une forme inattendue → rien n'est déclaré, le reste du plugin fonctionne).
/// </summary>
public sealed class HomeScreenSectionsIntegration : BackgroundService
{
    /// <summary>Identifiant de la rangée « Pour toi ».</summary>
    public const string SectionId = "RecoPlusPourToi";

    /// <summary>Préfixe des identifiants de section (l'identifiant de rangée suit).</summary>
    public const string Prefix = "RecoPlus";

    /// <summary>
    /// Les rangées Reco+ actives (identifiant, titre affiché, méthode), dans l'ordre des sections : elles figurent dans la
    /// liste de Home Screen Sections, où l'on choisit lesquelles afficher, dans quel ordre et pour quels comptes. Une section
    /// coupée dans Reco+ n'est pas déclarée (Home Screen Sections n'a pas de retrait : déjà déclarée, elle reste dans sa liste
    /// jusqu'au redémarrage de Jellyfin, vide donc masquée) ; ses réglages dans HSS sont gardés pour son retour. Une liste du
    /// moment n'existe qu'avec Seerr.
    /// </summary>
    /// <param name="cfg">Configuration.</param>
    /// <param name="lang">Langue des titres par défaut (« fr », « en ») ; null = celle du serveur (rangées déclarées à HSS).</param>
    public static List<(string Id, string Title, string Method, string Row)> Sections(Configuration.PluginConfiguration cfg, string? lang = null)
    {
        lang ??= I18n.Lang();
        var res = new List<(string, string, string, string)>();
        foreach (var sec in cfg.Sections().Where(c => c.Enabled && (c.Source != SectionSource.List || cfg.SeerrEnabled)))
        {
            foreach (var row in HomeRows.Expand(sec.Id, sec.Kind))
            {
                res.Add((Prefix + row, DisplayTitle(cfg, row, null, lang), MethodOf(row), row));
            }
        }

        return res;
    }

    /// <summary>Méthode d'une rangée : celle de toujours pour les rangées d'origine (déclarations existantes), sinon GetRow.</summary>
    private static string MethodOf(string row) => row switch
    {
        HomeRows.PourToi => nameof(HssSectionHandler.GetResults),
        HomeRows.Nouveautes => nameof(HssSectionHandler.GetNew),
        HomeRows.Films => nameof(HssSectionHandler.GetMovies),
        HomeRows.Series => nameof(HssSectionHandler.GetSeries),
        "ParceQue1" => nameof(HssSectionHandler.GetBecause1),
        "ParceQue2" => nameof(HssSectionHandler.GetBecause2),
        "ParceQue3" => nameof(HssSectionHandler.GetBecause3),
        _ => nameof(HssSectionHandler.GetRow),
    };

    /// <summary>Identifiant de rangée acceptable (lettres et chiffres).</summary>
    public static bool IsRowId(string? s) => !string.IsNullOrEmpty(s) && s.Length <= 40 && s.All(char.IsAsciiLetterOrDigit);

    /// <summary>
    /// Titre affiché d'une rangée : celui de sa section, avec « films » ou « séries » pour une moitié de section séparée
    /// (sauf titre propre de la moitié) ; pour une section ancrée, le titre aimé (<paramref name="anchor"/>) à la place de
    /// {titre}, ou la forme générique.
    /// </summary>
    public static string DisplayTitle(Configuration.PluginConfiguration cfg, string row, string? anchor, string lang)
    {
        var (b, sfx) = HomeRows.SplitOf(row);
        var sec = cfg.Section(b);
        bool anchored = sec?.Anchored ?? false;
        string Fill(string tpl) => !anchored ? tpl : anchor is null ? WithoutAnchor(tpl) : WithAnchor(tpl, anchor);
        string t = Fill(sec is null ? Texts.T(DefaultCustom, lang) : RowTitle(sec, lang));
        if (sfx is not { } half)
        {
            return t;
        }

        // moitié d'une section séparée : son propre titre s'il est saisi ; la suite du classement (« Films », « Series ») garde
        // ses titres de toujours
        var own = half == KindFilter.Movies ? sec?.TitleMovies : sec?.TitleSeries;
        if (!string.IsNullOrWhiteSpace(own))
        {
            return Fill(own.Trim());
        }

        if (b == HomeRows.Suite)
        {
            return Texts.T(half == KindFilter.Movies ? DefaultMovies : DefaultSeries, lang);
        }

        return Texts.T(half == KindFilter.Movies ? "{0}: movies" : "{0}: series", lang, t);
    }

    /// <summary>Default titles of the rows (English: the translation key; see <see cref="Texts"/>).</summary>
    public const string DefaultPourToi = "For you", DefaultNew = "New for you", DefaultMovies = "Movies for you",
        DefaultSeries = "Series for you", DefaultBecause = "Because you liked {title}", DefaultExtended = "Discover for you",
        DefaultTrending = "Trending", DefaultCustom = "My selection", DefaultSuite = "More for you", DefaultPopular = "Most popular of all time", DefaultBest = "Best rated of all time", DefaultReleases = "New releases", DefaultUpcoming = "Upcoming";

    /// <summary>
    /// Title chosen by the administrator, otherwise the default title in the wanted language. A title left equal to the
    /// French default (a configuration from before the translation, when French was the source) is a default title: it
    /// follows the language too.
    /// </summary>
    public static string Title(string? stored, string defaultTitle, string lang)
        => string.IsNullOrWhiteSpace(stored) || string.Equals(stored.Trim(), Texts.T(defaultTitle, "fr"), StringComparison.Ordinal) ? Texts.T(defaultTitle, lang) : stored.Trim();

    /// <summary>
    /// Titre par défaut d'une section (français) : celui de sa rangée d'avant pour une section préréglée ; sinon selon sa
    /// source (liste du moment : son nom ; nouveautés ; ancrée : « Parce que tu as aimé {titre} ») ; « Ma sélection » sinon.
    /// </summary>
    public static string DefaultTitle(HomeSection sec) => sec.Id switch
    {
        HomeRows.PourToi => DefaultPourToi,
        HomeRows.Suite => DefaultSuite,
        _ when sec.Anchored => DefaultBecause,
        _ => sec.Source switch
        {
            SectionSource.List => sec.List switch
            {
                HomeRows.Tendances => DefaultTrending,
                HomeRows.Populaires => DefaultPopular,
                HomeRows.Meilleurs => DefaultBest,
                HomeRows.Sorties => DefaultReleases,
                _ => DefaultUpcoming,
            },
            SectionSource.New => DefaultNew,
            _ => DefaultCustom,
        },
    };

    /// <summary>Titre d'une section (saisi, sinon par défaut dans la langue voulue), {titre} compris pour une section ancrée.</summary>
    public static string RowTitle(HomeSection sec, string lang) => Title(sec.Title, DefaultTitle(sec), lang);

    /// <summary>Titre de la rangée à part du mode étendu (sans Home Screen Sections).</summary>
    public static string ExtendedTitle(Configuration.PluginConfiguration cfg, string lang) => Title(cfg.ExtendedTitle, DefaultExtended, lang);

    /// <summary>Repère du titre aimé dans le modèle des rangées « Parce que … » : {titre} ou {title}.</summary>
    private static readonly string[] Anchors = { "{titre}", "{title}" };

    /// <summary>Modèle « … {titre} … » rempli avec le titre aimé.</summary>
    private static string WithAnchor(string t, string anchor)
    {
        foreach (var a in Anchors)
        {
            t = t.Replace(a, anchor, StringComparison.OrdinalIgnoreCase);
        }

        return t;
    }

    /// <summary>Modèle « … {titre} … » sans titre aimé : « Parce que tu as aimé… ».</summary>
    private static string WithoutAnchor(string t)
    {
        foreach (var a in Anchors)
        {
            int i = t.IndexOf(a, StringComparison.OrdinalIgnoreCase);
            if (i >= 0)
            {
                // « Parce que tu as aimé {titre} » → « Parce que tu as aimé… » (l'espace avant le repère disparaît)
                return (t[..i].TrimEnd() + "…" + t[(i + a.Length)..]).Trim();
            }
        }

        return t;
    }

    /// <summary>
    /// Rangées Reco+ que Home Screen Sections affiche à un compte (ses réglages, ou ceux par défaut de l'administrateur),
    /// lues par réflexion ; null si HSS est absent ou d'une forme inattendue (on remplit alors toutes les rangées).
    /// Sert à ne pas « réserver » des titres pour une rangée que le compte ne voit pas.
    /// </summary>
    public static HashSet<string>? EnabledFor(IServiceProvider sp, Guid user)
    {
        try
        {
            var m = UserSettingsApi(HssAssembly(), sp);
            var settings = m?.Get.Invoke(m.Value.Manager, new object[] { user });
            if (settings?.GetType().GetProperty("EnabledSections")?.GetValue(settings) is not System.Collections.IEnumerable list)
            {
                return null;
            }

            return list.OfType<string>().Where(x => x.StartsWith(Prefix, StringComparison.Ordinal)).Select(x => x[Prefix.Length..]).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is TargetInvocationException or InvalidOperationException or InvalidCastException or ArgumentException or MissingMethodException)
        {
            return null;
        }
    }

    private readonly ILogger<HomeScreenSectionsIntegration> _log;
    private readonly Notifier _notifier;
    private readonly IServiceProvider _services;
    private readonly IUserManager _users;
    private readonly IApplicationPaths _paths;

    public HomeScreenSectionsIntegration(ILogger<HomeScreenSectionsIntegration> log, Notifier notifier, IServiceProvider services, IUserManager users,
        IApplicationPaths paths)
    {
        _log = log;
        _notifier = notifier;
        _services = services;
        _users = users;
        _paths = paths;
        Instance = this;
    }

    /// <summary>Instance en service (assistant de mise en route).</summary>
    public static HomeScreenSectionsIntegration? Instance { get; private set; }

    /// <summary>Rangées de base déjà proposées à chaque compte qui a son propre choix de sections (voir <see cref="OfferedRows"/>).</summary>
    private static string? OfferedPath => Plugin.Instance is null ? null : System.IO.Path.Join(Plugin.Instance.DataFolderPath, "rangees-proposees.json");

    private readonly object _offeredLock = new();

    /// <summary>
    /// Rangées Reco+ actives du tableau de l'administrateur jamais proposées à un compte qui a enregistré son propre choix
    /// de sections : cochées chez lui, une fois (sinon il ne les voit jamais, ticket #80). Seulement ces comptes : ceux qui
    /// suivent le tableau les voient déjà. Rien si Home Screen Sections n'a pas la forme attendue.
    /// </summary>
    /// <returns>Nombre de comptes mis à jour.</returns>
    public int EnableNewRows()
    {
        lock (_offeredLock)
        {
            try
            {
                var asm = HssAssembly();
                if (UserSettingsApi(asm, _services) is null || AdminConfig() is not { } a || OfferedPath is not { } path)
                {
                    return 0;
                }

                var allow = a.Row.GetProperty("AllowUserOverride");
                var table = (a.Table.GetValue(a.Conf) as Array ?? Array.Empty<object>()).Cast<object>()
                    .Select(o => new OfferedRows.AdminRow(a.Id.GetValue(o) as string ?? string.Empty,
                        a.Row.GetProperty("Enabled")?.GetValue(o) as bool? ?? true, allow?.GetValue(o) as bool? ?? true))
                    .ToList();
                var known = ReadOffered(path);
                var alive = (Plugin.Instance?.Configuration.Sections() ?? new List<HomeSection>()).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
                bool dirty = false;
                int changed = EditSavedUsers(asm, (id, list) =>
                {
                    var key = id.ToString("N");
                    var (add, offered) = OfferedRows.Apply(list, table, known.TryGetValue(key, out var k) ? k : null, Prefix, alive);
                    list.AddRange(add);
                    if (!known.TryGetValue(key, out var prev) || !prev.SetEquals(offered))
                    {
                        known[key] = offered;
                        dirty = true;
                    }

                    return add.Count > 0;
                });

                // comptes disparus : oubliés
                var users = _users.GetUsers().Select(u => u.Id.ToString("N")).ToHashSet(StringComparer.Ordinal);
                dirty |= known.Keys.Where(x => !users.Contains(x)).ToList().Count(known.Remove) > 0;
                if (dirty)
                {
                    WriteOffered(path, known);
                }

                if (changed > 0)
                {
                    _log.LogInformation("Reco+: Reco+ rows never offered to them ticked for {N} account(s) with their own Home Screen Sections choice", changed);
                }

                return changed;
            }
            catch (Exception ex) when (ex is TargetInvocationException or TargetException or InvalidOperationException or InvalidCastException or ArgumentException or MissingMethodException or MemberAccessException)
            {
                _log.LogWarning("Reco+: could not tick the new rows for the accounts ({Msg})", (ex.InnerException ?? ex).Message);
                return 0;
            }
        }
    }

    private Dictionary<string, HashSet<string>> ReadOffered(string path)
    {
        var res = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        try
        {
            if (Data.JsonFile.Read<Dictionary<string, List<string>>>(path, 1024 * 1024) is { } d)
            {
                foreach (var (u, rows) in d)
                {
                    if (Guid.TryParseExact(u, "N", out _) && rows is not null)
                    {
                        res[u] = rows.Where(IsRowId).ToHashSet(StringComparer.Ordinal);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or JsonException)
        {
            _log.LogWarning("Reco+: unreadable offered-rows file ({Type}), starting from scratch", ex.GetType().Name);
        }

        return res;
    }

    private void WriteOffered(string path, Dictionary<string, HashSet<string>> known)
    {
        try
        {
            Data.JsonFile.Write(path, known.ToDictionary(kv => kv.Key, kv => kv.Value.OrderBy(x => x, StringComparer.Ordinal).ToList()));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Reco+: could not write the offered rows");
        }
    }

    /// <summary>
    /// Comptes qui ont enregistré leur propre choix de sections dans Home Screen Sections (fichier
    /// <c>ModularHomeSettings.json</c>) ; les autres suivent le tableau de l'administrateur.
    /// </summary>
    /// <summary>Assemblée de Home Screen Sections chargée dans Jellyfin, ou null.</summary>
    private static Assembly? HssAssembly()
        => AssemblyLoadContext.All.SelectMany(c => c.Assemblies).FirstOrDefault(a => a.GetName().Name == "Jellyfin.Plugin.HomeScreenSections");

    /// <summary>
    /// Gestionnaire des réglages d'accueil de chaque compte (HSS), lu par réflexion : lui, sa lecture et son écriture ; null
    /// si HSS est absent ou n'a pas la forme attendue.
    /// </summary>
    private static (object Manager, MethodInfo Get, MethodInfo Update)? UserSettingsApi(Assembly? asm, IServiceProvider sp)
    {
        var t = asm?.GetType("Jellyfin.Plugin.HomeScreenSections.Library.IHomeScreenManager");
        var mgr = t is null ? null : sp.GetService(t);
        var get = t?.GetMethod("GetUserSettings", new[] { typeof(Guid) });
        var upd = t?.GetMethods().FirstOrDefault(m => m.Name == "UpdateUserSettings" && m.GetParameters().Length == 2);
        return mgr is null || get is null || upd is null ? null : (mgr, get, upd);
    }

    /// <summary>
    /// Fait expirer la liste des sections que HSS garde pour chaque compte (<c>UserSectionsDataCache</c>, une heure après la
    /// dernière visite, prolongée à chaque visite) : sinon un compte qui a ouvert l'accueil avant que Reco+ ait déclaré ses
    /// rangées (pendant un redémarrage, une mise à jour) ne les voit pas tant qu'il revient dans l'heure (1.7.0, constaté chez
    /// le mainteneur). <c>ExpireAll</c> si HSS l'a (après 3.0.4), sinon ce qu'elle fait : chaque page marquée expirée, la
    /// suivante reconstruite. Rien si HSS est absent ou d'une autre forme.
    /// </summary>
    /// <returns>Vrai si le cache a été trouvé et expiré.</returns>
    internal static bool ExpireHssCache(Assembly? asm, IServiceProvider sp)
    {
        try
        {
            var t = asm?.GetType("Jellyfin.Plugin.HomeScreenSections.Data.UserSectionsDataCache");
            var cache = t is null ? null : sp.GetService(t);
            if (t is null || cache is null)
            {
                return false;
            }

            if (t.GetMethod("ExpireAll", Type.EmptyTypes) is { } expireAll)
            {
                expireAll.Invoke(cache, null);
                return true;
            }

            if (t.GetProperty("PageHashExpiry")?.GetValue(cache) is System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTime> expiry)
            {
                foreach (var page in expiry.Keys.ToArray())
                {
                    expiry[page] = DateTime.MinValue;
                }

                return true;
            }

            return false;
        }
        catch (Exception ex) when (ex is TargetInvocationException or InvalidOperationException or InvalidCastException or ArgumentException or MissingMethodException or MemberAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Modifie le choix des comptes qui ont enregistré le leur, et seulement eux : enregistrer un compte qui suit le
    /// tableau de l'administrateur le figerait. <paramref name="edit"/> change la liste des sections cochées et dit si elle
    /// a changé ; seuls ceux-là sont réenregistrés.
    /// </summary>
    /// <returns>Nombre de comptes modifiés (0 sans HSS de la forme attendue).</returns>
    private int EditSavedUsers(Assembly? asm, Func<Guid, List<string>, bool> edit)
    {
        if (UserSettingsApi(asm, _services) is not { } api)
        {
            return 0;
        }

        var saved = SavedHssUsers();
        int changed = 0;
        foreach (var u in _users.GetUsers().Where(u => saved.Contains(u.Id)))
        {
            var settings = api.Get.Invoke(api.Manager, new object[] { u.Id });
            if (settings?.GetType().GetProperty("EnabledSections")?.GetValue(settings) is List<string> list && edit(u.Id, list))
            {
                api.Update.Invoke(api.Manager, new[] { u.Id, settings });
                changed++;
            }
        }

        return changed;
    }

    /// <summary>Écrit le tableau des sections de l'administrateur (HSS) et l'enregistre.</summary>
    private static void SaveTable((object Inst, MethodInfo? Save, object Conf, PropertyInfo Table, Type Row, PropertyInfo Id, PropertyInfo? Enabled) a, List<object> items)
    {
        var arr = Array.CreateInstance(a.Row, items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            arr.SetValue(items[i], i);
        }

        a.Table.SetValue(a.Conf, arr);
        a.Save?.Invoke(a.Inst, null);
    }

    private HashSet<Guid> SavedHssUsers()
    {
        var res = new HashSet<Guid>();
        var file = System.IO.Path.Join(_paths.PluginConfigurationsPath, "Jellyfin.Plugin.HomeScreenSections", "ModularHomeSettings.json");
        try
        {
            // fichier d'un autre plugin : borné en taille avant lecture, comme toute entrée venue d'ailleurs
            if (Data.JsonFile.ReadText(file, 16L * 1024 * 1024) is { } text)
            {
                using var doc = JsonDocument.Parse(text);
                foreach (var e in doc.RootElement.EnumerateArray())
                {
                    if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("UserId", out var id) && id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var g))
                    {
                        res.Add(g);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            _log.LogWarning("Reco+: could not read Home Screen Sections user settings ({Msg})", ex.Message);
        }

        return res;
    }

    /// <summary>État de Home Screen Sections pour l'assistant de mise en route : installé, activé, rangées Reco+ dans son tableau.</summary>
    /// <param name="Present">Plugin installé (et de la forme attendue).</param>
    /// <param name="Enabled">Activé dans sa configuration.</param>
    /// <param name="InTable">Rangées Reco+ déclarées présentes dans le tableau de l'administrateur.</param>
    /// <param name="Declared">Rangées Reco+ déclarées.</param>
    public sealed record SetupState(bool Present, bool Enabled, int InTable, int Declared);

    /// <summary>Configuration de Home Screen Sections, lue par réflexion (vérifiée dans ses sources) ; null si absent ou d'une autre forme.</summary>
    private static (object Inst, MethodInfo? Save, object Conf, PropertyInfo Table, Type Row, PropertyInfo Id, PropertyInfo? Enabled)? AdminConfig()
    {
        var asm = HssAssembly();
        var pt = asm?.GetType("Jellyfin.Plugin.HomeScreenSections.HomeScreenSectionsPlugin");
        var inst = pt?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        var conf = inst is null ? null : pt!.GetProperty("Configuration")?.GetValue(inst);
        var table = conf?.GetType().GetProperty("SectionSettings");
        if (inst is null || conf is null || table?.PropertyType.GetElementType() is not { } row || row.GetProperty("SectionId") is not { } id)
        {
            return null;
        }

        return (inst, pt!.GetMethod("SaveConfiguration", Type.EmptyTypes), conf, table, row, id, conf.GetType().GetProperty("Enabled"));
    }

    /// <summary>État de Home Screen Sections pour les rangées Reco+ déclarées (<see cref="Sections"/>).</summary>
    public static SetupState Setup(Configuration.PluginConfiguration cfg)
    {
        var declared = Sections(cfg).Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        try
        {
            if (AdminConfig() is not { } a)
            {
                return new SetupState(false, false, 0, declared.Count);
            }

            var ids = (a.Table.GetValue(a.Conf) as Array ?? Array.Empty<object>()).Cast<object>().Select(o => a.Id.GetValue(o) as string ?? string.Empty);
            return new SetupState(true, a.Enabled?.GetValue(a.Conf) as bool? ?? true, ids.Count(declared.Contains), declared.Count);
        }
        catch (Exception ex) when (ex is TargetInvocationException or InvalidOperationException or InvalidCastException or ArgumentException or MemberAccessException)
        {
            return new SetupState(false, false, 0, declared.Count);
        }
    }

    /// <summary>
    /// Ce que ferait l'administrateur dans Home Screen Sections : l'activer et ajouter au tableau les rangées Reco+ qui n'y
    /// sont pas (affichées, modifiables par chaque compte, à la suite des autres). Les rangées déjà présentes ne changent
    /// pas. Renvoie le nombre de rangées ajoutées ; exception si Home Screen Sections est absent ou d'une autre forme.
    /// </summary>
    public static int AddRowsToAdminTable(Configuration.PluginConfiguration cfg)
    {
        var a = AdminConfig() ?? throw new InvalidOperationException("Home Screen Sections missing");
        var items = (a.Table.GetValue(a.Conf) as Array ?? Array.CreateInstance(a.Row, 0)).Cast<object>().ToList();
        var have = items.Select(o => a.Id.GetValue(o) as string ?? string.Empty).ToHashSet(StringComparer.Ordinal);
        var order = a.Row.GetProperty("OrderIndex");
        int next = items.Count == 0 || order is null ? 0 : items.Max(o => order.GetValue(o) is int i ? i : 0) + 1;
        int added = 0;
        foreach (var (id, _, _, _) in Sections(cfg).Where(x => !have.Contains(x.Id)))
        {
            var row = Activator.CreateInstance(a.Row)!;
            a.Id.SetValue(row, id);
            void Set(string name, object v)
            {
                if (a.Row.GetProperty(name) is { CanWrite: true } p && p.PropertyType == v.GetType())
                {
                    p.SetValue(row, v);
                }
            }

            Set("Enabled", true);
            Set("AllowUserOverride", true);
            Set("LowerLimit", 1);
            Set("UpperLimit", 1);
            Set("OrderIndex", next++);
            items.Add(row);
            added++;
        }

        a.Enabled?.SetValue(a.Conf, true);
        SaveTable(a, items);
        return added;
    }

    /// <summary>Section Reco+ d'un identifiant HSS (« RecoPlusPerso3Films » → « Perso3 », « RecoPlusFilms » → « Suite »), sinon null.</summary>
    private static string? SectionBaseOf(string sectionId)
        => sectionId.StartsWith(Prefix, StringComparison.Ordinal) && HomeRows.SectionOf(sectionId[Prefix.Length..]) is var b && HomeSection.IsId(b) ? b : null;

    /// <summary>
    /// Sections et tableau de Home Screen Sections : une section nouvelle (ajoutée, dupliquée, recréée) y est ajoutée une
    /// fois (affichée, modifiable par chaque compte, à la suite) ; retirée ensuite par l'administrateur, elle n'y est pas
    /// remise. Une section supprimée dans Reco+ sort du tableau et du choix des comptes qui l'avaient. Les sections d'avant
    /// 1.5.0 comptent comme déjà proposées (<see cref="Configuration.PluginConfiguration.MigrateSections"/>). Rien si HSS est
    /// absent ou d'une autre forme.
    /// </summary>
    private void SyncSectionRows(Configuration.PluginConfiguration cfg)
    {
        try
        {
            if (AdminConfig() is not { } a)
            {
                return;
            }

            var alive = cfg.Sections().Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
            var items = (a.Table.GetValue(a.Conf) as Array ?? Array.CreateInstance(a.Row, 0)).Cast<object>().ToList();
            string Id(object o) => a.Id.GetValue(o) as string ?? string.Empty;
            var order = a.Row.GetProperty("OrderIndex");
            int Place(object o) => order?.GetValue(o) is int i ? i : 0;
            var gone = items.Where(o => SectionBaseOf(Id(o)) is { } b && !alive.Contains(b)).ToList();
            bool changed = gone.Count > 0;
            if (changed)
            {
                items.RemoveAll(gone.Contains);
                // place laissée vide refermée : un écart après la première place vide tout l'accueil de HSS
                if (order is { CanWrite: true })
                {
                    var places = OfferedRows.CloseGaps(items.Select(Place).ToList(), gone.Select(Place));
                    for (int i = 0; i < items.Count; i++)
                    {
                        order.SetValue(items[i], places[i]);
                    }
                }
            }

            // nouvelles sections : leurs rangées, une fois
            var offered = (cfg.SectionsOffered ?? new List<string>()).ToHashSet(StringComparer.Ordinal);
            var have = items.Select(Id).ToHashSet(StringComparer.Ordinal);
            int next = items.Count == 0 || order is null ? 0 : items.Max(o => order.GetValue(o) is int i ? i : 0) + 1;
            var declared = Sections(cfg);
            foreach (var (id, _, _, row) in declared.Where(x => !have.Contains(x.Id) && !offered.Contains(HomeRows.SectionOf(x.Row))))
            {
                var o = Activator.CreateInstance(a.Row)!;
                a.Id.SetValue(o, id);
                void Set(string name, object v)
                {
                    if (a.Row.GetProperty(name) is { CanWrite: true } p && p.PropertyType == v.GetType())
                    {
                        p.SetValue(o, v);
                    }
                }

                Set("Enabled", true);
                Set("AllowUserOverride", true);
                Set("LowerLimit", 1);
                Set("UpperLimit", 1);
                Set("OrderIndex", next++);
                items.Add(o);
                changed = true;
            }

            if (changed)
            {
                SaveTable(a, items);
                _log.LogInformation("Reco+: Home Screen Sections table updated for added or deleted sections");
            }

            // proposées une fois : retenues (et oubliées une fois supprimées : recréées, elles comptent comme nouvelles)
            var nowOffered = offered.Where(alive.Contains).Concat(declared.Select(x => HomeRows.SectionOf(x.Row))).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (!nowOffered.SequenceEqual((cfg.SectionsOffered ?? new List<string>()).OrderBy(x => x, StringComparer.Ordinal)))
            {
                cfg.SectionsOffered = nowOffered;
                Plugin.Instance?.SaveConfiguration();
            }

            // comptes qui ont leur propre choix : une section supprimée en sort
            RemoveFromUsers(id => SectionBaseOf(id) is { } b && !alive.Contains(b));
        }
        catch (Exception ex) when (ex is TargetInvocationException or TargetException or InvalidOperationException or InvalidCastException or ArgumentException or MissingMethodException or MemberAccessException)
        {
            _log.LogWarning("Reco+: could not update Home Screen Sections for added or deleted sections ({Msg})", (ex.InnerException ?? ex).Message);
        }
    }

    /// <summary>Retire des sections du choix des comptes qui ont enregistré le leur (jamais ceux qui suivent le tableau).</summary>
    private void RemoveFromUsers(Func<string, bool> gone)
    {
        EditSavedUsers(HssAssembly(), (_, list) => list.RemoveAll(x => gone(x)) > 0);
    }

    /// <summary>
    /// Tableau des sections de l'administrateur (Home Screen Sections) : une rangée séparée ou réunie y prend la place de
    /// l'ancienne forme, avec ses réglages (ordre, affichage, droits). Sans cela, les comptes qui suivent le tableau par
    /// défaut perdraient la rangée jusqu'au prochain enregistrement de la page de HSS.
    /// </summary>
    /// <returns>Le tableau a changé.</returns>
    private bool ReconcileAdminTable(Assembly asm, IReadOnlyList<string> bases, Configuration.PluginConfiguration cfg)
    {
        var pt = asm.GetType("Jellyfin.Plugin.HomeScreenSections.HomeScreenSectionsPlugin");
        var inst = pt?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        var conf = inst is null ? null : pt!.GetProperty("Configuration")?.GetValue(inst);
        var prop = conf?.GetType().GetProperty("SectionSettings");
        if (prop?.GetValue(conf) is not Array arr || arr.GetType().GetElementType() is not { } et || et.GetProperty("SectionId") is not { } idProp)
        {
            return false;
        }

        var items = arr.Cast<object>().ToList();
        string Id(object o) => idProp.GetValue(o) as string ?? string.Empty;
        bool changed = false;
        foreach (var b in bases)
        {
            var (remove, add) = SplitLayout.Replace(items.Select(Id).ToList(), Prefix, b, cfg.KindOf(b));
            if (remove.Count == 0)
            {
                continue;
            }

            int at = items.FindIndex(o => Id(o) == remove[0]);
            var copies = add.Select(a =>
            {
                var from = items.First(o => Id(o) == a.From);
                var copy = Activator.CreateInstance(et)!;
                foreach (var p in et.GetProperties().Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0))
                {
                    p.SetValue(copy, p.GetValue(from));
                }

                idProp.SetValue(copy, a.Id);
                return copy;
            }).ToList();
            items.InsertRange(at, copies);
            items.RemoveAll(o => remove.Contains(Id(o)));
            changed = true;
        }

        if (!changed)
        {
            return false;
        }

        var res = Array.CreateInstance(et, items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            res.SetValue(items[i], i);
        }

        prop!.SetValue(conf, res);
        pt!.GetMethod("SaveConfiguration", Type.EmptyTypes)?.Invoke(inst, null);
        return true;
    }

    /// <summary>
    /// Rangées séparées ou réunies : l'accueil de chaque compte suit tout seul. Là où un compte affichait la rangée, il
    /// affiche ses deux moitiés (films, séries) à la même place, et inversement ; une rangée que le compte n'affichait
    /// pas reste absente. Rien n'est fait si Home Screen Sections n'a pas l'interface attendue.
    /// </summary>
    /// <returns>Nombre de comptes mis à jour.</returns>
    private int ReconcileSplits(Assembly asm, Configuration.PluginConfiguration cfg)
    {
        try
        {
            if (UserSettingsApi(asm, _services) is null)
            {
                return 0;
            }

            // toutes les sections, listes du moment comprises (même Seerr coupé : l'accueil reste cohérent)
            var bases = cfg.Sections().Select(c => c.Id).ToList();
            if (ReconcileAdminTable(asm, bases, cfg))
            {
                _log.LogInformation("Reco+: Home Screen Sections table updated after a row was split or merged");
            }

            // seulement les comptes qui ont leur propre choix : les enregistrer tous figerait ceux qui suivent le tableau
            int changed = EditSavedUsers(asm, (_, list) =>
            {
                bool any = false;
                foreach (var b in bases)
                {
                    any |= SplitLayout.Apply(list, Prefix, b, cfg.KindOf(b));
                }

                return any;
            });

            if (changed > 0)
            {
                _log.LogInformation("Reco+: home rows of {N} account(s) updated after a row was split or merged", changed);
            }

            return changed;
        }
        catch (Exception ex) when (ex is TargetInvocationException or TargetException or InvalidOperationException or InvalidCastException or ArgumentException or MissingMethodException or MemberAccessException)
        {
            _log.LogWarning("Reco+: could not update the accounts' home rows ({Msg})", (ex.InnerException ?? ex).Message);
            return 0;
        }
    }

    /// <summary>État lisible.</summary>
    public static string State { get; private set; } = "not attempted";   // emballé (Texts.Pack) : traduit à l'affichage

    /// <summary>La rangée « Pour toi » est déclarée auprès de Home Screen Sections.</summary>
    public static bool Registered { get; private set; }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false);
        Register();

        // titres ou rangées modifiés : déclarés à nouveau (HSS remplace la déclaration de même identifiant), sans redémarrage
        if (Plugin.Instance is { } p)
        {
            p.ConfigurationChanged += OnConfigChanged;
            try
            {
                await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // arrêt de Jellyfin
            }
            finally
            {
                p.ConfigurationChanged -= OnConfigChanged;
            }
        }
    }

    private void OnConfigChanged(object? sender, MediaBrowser.Model.Plugins.BasePluginConfiguration e) => Register();

    private void Register()
    {
        var cfg = Plugin.Instance?.Configuration;
        if (cfg is null)
        {
            return;
        }

        var asm = HssAssembly();
        if (asm is null)
        {
            State = "Home Screen Sections missing";
            return;
        }

        try
        {
            var iface = asm.GetType("Jellyfin.Plugin.HomeScreenSections.PluginInterface");
            var register = iface?.GetMethod("RegisterSection", BindingFlags.Public | BindingFlags.Static);
            var jobjType = register?.GetParameters().FirstOrDefault()?.ParameterType;
            var parse = jobjType?.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, new[] { typeof(string) });
            if (register is null || jobjType is null || parse is null || register.GetParameters().Length != 1)
            {
                throw new InvalidOperationException("PluginInterface.RegisterSection(JObject) introuvable");
            }

            var sections = Sections(cfg);
            foreach (var (id, title, method, row) in sections)
            {
                var payload = JsonSerializer.Serialize(new
                {
                    id,
                    displayText = title,
                    limit = 1,
                    additionalData = row,
                    resultsAssembly = typeof(HssSectionHandler).Assembly.FullName,
                    resultsClass = typeof(HssSectionHandler).FullName,
                    resultsMethod = method,
                });
                register.Invoke(null, new[] { parse.Invoke(null, new object[] { payload }) });
            }

            Registered = true;
            ReconcileSplits(asm, cfg);
            SyncSectionRows(cfg);
            EnableNewRows();
            // sections déclarées ou changées : HSS reconstruit la liste de chaque compte à sa prochaine visite
            ExpireHssCache(asm, _services);
            State = Texts.Pack("{0} rows declared ({1}) — to choose and order in the Home Screen Sections configuration", sections.Count, string.Join(" · ", sections.Select(x => x.Title).Distinct()));
            _notifier.Clear("off-" + Feature.HomeScreenSection);
            _log.LogInformation("Reco+: {N} rows registered with Home Screen Sections", sections.Count);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // runs at startup and on every configuration save, through another plugin's types: whatever that plugin
            // throws turns the rows off with the reason, never the server or the save (out of memory is not caught)
            State = Texts.Pack("failed: {0}", (ex.InnerException ?? ex).Message);
            CompatibilityGuard.Instance?.Disable(Feature.HomeScreenSection, Texts.Pack("Home Screen Sections doesn't have the expected interface ({0}).", (ex.InnerException ?? ex).Message));
        }
    }
}
