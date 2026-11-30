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
            if (row == HomeRows.PourToi && !r.Rows.ContainsKey(HomeRows.PourToi))
            {
                // « Pour toi » pas calculée : cache d'une version précédente, ou rangée que le compte masquait dans HSS et vient
                // de réafficher. Son classement sans les titres que ses autres rangées ont pris (aucun doublon), et un
                // recalcul du compte pour la remettre en place
                var taken = r.Rows.Where(kv => kv.Key != HomeRows.PourToi).SelectMany(kv => kv.Value).ToHashSet(StringComparer.Ordinal);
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
    /// Les rangées Reco+ actives (identifiant, titre affiché, méthode) : elles figurent dans la liste de Home Screen
    /// Sections, où l'on choisit lesquelles afficher, dans quel ordre et pour quels comptes. Une rangée coupée dans Reco+
    /// n'est pas déclarée (Home Screen Sections n'a pas de retrait : déjà déclarée, elle reste dans sa liste jusqu'au
    /// redémarrage de Jellyfin, vide donc masquée) ; ses réglages dans HSS sont gardés pour son retour.
    /// </summary>
    /// <param name="cfg">Configuration.</param>
    /// <param name="lang">Langue des titres par défaut (« fr », « en ») ; null = celle du serveur (rangées déclarées à HSS).</param>
    public static List<(string Id, string Title, string Method, string Row)> Sections(Configuration.PluginConfiguration cfg, string? lang = null)
    {
        lang ??= I18n.Lang();
        var res = new List<(string, string, string, string)>();
        // les listes TMDb seulement avec Seerr ; puis les sections personnalisées (une liste du moment : avec Seerr)
        foreach (var b in HomeRows.BaseRows(cfg.SeerrEnabled).Concat(cfg.Customs().Where(c => c.Source != SectionSource.List || cfg.SeerrEnabled).Select(c => c.Id)))
        {
            foreach (var row in HomeRows.Expand(b, cfg.KindOf(b)).Where(cfg.RowOn))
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
    /// Titre affiché d'une rangée : celui de sa rangée de base, avec « films » ou « séries » pour une moitié de rangée
    /// séparée ; pour « Parce que … », le titre aimé (<paramref name="anchor"/>) ou la forme générique.
    /// </summary>
    public static string DisplayTitle(Configuration.PluginConfiguration cfg, string row, string? anchor, string lang)
    {
        // moitiés de la suite du classement : leurs titres de toujours
        if (row is HomeRows.Films or HomeRows.Series)
        {
            return RowTitle(cfg, row, lang);
        }

        var (b, sfx) = HomeRows.SplitOf(row);

        bool because = b.StartsWith(HomeRows.ParceQue, StringComparison.Ordinal);
        string Fill(string tpl) => !because ? tpl : anchor is null ? WithoutAnchor(tpl) : WithAnchor(tpl, anchor);

        // moitié d'une rangée séparée : son propre titre s'il est saisi
        if (sfx is { } half && cfg.SplitTitle(HomeRows.KindOfRow(b), half) is { } custom && !string.IsNullOrWhiteSpace(custom))
        {
            return Fill(custom.Trim());
        }

        string t = Fill(because ? Title(cfg.RowBecauseTitle, DefaultBecause, lang) : RowTitle(cfg, b, lang));
        return sfx switch
        {
            KindFilter.Movies => Texts.T("{0} : films", lang, t),
            KindFilter.Series => Texts.T("{0} : séries", lang, t),
            _ => t,
        };
    }

    /// <summary>Titres par défaut des rangées (français : la clé de traduction ; voir <see cref="Texts"/>).</summary>
    public const string DefaultPourToi = "Pour toi", DefaultNew = "Nouveautés pour toi", DefaultMovies = "Films pour toi",
        DefaultSeries = "Séries pour toi", DefaultBecause = "Parce que tu as aimé {titre}", DefaultExtended = "À découvrir pour toi",
        DefaultTrending = "Tendances", DefaultCustom = "Ma sélection", DefaultSuite = "Encore pour toi", DefaultPopular = "Les plus populaires de tous les temps", DefaultReleases = "Nouvelles sorties", DefaultUpcoming = "À venir";

    /// <summary>
    /// Titre choisi par l'administrateur, sinon le titre par défaut dans la langue voulue. Un titre resté égal au défaut
    /// français (configuration d'avant la traduction) est un titre par défaut : il suit la langue lui aussi.
    /// </summary>
    public static string Title(string? stored, string frDefault, string lang)
        => string.IsNullOrWhiteSpace(stored) || string.Equals(stored.Trim(), frDefault, StringComparison.Ordinal) ? Texts.T(frDefault, lang) : stored.Trim();

    /// <summary>Titre d'une rangée simple (« PourToi », « Nouveautes », « Films », « Series »).</summary>
    public static string RowTitle(Configuration.PluginConfiguration cfg, string row, string lang) => row switch
    {
        HomeRows.Nouveautes => Title(cfg.RowNewTitle, DefaultNew, lang),
        HomeRows.Films => Title(cfg.RowMoviesTitle, DefaultMovies, lang),
        HomeRows.Series => Title(cfg.RowSeriesTitle, DefaultSeries, lang),
        HomeRows.Tendances => Title(cfg.RowTrendingTitle, DefaultTrending, lang),
        HomeRows.Populaires => Title(cfg.RowPopularTitle, DefaultPopular, lang),
        HomeRows.Sorties => Title(cfg.RowReleasesTitle, DefaultReleases, lang),
        HomeRows.AVenir => Title(cfg.RowUpcomingTitle, DefaultUpcoming, lang),
        HomeRows.Suite => Title(cfg.RowSuiteTitle, DefaultSuite, lang),
        var b when cfg.Custom(b) is { } c => string.IsNullOrWhiteSpace(c.Title) ? Texts.T(DefaultCustom, lang) : c.Title,
        _ => Title(cfg.HssSectionTitle, DefaultPourToi, lang),
    };

    /// <summary>Titre de la rangée à part du mode étendu (sans Home Screen Sections).</summary>
    public static string ExtendedTitle(Configuration.PluginConfiguration cfg, string lang) => Title(cfg.ExtendedTitle, DefaultExtended, lang);

    /// <summary>Repère du titre aimé dans le modèle des rangées « Parce que … » : {titre} ou {title}.</summary>
    private static readonly string[] Anchors = { "{titre}", "{title}" };

    /// <summary>Titre d'une rangée « Parce que … » autour d'un titre aimé.</summary>
    public static string Because(Configuration.PluginConfiguration cfg, string anchor, string lang)
        => WithAnchor(Title(cfg.RowBecauseTitle, DefaultBecause, lang), anchor);

    /// <summary>Titre générique des rangées « Parce que … » (clients sans le script web : TV, applications mobiles).</summary>
    public static string BecauseGeneric(Configuration.PluginConfiguration cfg, string lang)
        => WithoutAnchor(Title(cfg.RowBecauseTitle, DefaultBecause, lang));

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
            var asm = AssemblyLoadContext.All.SelectMany(c => c.Assemblies).FirstOrDefault(a => a.GetName().Name == "Jellyfin.Plugin.HomeScreenSections");
            var t = asm?.GetType("Jellyfin.Plugin.HomeScreenSections.Library.IHomeScreenManager");
            var mgr = t is null ? null : sp.GetService(t);
            var get = t?.GetMethod("GetUserSettings", new[] { typeof(Guid) });
            var settings = mgr is null || get is null ? null : get.Invoke(mgr, new object[] { user });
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
    private static string? OfferedPath => Plugin.Instance is null ? null : System.IO.Path.Combine(Plugin.Instance.DataFolderPath, "rangees-proposees.json");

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
                var asm = AssemblyLoadContext.All.SelectMany(c => c.Assemblies).FirstOrDefault(a => a.GetName().Name == "Jellyfin.Plugin.HomeScreenSections");
                var t = asm?.GetType("Jellyfin.Plugin.HomeScreenSections.Library.IHomeScreenManager");
                var mgr = t is null ? null : _services.GetService(t);
                var get = t?.GetMethod("GetUserSettings", new[] { typeof(Guid) });
                var upd = t?.GetMethods().FirstOrDefault(m => m.Name == "UpdateUserSettings" && m.GetParameters().Length == 2);
                if (mgr is null || get is null || upd is null || AdminConfig() is not { } a || OfferedPath is not { } path)
                {
                    return 0;
                }

                var allow = a.Row.GetProperty("AllowUserOverride");
                var table = (a.Table.GetValue(a.Conf) as Array ?? Array.Empty<object>()).Cast<object>()
                    .Select(o => new OfferedRows.AdminRow(a.Id.GetValue(o) as string ?? string.Empty,
                        a.Row.GetProperty("Enabled")?.GetValue(o) as bool? ?? true, allow?.GetValue(o) as bool? ?? true))
                    .ToList();
                var known = ReadOffered(path);
                var saved = SavedHssUsers();
                int changed = 0;
                bool dirty = false;
                foreach (var u in _users.GetUsers().Where(u => saved.Contains(u.Id)))
                {
                    var settings = get.Invoke(mgr, new object[] { u.Id });
                    if (settings?.GetType().GetProperty("EnabledSections")?.GetValue(settings) is not List<string> list)
                    {
                        continue;
                    }

                    var key = u.Id.ToString("N");
                    var (add, offered) = OfferedRows.Apply(list, table, known.TryGetValue(key, out var k) ? k : null, Prefix);
                    if (add.Count > 0)
                    {
                        list.AddRange(add);
                        upd.Invoke(mgr, new[] { u.Id, settings });
                        changed++;
                    }

                    if (!known.TryGetValue(key, out var prev) || !prev.SetEquals(offered))
                    {
                        known[key] = offered;
                        dirty = true;
                    }
                }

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
            var fi = new System.IO.FileInfo(path);
            if (fi.Exists && fi.Length is > 0 and < 1024 * 1024 && JsonSerializer.Deserialize<Dictionary<string, List<string>>>(System.IO.File.ReadAllText(path)) is { } d)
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
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            System.IO.File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(known.ToDictionary(kv => kv.Key, kv => kv.Value.OrderBy(x => x, StringComparer.Ordinal).ToList())));
            System.IO.File.Move(path + ".tmp", path, true);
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
    private HashSet<Guid> SavedHssUsers()
    {
        var res = new HashSet<Guid>();
        var file = System.IO.Path.Combine(_paths.PluginConfigurationsPath, "Jellyfin.Plugin.HomeScreenSections", "ModularHomeSettings.json");
        try
        {
            if (System.IO.File.Exists(file))
            {
                using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(file));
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
        var asm = AssemblyLoadContext.All.SelectMany(c => c.Assemblies).FirstOrDefault(a => a.GetName().Name == "Jellyfin.Plugin.HomeScreenSections");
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
        var a = AdminConfig() ?? throw new InvalidOperationException("Home Screen Sections absent");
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
        var arr = Array.CreateInstance(a.Row, items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            arr.SetValue(items[i], i);
        }

        a.Table.SetValue(a.Conf, arr);
        a.Save?.Invoke(a.Inst, null);
        return added;
    }

    /// <summary>Identifiant HSS d'une rangée d'une section personnalisée (« RecoPlusPerso3 », « RecoPlusPerso3Films »), sinon null : sa base.</summary>
    private static string? CustomBaseOf(string sectionId)
        => sectionId.StartsWith(Prefix, StringComparison.Ordinal) && HomeRows.SplitOf(sectionId[Prefix.Length..]).Base is var b && CustomSection.IsId(b) ? b : null;

    /// <summary>
    /// Sections personnalisées et tableau de Home Screen Sections : une section nouvelle y est ajoutée une fois (affichée,
    /// modifiable par chaque compte, à la suite) ; retirée ensuite par l'administrateur, elle n'est pas remise. Une section
    /// supprimée dans Reco+ sort du tableau et du choix des comptes qui l'avaient. Rien si HSS est absent ou d'une autre forme.
    /// </summary>
    private void SyncCustomRows(Configuration.PluginConfiguration cfg)
    {
        try
        {
            if (AdminConfig() is not { } a)
            {
                return;
            }

            var customs = cfg.Customs();
            var alive = customs.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
            var items = (a.Table.GetValue(a.Conf) as Array ?? Array.CreateInstance(a.Row, 0)).Cast<object>().ToList();
            string Id(object o) => a.Id.GetValue(o) as string ?? string.Empty;
            bool changed = items.RemoveAll(o => CustomBaseOf(Id(o)) is { } b && !alive.Contains(b)) > 0;

            // nouvelles sections : leurs rangées, une fois
            var offered = (cfg.CustomsOffered ?? new List<string>()).ToHashSet(StringComparer.Ordinal);
            var have = items.Select(Id).ToHashSet(StringComparer.Ordinal);
            var order = a.Row.GetProperty("OrderIndex");
            int next = items.Count == 0 || order is null ? 0 : items.Max(o => order.GetValue(o) is int i ? i : 0) + 1;
            var declared = Sections(cfg).Where(x => CustomBaseOf(x.Id) is not null).ToList();
            foreach (var (id, _, _, row) in declared.Where(x => !have.Contains(x.Id) && !offered.Contains(HomeRows.SplitOf(x.Row).Base)))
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
                var arr = Array.CreateInstance(a.Row, items.Count);
                for (int i = 0; i < items.Count; i++)
                {
                    arr.SetValue(items[i], i);
                }

                a.Table.SetValue(a.Conf, arr);
                a.Save?.Invoke(a.Inst, null);
                _log.LogInformation("Reco+: Home Screen Sections table updated for custom sections");
            }

            // proposées une fois : retenues (et oubliées une fois supprimées)
            var nowOffered = offered.Where(alive.Contains).Concat(declared.Select(x => HomeRows.SplitOf(x.Row).Base)).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (!nowOffered.SequenceEqual((cfg.CustomsOffered ?? new List<string>()).OrderBy(x => x, StringComparer.Ordinal)))
            {
                cfg.CustomsOffered = nowOffered;
                Plugin.Instance?.SaveConfiguration();
            }

            // comptes qui ont leur propre choix : une section supprimée en sort
            RemoveFromUsers(id => CustomBaseOf(id) is { } b && !alive.Contains(b));
        }
        catch (Exception ex) when (ex is TargetInvocationException or TargetException or InvalidOperationException or InvalidCastException or ArgumentException or MissingMethodException or MemberAccessException)
        {
            _log.LogWarning("Reco+: could not update Home Screen Sections for custom sections ({Msg})", (ex.InnerException ?? ex).Message);
        }
    }

    /// <summary>Retire des sections du choix des comptes qui ont enregistré le leur (jamais ceux qui suivent le tableau).</summary>
    private void RemoveFromUsers(Func<string, bool> gone)
    {
        var asm = AssemblyLoadContext.All.SelectMany(c => c.Assemblies).FirstOrDefault(x => x.GetName().Name == "Jellyfin.Plugin.HomeScreenSections");
        var t = asm?.GetType("Jellyfin.Plugin.HomeScreenSections.Library.IHomeScreenManager");
        var mgr = t is null ? null : _services.GetService(t);
        var get = t?.GetMethod("GetUserSettings", new[] { typeof(Guid) });
        var upd = t?.GetMethods().FirstOrDefault(m => m.Name == "UpdateUserSettings" && m.GetParameters().Length == 2);
        if (mgr is null || get is null || upd is null)
        {
            return;
        }

        var saved = SavedHssUsers();
        foreach (var u in _users.GetUsers().Where(u => saved.Contains(u.Id)))
        {
            var settings = get.Invoke(mgr, new object[] { u.Id });
            if (settings?.GetType().GetProperty("EnabledSections")?.GetValue(settings) is List<string> list && list.RemoveAll(x => gone(x)) > 0)
            {
                upd.Invoke(mgr, new[] { u.Id, settings });
            }
        }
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
            var t = asm.GetType("Jellyfin.Plugin.HomeScreenSections.Library.IHomeScreenManager");
            var mgr = t is null ? null : _services.GetService(t);
            var get = t?.GetMethod("GetUserSettings", new[] { typeof(Guid) });
            var upd = t?.GetMethods().FirstOrDefault(m => m.Name == "UpdateUserSettings" && m.GetParameters().Length == 2);
            if (mgr is null || get is null || upd is null)
            {
                return 0;
            }

            // toutes les rangées séparables, listes TMDb et sections personnalisées comprises (même Seerr coupé : l'accueil
            // reste cohérent)
            var bases = HomeRows.BaseRows(true).Concat(cfg.Customs().Select(c => c.Id)).ToList();
            if (ReconcileAdminTable(asm, bases, cfg))
            {
                _log.LogInformation("Reco+: Home Screen Sections table updated after a row was split or merged");
            }

            // seulement les comptes qui ont leur propre choix : les enregistrer tous figerait ceux qui suivent le tableau
            var saved = SavedHssUsers();
            int changed = 0;
            foreach (var u in _users.GetUsers().Where(u => saved.Contains(u.Id)))
            {
                var settings = get.Invoke(mgr, new object[] { u.Id });
                if (settings?.GetType().GetProperty("EnabledSections")?.GetValue(settings) is not List<string> list)
                {
                    continue;
                }

                bool any = false;
                foreach (var b in bases)
                {
                    any |= SplitLayout.Apply(list, Prefix, b, cfg.KindOf(b));
                }

                if (any)
                {
                    upd.Invoke(mgr, new[] { u.Id, settings });
                    changed++;
                }
            }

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
    public static string State { get; private set; } = "non tenté";   // emballé (Texts.Pack) : traduit à l'affichage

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

        var asm = AssemblyLoadContext.All.SelectMany(c => c.Assemblies).FirstOrDefault(a => a.GetName().Name == "Jellyfin.Plugin.HomeScreenSections");
        if (asm is null)
        {
            State = "Home Screen Sections absent";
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
            SyncCustomRows(cfg);
            EnableNewRows();
            State = Texts.Pack("{0} rangées déclarées ({1}) — à choisir et ordonner dans la configuration de Home Screen Sections", sections.Count, string.Join(" · ", sections.Select(x => x.Title).Distinct()));
            _notifier.Clear("off-" + Feature.HomeScreenSection);
            _log.LogInformation("Reco+: {N} rows registered with Home Screen Sections", sections.Count);
        }
        catch (Exception ex)
        {
            State = Texts.Pack("échec : {0}", (ex.InnerException ?? ex).Message);
            CompatibilityGuard.Instance?.Disable(Feature.HomeScreenSection, Texts.Pack("Home Screen Sections n'a pas l'interface attendue ({0}).", (ex.InnerException ?? ex).Message));
        }
    }
}
