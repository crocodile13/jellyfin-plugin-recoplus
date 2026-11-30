using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>D'où une section personnalisée tire ses titres.</summary>
public enum SectionSource
{
    /// <summary>Le classement du compte (tous ses candidats, du plus au moins à son goût).</summary>
    Ranking,

    /// <summary>Les titres arrivés dans la bibliothèque depuis <see cref="CustomSection.NewDays"/> jours.</summary>
    New,

    /// <summary>Une liste TMDb du moment (<see cref="CustomSection.List"/> : « Tendances », « Populaires », « Sorties », « AVenir »).</summary>
    List,
}

/// <summary>Ordre des titres dans une section personnalisée.</summary>
public enum SectionOrderBy
{
    /// <summary>Goût du compte (liste du moment : l'ordre de la liste, mêlé au goût selon ses réglages).</summary>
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

/// <summary>
/// Section d'accueil personnalisée (« Ajouter une section ») : même mécanisme que les rangées préréglées, entièrement au
/// choix. Enregistrée dans la configuration (XML : classe publique, constructeur sans paramètre, listes modifiables) ;
/// toute valeur est bornée à la lecture (<see cref="Sanitized"/>).
/// </summary>
public sealed class CustomSection
{
    /// <summary>Identifiant (« Perso1 »…), jamais réutilisé : rangée Home Screen Sections « RecoPlusPerso1 ».</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Section active.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Titre affiché.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>D'où viennent ses titres.</summary>
    public SectionSource Source { get; set; }

    /// <summary>Liste du moment lue (source <see cref="SectionSource.List"/>).</summary>
    public string List { get; set; } = HomeRows.Tendances;

    /// <summary>Arrivés depuis ce nombre de jours (source <see cref="SectionSource.New"/>).</summary>
    public int NewDays { get; set; } = 30;

    /// <summary>Films, séries, les deux, ou deux rangées séparées.</summary>
    public KindFilter Kind { get; set; } = KindFilter.Both;

    /// <summary>Titre de la rangée des films quand la section est séparée (vide : « titre : films »).</summary>
    public string TitleMovies { get; set; } = string.Empty;

    /// <summary>Titre de la rangée des séries quand la section est séparée (vide : « titre : séries »).</summary>
    public string TitleSeries { get; set; } = string.Empty;

    /// <summary>Bibliothèque seule, hors bibliothèque seuls, ou les deux mélangés.</summary>
    public RowSource Content { get; set; } = RowSource.Local;

    /// <summary>Ordre des titres.</summary>
    public SectionOrderBy OrderBy { get; set; }

    /// <summary>Titres de la section (0 = la taille des rangées).</summary>
    public int Size { get; set; }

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

    /// <summary>Année minimale (0 = aucune).</summary>
    public int YearMin { get; set; }

    /// <summary>Année maximale (0 = aucune).</summary>
    public int YearMax { get; set; }

    /// <summary>Note du public minimale sur 10 (0 = aucune).</summary>
    public double MinRating { get; set; }

    /// <summary>Identifiant acceptable : « Perso » suivi d'un nombre de 1 à 9 chiffres (toujours un <c>int</c>).</summary>
    public static bool IsId(string? id)
        => id is { Length: > 5 and <= 14 } && id.StartsWith("Perso", StringComparison.Ordinal) && id[5..].All(char.IsAsciiDigit) && id[5] != '0';

    private static List<string> Clean(IEnumerable<string>? values)
        => (values ?? Array.Empty<string>()).Select(v => (v ?? string.Empty).Trim()).Where(v => v.Length is > 0 and <= 200)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToList();

    /// <summary>Copie bornée (valeurs hors bornes ramenées, listes nettoyées, liste du moment inconnue → Tendances).</summary>
    public CustomSection Sanitized() => new()
    {
        Id = Id,
        Enabled = Enabled,
        Title = (Title ?? string.Empty).Trim() is { Length: > 200 } t ? t[..200] : (Title ?? string.Empty).Trim(),
        Source = Enum.IsDefined(Source) ? Source : SectionSource.Ranking,
        List = HomeRows.ListRows.Contains(List, StringComparer.Ordinal) ? List : HomeRows.Tendances,
        NewDays = Math.Clamp(NewDays, 1, 3650),
        Kind = Enum.IsDefined(Kind) ? Kind : KindFilter.Both,
        TitleMovies = (TitleMovies ?? string.Empty).Trim(),
        TitleSeries = (TitleSeries ?? string.Empty).Trim(),
        Content = Enum.IsDefined(Content) ? Content : RowSource.Local,
        OrderBy = Enum.IsDefined(OrderBy) ? OrderBy : SectionOrderBy.Taste,
        Size = Math.Clamp(Size, 0, 60),
        Genres = Clean(Genres),
        ExcludeGenres = Clean(ExcludeGenres),
        People = Clean(People),
        Studios = Clean(Studios),
        Tags = Clean(Tags),
        Countries = Clean(Countries),
        Languages = Clean(Languages),
        Libraries = Clean(Libraries),
        YearMin = YearMin is >= 1800 and <= 2200 ? YearMin : 0,
        YearMax = YearMax is >= 1800 and <= 2200 ? YearMax : 0,
        MinRating = double.IsFinite(MinRating) ? Math.Clamp(MinRating, 0, 10) : 0,
    };

    /// <summary>Copie sans le filtre des bibliothèques (bibliothèques de Jellyfin illisibles : ce filtre-là est sans effet).</summary>
    public CustomSection WithoutLibraries()
    {
        var c = Sanitized();
        c.Libraries = new List<string>();
        return c;
    }

    private static bool Any(IReadOnlyList<string> wanted, IEnumerable<string> have)
        => wanted.Count == 0 || have.Any(h => wanted.Contains(h, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Le titre passe les filtres (section déjà bornée par <see cref="Sanitized"/>) ; <paramref name="libraries"/> = ses
    /// bibliothèques Jellyfin (null : hors bibliothèque). Un filtre vide ne retient rien ; une valeur inconnue (année, note)
    /// ne passe pas un filtre qui la demande.
    /// </summary>
    public bool Accepts(Title t, IReadOnlyCollection<string>? libraries)
    {
        if (!Any(Genres, t.Genres) || (ExcludeGenres.Count > 0 && t.Genres.Any(g => ExcludeGenres.Contains(g, StringComparer.OrdinalIgnoreCase))))
        {
            return false;
        }

        if (!Any(People, t.People.Values.SelectMany(x => x)) || !Any(Studios, t.Studios) || !Any(Tags, t.Tags) || !Any(Countries, t.Countries))
        {
            return false;
        }

        if (Languages.Count > 0 && (t.Language is null || !Languages.Contains(t.Language, StringComparer.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (Libraries.Count > 0 && (libraries is null || !libraries.Any(l => Libraries.Contains(l, StringComparer.OrdinalIgnoreCase))))
        {
            return false;
        }

        if ((YearMin > 0 && !(t.Year >= YearMin)) || (YearMax > 0 && !(t.Year <= YearMax)))
        {
            return false;
        }

        return MinRating <= 0 || t.Community >= MinRating;
    }
}

/// <summary>Une section personnalisée prête pour la répartition (<see cref="HomeRows.Allocate"/>).</summary>
public sealed class SectionSpec
{
    /// <summary>Identifiant de rangée de base (« Perso1 »).</summary>
    public required string Id { get; init; }

    /// <summary>D'où viennent ses titres.</summary>
    public SectionSource Source { get; init; }

    /// <summary>Titres de la liste du moment, déjà dans l'ordre de la section pour ce compte (source <see cref="SectionSource.List"/>).</summary>
    public IReadOnlyList<string> List { get; init; } = Array.Empty<string>();

    /// <summary>Arrivés depuis ce nombre de jours (source <see cref="SectionSource.New"/>).</summary>
    public int NewDays { get; init; } = 30;

    /// <summary>Filtres (titre de la bibliothèque) ; null = aucun.</summary>
    public Func<string, bool>? Accept { get; init; }

    /// <summary>Ordre des titres.</summary>
    public SectionOrderBy OrderBy { get; init; }

    /// <summary>Titres de la section (0 = la taille des rangées).</summary>
    public int Size { get; init; }

    /// <summary>Graine du hasard du jour (compte et jour).</summary>
    public string Seed { get; init; } = string.Empty;
}

/// <summary>Ordre de priorité des sections (préréglées et personnalisées) dans la répartition.</summary>
public static class SectionOrder
{
    /// <summary>
    /// Ordre de répartition : celui enregistré, réparé. Un identifiant inconnu (section supprimée) est ignoré ; une rangée
    /// préréglée absente (ancienne configuration, rangée ajoutée par une version plus récente) reprend sa place par défaut,
    /// juste après celle qui la précède dans l'ordre par défaut ; une section personnalisée absente va avant la suite du
    /// classement (la suite reste ce qui vient après tout le reste).
    /// </summary>
    /// <param name="saved">Ordre enregistré (vide ou null : l'ordre par défaut).</param>
    /// <param name="presets">Rangées préréglées dans l'ordre par défaut (<see cref="HomeRows.KindRows"/>).</param>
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
