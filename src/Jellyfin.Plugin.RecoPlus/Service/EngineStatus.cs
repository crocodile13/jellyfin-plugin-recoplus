using System;
using System.Collections.Generic;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Service;

/// <summary>État du moteur, pour la page de configuration (textes emballés : <see cref="Texts.Pack"/>).</summary>
public sealed class EngineStatus
{
    public DateTime? LastFullRun { get; set; }

    public double LastFullRunSeconds { get; set; }

    public DateTime? LastUserRun { get; set; }

    public int UsersWithRecs { get; set; }

    public string? LastError { get; set; }

    public string PlaybackReporting { get; set; } = "not read|feminine";

    public string Seerr { get; set; } = "disabled";

    public string JellyfinEnhanced { get; set; } = "not read";

    public int ExternalTitles { get; set; }

    /// <summary>Accord TMDb pour la bibliothèque : titres aimés explorés et liens vers la bibliothèque.</summary>
    public string TmdbLibrary { get; set; } = "disabled";

    /// <summary>Listes TMDb (tendances, populaires, à venir) : titres lus et part présente dans la bibliothèque.</summary>
    public string TmdbLists { get; set; } = "disabled";

    /// <summary>
    /// Bilan de chaque liste TMDb (diagnostic : test d'intégration, état) : titres renvoyés par Seerr, gardés après les
    /// minimums, dans la bibliothèque, hors bibliothèque avec leur fiche.
    /// </summary>
    public Dictionary<string, int[]> TmdbListCounts { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Mesure de l'effet des propositions (null avant le premier calcul).</summary>
    public Measurement.Report? Measure { get; set; }

    /// <summary>Activité de l'accueil résumée (null sans données ; mesure coupée par défaut).</summary>
    public HomeActivity.Summary? Activity { get; set; }

    public bool Running { get; set; }
}
