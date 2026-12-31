using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Integration;

/// <summary>Parts of the plugin that touch Jellyfin, each can be turned off on its own.</summary>
public enum Feature
{
    /// <summary>/Movies/Recommendations.</summary>
    MovieRecommendations,

    /// <summary>/Items/Suggestions.</summary>
    Suggestions,

    /// <summary>« Plus comme ceci ».</summary>
    Similar,

    /// <summary>Home Screen Sections row.</summary>
    HomeScreenSection,

    /// <summary>Home client script (row titles, titles shown, titles outside the library).</summary>
    ClientScript
}

/// <summary>
/// Compatibility safeguard: checks at startup that Jellyfin's hook points are the expected ones, cleanly turns off a part
/// that no longer fits (Jellyfin then goes back to its normal behavior) and warns.
/// Also turns off a part that keeps failing (5 errors in 10 min) until the next restart.
/// </summary>
public sealed class CompatibilityGuard : IHostedService
{
    private readonly ConcurrentDictionary<Feature, string> _disabled = new();
    private readonly ConcurrentDictionary<Feature, Queue<DateTime>> _errors = new();
    private readonly Notifier _notifier;
    private readonly IServiceProvider _sp;
    private readonly IServerApplicationHost _host;
    private readonly ILogger<CompatibilityGuard> _log;

    public CompatibilityGuard(Notifier notifier, IServiceProvider sp, IServerApplicationHost host, ILogger<CompatibilityGuard> log)
    {
        _notifier = notifier;
        _sp = sp;
        _host = host;
        _log = log;
        Instance = this;
        // server configuration, read on demand: interface language (« Jellyfin's language » mode without a client:
        // notifications, activity log, HSS rows) and language / country of the metadata (TMDb, ratings)
        I18n.ServerConfig = () => (sp.GetService(typeof(MediaBrowser.Controller.Configuration.IServerConfigurationManager))
            as MediaBrowser.Controller.Configuration.IServerConfigurationManager)?.Configuration;
    }

    /// <summary>Instance courante.</summary>
    public static CompatibilityGuard? Instance { get; private set; }

    /// <summary>The ISimilarItemsManager decorator was set at service registration.</summary>
    public static bool DecoratorInstalled { get; set; }

    /// <summary>Why the decorator was not set (on failure).</summary>
    public static string? DecoratorProblem { get; set; }

    /// <summary>Results of the last finished checks, for the configuration page: replaced whole, it is read while they run.</summary>
    public IReadOnlyList<(string Check, bool Ok, string Detail)> Checks { get; private set; } = Array.Empty<(string, bool, string)>();

    /// <summary>Parts turned off and why.</summary>
    public IReadOnlyDictionary<Feature, string> Disabled => _disabled;

    /// <summary>True if the part is on (plugin on, switch, not turned off).</summary>
    public static bool Allowed(Feature f)
    {
        var c = Plugin.Instance?.Configuration;
        if (c is null || !c.Enabled || Instance is null || Instance._disabled.ContainsKey(f))
        {
            return false;
        }

        return f switch
        {
            Feature.MovieRecommendations => c.MovieRecsFeed() != Configuration.PluginConfiguration.JellyfinAnswers,
            Feature.Suggestions => c.SuggestionsFeed() != Configuration.PluginConfiguration.JellyfinAnswers,
            Feature.Similar => c.OverrideSimilar,
            Feature.HomeScreenSection => true,          // the rows shown are chosen in Home Screen Sections
            Feature.ClientScript => true,               // titles of the « Because … » rows, showings, extended mode
            _ => false,
        };
    }

    /// <summary>Turns a part off and warns.</summary>
    public void Disable(Feature f, string reason)
    {
        if (_disabled.TryAdd(f, reason))
        {
            _notifier.Raise("off-" + f, Texts.Pack("{0} disabled", Texts.Translatable(Label(f))),
                Texts.Pack("{0} Jellyfin resumes its normal behavior for this part.", reason));
        }
    }

    /// <summary>Reports an error; 5 in 10 minutes turn the part off until restart.</summary>
    public void ReportError(Feature f, Exception ex)
    {
        _log.LogWarning(ex, "Reco+: error in {Feature} (falling back to Jellyfin)", f);
        var q = _errors.GetOrAdd(f, _ => new Queue<DateTime>());
        lock (q)
        {
            q.Enqueue(DateTime.UtcNow);
            while (q.Count > 0 && DateTime.UtcNow - q.Peek() > TimeSpan.FromMinutes(10))
            {
                q.Dequeue();
            }

            if (q.Count >= 5)
            {
                Disable(f, Texts.Pack("5 errors in 10 minutes (last: {0}). Probably a Jellyfin version that no longer matches; part disabled until the next restart.", ex.GetType().Name + ": " + ex.Message));
            }
        }
    }

    /// <summary>Name of a part (a translation key).</summary>
    public static string Label(Feature f) => f switch
    {
        Feature.MovieRecommendations => "Replacement of /Movies/Recommendations",
        Feature.Suggestions => "Replacement of /Items/Suggestions",
        Feature.Similar => "Replacement of “More like this”",
        Feature.HomeScreenSection => "Home Screen Sections row",
        _ => "Home page script",
    };

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } p)
        {
            p.ConfigurationChanged += OnConfigChanged;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20), CancellationToken.None).ConfigureAwait(false);
            try
            {
                RaiseLostSettings();
                RunChecks();
            }
            catch (Exception ex) when (Faults.Contained(ex))
            {
                _log.LogError(ex, "Reco+: compatibility checks failed");
            }
        }, CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } p)
        {
            p.ConfigurationChanged -= OnConfigChanged;
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// The checks with the web clients connected now (a check run at start-up sees no browser yet): for the Status tab.
    /// </summary>
    public List<(string Check, bool Ok, string Detail)> Current()
    {
        var all = Checks.ToList();
        if (WebClient(_host.ApplicationVersion, Sessions()) is { } web)
        {
            all.Add(web);
        }

        return all;
    }

    /// <summary>Name under which jellyfin-web announces itself in its session (its version is its own).</summary>
    internal const string WebClientName = "Jellyfin Web";   // i18n:skip (compared with what the client sends, never shown)

    /// <summary>
    /// The web client of an older Jellyfin in a browser (a jellyfin-web package or web folder not updated with the server):
    /// Home Screen Sections changes the current web client, so its rows stay empty there, while Reco+'s preview shows them
    /// full (issue #292: web 10.11.5, server 12.4). Null when no browser is connected. Only versions that parse are kept,
    /// and at most three are named (a session's version is what its client claims).
    /// </summary>
    internal static (string Check, bool Ok, string Detail)? WebClient(Version server, IEnumerable<(string? Client, string? Version)> sessions)
    {
        var seen = sessions.Where(s => s.Client == WebClientName)
            .Select(s => Version.TryParse(s.Version, out var v) ? v : null).OfType<Version>()
            .Select(v => new Version(v.Major, v.Minor, Math.Max(0, v.Build))).Distinct().OrderBy(v => v).ToList();
        if (seen.Count == 0)
        {
            return null;
        }

        var older = seen.Where(v => v.Major < server.Major || (v.Major == server.Major && v.Minor < server.Minor)).Take(3).ToList();
        return older.Count == 0
            ? ("Jellyfin web client", true, Texts.Pack("{0}, as the server", string.Join(", ", seen.TakeLast(3))))
            : ("Jellyfin web client", false, Texts.Pack("a browser uses the web client of Jellyfin {0}, older than the server ({1}): Home Screen Sections cannot draw its rows there, they stay empty. Update the server's web client (jellyfin-web package or web folder) to the server's version, then reload the browser.",
                string.Join(", ", older), new Version(server.Major, server.Minor, Math.Max(0, server.Build))));
    }

    private List<(string? Client, string? Version)> Sessions()
    {
        try
        {
            return _sp.GetService<ISessionManager>()?.Sessions.Select<SessionInfo, (string? Client, string? Version)>(s => (s.Client, s.ApplicationVersion)).ToList() ?? new();
        }
        catch (Exception ex) when (Faults.Contained(ex))
        {
            return new();
        }
    }

    // said at each start until settings are saved: the page shows the default settings meanwhile
    private void OnConfigChanged(object? sender, MediaBrowser.Model.Plugins.BasePluginConfiguration e)
    {
        if (e is Configuration.PluginConfiguration { SettingsLost: false })
        {
            _notifier.Clear("settings");
        }
    }

    private void RaiseLostSettings()
    {
        if (Plugin.Instance is { Configuration.SettingsLost: true } p)
        {
            _notifier.Raise("settings", "settings unreadable",
                Texts.Pack("The Reco+ settings file could not be read: the default settings took its place, and the file is kept as {0}. Corrected and put back under its name while Jellyfin is stopped, it is read again. Until settings are saved, everyone's home screen keeps its rows.", p.ConfigurationFilePath + ".unreadable"));
        }
    }

    /// <summary>Checks the hook points (can be run again from the configuration page).</summary>
    public void RunChecks()
    {
        var checks = new List<(string Check, bool Ok, string Detail)>();
        var v = _host.ApplicationVersion;
        bool sameVersion = Plugin.IsTested(v);
        checks.Add(("Jellyfin version", sameVersion, sameVersion ? Texts.Pack("{0} (tested)", v) : Texts.Pack("{0} — plugin built and tested for Jellyfin {1} to {2}", v, Plugin.TestedFrom, Plugin.TestedTo)));
        if (!sameVersion)
        {
            _notifier.Raise("version", "untested Jellyfin version",
                Texts.Pack("Jellyfin {0} while Reco+ was built and tested for Jellyfin {1} to {2}. Hook points are checked one by one; any part that no longer fits is disabled automatically. A plugin update is to be expected.", v, Plugin.TestedFrom, Plugin.TestedTo));
        }
        else
        {
            _notifier.Clear("version");
        }

        // 1. ISimilarItemsManager decorator set and actually used
        var resolved = _sp.GetService<ISimilarItemsManager>();
        bool deco = DecoratorInstalled && resolved is SimilarItemsManagerDecorator;
        checks.Add(("Replacement of the recommendation manager", deco,
            deco ? Texts.Pack("active") : DecoratorProblem ?? Texts.Pack("the resolved service is {0} (another plugin replaces it?)", resolved?.GetType().FullName ?? Texts.Translatable("missing"))));
        if (!deco)
        {
            Disable(Feature.MovieRecommendations, Texts.Pack("Jellyfin's recommendation manager doesn't have the expected shape: {0}.", DecoratorProblem ?? Texts.Translatable("decorator not used")));
            Disable(Feature.Similar, "Same cause as above.");
        }

        // 2. suggestions controller: expected actions and parameters
        var actions = _sp.GetService<IActionDescriptorCollectionProvider>()?.ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>()
            .Where(a => a.ControllerName == "Suggestions")
            .ToList() ?? new List<ControllerActionDescriptor>();
        var expected = new[] { "userId", "mediaType", "type", "startIndex", "limit" };
        var bad = new List<string>();
        foreach (var name in SuggestionsFilter.Actions)
        {
            var a = actions.FirstOrDefault(x => x.ActionName == name);
            if (a is null)
            {
                bad.Add(Texts.Pack("{0} missing", name));
                continue;
            }

            var ps = a.Parameters.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            var missing = expected.Where(e => !ps.Contains(e)).ToList();
            if (missing.Count > 0)
            {
                bad.Add(Texts.Pack("{0} without {1}", name, string.Join(", ", missing)));
            }
        }

        string badText = bad.Count == 0 ? Texts.Pack("compliant") : Texts.Join(" ; ", bad);
        checks.Add(("/Items/Suggestions hook point", bad.Count == 0, badText));
        if (bad.Count > 0)
        {
            Disable(Feature.Suggestions, Texts.Pack("Jellyfin's suggestions controller has changed ({0}).", badText));
        }

        // 3. reading the history directly from Jellyfin's database (user data table)
        string? dbProblem = null;
        try
        {
            (_sp.GetService(typeof(Data.UserDataReader)) as Data.UserDataReader)?.Probe();
        }
        catch (Exception ex) when (Faults.Contained(ex))
        {
            dbProblem = (ex.InnerException ?? ex).GetType().Name + ": " + (ex.InnerException ?? ex).Message;
        }

        checks.Add(("Watch history reading (Jellyfin database)", dbProblem is null, dbProblem is null ? Texts.Pack("compliant") : Texts.Pack("unreadable: {0}", dbProblem)));
        if (dbProblem is not null)
        {
            _notifier.Raise("database", "watch history unreadable",
                Texts.Pack("Jellyfin's user data table does not have the expected shape ({0}): no computation can succeed, the previous lists are still served. A plugin update is needed.", dbProblem));
        }
        else
        {
            _notifier.Clear("database");
        }

        checks.AddRange(Neighbours());   // 4. optional dependencies
        Checks = checks;
    }

    // the other plugins Reco+ works with, or that would do its work twice
    private static List<(string Check, bool Ok, string Detail)> Neighbours()
    {
        var found = new List<(string Check, bool Ok, string Detail)>();
        var asm = AssemblyLoadContext.All.SelectMany(c => c.Assemblies).Select(a => a.GetName()).ToList();
        string Opt(string name) => asm.FirstOrDefault(a => a.Name == name)?.Version?.ToString() ?? string.Empty;
        var hss = Opt("Jellyfin.Plugin.HomeScreenSections");
        found.Add(("Home Screen Sections", hss.Length > 0, hss.Length > 0 ? Texts.Pack("present ({0}): Reco+ rows available in its configuration", hss) : "missing: no home row (everything else works)"));
        var jfe = Opt("Jellyfin.Plugin.JellyfinEnhanced");
        found.Add(("Jellyfin Enhanced", jfe.Length > 0, jfe.Length > 0 ? Texts.Pack("present ({0}): extended mode uses its cards, its details page and its requests (if it's connected to Seerr)", jfe) : "missing: extended mode uses Reco+ cards and opens the Seerr page"));
        var mbe = Opt("Jellyfin.Plugin.MediaBarEnhanced");
        found.Add(("Media Bar Enhanced", true, mbe.Length > 0 ? Texts.Pack("present ({0}): with “Personalized Recommendations” enabled in Media Bar Enhanced, it shows Reco+ recommendations (library only)", mbe) : Texts.Pack("missing")));
        var lr = asm.FirstOrDefault(a => a.Name?.Contains("LocalRecs", StringComparison.OrdinalIgnoreCase) == true);
        if (lr is not null)
        {
            found.Add(("LocalRecs", false, "installed: duplicate recommendations, uninstalling is advised"));
        }

        return found;
    }
}
