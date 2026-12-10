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
        Migrate();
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
    /// Old settings: « On the home screen » off (before 1.0.21) = no row with titles outside the library; row titles left
    /// at the French default values (before 1.0.25) = default titles, which follow the language; rows from before 1.5.0 =
    /// sections (<see cref="Configuration.PluginConfiguration.MigrateSections"/>).
    /// </summary>
    private void Migrate()
    {
        // before reading the configuration: Jellyfin creates and saves a default one when there is none
        bool fresh = !File.Exists(ConfigurationFilePath);
        var c = this.Configuration;
        bool changed = false;
        if (c.ExtendedHomeRow is bool home)
        {
            if (!home)
            {
                c.SourcePourToi = c.SourceNouveautes = c.SourceParceQue = c.SourceFilms = RowSource.Local;
            }

            c.ExtendedHomeRow = null;
            changed = true;
        }

        // 1.4.0: the old « Suggestions » and « Movie recommendations » switches become the choice of a section
        changed |= c.MigrateFeeds();

        // thresholds of the lists of the moment left at the old default values (before 1.2.1, far too lenient: 20 votes say
        // almost nothing): the new ones, drawn from the TMDb survey; a value set by hand stays
        if (c.ListThresholdsVersion < 1)
        {
            if (c.TrendingMinVotes == 50)
            {
                c.TrendingMinVotes = 300;
            }

            if (c.PopularMinVotes == 50)
            {
                c.PopularMinVotes = 1000;
            }

            if (c.ReleasesMinVotes == 20)
            {
                c.ReleasesMinVotes = 100;
            }

            if (c.ReleasesMinRating == 6)
            {
                c.ReleasesMinRating = 6.5;
            }

            c.ListThresholdsVersion = 1;
            changed = true;
        }

        // 1.5.0: home rows become sections (once, after the migrations of the old settings they take over); valid and unique
        // identifiers, next number never reused
        changed |= c.RepairSections();

        // 1.5.1: Trending and Upcoming thresholds left at the old default values: the new ones
        changed |= c.MigrateListThresholds();

        // 1.7.0: new default sections (on for a new installation, off otherwise)
        changed |= c.AddNewPresets(fresh);

        // 1.7.0: separate row without Home Screen Sections, off on a new installation, kept otherwise
        changed |= c.MigrateStandaloneRow(fresh);

        // top of the list left equal to the row size (before 1.0.40): automatic, it now follows it
        if (c.Lists is { } lists && lists.Window == c.RowSize)
        {
            lists.Window = 0;
            changed = true;
        }

        // the French default title stored by an older version (French was the source language): no title, it follows the language
        if ((c.ExtendedTitle ?? string.Empty).Trim() == Texts.T(Integration.HomeScreenSectionsIntegration.DefaultExtended, "fr"))
        {
            c.ExtendedTitle = string.Empty;
            changed = true;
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
