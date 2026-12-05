using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Activité de l'accueil de chaque compte (<see cref="HomeActivity"/>), seulement quand l'administrateur l'a activée :
/// événements bornés en nombre et en durée, écrits en différé (atomique). Les réglages de chaque section sont gardés une
/// fois par empreinte (clé <see cref="SettingsKey"/>), pour savoir avec quels réglages chaque événement a eu lieu.
/// </summary>
public sealed class ActivityStore : PerUserFile<HomeActivity.Event>
{
    /// <summary>Clé réservée aux réglages des sections (jamais une clé de compte : celles-ci sont en « N »).</summary>
    public const string SettingsKey = "~settings";

    /// <summary>Jeux de réglages gardés au plus.</summary>
    public const int MaxSettings = 500;

    /// <summary>Événements acceptés par appel.</summary>
    public const int MaxPerCall = 300;

    /// <summary>Activité de l'accueil, lue au premier usage.</summary>
    /// <param name="path">Chemin du fichier (null tant que le plugin n'est pas prêt).</param>
    public ActivityStore(Func<string?> path, ILogger<ActivityStore> log)
        : base(path, log, "home activity", TimeSpan.FromMinutes(2))   // journal du serveur, en anglais : i18n:skip
    {
    }

    /// <summary>Empreinte des réglages d'une section (8 caractères) : la même pour les mêmes réglages, titre compris.</summary>
    public static string Fingerprint(HomeSection s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SettingsJson(s))))[..8].ToLowerInvariant();

    private static string SettingsJson(HomeSection s)
    {
        var c = s.Copy();
        c.Id = string.Empty;   // une section dupliquée avec les mêmes réglages a la même empreinte
        return JsonSerializer.Serialize(c);
    }

    /// <summary>
    /// Note les événements d'un compte (ou de <see cref="HomeActivity.Anonymous"/> en mode « totaux seulement », sans titre).
    /// Les événements invalides sont ignorés ; au-delà de <paramref name="maxPerUser"/> ou de <paramref name="days"/>
    /// jours, les plus anciens sont oubliés.
    /// </summary>
    /// <returns>Nombre d'événements pris en compte.</returns>
    public int Record(string userKey, IEnumerable<HomeActivity.Event> events, Func<string, HomeSection?> sectionOf, bool keepItem, double days, int maxPerUser, double now)
    {
        EnsureLoaded();
        int n = 0;
        lock (Lock)
        {
            if (!ByUser.TryGetValue(userKey, out var m))
            {
                ByUser[userKey] = m = new Dictionary<string, HomeActivity.Event>(StringComparer.Ordinal);
            }

            foreach (var raw in events.Take(MaxPerCall))
            {
                raw.T = now;   // daté par le serveur : l'horloge du navigateur ne compte pas
                var section = HomeActivity.Valid(raw) ? sectionOf(raw.Row) : null;
                var item = ImpressionStore.Normalize(raw.Item);
                if (section is null || item is null)
                {
                    continue;
                }

                var fp = Fingerprint(section);
                var e = new HomeActivity.Event { T = now, Kind = raw.Kind, Row = raw.Row, Pos = raw.Pos, Ext = raw.Ext, Item = keepItem ? item : string.Empty, Fp = fp };
                m[FormattableString.Invariant($"{e.T:F0}:{e.Kind}:{e.Row}:{item}")] = e;
                RememberSettings(section, fp, now);
                n++;
            }

            Trim(m, now - (days * Core.Day), maxPerUser);
            Dirty |= n > 0;
        }

        return n;
    }

    /// <summary>Oublie ce qui dépasse la durée ou le nombre gardés, pour tous les comptes (à chaque calcul complet).</summary>
    public void Expire(double days, int maxPerUser, double now)
    {
        EnsureLoaded();
        lock (Lock)
        {
            foreach (var (u, m) in ByUser)
            {
                if (u != SettingsKey)
                {
                    Dirty |= Trim(m, now - (days * Core.Day), maxPerUser);
                }
            }
        }
    }

    /// <summary>Événements de chaque compte (copie, hors réglages).</summary>
    public Dictionary<string, List<HomeActivity.Event>> Snapshot()
    {
        EnsureLoaded();
        lock (Lock)
        {
            return ByUser.Where(kv => kv.Key != SettingsKey).ToDictionary(kv => kv.Key, kv => kv.Value.Values.OrderBy(e => e.T).ToList(), StringComparer.Ordinal);
        }
    }

    /// <summary>Réglages gardés : empreinte → (section, réglages en JSON, première fois vue).</summary>
    public Dictionary<string, (string Section, string Json, double First)> Settings()
    {
        EnsureLoaded();
        lock (Lock)
        {
            return (ByUser.GetValueOrDefault(SettingsKey) ?? new()).ToDictionary(kv => kv.Key, kv => (kv.Value.Row, kv.Value.Item, kv.Value.T), StringComparer.Ordinal);
        }
    }

    /// <inheritdoc />
    protected override bool Reserved(string key) => key is SettingsKey or HomeActivity.Anonymous;

    /// <inheritdoc />
    protected override bool Keep(string key, HomeActivity.Event entry)
        => entry.Kind == "settings" ? entry.Item.Length is > 0 and <= 16384 && entry.Row.Length <= 48 : HomeActivity.Valid(entry);

    // sous le verrou : les réglages d'une empreinte, une fois (l'élément garde le JSON, la rangée garde la section)
    private void RememberSettings(HomeSection section, string fp, double now)
    {
        if (!ByUser.TryGetValue(SettingsKey, out var all))
        {
            ByUser[SettingsKey] = all = new Dictionary<string, HomeActivity.Event>(StringComparer.Ordinal);
        }

        if (all.ContainsKey(fp))
        {
            return;
        }

        all[fp] = new HomeActivity.Event { Kind = "settings", Row = section.Id, Item = SettingsJson(section), T = now };
        foreach (var old in all.OrderBy(kv => kv.Value.T).Take(Math.Max(0, all.Count - MaxSettings)).Select(kv => kv.Key).ToList())
        {
            all.Remove(old);
        }
    }

    private static bool Trim(Dictionary<string, HomeActivity.Event> m, double before, int max)
    {
        var drop = m.Where(kv => kv.Value.T < before).Select(kv => kv.Key)
            .Concat(m.OrderByDescending(kv => kv.Value.T).Skip(Math.Max(1, max)).Select(kv => kv.Key)).Distinct(StringComparer.Ordinal).ToList();
        foreach (var k in drop)
        {
            m.Remove(k);
        }

        return drop.Count > 0;
    }
}
