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

/// <summary>Reco+ : recommandations personnelles qui remplacent celles de Jellyfin.</summary>
public sealed class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>Identifiant fixe du plugin.</summary>
    public static readonly Guid PluginGuid = Guid.Parse("6b1f3c52-8d0e-4f7a-9c41-2e5d7a90c3b8");

    /// <summary>
    /// Versions de Jellyfin (majeure.mineure) pour lesquelles ce plugin est construit et testé : compilé contre la plus
    /// ancienne (<c>targetAbi</c>), et en CI contre les paquets Jellyfin 12 les plus récents.
    /// </summary>
    public static readonly Version TestedFrom = new(12, 2), TestedTo = new(12, 4);

    /// <summary>La version de Jellyfin est dans l'intervalle testé.</summary>
    public static bool IsTested(Version v) => new Version(v.Major, v.Minor) >= TestedFrom && new Version(v.Major, v.Minor) <= TestedTo;

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        Migrate();
    }

    /// <summary>Instance courante (null avant le chargement).</summary>
    public static Plugin? Instance { get; private set; }

    /// <inheritdoc />
    public override string Name => "Reco+";

    /// <inheritdoc />
    public override Guid Id => PluginGuid;

    /// <inheritdoc />
    public override string Description => Texts.T("Personal recommendations (full history, abandons, sagas, Seerr requests, extended mode) instead of Jellyfin's.", I18n.Lang());

    /// <summary>
    /// Anciens réglages : « Sur l'accueil » coupé (avant 1.0.21) = aucune rangée avec des titres hors bibliothèque ;
    /// titres de rangées restés aux valeurs françaises par défaut (avant 1.0.25) = titres par défaut, qui suivent la langue ;
    /// rangées d'avant 1.5.0 = sections (<see cref="Configuration.PluginConfiguration.MigrateSections"/>).
    /// </summary>
    private void Migrate()
    {
        // avant de lire la configuration : Jellyfin en crée et enregistre une par défaut quand il n'y en a pas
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

        // 1.4.0 : les anciens interrupteurs « Suggestions » et « Recommandations de films » deviennent le choix d'une section
        changed |= c.MigrateFeeds();

        // seuils des listes du moment restés aux anciennes valeurs par défaut (avant 1.2.1, bien trop indulgentes : 20 votes
        // ne disent presque rien) : les nouvelles, tirées du relevé TMDb ; une valeur réglée à la main reste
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

        // 1.5.0 : les rangées d'accueil deviennent des sections (une fois, après les migrations des anciens réglages
        // qu'elles reprennent) ; identifiants valides et uniques, numéro suivant jamais réutilisé
        changed |= c.RepairSections();

        // 1.5.1 : seuils de Tendances et d'À venir restés aux anciennes valeurs par défaut : les nouvelles
        changed |= c.MigrateListThresholds();

        // 1.7.0 : nouvelles sections par défaut (actives sur une nouvelle installation, coupées sinon)
        changed |= c.AddNewPresets(fresh);

        // 1.7.0 : rangée à part sans Home Screen Sections, coupée sur une nouvelle installation, gardée sinon
        changed |= c.MigrateStandaloneRow(fresh);

        // haut de liste resté égal à la taille des rangées (avant 1.0.40) : automatique, il la suit désormais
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
        catch (Exception)
        {
            // gardé en mémoire ; réécrit au prochain enregistrement de la page de configuration
        }
    }

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        var ns = GetType().Namespace;
        // entrée « Reco+ » dans la section Extensions du menu du tableau de bord ; icône Material « style » (affiches
        // empilées), remplacée par le logo par le script de l'interface web (client.js)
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
