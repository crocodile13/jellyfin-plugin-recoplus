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

/// <summary>Payload sent by Home Screen Sections (deserialised by it, by property name).</summary>
public sealed class HssPayload
{
    public Guid UserId { get; set; }

    public string? AdditionalData { get; set; }
}

/// <summary>Content of the Reco+ rows (called by Home Screen Sections, created by its injector).</summary>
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

    /// <summary>« For you »: pins then the ranked list, the account's rights applied.</summary>
    private static readonly ItemFields[] CardFields = { ItemFields.PrimaryImageAspectRatio, ItemFields.MediaSourceCount };

    public QueryResult<BaseItemDto> GetResults(HssPayload payload) => Row(payload, HomeRows.PourToi);

    /// <summary>« Films pour toi ».</summary>
    public QueryResult<BaseItemDto> GetMovies(HssPayload payload) => Row(payload, HomeRows.Films);

    /// <summary>« Séries pour toi ».</summary>
    public QueryResult<BaseItemDto> GetSeries(HssPayload payload) => Row(payload, HomeRows.Series);

    /// <summary>« Recently added for you » (titles arrived in the library lately).</summary>
    public QueryResult<BaseItemDto> GetNew(HssPayload payload) => Row(payload, HomeRows.Nouveautes);

    /// <summary>First « Because you liked … » row.</summary>
    public QueryResult<BaseItemDto> GetBecause1(HssPayload payload) => Row(payload, HomeRows.ParceQue + 1);

    /// <summary>Second « Because you liked … » row.</summary>
    public QueryResult<BaseItemDto> GetBecause2(HssPayload payload) => Row(payload, HomeRows.ParceQue + 2);

    /// <summary>Third « Because you liked … » row.</summary>
    public QueryResult<BaseItemDto> GetBecause3(HssPayload payload) => Row(payload, HomeRows.ParceQue + 3);

    /// <summary>
    /// Any other row (trending, popular, upcoming, « movies » and « series » halves of a split row): the row's identifier
    /// comes in the data attached to the section when it was declared.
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
                return new QueryResult<BaseItemDto>();   // row switched off: empty, hence hidden by HSS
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
                // section with pins (« For you ») not computed: cache of a previous version, or a row the account hid in HSS and
                // just showed again. Its ranking without the titles its other rows took (no duplicate), and a recomputation of the
                // account to put it back in place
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
            // fields the cards need only (like HSS's rows): no actors, chapters nor sources per title
            var dtos = _dto.GetBaseItemDtos(items, new DtoOptions { Fields = CardFields }, user);
            return new QueryResult<BaseItemDto>(0, dtos.Count, dtos);
        }
        catch (Exception ex) when (Faults.Contained(ex))
        {
            CompatibilityGuard.Instance?.ReportError(Feature.HomeScreenSection, ex);
            return new QueryResult<BaseItemDto>();
        }
    }
}

/// <summary>
/// Declares the row to Home Screen Sections if it is installed (by reflection: no compile-time dependency; missing or of
/// an unexpected shape → nothing is declared, the rest of the plugin works).
/// </summary>
public sealed class HomeScreenSectionsIntegration : BackgroundService
{
    /// <summary>Identifier of the « For you » row.</summary>
    public const string SectionId = "RecoPlusPourToi";

    /// <summary>Prefix of the section identifiers (the row identifier follows).</summary>
    public const string Prefix = "RecoPlus";

    /// <summary>
    /// The active Reco+ rows (identifier, displayed title, method), in section order: they appear in Home Screen Sections'
    /// list, where one chooses which to show, in which order and for which accounts. A section switched off in Reco+ is not
    /// declared (Home Screen Sections has no removal: already declared, it stays in its list until Jellyfin restarts, empty
    /// hence hidden); its settings in HSS are kept for its return.
    /// A list of the moment exists only with Seerr.
    /// </summary>
    /// <param name="cfg">Configuration.</param>
    /// <param name="lang">Language of the default titles (« fr », « en »); null = the server's (rows declared to HSS).</param>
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

    /// <summary>Method of a row: the usual one for the original rows (existing declarations), otherwise GetRow.</summary>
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

    /// <summary>Acceptable row identifier (letters and digits).</summary>
    public static bool IsRowId(string? s) => !string.IsNullOrEmpty(s) && s.Length <= 40 && s.All(char.IsAsciiLetterOrDigit);

    /// <summary>
    /// Displayed title of a row: its section's, with « movies » or « series » for a half of a split section (unless the
    /// half has its own title); for an anchored section, the liked title (<paramref name="anchor"/>) in place of {title}, or
    /// the generic form.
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

        // half of a split section: its own title if one is typed; the continuation of the ranking (« Films », « Series »)
        // keeps its usual titles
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
    public const string DefaultPourToi = "For you", DefaultNew = "Recently added for you", DefaultMovies = "Movies for you",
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
    /// Default title of a section (English, its translation key): its former row's for a preset section; otherwise by its
    /// source (list of the moment: its name; new arrivals; anchored: « Because you liked {title} »); « My selection ».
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

    /// <summary>Title of a section (typed, otherwise the default in the wanted language), {title} included for an anchored section.</summary>
    public static string RowTitle(HomeSection sec, string lang) => Title(sec.Title, DefaultTitle(sec), lang);

    /// <summary>Title of the separate row of the extended mode (without Home Screen Sections).</summary>
    public static string ExtendedTitle(Configuration.PluginConfiguration cfg, string lang) => Title(cfg.ExtendedTitle, DefaultExtended, lang);

    /// <summary>Marker of the liked title in the template of the « Because … » rows: {titre} or {title}.</summary>
    private static readonly string[] Anchors = { "{titre}", "{title}" };

    /// <summary>« … {title} … » template filled with the liked title.</summary>
    private static string WithAnchor(string t, string anchor)
    {
        foreach (var a in Anchors)
        {
            t = t.Replace(a, anchor, StringComparison.OrdinalIgnoreCase);
        }

        return t;
    }

    /// <summary>« … {title} … » template without a liked title: « Because you liked… ».</summary>
    private static string WithoutAnchor(string t)
    {
        foreach (var a in Anchors)
        {
            int i = t.IndexOf(a, StringComparison.OrdinalIgnoreCase);
            if (i >= 0)
            {
                // « Because you liked {title} » → « Because you liked… » (the space before the marker goes)
                return (t[..i].TrimEnd() + "…" + t[(i + a.Length)..]).Trim();
            }
        }

        return t;
    }

    /// <summary>
    /// Reco+ rows Home Screen Sections shows to an account (its settings, or the administrator's default ones), read by
    /// reflection; null if HSS is missing or of an unexpected shape (every row is then filled). Serves not to « reserve »
    /// titles for a row the account does not see.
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

    /// <summary>The instance in service (setup assistant).</summary>
    public static HomeScreenSectionsIntegration? Instance { get; private set; }

    /// <summary>Base rows already offered to each account that has its own choice of sections (see <see cref="OfferedRows"/>).</summary>
    private static string? OfferedPath => Plugin.Instance is null ? null : System.IO.Path.Join(Plugin.Instance.DataFolderPath, "rangees-proposees.json");

    private readonly object _offeredLock = new();

    /// <summary>
    /// Active Reco+ rows of the administrator's table never offered to an account that saved its own choice of sections:
    /// ticked for it, once (otherwise it never sees them, issue #80). Only these accounts: those following the table already
    /// see them. Nothing if Home Screen Sections does not have the expected shape.
    /// </summary>
    /// <returns>Number of accounts updated.</returns>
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

                // accounts gone: forgotten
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
            _log.LogWarning("Reco+: unreadable offered-rows file ({Type}), kept as .unreadable, starting from scratch", ex.GetType().Name);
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

    /// <summary>Home Screen Sections assembly loaded in Jellyfin, or null.</summary>
    private static Assembly? HssAssembly()
        => AssemblyLoadContext.All.SelectMany(c => c.Assemblies).FirstOrDefault(a => a.GetName().Name == "Jellyfin.Plugin.HomeScreenSections");

    /// <summary>
    /// Manager of each account's home settings (HSS), read by reflection: itself, its reading and its writing; null if HSS is
    /// missing or does not have the expected shape.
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
    /// Expires the list of sections HSS keeps for each account (<c>UserSectionsDataCache</c>, one hour after the last visit,
    /// extended at each visit): otherwise an account that opened the home screen before Reco+ declared its rows (during a
    /// restart, an update) does not see them as long as it comes back within the hour (1.7.0, seen at the maintainer's).
    /// <c>ExpireAll</c> if HSS has it (after 3.0.4), otherwise what it does: each page marked expired, the next one rebuilt.
    /// Nothing if HSS is missing or of another shape.
    /// </summary>
    /// <returns>True if the cache was found and expired.</returns>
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
    /// Changes the choice of the accounts that saved theirs, and only them: saving an account that follows the
    /// administrator's table would freeze it. <paramref name="edit"/> changes the list of ticked sections and says whether it
    /// changed; only those are saved again.
    /// </summary>
    /// <returns>Number of accounts changed (0 without HSS of the expected shape).</returns>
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

    /// <summary>Writes the administrator's table of sections (HSS) and saves it.</summary>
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

    /// <summary>
    /// Accounts that saved their own choice of sections in Home Screen Sections (file <c>ModularHomeSettings.json</c>);
    /// the others follow the administrator's table.
    /// </summary>
    private HashSet<Guid> SavedHssUsers()
    {
        var res = new HashSet<Guid>();
        var file = System.IO.Path.Join(_paths.PluginConfigurationsPath, "Jellyfin.Plugin.HomeScreenSections", "ModularHomeSettings.json");
        try
        {
            // another plugin's file: size bounded before reading, like any input from elsewhere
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

    /// <summary>State of Home Screen Sections for the setup assistant: installed, enabled, Reco+ rows in its table.</summary>
    /// <param name="Present">Plugin installed (and of the expected shape).</param>
    /// <param name="Enabled">Enabled in its configuration.</param>
    /// <param name="InTable">Declared Reco+ rows present in the administrator's table.</param>
    /// <param name="Declared">Declared Reco+ rows.</param>
    public sealed record SetupState(bool Present, bool Enabled, int InTable, int Declared);

    /// <summary>Configuration of Home Screen Sections, read by reflection (checked in its sources); null if missing or of another shape.</summary>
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

    /// <summary>State of Home Screen Sections for the declared Reco+ rows (<see cref="Sections"/>).</summary>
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
    /// What the administrator would do in Home Screen Sections: enable it and add to the table the Reco+ rows not in it
    /// (shown, changeable by each account, after the others). The rows already there do not change. Returns the number of
    /// rows added; an exception if Home Screen Sections is missing or of another shape.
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

    /// <summary>Reco+ section of an HSS identifier (« RecoPlusPerso3Films » → « Perso3 », « RecoPlusFilms » → « Suite »), otherwise null.</summary>
    private static string? SectionBaseOf(string sectionId)
        => sectionId.StartsWith(Prefix, StringComparison.Ordinal) && HomeRows.SectionOf(sectionId[Prefix.Length..]) is var b && HomeSection.IsId(b) ? b : null;

    /// <summary>
    /// Sections and the Home Screen Sections table: a new section (added, duplicated, recreated) is added to it once (shown,
    /// changeable by each account, at the end); removed afterwards by the administrator, it is not put back. A section deleted
    /// in Reco+ leaves the table and the choice of the accounts that had it. The sections from before 1.5.0 count as already
    /// offered (<see cref="Configuration.PluginConfiguration.MigrateSections"/>). Nothing if HSS is missing or of another
    /// shape.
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
                // place left empty closed: a gap after the first place empties HSS's whole home screen
                if (order is { CanWrite: true })
                {
                    var places = OfferedRows.CloseGaps(items.Select(Place).ToList(), gone.Select(Place));
                    for (int i = 0; i < items.Count; i++)
                    {
                        order.SetValue(items[i], places[i]);
                    }
                }
            }

            // new sections: their rows, once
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

            // offered once: remembered (and forgotten once deleted: recreated, they count as new)
            var nowOffered = offered.Where(alive.Contains).Concat(declared.Select(x => HomeRows.SectionOf(x.Row))).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (!nowOffered.SequenceEqual((cfg.SectionsOffered ?? new List<string>()).OrderBy(x => x, StringComparer.Ordinal)))
            {
                cfg.SectionsOffered = nowOffered;
                Plugin.Instance?.SaveConfiguration();
            }

            // accounts that have their own choice: a deleted section leaves it
            RemoveFromUsers(id => SectionBaseOf(id) is { } b && !alive.Contains(b));
        }
        catch (Exception ex) when (ex is TargetInvocationException or TargetException or InvalidOperationException or InvalidCastException or ArgumentException or MissingMethodException or MemberAccessException)
        {
            _log.LogWarning("Reco+: could not update Home Screen Sections for added or deleted sections ({Msg})", (ex.InnerException ?? ex).Message);
        }
    }

    /// <summary>Removes sections from the choice of the accounts that saved theirs (never those following the table).</summary>
    private void RemoveFromUsers(Func<string, bool> gone)
    {
        EditSavedUsers(HssAssembly(), (_, list) => list.RemoveAll(x => gone(x)) > 0);
    }

    /// <summary>
    /// Administrator's table of sections (Home Screen Sections): a row split or joined takes the place of the old form in
    /// it, with its settings (order, display, rights). Without this, the accounts following the default table would lose the
    /// row until the next save of HSS's page.
    /// </summary>
    /// <returns>The table changed.</returns>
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
    /// Rows split or joined: each account's home screen follows by itself. Where an account showed the row, it shows its two
    /// halves (movies, series) at the same place, and the other way round; a row the account did not show stays absent.
    /// Nothing is done if Home Screen Sections does not have the expected interface.
    /// </summary>
    /// <returns>Number of accounts updated.</returns>
    private int ReconcileSplits(Assembly asm, Configuration.PluginConfiguration cfg)
    {
        try
        {
            if (UserSettingsApi(asm, _services) is null)
            {
                return 0;
            }

            // every section, lists of the moment included (even with Seerr off: the home screen stays consistent)
            var bases = cfg.Sections().Select(c => c.Id).ToList();
            if (ReconcileAdminTable(asm, bases, cfg))
            {
                _log.LogInformation("Reco+: Home Screen Sections table updated after a row was split or merged");
            }

            // only the accounts that have their own choice: saving them all would freeze those following the table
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

    /// <summary>Readable state.</summary>
    public static string State { get; private set; } = "not attempted";   // packed (Texts.Pack): translated on display

    /// <summary>The « For you » row is declared to Home Screen Sections.</summary>
    public static bool Registered { get; private set; }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false);
        Register();

        // titles or rows changed: declared again (HSS replaces the declaration of the same identifier), without a restart
        if (Plugin.Instance is { } p)
        {
            p.ConfigurationChanged += OnConfigChanged;
            try
            {
                await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Jellyfin shutting down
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
                throw new InvalidOperationException("PluginInterface.RegisterSection(JObject) not found");   // i18n:skip (another plugin's method name)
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
            // sections declared or changed: HSS rebuilds each account's list at its next visit
            ExpireHssCache(asm, _services);
            State = Texts.Pack("{0} rows declared ({1}) — to choose and order in the Home Screen Sections configuration", sections.Count, string.Join(" · ", sections.Select(x => x.Title).Distinct()));
            _notifier.Clear("off-" + Feature.HomeScreenSection);
            _log.LogInformation("Reco+: {N} rows registered with Home Screen Sections", sections.Count);
        }
        catch (Exception ex) when (Faults.Contained(ex))   // startup and every save: another plugin's failure turns the rows off
        {
            State = Texts.Pack("failed: {0}", (ex.InnerException ?? ex).Message);
            CompatibilityGuard.Instance?.Disable(Feature.HomeScreenSection, Texts.Pack("Home Screen Sections doesn't have the expected interface ({0}).", (ex.InnerException ?? ex).Message));
        }
    }
}
