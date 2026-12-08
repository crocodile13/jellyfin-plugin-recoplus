using System.Collections.Generic;
using System.Linq;
using System.Runtime.Loader;
using Jellyfin.Plugin.RecoPlus.Configuration;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Integration;

/// <summary>
/// Plugins dont une partie de Reco+ dépend et qui manquent : dit en tête de la page de configuration, sur chaque onglet
/// (demande du mainteneur : des avertissements bien visibles, pas une ligne de l'onglet État). Seulement ce qui empêche une
/// partie réglée de fonctionner ; Jellyfin Enhanced, qui n'est qu'un mieux (cartes et fiche), n'y est pas.
/// </summary>
public static class Dependencies
{
    /// <summary>Dépôt de plugins d'IAmParadox27 (Home Screen Sections, File Transformation, Plugin Pages), d'après leur README.</summary>
    public const string Repository = "https://www.iamparadox.dev/jellyfin/plugins/manifest.json";

    /// <summary>Un avertissement : titre et explication emballés (<see cref="Texts.Pack"/>), rendus dans la langue du lecteur.</summary>
    /// <param name="Key">Identifiant stable (tests, page).</param>
    /// <param name="Title">Ce qui manque.</param>
    /// <param name="Message">Ce que ça coupe et comment l'installer.</param>
    public sealed record Warning(string Key, string Title, string Message);

    /// <summary>Plugins chargés par Jellyfin, par nom d'assembly.</summary>
    public static bool Installed(string assembly)
        => AssemblyLoadContext.All.SelectMany(c => c.Assemblies).Any(a => a.GetName().Name == assembly);

    /// <summary>Avertissements pour les plugins chargés maintenant.</summary>
    public static List<Warning> Current(PluginConfiguration cfg)
        => For(cfg, Installed("Jellyfin.Plugin.HomeScreenSections"), Installed("Jellyfin.Plugin.FileTransformation"), Installed("Jellyfin.Plugin.PluginPages"));

    /// <summary>
    /// Avertissements selon les plugins présents : Home Screen Sections absent (les sections ne s'affichent pas sur
    /// l'accueil), File Transformation absent alors que Home Screen Sections ou Plugin Pages en a besoin, Plugin Pages absent
    /// alors que la page des utilisateurs est activée. Rien quand Reco+ est coupé.
    /// </summary>
    public static List<Warning> For(PluginConfiguration cfg, bool hss, bool fileTransformation, bool pluginPages)
    {
        var w = new List<Warning>();
        if (!cfg.Enabled)
        {
            return w;
        }

        if (!hss)
        {
            w.Add(new("hss", Texts.Pack("Home Screen Sections is not installed"),
                Texts.Pack("The sections of the Home tab do not appear on the Jellyfin home screen: only the suggestions and “More like this” come from Reco+. Add the repository {0} to Jellyfin's plugin repositories, install Home Screen Sections and File Transformation, then restart Jellyfin. Otherwise, the “Standalone row without Home Screen Sections” (Extended mode tab, with Seerr) adds a single row of titles outside the library: far less complete.", Repository)));
        }

        if (!fileTransformation && (hss || (pluginPages && cfg.UserPageEnabled)))
        {
            w.Add(new("ft", Texts.Pack("File Transformation is not installed"),
                Texts.Pack("Home Screen Sections and Plugin Pages need it to show up. Install it from the repository {0}, then restart Jellyfin.", Repository)));
        }

        if (!pluginPages && cfg.UserPageEnabled)
        {
            w.Add(new("pages", Texts.Pack("Plugin Pages is not installed"),
                Texts.Pack("The users' Reco+ page (General tab, “User page and country”) does not appear in their menu. Install Plugin Pages and File Transformation from the repository {0}, then restart Jellyfin, or turn this page off.", Repository)));
        }

        return w;
    }
}
