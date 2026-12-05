using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace RecoPlus.Engine;

/// <summary>
/// Mesure de l'activité de l'accueil (réglage coupé par défaut) : ce que chaque compte voit, ouvre et demande dans les
/// sections Reco+, puis ce qu'il commence ou finit ensuite ; résumé par section, par tranche de places et par jeu de
/// réglages (empreinte de la section au moment de l'événement), pour retravailler les réglages sur des données réelles.
/// </summary>
public static partial class HomeActivity
{
    /// <summary>Carte restée à l'écran (au plus une fois par jour et par titre).</summary>
    public const string Shown = "shown";

    /// <summary>Carte ouverte.</summary>
    public const string Open = "open";

    /// <summary>Titre hors bibliothèque demandé par le bouton de Reco+.</summary>
    public const string Request = "request";

    /// <summary>Clé du compte en mode « totaux seulement » : ni compte ni titre gardés.</summary>
    public const string Anonymous = "*";

    /// <summary>Une action sur l'accueil.</summary>
    public sealed class Event
    {
        /// <summary>Moment (secondes Unix).</summary>
        public double T { get; set; }

        /// <summary><see cref="Shown"/>, <see cref="Open"/> ou <see cref="Request"/>.</summary>
        public string Kind { get; set; } = string.Empty;

        /// <summary>Titre (identifiant Jellyfin ou « tmdb:movie:123 ») ; vide en mode « totaux seulement ».</summary>
        public string Item { get; set; } = string.Empty;

        /// <summary>Rangée Reco+ (« PourToi », « Perso3Films », « Extended » pour la rangée à part).</summary>
        public string Row { get; set; } = string.Empty;

        /// <summary>Place dans la rangée (1 = première).</summary>
        public int Pos { get; set; }

        /// <summary>Titre hors bibliothèque.</summary>
        public bool Ext { get; set; }

        /// <summary>Empreinte des réglages de la section à ce moment.</summary>
        public string Fp { get; set; } = string.Empty;
    }

    /// <summary>Compteurs d'un groupe.</summary>
    public sealed class Counts
    {
        /// <summary>Cartes vues.</summary>
        public int Shown { get; set; }

        /// <summary>Cartes ouvertes.</summary>
        public int Opened { get; set; }

        /// <summary>Demandes.</summary>
        public int Requested { get; set; }

        /// <summary>Titres ouverts puis commencés dans la fenêtre.</summary>
        public int Started { get; set; }

        /// <summary>Titres ouverts puis finis dans la fenêtre.</summary>
        public int Finished { get; set; }

        /// <summary>Part des cartes vues qui ont été ouvertes (null sans carte vue).</summary>
        public double? OpenRate => Shown > 0 ? Math.Round((double)Opened / Shown, 4) : null;

        /// <summary>Part des titres ouverts qui ont été commencés (null sans ouverture).</summary>
        public double? StartRate => Opened > 0 ? Math.Round((double)Started / Opened, 4) : null;
    }

    /// <summary>Résumé.</summary>
    public sealed class Summary
    {
        /// <summary>Par section.</summary>
        public SortedDictionary<string, Counts> BySection { get; } = new(StringComparer.Ordinal);

        /// <summary>Par tranche de places (<see cref="Measurement.Bucket"/>).</summary>
        public SortedDictionary<string, Counts> ByPosition { get; } = new(StringComparer.Ordinal);

        /// <summary>Par section et jeu de réglages (« section · empreinte »).</summary>
        public SortedDictionary<string, Counts> BySettings { get; } = new(StringComparer.Ordinal);

        /// <summary>Toutes sections.</summary>
        public Counts All { get; } = new();

        /// <summary>Comptes qui ont une activité (0 en mode « totaux seulement »).</summary>
        public int Accounts { get; set; }

        /// <summary>Recul : jours depuis le plus ancien événement.</summary>
        public double Days { get; set; }
    }

    [GeneratedRegex("^[A-Za-z0-9]{1,48}$", RegexOptions.CultureInvariant)]
    private static partial Regex RowPattern();

    /// <summary>Événement acceptable (sorte connue, rangée bien formée, place bornée, moment fini).</summary>
    public static bool Valid(Event e)
        => e.Kind is Shown or Open or Request && RowPattern().IsMatch(e.Row) && e.Pos is >= 1 and <= 500 && double.IsFinite(e.T) && e.T > 0
           && e.Item.Length <= 40 && e.Fp.Length <= 16;

    /// <summary>
    /// Résumé de l'activité de tous les comptes. Une ouverture compte « commencé » si la première lecture du titre suit
    /// l'ouverture de moins de <paramref name="startDays"/> jours, « fini » s'il est vu en entier dans les
    /// <paramref name="finishDays"/> jours ; une lecture antérieure ne doit rien à l'accueil. Un titre ouvert plusieurs
    /// fois n'est crédité qu'une fois, à sa première ouverture.
    /// </summary>
    public static Summary Summarize(IReadOnlyDictionary<string, List<Event>> byUser, IReadOnlyDictionary<string, Dictionary<string, Interaction>> history,
        IReadOnlyDictionary<string, Title> titles, double now, double startDays, double finishDays)
    {
        var s = new Summary();
        double oldest = now;
        foreach (var (user, events) in byUser)
        {
            s.Accounts += user == Anonymous || events.Count == 0 ? 0 : 1;
            var h = history.GetValueOrDefault(user);
            var credited = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in events.Where(Valid).OrderBy(e => e.T))
            {
                oldest = Math.Min(oldest, e.T);
                bool started = false, finished = false;
                if (e.Kind == Open && e.Item.Length > 0 && credited.Add(e.Item) && h?.GetValueOrDefault(e.Item) is { } x && x.Start >= e.T && Measurement.Began(x))
                {
                    started = x.Start - e.T <= startDays * Core.Day;
                    finished = Measurement.Finished(x, titles.GetValueOrDefault(e.Item)) && Math.Max(x.Last, x.Start) - e.T <= finishDays * Core.Day;
                }

                var section = HomeRows.SectionOf(e.Row);
                foreach (var c in new[] { s.All, Get(s.BySection, section), Get(s.ByPosition, Measurement.Bucket(e.Pos)), Get(s.BySettings, section + " · " + e.Fp) })
                {
                    c.Shown += e.Kind == Shown ? 1 : 0;
                    c.Opened += e.Kind == Open ? 1 : 0;
                    c.Requested += e.Kind == Request ? 1 : 0;
                    c.Started += started ? 1 : 0;
                    c.Finished += finished ? 1 : 0;
                }
            }
        }

        s.Days = Math.Round(Math.Max(0, now - oldest) / Core.Day, 1);
        return s;
    }

    private static Counts Get(SortedDictionary<string, Counts> d, string k)
    {
        if (!d.TryGetValue(k, out var c))
        {
            d[k] = c = new Counts();
        }

        return c;
    }
}
