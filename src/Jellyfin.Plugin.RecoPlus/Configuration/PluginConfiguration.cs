using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Plugins;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Configuration;

/// <summary>Mélange des titres hors bibliothèque dans les rangées mélangées.</summary>
public enum MixMode
{
    /// <summary>Un titre hors bibliothèque toutes les N cartes.</summary>
    Interleave,

    /// <summary>Libre : chacun à la place que lui donne le classement commun du moteur.</summary>
    Score
}

/// <summary>Réglages d'une rangée de liste TMDb : titres lus, part du goût, filtres des titres hors bibliothèque.</summary>
/// <param name="Count">Titres lus par sorte.</param>
/// <param name="Taste">Part du goût dans l'ordre (0 = ordre de TMDb).</param>
/// <param name="MinPopularity">Popularité TMDb minimale d'un titre hors bibliothèque.</param>
/// <param name="MinVotes">Votes TMDb minimum d'un titre hors bibliothèque.</param>
/// <param name="TasteFloor">Goût minimal d'un titre hors bibliothèque : quantile du classement de la bibliothèque du compte.</param>
/// <param name="Rotation">Renouvellement du jour (0 = ordre fixe ; <see cref="Trending.Daily"/>).</param>
public sealed record ListRowSettings(int Count, double Taste, double MinPopularity, int MinVotes, double TasteFloor, double MinRating = 0, double Rotation = 0);

/// <summary>Où une demande arrivée passe en tête.</summary>
public enum ArrivedPlace
{
    /// <summary>En tête de « Pour toi » et des suggestions (bandeaux comme Media Bar Enhanced).</summary>
    Both,

    /// <summary>En tête de « Pour toi » seulement.</summary>
    Home,

    /// <summary>En tête des suggestions seulement (bandeaux).</summary>
    Banner,
}

/// <summary>Période des tendances TMDb.</summary>
public enum TrendWindow
{
    /// <summary>Tendances de la semaine (plus stables).</summary>
    Week,

    /// <summary>Tendances du jour.</summary>
    Day
}

/// <summary>Type de webhook de notification.</summary>
public enum WebhookKind
{
    /// <summary>Aucun.</summary>
    None,

    /// <summary>ntfy (texte brut, en-têtes Title/Priority).</summary>
    Ntfy,

    /// <summary>Gotify (JSON, jeton dans X-Gotify-Key).</summary>
    Gotify,

    /// <summary>Discord (JSON « content »).</summary>
    Discord,

    /// <summary>JSON générique {title, message, level}.</summary>
    Json
}

/// <summary>
/// Configuration. Les secrets (clé Seerr, jeton de webhook) ne sont PAS ici : ils sont dans un fichier séparé
/// (droits 600) et ne sont jamais renvoyés par l'API.
/// </summary>
public sealed class PluginConfiguration : BasePluginConfiguration
{
    // ---- interrupteurs généraux

    /// <summary>Plugin actif. Désactivé : Jellyfin se comporte exactement comme sans le plugin.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Valeur d'un usage (<see cref="SuggestionsSection"/>, <see cref="MovieRecsSection"/>) : Jellyfin répond comme sans le plugin.</summary>
    public const string JellyfinAnswers = "Jellyfin";

    /// <summary>
    /// Section qui remplit les suggestions de Jellyfin (/Items/Suggestions : bandeaux comme Media Bar Enhanced, certaines
    /// applications) : son identifiant de rangée de base (« PourToi », « Tendances »… ; titres de la bibliothèque seulement),
    /// ou <see cref="JellyfinAnswers"/>. Par défaut « Pour toi », comme avant 1.4.0.
    /// </summary>
    public string SuggestionsSection { get; set; } = HomeRows.PourToi;

    /// <summary>
    /// Section qui remplit /Movies/Recommendations (onglet « Suggestions » des films, Media Bar Enhanced) : « ParceQue » =
    /// des catégories « Parce que tu as aimé X » (comme avant 1.4.0) ; une autre section = une seule catégorie, ses films ;
    /// <see cref="JellyfinAnswers"/> = Jellyfin.
    /// </summary>
    public string MovieRecsSection { get; set; } = HomeRows.ParceQue;

    /// <summary>Ancien interrupteur (avant 1.4.0), lu une fois pour la migration : coupé, <see cref="MovieRecsSection"/> = Jellyfin.</summary>
    public bool? OverrideMovieRecommendations { get; set; }

    /// <summary>N'écrit pas l'ancien interrupteur une fois migré.</summary>
    public bool ShouldSerializeOverrideMovieRecommendations() => OverrideMovieRecommendations.HasValue;

    /// <summary>Ancien interrupteur (avant 1.4.0), lu une fois pour la migration : coupé, <see cref="SuggestionsSection"/> = Jellyfin.</summary>
    public bool? OverrideSuggestions { get; set; }

    /// <summary>N'écrit pas l'ancien interrupteur une fois migré.</summary>
    public bool ShouldSerializeOverrideSuggestions() => OverrideSuggestions.HasValue;

    /// <summary>
    /// Anciens interrupteurs « Recommandations de films » et « Suggestions » (avant 1.4.0) : coupés, l'usage revient à
    /// Jellyfin ; activés (ou absents), il garde sa section par défaut, celle d'avant. Vrai si quelque chose a changé.
    /// </summary>
    public bool MigrateFeeds()
    {
        bool changed = false;
        if (OverrideSuggestions is bool sugg)
        {
            if (!sugg)
            {
                SuggestionsSection = JellyfinAnswers;
            }

            OverrideSuggestions = null;
            changed = true;
        }

        if (OverrideMovieRecommendations is bool recs)
        {
            if (!recs)
            {
                MovieRecsSection = JellyfinAnswers;
            }

            OverrideMovieRecommendations = null;
            changed = true;
        }

        return changed;
    }

    /// <summary>Section d'un usage, nettoyée : vide ou inconnue → celle par défaut ; <see cref="JellyfinAnswers"/> gardé.</summary>
    public static string FeedOf(string? value, string fallback)
    {
        var v = (value ?? string.Empty).Trim();
        if (string.Equals(v, JellyfinAnswers, StringComparison.OrdinalIgnoreCase))
        {
            return JellyfinAnswers;
        }

        return HomeRows.KindRows.Contains(v, StringComparer.Ordinal) ? v : fallback;
    }

    /// <summary>Section des suggestions, nettoyée (méthode : rien de plus dans la configuration enregistrée).</summary>
    public string SuggestionsFeed() => CustomFeed(SuggestionsSection) ?? FeedOf(SuggestionsSection, HomeRows.PourToi);

    /// <summary>Section de /Movies/Recommendations, nettoyée.</summary>
    public string MovieRecsFeed() => CustomFeed(MovieRecsSection) ?? FeedOf(MovieRecsSection, HomeRows.ParceQue);

    // une section personnalisée existante (même coupée sur l'accueil), sinon null
    private string? CustomFeed(string? value) => Custom((value ?? string.Empty).Trim())?.Id;

    /// <summary>Remplace « Plus comme ceci » pour les films et séries (aujourd'hui : séries au hasard).</summary>
    public bool OverrideSimilar { get; set; } = true;

    /// <summary>Part de personnalisation dans « Plus comme ceci » (0 = pure ressemblance).</summary>
    public double SimilarPersonalization { get; set; } = 0.25;

    /// <summary>
    /// Titre de la rangée principale. Les rangées affichées, leur ordre et leur activation par compte se règlent dans
    /// Home Screen Sections : Reco+ déclare toujours toutes ses rangées et ne fait que les remplir.
    /// </summary>
    public string HssSectionTitle { get; set; } = string.Empty;

    /// <summary>Titres par rangée d'accueil.</summary>
    public int RowSize { get; set; } = 20;

    /// <summary>
    /// Reprises entre rangées : un titre déjà montré revient dans une autre rangée s'il fait partie de ce pourcentage de
    /// ses meilleurs titres (0 = aucun titre dans deux rangées).
    /// </summary>
    public int RowRepeatPercent { get; set; }

    /// <summary>Reprises entre rangées : nombre maximal de rangées où un même titre apparaît (1 = aucune reprise).</summary>
    public int RowRepeatMax { get; set; } = 3;

    /// <summary>
    /// Titre de la rangée des films, moitié de la suite du classement (vide = titre par défaut, dans la langue du lecteur ;
    /// de même pour les autres titres).
    /// </summary>
    public string RowMoviesTitle { get; set; } = string.Empty;

    /// <summary>Titre de la rangée des séries, moitié de la suite du classement.</summary>
    public string RowSeriesTitle { get; set; } = string.Empty;

    /// <summary>Titre de la suite du classement réunie (films et séries).</summary>
    public string RowSuiteTitle { get; set; } = string.Empty;

    /// <summary>Titre de la rangée des nouveautés.</summary>
    public string RowNewTitle { get; set; } = string.Empty;

    /// <summary>« Nouveautés » : arrivés depuis ce nombre de jours.</summary>
    public int RowNewDays { get; set; } = 30;

    /// <summary>Titre des rangées « Parce que … » ({titre} ou {title} = le titre aimé).</summary>
    public string RowBecauseTitle { get; set; } = string.Empty;

    /// <summary>Titre de la rangée des tendances.</summary>
    public string RowTrendingTitle { get; set; } = string.Empty;

    /// <summary>Titre de la rangée des plus populaires de tous les temps (titres les plus votés sur TMDb).</summary>
    public string RowPopularTitle { get; set; } = string.Empty;

    /// <summary>Titre de la rangée des nouvelles sorties.</summary>
    public string RowReleasesTitle { get; set; } = string.Empty;

    /// <summary>Titre de la rangée des titres à venir.</summary>
    public string RowUpcomingTitle { get; set; } = string.Empty;

    // sortes de titres de chaque rangée : films et séries ensemble, films, séries, ou deux rangées séparées
    // (« Films pour toi » et « Séries pour toi » sont déjà d'une seule sorte)

    /// <summary>Sortes de titres de la rangée principale.</summary>
    public KindFilter KindPourToi { get; set; } = KindFilter.Both;

    /// <summary>Sortes de titres de la rangée des tendances.</summary>
    public KindFilter KindTendances { get; set; } = KindFilter.Both;

    /// <summary>Sortes de titres de la rangée des titres populaires.</summary>
    public KindFilter KindPopulaires { get; set; } = KindFilter.Both;

    /// <summary>Sortes de titres de la rangée des nouvelles sorties.</summary>
    public KindFilter KindSorties { get; set; } = KindFilter.Both;

    /// <summary>Sortes de titres de la rangée des titres à venir.</summary>
    public KindFilter KindAVenir { get; set; } = KindFilter.Both;

    /// <summary>Sortes de titres de la rangée des nouveautés.</summary>
    public KindFilter KindNouveautes { get; set; } = KindFilter.Both;

    /// <summary>Sortes de titres des rangées « Parce que … ».</summary>
    public KindFilter KindParceQue { get; set; } = KindFilter.Both;

    /// <summary>Sortes de titres de la suite du classement : séparée par défaut (rangées « Films » et « Séries »).</summary>
    public KindFilter KindSuite { get; set; } = KindFilter.Split;

    /// <summary>Titre de la moitié « films » de la rangée principale séparée (vide = titre de la rangée suivi de « : films »).</summary>
    public string TitlePourToiFilms { get; set; } = string.Empty;

    /// <summary>Titre de la moitié « séries » de la rangée principale séparée (vide = titre de la rangée suivi de « : séries »).</summary>
    public string TitlePourToiSeries { get; set; } = string.Empty;

    /// <summary>Titre de la moitié « films » de la rangée des tendances séparée (vide = titre de la rangée suivi de « : films »).</summary>
    public string TitleTendancesFilms { get; set; } = string.Empty;

    /// <summary>Titre de la moitié « séries » de la rangée des tendances séparée (vide = titre de la rangée suivi de « : séries »).</summary>
    public string TitleTendancesSeries { get; set; } = string.Empty;

    /// <summary>Titre de la moitié « films » de la rangée des titres populaires séparée (vide = titre de la rangée suivi de « : films »).</summary>
    public string TitlePopulairesFilms { get; set; } = string.Empty;

    /// <summary>Titre de la moitié « séries » de la rangée des titres populaires séparée (vide = titre de la rangée suivi de « : séries »).</summary>
    public string TitlePopulairesSeries { get; set; } = string.Empty;

    /// <summary>Titre de la moitié « films » de la rangée des nouvelles sorties séparée (vide = titre de la rangée suivi de « : films »).</summary>
    public string TitleSortiesFilms { get; set; } = string.Empty;

    /// <summary>Titre de la moitié « séries » de la rangée des nouvelles sorties séparée (vide = titre de la rangée suivi de « : séries »).</summary>
    public string TitleSortiesSeries { get; set; } = string.Empty;

    /// <summary>Titre de la moitié « films » de la rangée des titres à venir séparée (vide = titre de la rangée suivi de « : films »).</summary>
    public string TitleAVenirFilms { get; set; } = string.Empty;

    /// <summary>Titre de la moitié « séries » de la rangée des titres à venir séparée (vide = titre de la rangée suivi de « : séries »).</summary>
    public string TitleAVenirSeries { get; set; } = string.Empty;

    /// <summary>Titre de la moitié « films » de la rangée des nouveautés séparée (vide = titre de la rangée suivi de « : films »).</summary>
    public string TitleNouveautesFilms { get; set; } = string.Empty;

    /// <summary>Titre de la moitié « séries » de la rangée des nouveautés séparée (vide = titre de la rangée suivi de « : séries »).</summary>
    public string TitleNouveautesSeries { get; set; } = string.Empty;

    /// <summary>Titre de la moitié « films » de la rangée « Parce que … » ({titre} possible) séparée (vide = titre de la rangée suivi de « : films »).</summary>
    public string TitleParceQueFilms { get; set; } = string.Empty;

    /// <summary>Titre de la moitié « séries » de la rangée « Parce que … » ({titre} possible) séparée (vide = titre de la rangée suivi de « : séries »).</summary>
    public string TitleParceQueSeries { get; set; } = string.Empty;

    /// <summary>Titre saisi pour une moitié de rangée séparée (null : aucun pour cette rangée).</summary>
    public string? SplitTitle(string kindRow, KindFilter half) => (kindRow, half == KindFilter.Movies) switch
    {
        (HomeRows.PourToi, true) => TitlePourToiFilms,
        (HomeRows.PourToi, false) => TitlePourToiSeries,
        (HomeRows.Tendances, true) => TitleTendancesFilms,
        (HomeRows.Tendances, false) => TitleTendancesSeries,
        (HomeRows.Populaires, true) => TitlePopulairesFilms,
        (HomeRows.Populaires, false) => TitlePopulairesSeries,
        (HomeRows.Sorties, true) => TitleSortiesFilms,
        (HomeRows.Sorties, false) => TitleSortiesSeries,
        (HomeRows.AVenir, true) => TitleAVenirFilms,
        (HomeRows.AVenir, false) => TitleAVenirSeries,
        (HomeRows.Nouveautes, true) => TitleNouveautesFilms,
        (HomeRows.Nouveautes, false) => TitleNouveautesSeries,
        (HomeRows.ParceQue, true) => TitleParceQueFilms,
        (HomeRows.ParceQue, false) => TitleParceQueSeries,
        _ => Custom(kindRow) is { } c ? (half == KindFilter.Movies ? c.TitleMovies : c.TitleSeries) : null,
    };

    /// <summary>Rangée des tendances active (coupée : ni déclarée à Home Screen Sections, ni calculée, ni lue sur TMDb).</summary>
    public bool ShowTendances { get; set; } = true;

    /// <summary>
    /// Rangée « Pour toi » active (coupée : ni déclarée ni calculée comme rangée, ses titres vont aux rangées suivantes ;
    /// les usages qui la lisent, suggestions et bandeaux, la gardent : elle reste leur classement).
    /// </summary>
    public bool ShowPourToi { get; set; } = true;

    /// <summary>
    /// Sections personnalisées (« Ajouter une section »), dans l'ordre de leur création. Une nouvelle installation, ou une
    /// configuration d'avant 1.4.0, n'en a aucune : rien ne change.
    /// </summary>
    public List<CustomSection> CustomSections { get; set; } = new();

    /// <summary>
    /// Ordre de priorité des sections dans la répartition (identifiants de rangées de base, préréglées et personnalisées).
    /// Vide : l'ordre d'avant 1.4.0. Réparé à la lecture (<see cref="global::RecoPlus.Engine.SectionOrder.Effective"/>) : rien d'inconnu, rien d'oublié.
    /// </summary>
    public List<string> SectionOrder { get; set; } = new();

    /// <summary>
    /// Sections personnalisées déjà ajoutées une fois au tableau de Home Screen Sections (tenu par Reco+) : retirées ensuite
    /// par l'administrateur, elles n'y sont pas remises.
    /// </summary>
    public List<string> CustomsOffered { get; set; } = new();

    /// <summary>Numéro de la prochaine section personnalisée (« Perso7 ») : un identifiant n'est jamais réutilisé.</summary>
    public int NextCustomId { get; set; } = 1;

    /// <summary>Section personnalisée (bornée) d'un identifiant de rangée de base, ou null.</summary>
    public CustomSection? Custom(string? baseRow)
        => baseRow is null || !CustomSection.IsId(baseRow) ? null : SanitizedCustoms().FirstOrDefault(c => c.Id == baseRow);

    /// <summary>Sections personnalisées valides (bornées), sans doublon d'identifiant, dans l'ordre de leur création.</summary>
    public List<CustomSection> Customs() => new(SanitizedCustoms());

    // copies bornées, relues à chaque appel : jamais une copie périmée (une section modifiée sur place se voit aussitôt)
    private List<CustomSection> SanitizedCustoms() => ValidCustoms(CustomSections).Select(x => x.Sanitized()).ToList();

    // sections d'identifiant valide, la première de chaque identifiant, telles qu'enregistrées
    private static List<CustomSection> ValidCustoms(List<CustomSection>? src)
        => (src ?? new List<CustomSection>()).Where(c => c is not null && CustomSection.IsId(c.Id)).GroupBy(c => c.Id, StringComparer.Ordinal)
            .Select(g => g.First()).ToList();

    /// <summary>Titres montrés d'une rangée : la taille propre d'une section personnalisée, sinon celle des rangées.</summary>
    public int RowSizeOf(string row) => Custom(HomeRows.KindOfRow(row)) is { Size: > 0 } c ? Math.Clamp(c.Size, 5, 60) : Math.Clamp(RowSize, 5, 60);

    /// <summary>Toutes les rangées de base dans l'ordre de priorité (préréglées et personnalisées), réparé.</summary>
    public List<string> Order() => global::RecoPlus.Engine.SectionOrder.Effective(SectionOrder, HomeRows.KindRows, Customs().Select(c => c.Id).ToList());

    /// <summary>
    /// Sections personnalisées : identifiants valides et uniques, numéro suivant au-delà du plus grand (un identifiant n'est
    /// jamais réutilisé). Seuls les identifiants sont réparés : chaque section garde ses valeurs telles qu'enregistrées
    /// (bornées seulement à la lecture), une valeur qu'une autre version connaît n'est jamais perdue. Vrai si quelque chose a
    /// changé (enregistré par l'appelant).
    /// </summary>
    public bool RepairCustoms()
    {
        var before = (CustomSections?.Count ?? -1, NextCustomId);
        CustomSections = ValidCustoms(CustomSections);
        int max = CustomSections.Select(c => int.TryParse(c.Id[5..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0).DefaultIfEmpty(0).Max();
        NextCustomId = Math.Max(Math.Max(1, NextCustomId), max + 1);
        return before != (CustomSections.Count, NextCustomId);
    }

    /// <summary>Rangée des plus populaires de tous les temps active.</summary>
    public bool ShowPopulaires { get; set; } = true;

    /// <summary>Rangée des nouvelles sorties active.</summary>
    public bool ShowSorties { get; set; } = true;

    /// <summary>Rangée des titres à venir active.</summary>
    public bool ShowAVenir { get; set; } = true;

    /// <summary>Rangée des nouveautés active.</summary>
    public bool ShowNouveautes { get; set; } = true;

    /// <summary>Rangées « Parce que tu as aimé … » actives (les trois).</summary>
    public bool ShowParceQue { get; set; } = true;

    /// <summary>Suite du classement active (ses deux moitiés quand elle est séparée).</summary>
    public bool ShowSuite { get; set; } = true;

    /// <summary>Rangée active (« ParceQue2 », « TendancesFilms », « Films » → leur rangée de base).</summary>
    public bool RowOn(string row) => HomeRows.KindOfRow(row) switch
    {
        HomeRows.PourToi => ShowPourToi,
        HomeRows.Tendances => ShowTendances,
        HomeRows.Populaires => ShowPopulaires,
        HomeRows.Sorties => ShowSorties,
        HomeRows.AVenir => ShowAVenir,
        HomeRows.Nouveautes => ShowNouveautes,
        HomeRows.ParceQue => ShowParceQue,
        HomeRows.Suite => ShowSuite,
        var b => Custom(b) is not { } c || c.Enabled,
    };

    /// <summary>Sortes de titres choisies pour une rangée de base (« ParceQue2 » → celles de « ParceQue »).</summary>
    public KindFilter KindOf(string baseRow) => HomeRows.KindOfRow(baseRow) switch
    {
        HomeRows.PourToi => KindPourToi,
        HomeRows.Tendances => KindTendances,
        HomeRows.Populaires => KindPopulaires,
        HomeRows.Sorties => KindSorties,
        HomeRows.AVenir => KindAVenir,
        HomeRows.Nouveautes => KindNouveautes,
        HomeRows.ParceQue => KindParceQue,
        HomeRows.Suite => KindSuite,
        var b => Custom(b)?.Kind ?? KindFilter.Both,
    };

    // rangées tirées des listes TMDb (via Seerr)

    /// <summary>Tendances : celles de la semaine ou du jour.</summary>
    public TrendWindow TrendingWindow { get; set; } = TrendWindow.Week;

    /// <summary>Tendances : titres lus par sorte (films, séries), dans l'ordre de TMDb.</summary>
    public int TrendingCount { get; set; } = 40;

    /// <summary>Tendances : part du goût du compte dans l'ordre de la rangée (0 = ordre de TMDb, 1 = goût seul).</summary>
    public double TrendingTaste { get; set; } = 0.6;

    /// <summary>Populaires : titres lus par sorte.</summary>
    public int PopularCount { get; set; } = 40;

    /// <summary>Populaires : part du goût du compte dans l'ordre de la rangée.</summary>
    public double PopularTaste { get; set; } = 0.6;

    /// <summary>Nouvelles sorties : titres lus par sorte.</summary>
    public int ReleasesCount { get; set; } = 40;

    /// <summary>Nouvelles sorties : part du goût du compte dans l'ordre de la rangée (bas : ce qui sort compte plus que les goûts).</summary>
    public double ReleasesTaste { get; set; } = 0.3;

    /// <summary>Nouvelles sorties : sortis depuis ce nombre de jours (films : dans le pays du compte ; séries : première diffusion).</summary>
    public int ReleasesDays { get; set; } = 60;

    /// <summary>À venir : titres lus par sorte.</summary>
    public int UpcomingCount { get; set; } = 40;

    /// <summary>À venir : part du goût du compte dans l'ordre de la rangée.</summary>
    public double UpcomingTaste { get; set; } = 0.8;

    /// <summary>Tendances : renouvellement du jour (0 = ordre fixe, 1 = le plus fort).</summary>
    public double TrendingRotation { get; set; } = 0.3;

    /// <summary>Les plus populaires de tous les temps : renouvellement du jour (la liste elle-même ne bouge presque pas).</summary>
    public double PopularRotation { get; set; } = 0.6;

    /// <summary>Nouvelles sorties : renouvellement du jour.</summary>
    public double ReleasesRotation { get; set; } = 0.3;

    /// <summary>À venir : renouvellement du jour.</summary>
    public double UpcomingRotation { get; set; } = 0.3;

    /// <summary>Rangées de listes : proposer aussi un titre vu il y a très longtemps (coupé par défaut).</summary>
    public bool ListsLongAgoWatched { get; set; }

    /// <summary>Rangées de listes : « très longtemps » = au moins ce nombre d'années depuis la dernière lecture.</summary>
    public int ListsLongAgoYears { get; set; } = 3;

    /// <summary>Taille de lecture et part du goût d'une rangée de liste.</summary>
    public ListRowSettings ListSettings(string row) => row switch
    {
        HomeRows.Tendances => new(Math.Clamp(TrendingCount, 5, 100), Unit(TrendingTaste), Pos(TrendingMinPopularity), Math.Max(0, TrendingMinVotes), Unit(TrendingTasteFloor),
            Rating(TrendingMinRating), Unit(TrendingRotation)),
        HomeRows.Populaires => new(Math.Clamp(PopularCount, 5, 100), Unit(PopularTaste), Pos(PopularMinPopularity), Math.Max(0, PopularMinVotes), Unit(PopularTasteFloor),
            Rating(PopularMinRating), Unit(PopularRotation)),
        HomeRows.Sorties => new(Math.Clamp(ReleasesCount, 5, 100), Unit(ReleasesTaste), Pos(ReleasesMinPopularity), Math.Max(0, ReleasesMinVotes), Unit(ReleasesTasteFloor),
            Rating(ReleasesMinRating), Unit(ReleasesRotation)),
        // à venir : pas encore sortis, donc ni votes ni note (relevé : 0 vote pour tous) ; l'attente (popularité) et le goût font le tri
        _ => new(Math.Clamp(UpcomingCount, 5, 100), Unit(UpcomingTaste), Pos(UpcomingMinPopularity), 0, Unit(UpcomingTasteFloor),
            0, Unit(UpcomingRotation)),
    };

    // listes du moment, titres hors bibliothèque : seulement ceux qui comptent (popularité TMDb, votes) et qui
    // conviennent assez au compte (goût minimal : place dans son propre classement de la bibliothèque)

    /// <summary>Seuils des listes passés aux valeurs du relevé TMDb (migration, une seule fois ; 0 = pas encore).</summary>
    public int ListThresholdsVersion { get; set; }

    /// <summary>Tendances hors bibliothèque : popularité TMDb minimale (0 = aucune).</summary>
    public double TrendingMinPopularity { get; set; }

    // seuils de votes et de note : relevé TMDb de novembre 2026 (2 800 titres des listes, via Seerr) ; un minimum de
    // votes vaut pour un film d'au moins un mois (moins pour un plus récent), une série n'en demande que le quart
    // (Releases.SeriesVoteShare) ; la note est la note fiable (peu de votes : ramenée vers la moyenne)

    /// <summary>Tendances hors bibliothèque : votes TMDb minimum (300 : les tendances de plus de deux mois en ont 563 en médiane).</summary>
    public int TrendingMinVotes { get; set; } = 300;

    /// <summary>Tendances hors bibliothèque : note TMDb minimale (0 = aucune).</summary>
    public double TrendingMinRating { get; set; } = 6;

    /// <summary>Tendances hors bibliothèque : goût minimal (0 = aucun ; 0,5 = au moins aussi bien classé que la moitié de la bibliothèque du compte).</summary>
    public double TrendingTasteFloor { get; set; } = 0.3;

    /// <summary>Populaires hors bibliothèque : popularité TMDb minimale.</summary>
    public double PopularMinPopularity { get; set; }

    /// <summary>Les plus populaires de tous les temps, hors bibliothèque : votes TMDb minimum.</summary>
    public int PopularMinVotes { get; set; } = 1000;

    /// <summary>Les plus populaires de tous les temps, hors bibliothèque : note TMDb minimale (très votés ne veut pas dire bons).</summary>
    public double PopularMinRating { get; set; } = 6.5;

    /// <summary>Populaires hors bibliothèque : goût minimal.</summary>
    public double PopularTasteFloor { get; set; } = 0.3;

    /// <summary>
    /// Nouvelles sorties : popularité TMDb minimale, bibliothèque comprise (le tri de la rangée : ce que le public attend
    /// vraiment, pas tout ce qui sort).
    /// </summary>
    public double ReleasesMinPopularity { get; set; } = 10;

    /// <summary>
    /// Nouvelles sorties : votes TMDb minimum, bibliothèque comprise (100 : le quart le plus voté des films sortis depuis
    /// un à deux mois ; 20 laissait passer presque tout).
    /// </summary>
    public int ReleasesMinVotes { get; set; } = 100;

    /// <summary>Nouvelles sorties : note TMDb minimale, bibliothèque comprise (écarte les sorties de piètre qualité).</summary>
    public double ReleasesMinRating { get; set; } = 6.5;

    /// <summary>Nouvelles sorties hors bibliothèque : goût minimal (bas : la rangée suit l'actualité plus que les goûts).</summary>
    public double ReleasesTasteFloor { get; set; } = 0.1;

    /// <summary>À venir hors bibliothèque : popularité TMDb minimale (pas encore de votes : c'est l'attente qui compte).</summary>
    public double UpcomingMinPopularity { get; set; } = 10;

    /// <summary>À venir hors bibliothèque : goût minimal (plus haut : sans note ni votes, le goût fait le tri).</summary>
    public double UpcomingTasteFloor { get; set; } = 0.5;

    private static double Pos(double v) => double.IsFinite(v) ? Math.Max(0, v) : 0;

    private static double Rating(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 10) : 0;

    private static double Unit(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;

    /// <summary>
    /// Compter ce qui est montré sans être ouvert (seulement quand une rangée Reco+ est réellement à l'écran du compte
    /// connecté) : un titre ignoré plusieurs jours descend, puis remonte avec le temps.
    /// </summary>
    public bool TrackImpressions { get; set; } = true;

    /// <summary>Fuseau horaire des visionnages (identifiant IANA, ex. Europe/Paris) ; vide = celui du serveur.</summary>
    public string TimeZone { get; set; } = string.Empty;

    /// <summary>Langue de l'interface du plugin (page de configuration, accueil, notifications) ; système = celle de Jellyfin.</summary>
    public UiLanguage Language { get; set; } = UiLanguage.System;

    /// <summary>Méthode du calibrage.</summary>
    public CalibrationMethod CalibrationMethod { get; set; } = CalibrationMethod.ChoiceModel;   // rapide ; Auto lance aussi les méthodes longues

    /// <summary>Calibrage : groupes de comptes de la validation croisée (2-10) ; 0 = automatique (√comptes).</summary>
    public int CalibrationFolds { get; set; }

    /// <summary>Calibrage : groupes pour la recherche par curseurs et le réseau (2-10) ; 0 = automatique (√(2 × groupes)).</summary>
    public int CalibrationSlowFolds { get; set; }

    /// <summary>Calibrage : groupes du choix de régularisation imbriqué (2-10) ; 0 = automatique (2).</summary>
    public int CalibrationInnerFolds { get; set; }

    /// <summary>Calibrage : choix de l'étape du chemin (automatique = prudent).</summary>
    public CalibrationPrudence CalibrationPrudence { get; set; } = CalibrationPrudence.Auto;

    /// <summary>Calibrage : passes de la recherche par curseurs ; 0 = automatique (2).</summary>
    public int CalibrationPasses { get; set; }

    /// <summary>Calibrage : affinages par réglage de la recherche par curseurs ; 0 = automatique (4).</summary>
    public int CalibrationRefine { get; set; }

    /// <summary>Calibrage : gain minimal en validation croisée pour recommander (%) ; 0 = automatique (1 %).</summary>
    public double CalibrationMinGain { get; set; }

    /// <summary>Réglages du calibrage lui-même.</summary>
    public CalibrationOptions BuildCalibrationOptions() => new()
    {
        Folds = CalibrationFolds,
        SlowFolds = CalibrationSlowFolds,
        InnerFolds = CalibrationInnerFolds,
        Prudence = CalibrationPrudence,
        Passes = CalibrationPasses,
        Refine = CalibrationRefine,
        MinGainPercent = CalibrationMinGain,
    };

    /// <summary>
    /// Proposer aussi ce que le compte a déjà marqué sans l'avoir lu : noté, en favori, en liste de suivi, demandé. Non
    /// par défaut : une note ou un favori, c'est un titre vu ; une liste de suivi, c'est déjà une liste.
    /// </summary>
    public bool ProposeMarked { get; set; }

    /// <summary>Taille de la liste calculée par utilisateur.</summary>
    public int ListSize { get; set; } = 200;

    /// <summary>Délai avant recalcul d'un compte après une lecture (secondes).</summary>
    public int DebounceSeconds { get; set; } = 120;

    /// <summary>Écart minimal entre deux recalculs d'un même compte, en minutes (0 = aucun).</summary>
    public int UserMinIntervalMinutes { get; set; } = 15;

    /// <summary>Réglages du moteur.</summary>
    public EngineSettings Engine { get; set; } = new();

    /// <summary>
    /// Nouveautés de ce que le compte suit placées en tête (0 = jamais) : nouveaux épisodes ou nouvelle saison d'une
    /// série qu'il a rattrapée, volet suivant d'une saga. Jamais un titre qu'il a demandé lui-même.
    /// </summary>
    public int NewEpisodesPinned { get; set; } = 3;

    /// <summary>Pendant ce nombre de jours après l'arrivée de la nouveauté.</summary>
    public int NewEpisodesMaxDays { get; set; } = 45;

    /// <summary>
    /// Titre demandé par le compte (Seerr) qui vient d'arriver dans la bibliothèque : en tête de « Pour toi » (et des
    /// suggestions lues par les bandeaux) pendant ce nombre de jours, puis classé comme n'importe quel titre (0 = jamais).
    /// </summary>
    public int RequestArrivedDays { get; set; } = 3;

    /// <summary>Où une demande arrivée passe en tête : « Pour toi », les suggestions lues par les bandeaux, ou les deux.</summary>
    public ArrivedPlace RequestArrivedWhere { get; set; } = ArrivedPlace.Both;

    /// <summary>Lire les masquages (« pas intéressé ») et les avis notés de Jellyfin Enhanced.</summary>
    public bool UseJellyfinEnhanced { get; set; } = true;

    /// <summary>Lire le nombre de votes TMDb dans les fiches Seerr (confiance dans les notes).</summary>
    public bool UseSeerrVotes { get; set; } = true;

    /// <summary>Lire les listes de suivi Seerr (intention, plus faible qu'une demande).</summary>
    public bool UseSeerrWatchlist { get; set; } = true;

    /// <summary>
    /// Recommandations TMDb des titres aimés (via Seerr, en cache) pour classer aussi les titres de la bibliothèque :
    /// « Accord TMDb » (onglet Moteur).
    /// </summary>
    public bool UseTmdbLibrarySignal { get; set; } = true;

    /// <summary>Titres aimés par compte dont on lit les recommandations TMDb pour la bibliothèque.</summary>
    public int TmdbLibraryAnchors { get; set; } = 30;

    /// <summary>Présentation des listes : filtres, hasard du jour, minimums de films et de séries.</summary>
    public ListOptions Lists { get; set; } = new();

    /// <summary>Comptes ignorés par Reco+ (identifiants) : Jellyfin leur répond normalement et leur historique ne compte pas pour le foyer.</summary>
    public List<string> ExcludedUsers { get; set; } = new();

    /// <summary>Réglages précédents (retour arrière après un calibrage appliqué).</summary>
    public EngineSettings? PreviousEngine { get; set; }

    /// <summary>Chemin de la base Playback Reporting (vide = détection automatique).</summary>
    public string PlaybackReportingDbPath { get; set; } = string.Empty;

    // ---- Seerr

    /// <summary>Utiliser Seerr (demandes = signal, titres demandés arrivés en tête).</summary>
    public bool SeerrEnabled { get; set; }

    /// <summary>URL interne de Seerr, vue depuis le serveur Jellyfin.</summary>
    public string SeerrUrl { get; set; } = string.Empty;

    /// <summary>URL publique de Seerr pour les liens (vide = URL interne).</summary>
    public string SeerrPublicUrl { get; set; } = string.Empty;

    /// <summary>Langue des métadonnées TMDb (doit correspondre à celle de la bibliothèque) ; vide = celle des métadonnées de Jellyfin.</summary>
    public string SeerrLanguage { get; set; } = string.Empty;

    /// <summary>Langue TMDb effective : le réglage, sinon la langue préférée des métadonnées du serveur, sinon l'anglais.</summary>
    public string TmdbLanguage() => !string.IsNullOrWhiteSpace(SeerrLanguage) ? SeerrLanguage.Trim() : I18n.Metadata().Language ?? "en";

    /// <summary>Appels de Reco+ à Seerr par seconde, au plus (2 en cours au plus) : laisse Seerr répondre aux utilisateurs.</summary>
    public int SeerrRate { get; set; } = 8;

    /// <summary>Pays de référence des classifications (contrôle parental des titres hors bibliothèque) ; vide = celui des métadonnées de Jellyfin.</summary>
    public string RatingCountry { get; set; } = string.Empty;

    /// <summary>Pays des classifications effectif : le réglage, sinon le pays des métadonnées du serveur, sinon les États-Unis.</summary>
    public string ClassificationCountry() => (!string.IsNullOrWhiteSpace(RatingCountry) ? RatingCountry : I18n.Metadata().Country ?? "US").Trim().ToUpperInvariant();

    /// <summary>
    /// Pays des comptes : vide = détecté pour chaque compte (<see cref="Regions"/>), sauf s'il a choisi le sien dans sa page
    /// Reco+ ; « FR » ou « FR,BE,CH » = ces pays pour tous ; « * » = international (aucun pays favorisé, dates de sortie
    /// mondiales).
    /// </summary>
    public string Region { get; set; } = string.Empty;

    /// <summary>Pays d'un compte quand rien ne permet de le détecter ; vide = le pays des métadonnées de Jellyfin (sinon les États-Unis).</summary>
    public string RegionFallback { get; set; } = string.Empty;

    // ---- page de chaque utilisateur (Plugin Pages)

    /// <summary>Page « Reco+ » dans le menu de chaque utilisateur (Plugin Pages installé) : ses propres réglages.</summary>
    public bool UserPageEnabled { get; set; } = true;

    /// <summary>Page de l'utilisateur : il peut choisir son pays.</summary>
    public bool UserCanSetRegion { get; set; } = true;

    /// <summary>Page de l'utilisateur : il peut couper les titres hors bibliothèque pour lui.</summary>
    public bool UserCanSetExtended { get; set; } = true;

    // ---- mode étendu

    /// <summary>Mode étendu : recommande aussi des titres absents de la bibliothèque (catalogue Seerr).</summary>
    public bool ExtendedEnabled { get; set; }

    /// <summary>Nombre de titres hors bibliothèque proposés.</summary>
    public int ExtendedCount { get; set; } = 40;

    /// <summary>
    /// Audace des découvertes (0 prudente, 50 équilibrée, 100 aventureuse) : position du curseur de la page, qui règle d'un
    /// geste les votes et la note TMDb minimum de l'exploration, les genres explorés pour les pépites et le hasard du jour
    /// (ces réglages restent seuls lus par le calcul ; 50 = leurs valeurs par défaut).
    /// </summary>
    public int ExtendedBoldness { get; set; } = 50;

    /// <summary>Titres aimés utilisés comme points de départ dans le catalogue.</summary>
    public int ExtendedAnchors { get; set; } = 30;

    /// <summary>Pages de recommandations et de titres similaires TMDb lues par titre aimé (20 titres environ par page).</summary>
    public int ExtendedPages { get; set; } = 2;

    /// <summary>Candidats détaillés par compte (appels Seerr, mis en cache).</summary>
    public int ExtendedDetails { get; set; } = 200;

    // exploration : d'autres sources de candidats que les recommandations des titres aimés

    /// <summary>Source : les mieux notés de TMDb, tous genres (liste commune à tous les comptes).</summary>
    public bool ExtendedTopRated { get; set; } = true;

    /// <summary>« Les mieux notés » : nombre minimal de votes TMDb.</summary>
    public int ExtendedTopRatedMinVotes { get; set; } = 1000;

    /// <summary>« Les mieux notés » : pages lues par sorte (films, séries), la première et les autres tirées au hasard du jour.</summary>
    public int ExtendedTopRatedPages { get; set; } = 2;

    /// <summary>Source : les mieux notés des genres préférés du compte.</summary>
    public bool ExtendedByGenre { get; set; } = true;

    /// <summary>Genres préférés explorés.</summary>
    public int ExtendedGenres { get; set; } = 5;

    /// <summary>Source : les mieux notés des thèmes (mots-clés TMDb) récurrents dans les titres aimés.</summary>
    public bool ExtendedByKeyword { get; set; } = true;

    /// <summary>Thèmes explorés (présents dans au moins 2 titres aimés).</summary>
    public int ExtendedKeywords { get; set; } = 10;

    /// <summary>Source : volets manquants des sagas dont un titre est aimé.</summary>
    public bool ExtendedSagas { get; set; } = true;

    /// <summary>Source : titres des réalisateurs, créateurs et scénaristes récurrents dans les titres aimés.</summary>
    public bool ExtendedByPeople { get; set; } = true;

    /// <summary>Auteurs : présents dans au moins ce nombre de titres aimés.</summary>
    public int ExtendedPeopleMinTitles { get; set; } = 2;

    /// <summary>Auteurs explorés.</summary>
    public int ExtendedPeople { get; set; } = 10;

    /// <summary>Source : les mieux notés des studios (films) et chaînes (séries) récurrents dans les titres aimés.</summary>
    public bool ExtendedByStudio { get; set; } = true;

    /// <summary>Studios : présents dans au moins ce nombre de titres aimés.</summary>
    public int ExtendedStudioMinTitles { get; set; } = 3;

    /// <summary>Studios explorés.</summary>
    public int ExtendedStudios { get; set; } = 5;

    /// <summary>Source : les mieux notés dans les langues d'origine qui pèsent dans les titres aimés.</summary>
    public bool ExtendedByLanguage { get; set; } = true;

    /// <summary>Langues : part minimale (en %) des titres aimés.</summary>
    public int ExtendedLanguageMinShare { get; set; } = 15;

    /// <summary>Source : croisements des pistes les plus fortes (genre × thème, genre × langue d'origine).</summary>
    public bool ExtendedCrossings { get; set; } = true;

    /// <summary>Croisements explorés (par sorte : films, séries).</summary>
    public int ExtendedCrossingsMax { get; set; } = 6;

    /// <summary>Source : pépites, titres très bien notés mais peu connus (peu de votes), dans les genres préférés.</summary>
    public bool ExtendedGems { get; set; } = true;

    /// <summary>Pépites : note TMDb minimale (plus haute : peu de votes, note moins sûre).</summary>
    public double ExtendedGemMinRating { get; set; } = 7.8;

    /// <summary>Titres hors bibliothèque, toutes sources : votes TMDb minimum (et titres pas encore sortis écartés).</summary>
    public int ExtendedMinVotesAll { get; set; } = 50;

    /// <summary>Titres hors bibliothèque : durée minimale d'un film en minutes (courts métrages écartés ; 0 = aucune).</summary>
    public int ExtendedMinRuntime { get; set; } = 40;

    /// <summary>Pépites : votes TMDb minimum (en dessous, la note ne veut rien dire).</summary>
    public int ExtendedGemMinVotes { get; set; } = 50;

    /// <summary>Pépites : votes TMDb maximum (au-dessus, le titre est déjà connu).</summary>
    public int ExtendedGemMaxVotes { get; set; } = 500;

    /// <summary>Pépites : genres préférés explorés (en plus d'une recherche tous genres).</summary>
    public int ExtendedGemGenres { get; set; } = 3;

    /// <summary>Exploration : note TMDb minimale (genres, thèmes, studios, langues, mieux notés).</summary>
    public double ExtendedMinRating { get; set; } = 7.5;

    /// <summary>Exploration : nombre minimal de votes TMDb (genres, thèmes, studios, langues).</summary>
    public int ExtendedMinVotes { get; set; } = 500;

    /// <summary>Exploration : pages lues par recherche (la première, puis des pages tirées au hasard du jour).</summary>
    public int ExtendedDiscoverPages { get; set; } = 2;

    /// <summary>Exploration : profondeur du tirage (pages 2 à N), donc jusqu'où on va chercher sous le haut du classement.</summary>
    public int ExtendedDiscoverDepth { get; set; } = 10;

    /// <summary>
    /// Bruit du jour sur le classement des titres hors bibliothèque (0 = aucun, 1 = fort) : les titres de valeur proche
    /// changent de place d'un jour à l'autre.
    /// </summary>
    public double ExtendedNoise { get; set; } = 0.3;

    /// <summary>
    /// Recalcul complet : l'exploration Seerr n'est refaite que pour les comptes actifs depuis ce nombre de jours (0 = tous) ;
    /// les autres gardent leurs titres hors bibliothèque jusqu'à leur prochaine activité.
    /// </summary>
    public int ExtendedActiveDays { get; set; } = 30;

    /// <summary>Mélange libre : places « découverte » par rangée mélangée, pour les titres hors bibliothèque les mieux notés (0 = aucune).</summary>
    public int ExtendedDiscoverySlots { get; set; }

    /// <summary>
    /// Ancien interrupteur « Sur l'accueil » (avant 1.0.21), lu une fois pour la migration : coupé, toutes les rangées
    /// passent en bibliothèque seule. Remplacé par le contenu de chaque rangée.
    /// </summary>
    public bool? ExtendedHomeRow { get; set; }

    /// <summary>N'écrit pas l'ancien interrupteur une fois migré.</summary>
    public bool ShouldSerializeExtendedHomeRow() => ExtendedHomeRow.HasValue;

    /// <summary>
    /// Contenu de la rangée « Pour toi » : bibliothèque, titres hors bibliothèque (Seerr) ou les deux mélangés. Sans
    /// Home Screen Sections, décide de la rangée à part du mode étendu.
    /// </summary>
    public RowSource SourcePourToi { get; set; } = RowSource.Mix;

    /// <summary>Contenu de la rangée « Nouveautés » (hors bibliothèque : sortis récemment).</summary>
    public RowSource SourceNouveautes { get; set; } = RowSource.Mix;

    /// <summary>Contenu des rangées « Parce que tu as aimé … » (hors bibliothèque : proches du titre aimé).</summary>
    public RowSource SourceParceQue { get; set; } = RowSource.Mix;

    /// <summary>Contenu de la suite du classement (rangées « Films » et « Séries », ou réunie ; nom historique).</summary>
    public RowSource SourceFilms { get; set; } = RowSource.Mix;

    /// <summary>Contenu de la rangée des tendances (hors bibliothèque : les tendances absentes de la bibliothèque).</summary>
    public RowSource SourceTendances { get; set; } = RowSource.Mix;

    /// <summary>Contenu de la rangée des titres populaires.</summary>
    public RowSource SourcePopulaires { get; set; } = RowSource.Mix;

    /// <summary>Contenu de la rangée des nouvelles sorties.</summary>
    public RowSource SourceSorties { get; set; } = RowSource.Mix;

    /// <summary>Contenu de la rangée des titres à venir (presque jamais dans la bibliothèque : Seerr par défaut).</summary>
    public RowSource SourceAVenir { get; set; } = RowSource.Seerr;

    /// <summary>Nouveautés hors bibliothèque : sortis depuis ce nombre de jours.</summary>
    public int RowNewReleasedDays { get; set; } = 365;

    /// <summary>Rangées mélangées : à intervalle fixe, ou libre (classement commun du moteur).</summary>
    public MixMode ExtendedMixMode { get; set; } = MixMode.Interleave;

    /// <summary>Mélange à intervalle fixe : un titre hors bibliothèque toutes les N cartes (2 = un sur deux).</summary>
    public int ExtendedMixEvery { get; set; } = 3;

    /// <summary>
    /// Mélange libre : nombre minimal de titres hors bibliothèque montrés par rangée mélangée ; si le classement commun
    /// en place moins, les mieux classés sont ajoutés quand même, répartis dans la rangée (0 = classement seul).
    /// </summary>
    public int ExtendedMinFree { get; set; }

    /// <summary>Mélange libre : titres hors bibliothèque au plus par rangée mélangée (hors places découverte) ; 0 = aucune limite.</summary>
    public int ExtendedMaxFree { get; set; }

    /// <summary>Titre de la rangée à part du mode étendu (sans Home Screen Sections).</summary>
    public string ExtendedTitle { get; set; } = string.Empty;

    /// <summary>Contenu choisi pour une rangée (« ParceQue1 » à « ParceQue3 » partagent le leur).</summary>
    public RowSource SourceOf(string row) => HomeRows.KindOfRow(row) switch
    {
        HomeRows.PourToi => SourcePourToi,
        HomeRows.Nouveautes => SourceNouveautes,
        HomeRows.Suite => SourceFilms,
        HomeRows.ParceQue => SourceParceQue,
        HomeRows.Tendances => SourceTendances,
        HomeRows.Populaires => SourcePopulaires,
        HomeRows.Sorties => SourceSorties,
        HomeRows.AVenir => SourceAVenir,
        var b => Custom(b)?.Content ?? RowSource.Local,
    };

    /// <summary>Au moins une rangée reçoit des titres hors bibliothèque.</summary>
    public bool AnyExternalRow() => Array.Exists(HomeRows.SourceRows, r => SourceOf(r) != RowSource.Local) || Customs().Any(c => c.Enabled && c.Content != RowSource.Local);

    /// <summary>Bouton « Demander » (la demande est faite au nom de l'utilisateur, avec ses droits et quotas Seerr).</summary>
    public bool ExtendedRequestButton { get; set; } = true;

    /// <summary>
    /// Fils d'exécution des calculs parallèles (comptes calculés en même temps, calibrage) ; 0 = automatique (la moitié
    /// des cœurs), au plus le nombre de cœurs.
    /// </summary>
    public int Threads { get; set; }

    // ---- notifications

    /// <summary>Type de webhook (URL et jeton sont des secrets, stockés à part : un sujet ntfy est un secret).</summary>
    public WebhookKind Webhook { get; set; } = WebhookKind.None;
}
