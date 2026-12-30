using System;
using System.Collections.Generic;
using System.IO;
using Jellyfin.Plugin.RecoPlus.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus;

/// <summary>Reco+: personal recommendations that replace Jellyfin's.</summary>
public sealed class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>Fixed identifier of the plugin.</summary>
    public static readonly Guid PluginGuid = Guid.Parse("6b1f3c52-8d0e-4f7a-9c41-2e5d7a90c3b8");

    /// <summary>
    /// Jellyfin versions (major.minor) this plugin is built and tested for: compiled against the oldest (<c>targetAbi</c>),
    /// and in CI against the most recent Jellyfin 12 packages.
    /// </summary>
    public static readonly Version TestedFrom = new(12, 2), TestedTo = new(12, 4);

    /// <summary>The Jellyfin version is within the tested range.</summary>
    public static bool IsTested(Version v) => new Version(v.Major, v.Minor) >= TestedFrom && new Version(v.Major, v.Minor) <= TestedTo;

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        // before the first reading: Jellyfin replaces a file it cannot read by the default settings
        Migrate(StoredSettings.Check(ConfigurationFilePath, path => xmlSerializer.DeserializeFromFile(typeof(PluginConfiguration), path)) == StoredSettings.State.SetAside);
    }

    /// <summary>Current instance (null before loading).</summary>
    public static Plugin? Instance { get; private set; }

    /// <inheritdoc />
    public override string Name => "Reco+";

    /// <inheritdoc />
    public override Guid Id => PluginGuid;

    /// <inheritdoc />
    public override string Description => Texts.T("Personal recommendations (full history, abandons, sagas, Seerr requests, extended mode) instead of Jellyfin's.", I18n.Lang());

    /// <summary>
    /// The settings saved by the page. A page left open since before an update posts the old settings, without what replaced
    /// them: carried over as at a start, otherwise the replacements would silently go back to their defaults. The settings
    /// stay « lost » until the form itself is saved (it posts them as found): a calibration setting, saved alone as soon as it
    /// changes, says nothing of the others.
    /// </summary>
    public override void UpdateConfiguration(BasePluginConfiguration configuration)
    {
        if (configuration is PluginConfiguration c)
        {
            if (c.ListsLongAgoWatched is not null || c.ListsLongAgoYears is not null || c.ProposeMarked is not null)
            {
                c.SectionRulesVersion = 0;   // that page keeps today's marker but writes its own sections: these three are only in it
            }

            c.Upgrade(fresh: false);
        }

        base.UpdateConfiguration(configuration);
    }

    // old settings carried over (PluginConfiguration.Upgrade), and what a lost file leaves to remember
    private void Migrate(bool lost)
    {
        // before reading the configuration: Jellyfin creates and saves a default one when there is none
        bool fresh = !File.Exists(ConfigurationFilePath);
        var c = this.Configuration;
        bool changed = c.Upgrade(fresh);
        if (lost)
        {
            c.SettingsLost = changed = true;
        }

        if (!changed)
        {
            return;
        }

        try
        {
            SaveConfiguration();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // kept in memory; written again at the next save of the configuration page
        }
    }

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        var ns = GetType().Namespace;
        // « Reco+ » entry in the Extensions section of the dashboard menu; Material icon « style » (stacked posters), replaced
        // by the logo by the web interface script (client.js)
        yield return new PluginPageInfo
        {
            Name = "RecoPlus",
            DisplayName = "Reco+",
            EmbeddedResourcePath = ns + ".Web.configPage.html",
            EnableInMainMenu = true,
            MenuIcon = "style",
        };
    }
}
