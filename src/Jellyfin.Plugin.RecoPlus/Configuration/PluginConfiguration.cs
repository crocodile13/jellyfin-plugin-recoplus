using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Plugins;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Configuration;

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
public sealed partial class PluginConfiguration : BasePluginConfiguration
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

    /// <summary>
    /// Valeur d'un usage : les sections ancrées (« Parce que tu as aimé … »). Suggestions : leurs titres à tour de rôle ;
    /// recommandations de films : les catégories « Parce que tu as aimé X » tirées de tout l'historique (comme avant 1.5.0).
    /// </summary>
    public const string BecauseFeed = HomeRows.ParceQue;

    /// <summary>Valeur des recommandations de films : une catégorie par section ancrée (son titre aimé, ses films).</summary>
    public const string AnchoredFeed = "Ancrees";

    /// <summary>
    /// Usage nettoyé : Jellyfin, une valeur spéciale de l'usage (<paramref name="specials"/>), ou une section qui existe
    /// (même coupée sur l'accueil). Vide : la valeur par défaut ; une section supprimée depuis : Jellyfin (dit sur la page,
    /// <see cref="FeedMissing"/>).
    /// </summary>
    private string FeedOf(string? value, string fallback, params string[] specials)
    {
        var v = (value ?? string.Empty).Trim();
        if (v.Length == 0)
        {
            return fallback;
        }

        if (string.Equals(v, JellyfinAnswers, StringComparison.OrdinalIgnoreCase))
        {
            return JellyfinAnswers;
        }

        return specials.Contains(v, StringComparer.Ordinal) || Section(v) is not null ? v : JellyfinAnswers;
    }

    /// <summary>Section des suggestions, nettoyée (méthode : rien de plus dans la configuration enregistrée).</summary>
    public string SuggestionsFeed() => FeedOf(SuggestionsSection, HomeRows.PourToi, BecauseFeed);

    /// <summary>Section de /Movies/Recommendations, nettoyée.</summary>
    public string MovieRecsFeed() => FeedOf(MovieRecsSection, BecauseFeed, BecauseFeed, AnchoredFeed);

    /// <summary>L'usage lit une section qui n'existe plus : Jellyfin répond à sa place (la page le dit).</summary>
    public bool FeedMissing(string? value) => (value ?? string.Empty).Trim() is { Length: > 0 } v && !string.Equals(v, JellyfinAnswers, StringComparison.OrdinalIgnoreCase)
        && v is not BecauseFeed and not AnchoredFeed && Section(v) is null;

    /// <summary>Demande arrivée en tête des suggestions (bandeaux comme Media Bar Enhanced).</summary>
    public bool SuggestionsArrivedFirst { get; set; } = true;

    /// <summary>Demande arrivée en tête des recommandations de films.</summary>
    public bool MovieRecsArrivedFirst { get; set; } = true;

    /// <summary>
    /// L'usage lit la liste présentée elle-même (déjà calculée : <c>UserRecs.Ranked</c>) : section du classement qui porte
    /// les épinglés, sans ancrage, filtre ni autre ordre, films et séries (« Pour toi » par défaut), avec la composition du
    /// haut de liste de la liste présentée (<see cref="MainTop"/>).
    /// </summary>
    public bool ReadsRankedList(string feed) => Section(feed) is { Source: SectionSource.Ranking, Pins: true, Anchored: false, Filtered: false, OrderBy: SectionOrderBy.Taste } s
        && s.Kind is KindFilter.Both or KindFilter.Split && HomeSection.SameTop(s.Top(RowSize), MainTop());

    /// <summary>
    /// Composition du haut de la liste présentée du compte (<c>UserRecs.Ranked</c>) : celle de la première section active, dans
    /// l'ordre de priorité, que la composition concerne (<see cref="HomeSection.ComposesTop"/> : « Pour toi » par défaut),
    /// sinon de la première qu'elle concerne, sinon aucune. Elle ordonne aussi les titres des sections qui suivent le
    /// classement sans en avoir une propre (nouveautés, sections triées par le goût) ; une section du classement d'une autre
    /// composition a sa propre liste présentée.
    /// </summary>
    /// <param name="sections">Sections bornées déjà lues pour un calcul (null : celles de la configuration).</param>
    public ListOptions MainTop(IReadOnlyList<HomeSection>? sections = null)
    {
        var all = (sections ?? Sections()).Where(x => x.ComposesTop).ToList();
        var main = all.FirstOrDefault(x => x.Enabled) ?? all.FirstOrDefault();
        return main?.Top(RowSize) ?? new ListOptions().Sanitized(RowSize);
    }

    /// <summary>Tous les épinglés en tête de l'usage (section qui les porte, titres aimés) ; sinon les demandes arrivées seules.</summary>
    public bool PinsWholeList(string feed) => feed is BecauseFeed or AnchoredFeed || Section(feed) is { Source: SectionSource.Ranking, Pins: true };

    /// <summary>Remplace « Plus comme ceci » pour les films et séries (aujourd'hui : séries au hasard).</summary>
    public bool OverrideSimilar { get; set; } = true;

    /// <summary>Part de personnalisation dans « Plus comme ceci » (0 = pure ressemblance).</summary>
    public double SimilarPersonalization { get; set; } = 0.25;

    /// <summary>Titres par rangée d'accueil : taille d'une section qui n'a pas la sienne.</summary>
    public int RowSize { get; set; } = 20;

    /// <summary>Reprises entre sections : nombre maximal de rangées où un même titre apparaît (1 = aucune reprise).</summary>
    public int RowRepeatMax { get; set; } = 3;

    /// <summary>Listes du moment : proposer aussi un titre vu il y a très longtemps (coupé par défaut).</summary>
    public bool ListsLongAgoWatched { get; set; }

    /// <summary>Listes du moment : « très longtemps » = au moins ce nombre d'années depuis la dernière lecture.</summary>
    public int ListsLongAgoYears { get; set; } = 3;

    /// <summary>Seuils des listes passés aux valeurs du relevé TMDb (migration, une seule fois ; 0 = pas encore).</summary>
    public int ListThresholdsVersion { get; set; }

    /// <summary>
    /// 1.5.1 : seuils de Tendances et d'À venir restés aux valeurs par défaut d'avant, mal réglées (relevé TMDb de décembre
    /// 2026 : les votes rejetaient les sorties de 1 à 3 mois et laissaient passer celles de la veille ; À venir ne gardait
    /// que 12 films et 2 séries) : les nouvelles. Une section réglée à la main garde ses valeurs. Une fois.
    /// </summary>
    /// <returns>La configuration a changé.</returns>
    public bool MigrateListThresholds()
    {
        if (ListThresholdsVersion >= 3)
        {
            return false;
        }

        foreach (var s in HomeSections.Where(s => s.Source == SectionSource.List))
        {
            // 1.7.0 (relevé du 6 décembre 2026, comparé aux vrais classements) : dans les tendances, les séries sans saison
            // récente reculent ; 80 titres lus pour les plus populaires de tous les temps ; une valeur réglée à la main reste
            if (s.List == HomeRows.Tendances && s.SeriesSeasonDays == 0)
            {
                s.SeriesSeasonDays = 60;
            }
            else if (s.List == HomeRows.Populaires && s.ListCount == 40 && s.EraCorrection <= 0)
            {
                (s.ListCount, s.EraCorrection) = (80, 0.5);
            }

            if (ListThresholdsVersion >= 2)
            {
                continue;
            }

            if (s.List == HomeRows.Tendances && (s.MinVotesMovies, s.MinVotesSeries, s.MinPopularity, s.MinTmdbRating) == (300, 75, 0, 6))
            {
                (s.MinVotesMovies, s.MinVotesSeries, s.MinPopularity) = (0, 0, 25);
            }
            else if (s.List == HomeRows.AVenir && (s.MinVotesMovies, s.MinVotesSeries, s.MinPopularity, s.MinTmdbRating) == (0, 0, 10, 0))
            {
                s.MinPopularity = 5;
            }
        }

        ListThresholdsVersion = 3;
        return true;
    }

    /// <summary>Sections par défaut ajoutées après 1.5.0 déjà traitées (migration, une seule fois chacune ; 0 = aucune).</summary>
    public int PresetsVersion { get; set; }

    /// <summary>
    /// Sections par défaut nouvelles (1.7.0 : « Les mieux notés de tous les temps ») : ajoutées une fois, après « Les plus
    /// populaires de tous les temps » (sinon à la fin), actives sur une nouvelle installation, coupées sinon (la mise à jour
    /// garde l'accueil ; l'administrateur l'allume s'il la veut, et elle entre alors dans Home Screen Sections comme une
    /// section nouvelle). Supprimée ensuite, elle ne revient pas.
    /// </summary>
    /// <param name="fresh">Nouvelle installation (aucune configuration enregistrée).</param>
    /// <returns>La configuration a changé.</returns>
    public bool AddNewPresets(bool fresh)
    {
        bool migrated = MigrateSections();   // rangées d'avant 1.5.0 converties d'abord (sinon elles remplaceraient l'ajout)
        if (PresetsVersion >= 1)
        {
            return migrated;
        }

        if (!HomeSections.Any(s => s.Id == HomeRows.Meilleurs))
        {
            var best = HomeSection.Preset(HomeRows.Meilleurs);
            best.Enabled = fresh;
            int after = HomeSections.FindIndex(s => s.Id == HomeRows.Populaires);
            HomeSections.Insert(after >= 0 ? after + 1 : HomeSections.Count, best);
            if (!fresh)
            {
                SectionsOffered.Remove(HomeRows.Meilleurs);
            }
        }

        PresetsVersion = 1;
        return true;
    }

    /// <summary>
    /// Sections de l'accueil, dans l'ordre de priorité (la première prend ses titres d'abord). Les rangées d'avant 1.5.0 en
    /// sont les sections par défaut, avec leurs identifiants (<see cref="HomeSection.Presets"/>).
    /// </summary>
    public List<HomeSection> HomeSections { get; set; } = new();

    /// <summary>Version des sections (0 : rangées d'avant 1.5.0 pas encore converties, <see cref="MigrateSections"/>).</summary>
    public int SectionsVersion { get; set; }

    /// <summary>
    /// Sections déjà ajoutées une fois au tableau de Home Screen Sections (tenu par Reco+) : retirées ensuite par
    /// l'administrateur, elles n'y sont pas remises ; supprimées puis recréées, elles comptent comme nouvelles.
    /// </summary>
    public List<string> SectionsOffered { get; set; } = new();

    /// <summary>Numéro de la prochaine section ajoutée (« Perso7 ») : un identifiant n'est jamais réutilisé.</summary>
    public int NextCustomId { get; set; } = 1;

    private readonly object _sectionsLock = new();

    /// <summary>Sections valides (bornées), sans doublon d'identifiant, dans l'ordre de priorité ; converties d'abord si besoin.</summary>
    public List<HomeSection> Sections()
    {
        MigrateSections();
        return ValidSections(HomeSections).Select(x => x.Sanitized()).ToList();
    }

    /// <summary>Section (bornée) d'une rangée (« ParceQue2Films » → « ParceQue2 », « Films » → « Suite »), ou null.</summary>
    public HomeSection? Section(string? row)
        => row is null ? null : Sections().FirstOrDefault(c => c.Id == HomeRows.SectionOf(row));

    // sections d'identifiant valide, la première de chaque identifiant, telles qu'enregistrées
    private static List<HomeSection> ValidSections(List<HomeSection>? src)
        => (src ?? new List<HomeSection>()).Where(c => c is not null && HomeSection.IsId(c.Id)).GroupBy(c => c.Id, StringComparer.Ordinal)
            .Select(g => g.First()).ToList();

    /// <summary>
    /// Sections : identifiants valides et uniques, numéro suivant au-delà du plus grand (un identifiant n'est jamais
    /// réutilisé). Seuls les identifiants sont réparés : chaque section garde ses valeurs telles qu'enregistrées (bornées
    /// seulement à la lecture). Vrai si quelque chose a changé (enregistré par l'appelant).
    /// </summary>
    public bool RepairSections()
    {
        bool migrated = MigrateSections();
        var before = (HomeSections?.Count ?? -1, NextCustomId);
        HomeSections = ValidSections(HomeSections);
        int max = HomeSections.Where(c => HomeSection.IsCustomId(c.Id))
            .Select(c => int.TryParse(c.Id[5..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0).DefaultIfEmpty(0).Max();
        NextCustomId = Math.Max(Math.Max(1, NextCustomId), max + 1);
        SectionsOffered ??= new List<string>();
        // XmlSerializer recrée une liste vide pour une ancienne propriété absente du fichier : déjà convertie, elle reste null
        // (ni écrite ni montrée, comme juste après la conversion)
        if (SectionsVersion >= 1)
        {
            CustomSections = CustomSections is { Count: > 0 } ? CustomSections : null;
            SectionOrder = SectionOrder is { Count: > 0 } ? SectionOrder : null;
            CustomsOffered = CustomsOffered is { Count: > 0 } ? CustomsOffered : null;
        }

        return migrated || before != (HomeSections.Count, NextCustomId);
    }

    /// <summary>Titres montrés d'une rangée : la taille propre de sa section, sinon celle des rangées.</summary>
    public int RowSizeOf(string row) => Section(row) is { Size: > 0 } c ? Math.Clamp(c.Size, 5, 60) : Math.Clamp(RowSize, 5, 60);

    /// <summary>Rangée active : sa section existe et n'est pas coupée.</summary>
    public bool RowOn(string row) => Section(row) is { Enabled: true };

    /// <summary>Sortes de titres choisies pour une section (inconnue : films et séries).</summary>
    public KindFilter KindOf(string baseRow) => Section(baseRow)?.Kind ?? KindFilter.Both;

    /// <summary>Contenu d'une rangée : bibliothèque, hors bibliothèque ou mélange (section inconnue : bibliothèque).</summary>
    public RowSource SourceOf(string row) => Section(row)?.Content ?? RowSource.Local;

    /// <summary>
    /// Section principale : la première active du classement qui porte les épinglés, sinon la première active du classement.
    /// Sans Home Screen Sections, son contenu décide de la rangée à part des titres hors bibliothèque.
    /// </summary>
    public HomeSection? MainSection()
    {
        var on = Sections().Where(s => s.Enabled && s.Source == SectionSource.Ranking && !s.Anchored).ToList();
        return on.FirstOrDefault(s => s.Pins) ?? on.FirstOrDefault();
    }

    /// <summary>Au moins une section active reçoit des titres hors bibliothèque.</summary>
    public bool AnyExternalRow() => Sections().Any(c => c.Enabled && c.Content != RowSource.Local);

    /// <summary>
    /// Compter ce qui est montré sans être ouvert (seulement quand une rangée Reco+ est réellement à l'écran du compte
    /// connecté) : un titre ignoré plusieurs jours descend, puis remonte avec le temps.
    /// </summary>
    public bool TrackImpressions { get; set; } = true;

    /// <summary>
    /// Mesure de l'activité de l'accueil (cartes vues, ouvertes, demandées, par section, avec les réglages du moment), pour
    /// retravailler les réglages ; coupée par défaut. La couper n'efface rien (bouton d'effacement à part).
    /// </summary>
    public bool TrackActivity { get; set; }

    /// <summary>Activité : noter les cartes vues.</summary>
    public bool ActivityShown { get; set; } = true;

    /// <summary>Activité : noter les cartes ouvertes.</summary>
    public bool ActivityOpens { get; set; } = true;

    /// <summary>Activité : noter les demandes faites par le bouton de Reco+.</summary>
    public bool ActivityRequests { get; set; } = true;

    /// <summary>Activité : garder le compte et le titre de chaque événement (sinon des totaux seulement, sans lectures recoupées).</summary>
    public bool ActivityPerAccount { get; set; } = true;

    /// <summary>Activité : jours gardés.</summary>
    public int ActivityDays { get; set; } = 90;

    /// <summary>Activité : événements gardés au plus par compte.</summary>
    public int ActivityMaxEvents { get; set; } = 20000;

    /// <summary>Activité : une ouverture compte « commencé » si la lecture suit dans ce nombre de jours.</summary>
    public int ActivityStartDays { get; set; } = 7;

    /// <summary>Activité : … et « fini » si le titre est vu en entier dans ce nombre de jours.</summary>
    public int ActivityFinishDays { get; set; } = 30;

    /// <summary>Activité : seulement ces comptes (identifiants ; vide = tous ceux qui ne sont pas ignorés).</summary>
    public List<string> ActivityAccounts { get; set; } = new();

    /// <summary>Activité : seulement ces sections (identifiants ; vide = toutes).</summary>
    public List<string> ActivitySections { get; set; } = new();

    /// <summary>Page de l'utilisateur : il peut refuser que son activité soit mesurée.</summary>
    public bool UserCanSetActivity { get; set; } = true;

    /// <summary>Sortes d'événements notées (vide : mesure coupée).</summary>
    public HashSet<string> ActivityKinds() => !TrackActivity ? new HashSet<string>()
        : new[] { (ActivityShown, HomeActivity.Shown), (ActivityOpens, HomeActivity.Open), (ActivityRequests, HomeActivity.Request) }.Where(x => x.Item1).Select(x => x.Item2).ToHashSet(StringComparer.Ordinal);

    /// <summary>Jours gardés, bornés.</summary>
    public int ActivityKeepDays() => Math.Clamp(ActivityDays, 7, 730);

    /// <summary>Événements par compte, bornés.</summary>
    public int ActivityMaxPerAccount() => Math.Clamp(ActivityMaxEvents, 1000, 200000);

    /// <summary>
    /// Le compte (clé « N ») figure dans une liste d'identifiants de la configuration (avec ou sans tirets) ; une liste ou
    /// une entrée absente ou mal formée ne compte pas (la configuration peut arriver en JSON par l'API).
    /// </summary>
    public static bool ListsAccount(IEnumerable<string?>? ids, string userKey)
        => ids is not null && ids.Any(e => Guid.TryParse(e, out var g) && g.ToString("N") == userKey);

    /// <summary>Le compte est mesuré : mesure active, compte ni ignoré ni hors de la liste choisie, et il n'a pas refusé.</summary>
    public bool ActivityFor(string userKey, bool refused)
        => TrackActivity && !ListsAccount(ExcludedUsers, userKey)
           && ((ActivityAccounts?.Count ?? 0) == 0 || ListsAccount(ActivityAccounts, userKey))
           && !(UserCanSetActivity && refused);

    /// <summary>Section mesurée (vide : toutes).</summary>
    public bool ActivitySection(string sectionId) => (ActivitySections?.Count ?? 0) == 0 || ActivitySections!.Contains(sectionId, StringComparer.Ordinal);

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

    /// <summary>Demande arrivée en tête de l'accueil, dans les sections du classement qui portent les épinglés (« Pour toi »).</summary>
    public bool HomeArrivedFirst { get; set; } = true;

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

    /// <summary>
    /// Filtres communs à toutes les sections et à tous les usages (genres jamais proposés, note et année minimales). Avant
    /// 1.5.0, aussi la composition du haut de liste : elle est passée dans les sections du classement (<see cref="MigrateSections"/>).
    /// </summary>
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

    /// <summary>Détection du pays : poids du fuseau horaire du navigateur (0 = ignoré).</summary>
    public double RegionTimeZoneWeight { get; set; } = RegionWeights.Default.TimeZone;

    /// <summary>Détection du pays : poids de la langue du navigateur (avec un pays ; sans : moitié).</summary>
    public double RegionBrowserWeight { get; set; } = RegionWeights.Default.Browser;

    /// <summary>Détection du pays : poids de la langue de l'interface Jellyfin du compte (avec un pays ; sans : moitié).</summary>
    public double RegionInterfaceWeight { get; set; } = RegionWeights.Default.Interface;

    /// <summary>Détection du pays : poids de la langue des sous-titres préférée.</summary>
    public double RegionSubtitlesWeight { get; set; } = RegionWeights.Default.Subtitles;

    /// <summary>Détection du pays : poids de la langue audio préférée.</summary>
    public double RegionAudioWeight { get; set; } = RegionWeights.Default.Audio;

    /// <summary>Détection du pays : poids des réglages du serveur (pays, langue, fuseau).</summary>
    public double RegionServerWeight { get; set; } = RegionWeights.Default.Server;

    /// <summary>Détection du pays : plafond, par pays, des indices tirés d'une langue.</summary>
    public double RegionLanguageCap { get; set; } = RegionWeights.Default.LanguageCap;

    /// <summary>Poids de la détection du pays, bornés.</summary>
    public RegionWeights RegionWeightsOf() => new RegionWeights(RegionTimeZoneWeight, RegionBrowserWeight, RegionInterfaceWeight, RegionSubtitlesWeight,
        RegionAudioWeight, RegionServerWeight, RegionLanguageCap).Sanitized();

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

    /// <summary>
    /// Ancien interrupteur « Sur l'accueil » (avant 1.0.21), lu une fois pour la migration : coupé, toutes les rangées
    /// passent en bibliothèque seule. Remplacé par le contenu de chaque rangée.
    /// </summary>
    public bool? ExtendedHomeRow { get; set; }

    /// <summary>N'écrit pas l'ancien interrupteur une fois migré.</summary>
    public bool ShouldSerializeExtendedHomeRow() => ExtendedHomeRow.HasValue;

    /// <summary>
    /// Sans Home Screen Sections : une rangée à part de titres hors bibliothèque sur l'accueil de Jellyfin (titres trouvés
    /// selon les goûts, taille de la section principale ; ni les autres sections ni leurs réglages). Coupée sur une
    /// nouvelle installation (demande du mainteneur : HSS est la vraie forme de l'accueil, la page avertit sans lui) ; une
    /// installation d'avant 1.7.0 la garde (null dans son XML : <see cref="MigrateStandaloneRow"/>).
    /// </summary>
    public bool? StandaloneRow { get; set; }

    /// <summary>La rangée à part est allumée.</summary>
    public bool StandaloneRowOn => StandaloneRow == true;

    /// <summary>
    /// Valeur de la rangée à part pour une configuration qui ne l'a pas encore (avant 1.7.0 ou nouvelle installation) :
    /// allumée pour une mise à jour (l'accueil ne change pas), coupée pour une nouvelle installation.
    /// </summary>
    /// <param name="fresh">Nouvelle installation (aucune configuration enregistrée).</param>
    /// <returns>La configuration a changé.</returns>
    public bool MigrateStandaloneRow(bool fresh)
    {
        if (StandaloneRow.HasValue)
        {
            return false;
        }

        StandaloneRow = !fresh;
        return true;
    }

    /// <summary>Titre de la rangée à part du mode étendu (sans Home Screen Sections).</summary>
    public string ExtendedTitle { get; set; } = string.Empty;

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
