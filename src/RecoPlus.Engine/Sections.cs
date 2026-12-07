using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>D'où une section d'accueil tire ses titres (valeurs enregistrées : ne jamais renuméroter).</summary>
public enum SectionSource
{
    /// <summary>Le classement du compte (tous ses candidats, du plus au moins à son goût).</summary>
    Ranking,

    /// <summary>Les titres arrivés dans la bibliothèque depuis <see cref="HomeSection.NewDays"/> jours.</summary>
    New,

    /// <summary>Une liste TMDb du moment (<see cref="HomeSection.List"/> : « Tendances », « Populaires », « Sorties », « AVenir »).</summary>
    List,
}

/// <summary>Ordre des titres dans une section.</summary>
public enum SectionOrderBy
{
    /// <summary>Goût du compte (liste du moment : l'ordre de la liste, mêlé au goût selon la part des goûts).</summary>
    Taste,

    /// <summary>Arrivés le plus récemment dans la bibliothèque d'abord.</summary>
    Added,

    /// <summary>Sortis le plus récemment d'abord.</summary>
    Released,

    /// <summary>Mieux notés d'abord (note du public).</summary>
    Rating,

    /// <summary>Hasard du jour (le même toute la journée, propre au compte et à la section).</summary>
    Random,
}

/// <summary>Période d'une liste de tendances TMDb.</summary>
public enum TrendWindow
{
    /// <summary>Tendances de la semaine (plus stables).</summary>
    Week,

    /// <summary>Tendances du jour.</summary>
    Day
}

/// <summary>Classement d'une liste du moment avant les goûts du compte.</summary>
public enum ListRanking
{
    /// <summary>L'ordre de TMDb, filtré par les seuils de la section (défaut : comportement d'avant 1.7.0).</summary>
    Tmdb,

    /// <summary>
    /// Rangs relatifs dans la liste lue : public (popularité TMDb) et qualité (note fiable) mêlés selon la part de la note,
    /// la meilleure part gardée (<see cref="ListRank"/>) ; aucun seuil fixe nécessaire.
    /// </summary>
    Blend
}

/// <summary>Mélange des titres hors bibliothèque dans une section au contenu « mélange ».</summary>
public enum MixMode
{
    /// <summary>Un titre hors bibliothèque toutes les N cartes.</summary>
    Interleave,

    /// <summary>Libre : chacun à la place que lui donne le classement commun du moteur.</summary>
    Score
}

/// <summary>
/// Section d'accueil (une rangée de Home Screen Sections, ou deux si elle est séparée en films et séries). Toutes les
/// sections ont les mêmes réglages possibles : les rangées d'avant 1.5.0 (« Pour toi », listes du moment, Nouveautés,
/// « Parce que tu as aimé … », suite du classement) ne sont que les sections créées par défaut (<see cref="Presets"/>),
/// avec leurs identifiants historiques. Enregistrée dans la configuration (XML : classe publique, constructeur sans
/// paramètre, listes modifiables) ; toute valeur est bornée à la lecture (<see cref="Sanitized"/>). Les valeurs par défaut
/// d'une nouvelle section sont celles du modèle « classement du compte ».
/// </summary>
public sealed class HomeSection
{
    /// <summary>Identifiant : une rangée préréglée (<see cref="HomeRows.PresetIds"/>) ou « Perso1 »… (jamais réutilisé).</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Section active (coupée : ni déclarée à Home Screen Sections, ni calculée ; ses réglages sont gardés).</summary>
    public bool Enabled { get; set; } = true;

    // ---- source

    /// <summary>D'où viennent ses titres.</summary>
    public SectionSource Source { get; set; }

    /// <summary>Classement : demandes arrivées et nouveautés de ce que le compte suit en tête (« Pour toi »).</summary>
    public bool Pins { get; set; }

    /// <summary>Liste du moment lue (source <see cref="SectionSource.List"/>).</summary>
    public string List { get; set; } = HomeRows.Tendances;

    /// <summary>Tendances : celles de la semaine ou du jour.</summary>
    public TrendWindow Window { get; set; }

    /// <summary>Liste du moment : titres lus par sorte (films, séries), dans l'ordre de TMDb.</summary>
    public int ListCount { get; set; } = 40;

    /// <summary>Liste du moment : ordre de TMDb, ou rangs relatifs du public et de la note (<see cref="ListRanking"/>).</summary>
    public ListRanking Ranking { get; set; }

    /// <summary>Rangs relatifs : part de la note fiable face au public (popularité TMDb) dans le rang de liste.</summary>
    public double QualityShare { get; set; } = 0.4;

    /// <summary>Rangs relatifs : part de la liste lue gardée, les mieux classés d'abord.</summary>
    public double KeepShare { get; set; } = 0.7;

    /// <summary>Nouvelles sorties : sorties depuis ce nombre de jours (films : dans le pays du compte).</summary>
    public int ReleasedDays { get; set; } = 60;

    /// <summary>
    /// Liste du moment : une série dont la saison en cours a commencé depuis plus de ce nombre de jours recule dans la
    /// liste (<see cref="Releases.SeasonFresh"/>, <see cref="Releases.Demote{T}"/>), sans en être retirée ; 0 = aucun recul.
    /// </summary>
    public int SeriesSeasonDays { get; set; }

    /// <summary>
    /// Listes « de tous les temps » (les plus populaires, les mieux notées) : force de la correction de l'époque des votes
    /// TMDb (<see cref="Eras"/>), 0 = votes bruts, 1 = chaque époque compte autant.
    /// </summary>
    public double EraCorrection { get; set; }

    /// <summary>Liste du moment : ses seuils TMDb (popularité, votes, note) valent aussi pour les titres de la bibliothèque.</summary>
    public bool LibraryThresholds { get; set; }

    /// <summary>Nouveautés : arrivées depuis ce nombre de jours.</summary>
    public int NewDays { get; set; } = 30;

    /// <summary>
    /// Nouveautés : seulement les arrivées qui figurent dans cette part du haut du classement du compte (100 = toutes ; la
    /// rangée « Nouveautés » d'avant 1.5.0 : le premier quart, sans quoi tout ce qui arrive la remplit).
    /// </summary>
    public int NewTopPercent { get; set; } = 100;

    /// <summary>Nouveautés hors bibliothèque : sorties depuis ce nombre de jours.</summary>
    public int NewReleasedDays { get; set; } = 365;

    // ---- sortes

    /// <summary>Films, séries, les deux, ou deux rangées séparées.</summary>
    public KindFilter Kind { get; set; } = KindFilter.Both;

    /// <summary>Titre de la rangée des films quand la section est séparée (vide : par défaut).</summary>
    public string TitleMovies { get; set; } = string.Empty;

    /// <summary>Titre de la rangée des séries quand la section est séparée (vide : par défaut).</summary>
    public string TitleSeries { get; set; } = string.Empty;

    // ---- filtres (tous les titres de la section)

    /// <summary>Au moins un de ces genres (vide : tous).</summary>
    public List<string> Genres { get; set; } = new();

    /// <summary>Aucun de ces genres.</summary>
    public List<string> ExcludeGenres { get; set; } = new();

    /// <summary>Au moins une de ces personnes (réalisation, distribution, scénario…).</summary>
    public List<string> People { get; set; } = new();

    /// <summary>Au moins un de ces studios ou chaînes.</summary>
    public List<string> Studios { get; set; } = new();

    /// <summary>Au moins une de ces étiquettes (Jellyfin) ou mots-clés (TMDb).</summary>
    public List<string> Tags { get; set; } = new();

    /// <summary>Au moins un de ces pays de production.</summary>
    public List<string> Countries { get; set; } = new();

    /// <summary>Langue originale parmi celles-ci (codes : « fr », « ja »…).</summary>
    public List<string> Languages { get; set; } = new();

    /// <summary>Dans une de ces bibliothèques Jellyfin (identifiants) ; un titre hors bibliothèque n'y est jamais.</summary>
    public List<string> Libraries { get; set; } = new();

    /// <summary>Aucune de ces personnes.</summary>
    public List<string> ExcludePeople { get; set; } = new();

    /// <summary>Aucun de ces studios ou chaînes.</summary>
    public List<string> ExcludeStudios { get; set; } = new();

    /// <summary>Aucune de ces étiquettes ou mots-clés.</summary>
    public List<string> ExcludeTags { get; set; } = new();

    /// <summary>Aucun de ces pays de production.</summary>
    public List<string> ExcludeCountries { get; set; } = new();

    /// <summary>Langue originale autre que celles-ci (un titre de langue inconnue passe).</summary>
    public List<string> ExcludeLanguages { get; set; } = new();

    /// <summary>Dans aucune de ces bibliothèques Jellyfin (un titre hors bibliothèque passe).</summary>
    public List<string> ExcludeLibraries { get; set; } = new();

    /// <summary>Année minimale (0 = aucune).</summary>
    public int YearMin { get; set; }

    /// <summary>Année maximale (0 = aucune).</summary>
    public int YearMax { get; set; }

    /// <summary>Note du public minimale sur 10 (0 = aucune).</summary>
    public double MinRating { get; set; }

    // ---- filtres des titres hors bibliothèque (liste du moment : aussi ceux de la bibliothèque si LibraryThresholds)

    /// <summary>Popularité TMDb minimale (liste du moment seulement : 0 = aucune).</summary>
    public double MinPopularity { get; set; }

    /// <summary>Votes TMDb minimum d'un film (d'au moins un mois ; proportionnellement moins avant).</summary>
    public int MinVotesMovies { get; set; }

    /// <summary>Votes TMDb minimum d'une série (TMDb en compte environ quatre fois moins que pour les films).</summary>
    public int MinVotesSeries { get; set; }

    /// <summary>Note TMDb fiable minimale (peu de votes : ramenée vers la moyenne ; 0 = aucune).</summary>
    public double MinTmdbRating { get; set; }

    /// <summary>Goût minimal : quantile du classement de la bibliothèque du compte qu'un titre hors bibliothèque doit atteindre.</summary>
    public double TasteFloor { get; set; }

    // ---- ordre

    /// <summary>Ordre des titres.</summary>
    public SectionOrderBy OrderBy { get; set; }

    /// <summary>Liste du moment : part du goût du compte face à l'ordre de TMDb (0 = ordre de TMDb, 1 = goût seul).</summary>
    public double TasteShare { get; set; } = 0.6;

    /// <summary>Renouvellement du jour d'une liste du moment (0 = ordre fixe ; <see cref="Trending.Daily"/>).</summary>
    public double Rotation { get; set; }

    /// <summary>
    /// Force de la diversité dans la section, en pourcentage de celle des réglages communs (100 = la même, 0 = ordre pur des
    /// goûts) ; seulement avec la diversité appliquée dans chaque section (<see cref="RowOptions.Diversify"/>).
    /// </summary>
    public int DiversityPercent { get; set; } = 100;

    // ---- composition du haut de liste (source « classement du compte », dans l'ordre du classement)

    /// <summary>Haut de liste concerné par le hasard et les minimums (0 = automatique : la taille de la section).</summary>
    public int TopWindow { get; set; }

    /// <summary>Part du haut de liste tirée au hasard du jour parmi tout ce qui est proposable au compte (0-50 %).</summary>
    public double TopRandomPercent { get; set; }

    /// <summary>Films au minimum dans le haut de liste.</summary>
    public int TopMinMovies { get; set; }

    /// <summary>Séries au minimum dans le haut de liste.</summary>
    public int TopMinSeries { get; set; }

    /// <summary>
    /// Ancrage : la section se construit autour d'un titre aimé du compte (« Parce que tu as aimé … ») ; les sections ancrées
    /// prennent les titres aimés dans l'ordre de priorité, jamais le même ni deux d'une même saga.
    /// </summary>
    public bool Anchored { get; set; }

    /// <summary>Section ancrée : part de la ressemblance au titre aimé dans l'ordre (le reste : le goût du compte).</summary>
    public double SimilarityShare { get; set; } = 0.7;

    // ---- titres hors bibliothèque

    /// <summary>Bibliothèque seule, hors bibliothèque seuls, ou les deux mélangés.</summary>
    public RowSource Content { get; set; } = RowSource.Local;

    /// <summary>Mélange : à intervalle fixe, ou libre (classement commun du moteur).</summary>
    public MixMode MixMode { get; set; }

    /// <summary>Mélange à intervalle fixe : un titre hors bibliothèque toutes les N cartes.</summary>
    public int MixEvery { get; set; } = 3;

    /// <summary>Mélange libre : titres hors bibliothèque au minimum.</summary>
    public int MinFree { get; set; }

    /// <summary>Mélange libre : titres hors bibliothèque au plus (0 = aucune limite).</summary>
    public int MaxFree { get; set; }

    /// <summary>Mélange libre : places découverte (les mieux notés qui n'ont pas trouvé de place).</summary>
    public int DiscoverySlots { get; set; }

    // ---- affichage

    /// <summary>Titre affiché (vide : le titre par défaut, dans la langue du lecteur ; {titre} = le titre aimé d'une section ancrée).</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Titres de la section (0 = la taille par défaut des rangées).</summary>
    public int Size { get; set; }

    /// <summary>Titres au minimum : en dessous, la rangée reste vide, donc masquée (section ancrée : titre aimé suivant).</summary>
    public int MinTitles { get; set; }

    /// <summary>Reprend un titre déjà montré plus haut s'il est parmi ce pourcentage de ses meilleurs titres (0 = jamais).</summary>
    public int RepeatPercent { get; set; }

    /// <summary>Identifiant acceptable : une rangée préréglée, ou « Perso » suivi d'un nombre de 1 à 9 chiffres (toujours un <c>int</c>).</summary>
    public static bool IsId(string? id)
        => id is not null && (Array.IndexOf(HomeRows.PresetIds, id) >= 0 || IsCustomId(id));

    /// <summary>Identifiant d'une section ajoutée (« Perso12 »).</summary>
    public static bool IsCustomId(string? id)
        => id is { Length: > 5 and <= 14 } && id.StartsWith("Perso", StringComparison.Ordinal) && id[5..].All(char.IsAsciiDigit) && id[5] != '0';

    private static List<string> Clean(IEnumerable<string>? values)
        => (values ?? Array.Empty<string>()).Select(v => (v ?? string.Empty).Trim()).Where(v => v.Length is > 0 and <= 200)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToList();

    private static string Text(string? s) => (s ?? string.Empty).Trim() is { Length: > 200 } t ? t[..200] : (s ?? string.Empty).Trim();

    private static double Unit(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;

    /// <summary>Copie bornée (valeurs hors bornes ramenées, listes nettoyées, liste du moment inconnue → Tendances).</summary>
    public HomeSection Sanitized() => new()
    {
        Id = Id,
        Enabled = Enabled,
        Source = Enum.IsDefined(Source) ? Source : SectionSource.Ranking,
        Pins = Pins,
        List = HomeRows.ListRows.Contains(List, StringComparer.Ordinal) ? List : HomeRows.Tendances,
        Window = Enum.IsDefined(Window) ? Window : TrendWindow.Week,
        Ranking = Enum.IsDefined(Ranking) ? Ranking : ListRanking.Tmdb,
        QualityShare = Unit(QualityShare),
        KeepShare = Math.Clamp(double.IsFinite(KeepShare) ? KeepShare : 0.7, 0.1, 1),
        ListCount = Math.Clamp(ListCount, 5, 100),
        ReleasedDays = Math.Clamp(ReleasedDays, 1, 365),
        SeriesSeasonDays = Math.Clamp(SeriesSeasonDays, 0, 365),
        EraCorrection = Unit(EraCorrection),
        LibraryThresholds = LibraryThresholds,
        NewDays = Math.Clamp(NewDays, 1, 3650),
        NewTopPercent = Math.Clamp(NewTopPercent, 1, 100),
        NewReleasedDays = Math.Clamp(NewReleasedDays, 1, 3650),
        Kind = Enum.IsDefined(Kind) ? Kind : KindFilter.Both,
        TitleMovies = Text(TitleMovies),
        TitleSeries = Text(TitleSeries),
        Genres = Clean(Genres),
        ExcludeGenres = Clean(ExcludeGenres),
        People = Clean(People),
        Studios = Clean(Studios),
        Tags = Clean(Tags),
        Countries = Clean(Countries),
        Languages = Clean(Languages),
        Libraries = Clean(Libraries),
        ExcludePeople = Clean(ExcludePeople),
        ExcludeStudios = Clean(ExcludeStudios),
        ExcludeTags = Clean(ExcludeTags),
        ExcludeCountries = Clean(ExcludeCountries),
        ExcludeLanguages = Clean(ExcludeLanguages),
        ExcludeLibraries = Clean(ExcludeLibraries),
        YearMin = YearMin is >= 1800 and <= 2200 ? YearMin : 0,
        YearMax = YearMax is >= 1800 and <= 2200 ? YearMax : 0,
        MinRating = double.IsFinite(MinRating) ? Math.Clamp(MinRating, 0, 10) : 0,
        MinPopularity = double.IsFinite(MinPopularity) ? Math.Clamp(MinPopularity, 0, 100_000) : 0,
        MinVotesMovies = Math.Clamp(MinVotesMovies, 0, 1_000_000),
        MinVotesSeries = Math.Clamp(MinVotesSeries, 0, 1_000_000),
        MinTmdbRating = double.IsFinite(MinTmdbRating) ? Math.Clamp(MinTmdbRating, 0, 10) : 0,
        TasteFloor = Unit(TasteFloor),
        OrderBy = Enum.IsDefined(OrderBy) ? OrderBy : SectionOrderBy.Taste,
        TasteShare = Unit(TasteShare),
        Rotation = Unit(Rotation),
        Anchored = Anchored,
        SimilarityShare = Unit(SimilarityShare),
        TopWindow = Math.Clamp(TopWindow, 0, 100),
        TopRandomPercent = double.IsFinite(TopRandomPercent) ? Math.Clamp(TopRandomPercent, 0, 50) : 0,
        TopMinMovies = Math.Clamp(TopMinMovies, 0, 100),
        TopMinSeries = Math.Clamp(TopMinSeries, 0, 100),
        Content = Enum.IsDefined(Content) ? Content : RowSource.Local,
        MixMode = Enum.IsDefined(MixMode) ? MixMode : MixMode.Interleave,
        MixEvery = Math.Clamp(MixEvery, 2, 20),
        MinFree = Math.Clamp(MinFree, 0, 20),
        MaxFree = Math.Clamp(MaxFree, 0, 60),
        DiscoverySlots = Math.Clamp(DiscoverySlots, 0, 10),
        Title = Text(Title),
        Size = Math.Clamp(Size, 0, 60),
        MinTitles = Math.Clamp(MinTitles, 0, 60),
        RepeatPercent = Math.Clamp(RepeatPercent, 0, 100),
        DiversityPercent = Math.Clamp(DiversityPercent, 0, 300),
    };

    /// <summary>Copie (listes comprises), pour un modèle ou une section dupliquée.</summary>
    public HomeSection Copy()
    {
        var c = (HomeSection)MemberwiseClone();
        c.Genres = new(Genres);
        c.ExcludeGenres = new(ExcludeGenres);
        c.People = new(People);
        c.Studios = new(Studios);
        c.Tags = new(Tags);
        c.Countries = new(Countries);
        c.Languages = new(Languages);
        c.Libraries = new(Libraries);
        c.ExcludePeople = new(ExcludePeople);
        c.ExcludeStudios = new(ExcludeStudios);
        c.ExcludeTags = new(ExcludeTags);
        c.ExcludeCountries = new(ExcludeCountries);
        c.ExcludeLanguages = new(ExcludeLanguages);
        c.ExcludeLibraries = new(ExcludeLibraries);
        return c;
    }

    /// <summary>Copie sans le filtre des bibliothèques (bibliothèques de Jellyfin illisibles : ce filtre-là est sans effet).</summary>
    public HomeSection WithoutLibraries()
    {
        var c = Sanitized();
        c.Libraries = new List<string>();
        c.ExcludeLibraries = new List<string>();
        return c;
    }

    /// <summary>
    /// La composition du haut de liste a un effet : source « classement du compte », ni ancrée ni rangée dans un autre ordre
    /// (une section ancrée ou triée autrement réordonne tous ses titres : son haut de liste n'y change rien).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ComposesTop => Source == SectionSource.Ranking && !Anchored && OrderBy == SectionOrderBy.Taste;

    /// <summary>
    /// Composition du haut de liste de la section, bornée (<see cref="ListOptions.Sanitized"/>) ; haut de liste automatique =
    /// la taille de la section. Sans les filtres de <see cref="ListOptions"/>, communs à toutes les sections.
    /// </summary>
    /// <param name="rowSize">Taille par défaut des rangées (section de taille 0).</param>
    public ListOptions Top(int rowSize)
    {
        int size = Math.Clamp(Size > 0 ? Size : rowSize, 5, 60);
        return new ListOptions
        {
            Window = TopWindow > 0 ? TopWindow : size,
            RandomPercent = TopRandomPercent,
            MinMovies = TopMinMovies,
            MinSeries = TopMinSeries,
        }.Sanitized(size);
    }

    /// <summary>Même composition du haut de liste (après bornes) : même liste présentée.</summary>
    public static bool SameTop(ListOptions a, ListOptions b)
        => a.Window == b.Window && a.RandomPercent.Equals(b.RandomPercent) && a.MinMovies == b.MinMovies && a.MinSeries == b.MinSeries;

    /// <summary>La section a un filtre de contenu (genres, personnes… ; pas les seuils TMDb des titres hors bibliothèque).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Filtered => Genres.Count + ExcludeGenres.Count + People.Count + Studios.Count + Tags.Count + Countries.Count + Languages.Count
        + Libraries.Count + ExcludePeople.Count + ExcludeStudios.Count + ExcludeTags.Count + ExcludeCountries.Count + ExcludeLanguages.Count
        + ExcludeLibraries.Count > 0 || YearMin > 0 || YearMax > 0 || MinRating > 0;

    private static bool None(IReadOnlyList<string> unwanted, IEnumerable<string> have)
        => unwanted.Count == 0 || !have.Any(h => unwanted.Contains(h, StringComparer.OrdinalIgnoreCase));

    private static bool Any(IReadOnlyList<string> wanted, IEnumerable<string> have)
        => wanted.Count == 0 || have.Any(h => wanted.Contains(h, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Le titre passe les filtres de contenu (section déjà bornée par <see cref="Sanitized"/>) ; <paramref name="libraries"/> =
    /// ses bibliothèques Jellyfin (null : hors bibliothèque). Un filtre vide ne retient rien ; une valeur inconnue (année,
    /// note) ne passe pas un filtre qui la demande.
    /// </summary>
    public bool Accepts(Title t, IReadOnlyCollection<string>? libraries)
    {
        // chaque filtre de liste : au moins une des valeurs à inclure (vide : tout), aucune des valeurs à exclure
        if (!Any(Genres, t.Genres) || !None(ExcludeGenres, t.Genres))
        {
            return false;
        }

        var people = t.People.Values.SelectMany(x => x);
        if (!Any(People, people) || !Any(Studios, t.Studios) || !Any(Tags, t.Tags) || !Any(Countries, t.Countries)
            || !None(ExcludePeople, people) || !None(ExcludeStudios, t.Studios) || !None(ExcludeTags, t.Tags) || !None(ExcludeCountries, t.Countries))
        {
            return false;
        }

        if (Languages.Count > 0 && (t.Language is null || !Languages.Contains(t.Language, StringComparer.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (t.Language is not null && ExcludeLanguages.Contains(t.Language, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (Libraries.Count > 0 && (libraries is null || !libraries.Any(l => Libraries.Contains(l, StringComparer.OrdinalIgnoreCase))))
        {
            return false;
        }

        if (libraries is not null && !None(ExcludeLibraries, libraries))
        {
            return false;
        }

        if ((YearMin > 0 && !(t.Year >= YearMin)) || (YearMax > 0 && !(t.Year <= YearMax)))
        {
            return false;
        }

        return MinRating <= 0 || t.Community >= MinRating;
    }

    /// <summary>
    /// Seuils TMDb d'un titre (votes selon l'âge et la sorte, note fiable) ; un titre sans votes connus ne passe pas un
    /// minimum de votes. Un titre pas encore sorti n'entre que dans une section de la liste « À venir » (seuils dont il est
    /// alors dispensé) : sans votes ni note, il passait les seuils de Tendances et des autres listes (une sortie de 2027 en
    /// tête des tendances, 1.5.1). La popularité n'est connue que dans une liste du moment (lue avec elle).
    /// </summary>
    /// <param name="series">Le titre est une série.</param>
    /// <param name="votes">Votes TMDb.</param>
    /// <param name="rating">Note TMDb (moyenne des votes).</param>
    /// <param name="ageDays">Âge du titre en jours (null : inconnu, le minimum complet).</param>
    /// <param name="confident">Note fiable à comparer : celle des sorties récentes (listes) ou celle de l'exploration.</param>
    public bool PassesTmdb(bool series, int? votes, double? rating, double? ageDays, Func<double, int, double> confident)
    {
        if (ageDays < 0 && !(Source == SectionSource.List && List == HomeRows.AVenir))
        {
            return false;
        }

        int min = series ? MinVotesSeries : MinVotesMovies;
        if (min > 0 && !Releases.EnoughVotes(votes ?? 0, ageDays, min))
        {
            return false;
        }

        // indulgence pour un titre neuf : pas dans une liste « de tous les temps », où un titre doit avoir fait ses preuves
        bool allTime = Source == SectionSource.List && List is HomeRows.Populaires or HomeRows.Meilleurs;
        return MinTmdbRating <= 0 || confident(rating ?? 0, votes ?? 0) >= (allTime ? MinTmdbRating : Releases.MinRatingFor(MinTmdbRating, ageDays));
    }

    /// <summary>Votes minimum d'une série tirés de ceux d'un film (règle d'avant 1.5.0, cachée : le quart, arrondi).</summary>
    public static int SeriesVotes(int movieVotes) => (int)Math.Round(movieVotes * Releases.SeriesVoteShare);

    /// <summary>
    /// Section par défaut d'un identifiant préréglé, avec les valeurs d'avant 1.5.0 ; un identifiant inconnu donne une
    /// section du classement du compte.
    /// </summary>
    public static HomeSection Preset(string id)
    {
        var s = new HomeSection { Id = id, Content = RowSource.Mix };
        switch (id)
        {
            case HomeRows.PourToi:
                s.Pins = true;
                break;
            case HomeRows.Tendances:
                // relevé TMDb du 3 décembre 2026 : la popularité trie bien mieux que les votes (9 titres du box-office
                // sur 11 au lieu de 6, aucun titre sans public) ; les votes rejetaient les sorties de 1 à 3 mois
                ListPreset(s, id, 0.6, 0.3, 25, 0, 6, 0.3);
                // relevé du 6 décembre 2026 : la moitié des tendances séries sont des séries anciennes toujours consultées
                // (Les Simpson, One Piece…), sur aucun classement réel : elles reculent derrière les saisons de moins de 60 jours
                s.SeriesSeasonDays = 60;
                break;
            // 80 par sorte (relevé du 6 décembre 2026 : les 40 premiers sont presque tous vus par un grand spectateur, et
            // le classement s'arrête aux années 2008-2019 ; plus loin entrent les titres plus anciens et familiaux)
            case HomeRows.Populaires:
                ListPreset(s, id, 0.6, 0.6, 0, 1000, 6.5, 0.3);
                s.ListCount = 80;
                s.EraCorrection = 0.5;   // à mi-chemin : les classiques entrent sans chasser les films récents
                break;
            // les mieux notés de tous les temps : très sélectifs (5 000 votes pour un film, le quart pour une série, note 8),
            // renouvelés chaque jour dans ce réservoir, un peu orientés par les goûts ; films et séries ensemble
            case HomeRows.Meilleurs:
                ListPreset(s, id, 0.4, 0.5, 0, 5000, 8, 0.2);
                s.EraCorrection = 0.5;
                break;
            case HomeRows.Sorties:
                ListPreset(s, id, 0.3, 0.3, 10, 100, 6.5, 0.1);
                s.LibraryThresholds = true;
                break;
            // à venir : popularité 5 (à 10, seulement 12 films et 2 séries sur 400 à venir ; à 5 : 25 et 9, toujours les plus attendus)
            case HomeRows.AVenir:
                ListPreset(s, id, 0.8, 0.3, 5, 0, 0, 0.5);
                s.Content = RowSource.Seerr;
                break;
            case HomeRows.Nouveautes:
                s.Source = SectionSource.New;
                s.NewTopPercent = 25;
                s.MinTitles = 4;
                break;
            case HomeRows.Suite:
                s.Kind = KindFilter.Split;
                break;
            default:
                if (id.StartsWith(HomeRows.ParceQue, StringComparison.Ordinal))
                {
                    s.Anchored = true;
                    s.MinTitles = HomeRows.MinBecause;
                }

                break;
        }

        return s;
    }

    private static void ListPreset(HomeSection s, string list, double taste, double rotation, double popularity, int votes, double rating, double floor)
    {
        (s.Source, s.List, s.TasteShare, s.Rotation, s.MinPopularity, s.MinVotesMovies, s.MinVotesSeries, s.MinTmdbRating, s.TasteFloor)
            = (SectionSource.List, list, taste, rotation, popularity, votes, SeriesVotes(votes), rating, floor);
    }

    /// <summary>
    /// Modèle vierge de « Ajouter une section » : le classement du compte, sans épinglés, sans ancrage, sans filtre, avec
    /// les valeurs par défaut de chaque réglage.
    /// </summary>
    public static HomeSection Blank() => Preset(string.Empty);

    /// <summary>Sections créées par défaut (et par « Remettre les sections par défaut »), dans l'ordre de priorité.</summary>
    public static List<HomeSection> Presets() => HomeRows.PresetIds.Select(Preset).ToList();
}

/// <summary>Une section prête pour la répartition d'un compte (<see cref="HomeRows.Allocate"/>).</summary>
public sealed class SectionSpec
{
    /// <summary>Identifiant de rangée de base (« PourToi », « Perso1 »).</summary>
    public required string Id { get; init; }

    /// <summary>D'où viennent ses titres.</summary>
    public SectionSource Source { get; init; }

    /// <summary>Films, séries, les deux, ou séparée.</summary>
    public KindFilter Kind { get; init; } = KindFilter.Both;

    /// <summary>Classement : demandes arrivées et nouveautés suivies en tête (la liste présentée telle quelle).</summary>
    public bool Pins { get; init; }

    /// <summary>Titres de la liste du moment, déjà dans l'ordre de la section pour ce compte (source <see cref="SectionSource.List"/>).</summary>
    public IReadOnlyList<string> List { get; init; } = Array.Empty<string>();

    /// <summary>Arrivés depuis ce nombre de jours (source <see cref="SectionSource.New"/>).</summary>
    public int NewDays { get; init; } = 30;

    /// <summary>Nouveautés : part du haut du classement du compte où elles doivent figurer (1 = toutes).</summary>
    public double NewTopShare { get; init; } = 1;

    /// <summary>Filtres (titre de la bibliothèque) ; null = aucun.</summary>
    public Func<string, bool>? Accept { get; init; }

    /// <summary>Ordre des titres.</summary>
    public SectionOrderBy OrderBy { get; init; }

    /// <summary>Force de la diversité dans la section, relative à celle des réglages communs (1 = la même).</summary>
    public double Diversity { get; init; } = 1;

    /// <summary>Titres de la section (0 = la taille des rangées).</summary>
    public int Size { get; init; }

    /// <summary>Titres au minimum, sinon rangée vide (ancrée : titre aimé suivant).</summary>
    public int MinTitles { get; init; }

    /// <summary>Reprises : part de ses meilleurs titres où un titre déjà montré peut revenir (0 = jamais).</summary>
    public double RepeatShare { get; init; }

    /// <summary>Construite autour d'un titre aimé du compte.</summary>
    public bool Anchored { get; init; }

    /// <summary>Section ancrée : part de la ressemblance au titre aimé dans l'ordre.</summary>
    public double SimilarityShare { get; init; } = 0.7;

    /// <summary>Graine du hasard du jour (compte et jour).</summary>
    public string Seed { get; init; } = string.Empty;

    /// <summary>
    /// Section du classement avec sa propre composition du haut de liste : sa liste présentée (épinglés en tête) ; null = celle
    /// du compte reçue par <see cref="HomeRows.Allocate"/>.
    /// </summary>
    public IReadOnlyList<string>? Presented { get; init; }

    /// <summary>Même cas : son ordre des titres de la bibliothèque (sa liste présentée puis le reste par score) ; null = celui du compte.</summary>
    public IReadOnlyList<string>? Ordered { get; init; }
}

/// <summary>Ordre de priorité enregistré avant 1.5.0 (sections préréglées et personnalisées), lu une fois pour la migration.</summary>
public static class SectionOrder
{
    /// <summary>Rangées de base réglables avant 1.5.0, dans l'ordre par défaut (« ParceQue » valait pour les trois).</summary>
    public static readonly string[] LegacyRows = { HomeRows.PourToi, HomeRows.Tendances, HomeRows.Populaires, HomeRows.Sorties, HomeRows.AVenir, HomeRows.Nouveautes, HomeRows.ParceQue, HomeRows.Suite };

    /// <summary>
    /// Ordre de répartition : celui enregistré, réparé. Un identifiant inconnu (section supprimée) est ignoré ; une rangée
    /// préréglée absente reprend sa place par défaut, juste après celle qui la précède dans l'ordre par défaut ; une section
    /// personnalisée absente va avant la suite du classement (la suite reste ce qui vient après tout le reste).
    /// </summary>
    /// <param name="saved">Ordre enregistré (vide ou null : l'ordre par défaut).</param>
    /// <param name="presets">Rangées préréglées dans l'ordre par défaut (<see cref="LegacyRows"/>).</param>
    /// <param name="customs">Sections personnalisées existantes, dans l'ordre de leur création.</param>
    public static List<string> Effective(IEnumerable<string>? saved, IReadOnlyList<string> presets, IReadOnlyList<string> customs)
    {
        var known = new HashSet<string>(presets.Concat(customs), StringComparer.Ordinal);
        var res = (saved ?? Array.Empty<string>()).Where(known.Contains).Distinct(StringComparer.Ordinal).ToList();
        for (int i = 0; i < presets.Count; i++)
        {
            if (res.Contains(presets[i]))
            {
                continue;
            }

            // après la dernière rangée préréglée qui la précède et qui est déjà placée ; sinon en tête
            int at = 0;
            for (int j = i - 1; j >= 0; j--)
            {
                int k = res.IndexOf(presets[j]);
                if (k >= 0)
                {
                    at = k + 1;
                    break;
                }
            }

            res.Insert(at, presets[i]);
        }

        foreach (var c in customs.Where(c => !res.Contains(c)))
        {
            int suite = res.IndexOf(HomeRows.Suite);
            res.Insert(suite >= 0 ? suite : res.Count, c);
        }

        return res;
    }
}
