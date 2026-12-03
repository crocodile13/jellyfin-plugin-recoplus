using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Registre des propositions (<see cref="Measurement"/>) : pour chaque compte, les titres de la bibliothèque proposés dans
/// ses rangées, avec la rangée et la place de la première proposition. Alimenté par chaque calcul, lu pour le bilan de
/// l'état du moteur. Écrit sur disque en différé (atomique) ; rien n'y identifie un compte au-delà de sa clé Jellyfin.
/// </summary>
public sealed class RecoLedger : PerUserFile<Measurement.Entry>
{
    /// <summary>Registre des propositions, lu au premier usage.</summary>
    /// <param name="path">Chemin du fichier (null tant que le plugin n'est pas prêt).</param>
    public RecoLedger(Func<string?> path, ILogger<RecoLedger> log)
        : base(path, log, "recommendation ledger", TimeSpan.FromMinutes(5))   // journal du serveur, en anglais : i18n:skip
    {
    }

    /// <summary>Note les rangées calculées pour un compte (titres de la bibliothèque seulement).</summary>
    public void Record(string userKey, IReadOnlyDictionary<string, List<string>> rows, Func<string, bool> keep, double now)
    {
        EnsureLoaded();
        lock (Lock)
        {
            if (!ByUser.TryGetValue(userKey, out var m))
            {
                ByUser[userKey] = m = new Dictionary<string, Measurement.Entry>(StringComparer.Ordinal);
            }

            Measurement.Record(m, rows, keep, now);
            Dirty = true;
        }
    }

    /// <summary>Copie du registre de tous les comptes (pour le bilan, hors verrou).</summary>
    public Dictionary<string, Dictionary<string, Measurement.Entry>> Snapshot()
    {
        EnsureLoaded();
        lock (Lock)
        {
            return ByUser.ToDictionary(
                kv => kv.Key,
                kv => kv.Value.ToDictionary(e => e.Key, e => new Measurement.Entry { Row = e.Value.Row, Position = e.Value.Position, First = e.Value.First, Last = e.Value.Last }, StringComparer.Ordinal),
                StringComparer.Ordinal);
        }
    }

    /// <inheritdoc />
    protected override bool Keep(string key, Measurement.Entry entry) => entry.Position > 0 && !string.IsNullOrEmpty(entry.Row) && double.IsFinite(entry.First) && double.IsFinite(entry.Last) && entry.First <= entry.Last;
}
