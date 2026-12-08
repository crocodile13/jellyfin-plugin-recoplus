using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Integration;

/// <summary>Parties du plugin qui touchent à Jellyfin, désactivables une à une.</summary>
public enum Feature
{
    /// <summary>/Movies/Recommendations.</summary>
    MovieRecommendations,

    /// <summary>/Items/Suggestions.</summary>
    Suggestions,

    /// <summary>« Plus comme ceci ».</summary>
    Similar,

    /// <summary>Rangée Home Screen Sections.</summary>
    HomeScreenSection,

    /// <summary>Script client de l'accueil (titres des rangées, titres montrés, titres hors bibliothèque).</summary>
    ClientScript
}

/// <summary>
/// Garde-fou de compatibilité : vérifie au démarrage que les points d'accroche de Jellyfin sont ceux attendus, coupe
/// proprement une partie qui ne colle plus (Jellyfin reprend alors son comportement normal) et prévient.
/// Coupe aussi une partie qui enchaîne les erreurs (5 en 10 min) jusqu'au prochain redémarrage.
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
        // configuration du serveur, lue à la demande : langue de l'interface (mode « langue de Jellyfin » sans client :
        // notifications, journal d'activité, rangées HSS) et langue / pays des métadonnées (TMDb, classifications)
        I18n.ServerConfig = () => (sp.GetService(typeof(MediaBrowser.Controller.Configuration.IServerConfigurationManager))
            as MediaBrowser.Controller.Configuration.IServerConfigurationManager)?.Configuration;
    }

    /// <summary>Instance courante.</summary>
    public static CompatibilityGuard? Instance { get; private set; }

    /// <summary>Le décorateur de ISimilarItemsManager a été posé à l'enregistrement des services.</summary>
    public static bool DecoratorInstalled { get; set; }

    /// <summary>Raison de non-pose du décorateur (si échec).</summary>
    public static string? DecoratorProblem { get; set; }

    /// <summary>Résultats des vérifications, pour la page de configuration.</summary>
    public List<(string Check, bool Ok, string Detail)> Checks { get; } = new();

    /// <summary>Parties coupées et pourquoi.</summary>
    public IReadOnlyDictionary<Feature, string> Disabled => _disabled;

    /// <summary>Vrai si la partie est active (plugin actif, interrupteur, non coupée).</summary>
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
            Feature.HomeScreenSection => true,          // les rangées affichées se choisissent dans Home Screen Sections
            Feature.ClientScript => true,               // titres des rangées « Parce que … », affichages, mode étendu
            _ => false,
        };
    }

    /// <summary>Coupe une partie et prévient.</summary>
    public void Disable(Feature f, string reason)
    {
        if (_disabled.TryAdd(f, reason))
        {
            _notifier.Raise("off-" + f, Texts.Pack("{0} disabled", Texts.Translatable(Label(f))),
                Texts.Pack("{0} Jellyfin resumes its normal behavior for this part.", reason));
        }
    }

    /// <summary>Signale une erreur ; 5 en 10 minutes coupent la partie jusqu'au redémarrage.</summary>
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

    /// <summary>Nom d'une partie (français : clé de traduction).</summary>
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
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20), CancellationToken.None).ConfigureAwait(false);
            try
            {
                RunChecks();
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Reco+: compatibility checks failed");
            }
        }, CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Vérifie les points d'accroche (rejouable depuis la page de configuration).</summary>
    public void RunChecks()
    {
        Checks.Clear();
        var v = _host.ApplicationVersion;
        bool sameVersion = Plugin.IsTested(v);
        Checks.Add(("Jellyfin version", sameVersion, sameVersion ? Texts.Pack("{0} (tested)", v) : Texts.Pack("{0} — plugin built and tested for Jellyfin {1} to {2}", v, Plugin.TestedFrom, Plugin.TestedTo)));
        if (!sameVersion)
        {
            _notifier.Raise("version", "untested Jellyfin version",
                Texts.Pack("Jellyfin {0} while Reco+ was built and tested for Jellyfin {1} to {2}. Hook points are checked one by one; any part that no longer fits is disabled automatically. A plugin update is to be expected.", v, Plugin.TestedFrom, Plugin.TestedTo));
        }
        else
        {
            _notifier.Clear("version");
        }

        // 1. décorateur de ISimilarItemsManager posé et effectivement utilisé
        var resolved = _sp.GetService<ISimilarItemsManager>();
        bool deco = DecoratorInstalled && resolved is SimilarItemsManagerDecorator;
        Checks.Add(("Replacement of the recommendation manager", deco,
            deco ? Texts.Pack("active") : DecoratorProblem ?? Texts.Pack("the resolved service is {0} (another plugin replaces it?)", resolved?.GetType().FullName ?? Texts.Translatable("missing"))));
        if (!deco)
        {
            Disable(Feature.MovieRecommendations, Texts.Pack("Jellyfin's recommendation manager doesn't have the expected shape: {0}.", DecoratorProblem ?? Texts.Translatable("decorator not used")));
            Disable(Feature.Similar, "Same cause as above.");
        }

        // 2. contrôleur des suggestions : actions et paramètres attendus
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
        Checks.Add(("/Items/Suggestions hook point", bad.Count == 0, badText));
        if (bad.Count > 0)
        {
            Disable(Feature.Suggestions, Texts.Pack("Jellyfin's suggestions controller has changed ({0}).", badText));
        }

        // 3. lecture de l'historique directement dans la base de Jellyfin (table des données utilisateur)
        string? dbProblem = null;
        try
        {
            (_sp.GetService(typeof(Data.UserDataReader)) as Data.UserDataReader)?.Probe();
        }
        catch (Exception ex)
        {
            dbProblem = (ex.InnerException ?? ex).GetType().Name + ": " + (ex.InnerException ?? ex).Message;
        }

        Checks.Add(("Watch history reading (Jellyfin database)", dbProblem is null, dbProblem is null ? Texts.Pack("compliant") : Texts.Pack("unreadable: {0}", dbProblem)));
        if (dbProblem is not null)
        {
            _notifier.Raise("database", "watch history unreadable",
                Texts.Pack("Jellyfin's user data table does not have the expected shape ({0}): no computation can succeed, the previous lists are still served. A plugin update is needed.", dbProblem));
        }
        else
        {
            _notifier.Clear("database");
        }

        // 4. dépendances facultatives
        var asm = AssemblyLoadContext.All.SelectMany(c => c.Assemblies).Select(a => a.GetName()).ToList();
        string Opt(string name) => asm.FirstOrDefault(a => a.Name == name)?.Version?.ToString() ?? string.Empty;
        var hss = Opt("Jellyfin.Plugin.HomeScreenSections");
        Checks.Add(("Home Screen Sections", hss.Length > 0, hss.Length > 0 ? Texts.Pack("present ({0}): Reco+ rows available in its configuration", hss) : "missing: no home row (everything else works)"));
        var jfe = Opt("Jellyfin.Plugin.JellyfinEnhanced");
        Checks.Add(("Jellyfin Enhanced", jfe.Length > 0, jfe.Length > 0 ? Texts.Pack("present ({0}): extended mode uses its cards, its details page and its requests (if it's connected to Seerr)", jfe) : "missing: extended mode uses Reco+ cards and opens the Seerr page"));
        var mbe = Opt("Jellyfin.Plugin.MediaBarEnhanced");
        Checks.Add(("Media Bar Enhanced", true, mbe.Length > 0 ? Texts.Pack("present ({0}): with “Personalized Recommendations” enabled in Media Bar Enhanced, it shows Reco+ recommendations (library only)", mbe) : Texts.Pack("missing")));
        var lr = asm.FirstOrDefault(a => a.Name?.Contains("LocalRecs", StringComparison.OrdinalIgnoreCase) == true);
        if (lr is not null)
        {
            Checks.Add(("LocalRecs", false, "installed: duplicate recommendations, uninstalling is advised"));
        }
    }
}
