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
            w.Add(new("hss", Texts.Pack("Home Screen Sections n'est pas installé"),
                Texts.Pack("Les sections de l'onglet Accueil n'apparaissent pas sur l'accueil de Jellyfin : seuls les suggestions et « Plus comme ceci » viennent de Reco+. Ajoutez le dépôt {0} aux dépôts de plugins de Jellyfin, installez Home Screen Sections et File Transformation, puis redémarrez Jellyfin. À défaut, la « Rangée à part sans Home Screen Sections » (onglet Mode étendu, avec Seerr) ajoute une seule rangée de titres hors bibliothèque : bien moins complet.", Repository)));
        }

        if (!fileTransformation && (hss || (pluginPages && cfg.UserPageEnabled)))
        {
            w.Add(new("ft", Texts.Pack("File Transformation n'est pas installé"),
                Texts.Pack("Home Screen Sections et Plugin Pages en ont besoin pour s'afficher. Installez-le depuis le dépôt {0}, puis redémarrez Jellyfin.", Repository)));
        }

        if (!pluginPages && cfg.UserPageEnabled)
        {
            w.Add(new("pages", Texts.Pack("Plugin Pages n'est pas installé"),
                Texts.Pack("La page Reco+ des utilisateurs (onglet Général, « Page des utilisateurs et pays ») n'apparaît pas dans leur menu. Installez Plugin Pages et File Transformation depuis le dépôt {0}, puis redémarrez Jellyfin, ou coupez cette page.", Repository)));
        }

        return w;
    }
}
