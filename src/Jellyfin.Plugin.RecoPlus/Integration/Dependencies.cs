using System.Collections.Generic;
using System.Linq;
using System.Runtime.Loader;
using Jellyfin.Plugin.RecoPlus.Configuration;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Integration;

/// <summary>
/// Plugins a part of Reco+ depends on that are missing: said at the top of the configuration page, on every tab (the
/// maintainer's request: warnings well in sight, not a line of the Status tab). Only what keeps a configured part from
/// working; Jellyfin Enhanced, which is only a plus (cards and detail page), is not there.
/// </summary>
public static class Dependencies
{
    /// <summary>IAmParadox27's plugin repository (Home Screen Sections, File Transformation, Plugin Pages), from their README.</summary>
    public const string Repository = "https://www.iamparadox.dev/jellyfin/plugins/manifest.json";

    /// <summary>A warning: title and explanation packed (<see cref="Texts.Pack"/>), rendered in the reader's language.</summary>
    /// <param name="Key">Stable identifier (tests, page).</param>
    /// <param name="Title">What is missing.</param>
    /// <param name="Message">What it cuts and how to install it.</param>
    public sealed record Warning(string Key, string Title, string Message);

    /// <summary>Plugins loaded by Jellyfin, by assembly name.</summary>
    public static bool Installed(string assembly)
        => AssemblyLoadContext.All.SelectMany(c => c.Assemblies).Any(a => a.GetName().Name == assembly);

    /// <summary>Warnings for the plugins loaded now.</summary>
    public static List<Warning> Current(PluginConfiguration cfg)
        => For(cfg, Installed("Jellyfin.Plugin.HomeScreenSections"), Installed("Jellyfin.Plugin.FileTransformation"), Installed("Jellyfin.Plugin.PluginPages"));

    /// <summary>
    /// Warnings by the plugins present: Home Screen Sections missing (the sections are not shown on the home screen), File
    /// Transformation missing while Home Screen Sections or Plugin Pages needs it, Plugin Pages missing while the users page
    /// is on. Nothing when Reco+ is off.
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
