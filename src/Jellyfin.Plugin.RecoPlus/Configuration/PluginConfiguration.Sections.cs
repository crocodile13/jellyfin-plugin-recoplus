using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Configuration;

/// <summary>
/// The home sections: the stored list (<see cref="HomeSections"/>), read as the single source of truth
/// (<see cref="Sections"/>, <see cref="Section"/>), repaired, and the changes of the default sections over versions.
/// </summary>
public sealed partial class PluginConfiguration
{
    /// <summary>Changes of the default sections after 1.5.0 already applied (migration, each once; 0 = none).</summary>
    public int PresetsVersion { get; set; }

    /// <summary>
    /// Changes of the default sections, each applied once (<see cref="PresetsVersion"/>): 1.7.0 adds « Best rated of all
    /// time » (<see cref="AddBest"/>), 1.8.0 gives a new installation one « Because you liked … » section of three rows
    /// (<see cref="FoldBecause"/>). An update keeps the home screen as it was.
    /// </summary>
    /// <param name="fresh">New installation (no stored configuration).</param>
    /// <returns>The configuration changed.</returns>
    public bool AddNewPresets(bool fresh)
    {
        bool migrated = MigrateSections();   // rows from before 1.5.0 converted first (otherwise they would replace the change)
        if (PresetsVersion >= 2)
        {
            return migrated;
        }

        if (PresetsVersion < 1)
        {
            AddBest(fresh);
        }

        if (fresh)
        {
            FoldBecause();
        }

        PresetsVersion = 2;
        return true;
    }

    // « Best rated of all time » added once, after « Most popular of all time » (otherwise at the end), on for a new
    // installation, off otherwise (the administrator turns it on, and it then enters Home Screen Sections as a new
    // section); deleted afterwards, it does not come back
    private void AddBest(bool fresh)
    {
        if (HomeSections.Any(s => s.Id == HomeRows.Meilleurs))
        {
            return;
        }

        var best = HomeSection.Preset(HomeRows.Meilleurs);
        best.Enabled = fresh;
        int after = HomeSections.FindIndex(s => s.Id == HomeRows.Populaires);
        HomeSections.Insert(after >= 0 ? after + 1 : HomeSections.Count, best);
        if (!fresh)
        {
            SectionsOffered.Remove(HomeRows.Meilleurs);
        }
    }

    // a new installation: the three default « Because you liked … » sections become the first one with three rows (its
    // copies take the place of the two others, offered to Home Screen Sections like them)
    private void FoldBecause()
    {
        var first = HomeSections.FirstOrDefault(s => s.Id == HomeRows.ParceQue + 1);
        var others = HomeSections.Where(s => s.Id == HomeRows.ParceQue + 2 || s.Id == HomeRows.ParceQue + 3).ToList();
        if (first is null || others.Count == 0)
        {
            return;
        }

        HomeSections.RemoveAll(others.Contains);
        first.AnchorRows = others.Count + 1;
        if (SectionsOffered.RemoveAll(id => others.Any(o => o.Id == id)) > 0)
        {
            SectionsOffered.AddRange(Enumerable.Range(2, others.Count).Select(k => HomeSection.CopyId(first.Id, k)));
        }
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

    /// <summary>
    /// Valid sections (bounded), without a duplicate identifier, in priority order, converted first if needed; an anchored
    /// section of several rows gives its copies right after it (<see cref="HomeSection.Expanded"/>).
    /// </summary>
    public List<HomeSection> Sections()
    {
        MigrateSections();
        return ValidSections(HomeSections).SelectMany(x => x.Sanitized().Expanded()).ToList();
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
}
