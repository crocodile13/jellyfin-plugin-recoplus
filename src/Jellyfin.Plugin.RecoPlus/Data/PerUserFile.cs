using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Registre par compte (titre → entrée), lu au premier usage et écrit sur disque en différé (minuterie, arrêt, oubli
/// d'un compte), atomiquement. Base commune des titres montrés (<see cref="ImpressionStore"/>) et du registre des
/// propositions (<see cref="RecoLedger"/>) : verrous, lecture validée, écriture et oubli des comptes au même endroit.
/// </summary>
/// <typeparam name="TEntry">Ce qui est retenu pour un titre.</typeparam>
public abstract class PerUserFile<TEntry> : IDisposable
    where TEntry : class
{
    /// <summary>Taille maximale du fichier relu.</summary>
    private const long MaxBytes = 64 * 1024 * 1024;

    private readonly Func<string?> _path;
    private readonly ILogger _log;
    private readonly string _what;
    private readonly object _writeLock = new();
    private readonly Timer _flush;
    private bool _loaded;

    /// <summary>Registre lu au premier usage.</summary>
    /// <param name="path">Chemin du fichier (null tant que le plugin n'est pas prêt).</param>
    /// <param name="log">Journal du serveur.</param>
    /// <param name="what">Ce que contient le fichier, pour le journal (anglais).</param>
    /// <param name="flushEvery">Écart entre deux écritures différées.</param>
    protected PerUserFile(Func<string?> path, ILogger log, string what, TimeSpan flushEvery)
    {
        _path = path;
        _log = log;
        _what = what;
        _flush = new Timer(_ => Flush(), null, flushEvery, flushEvery);
    }

    /// <summary>Verrou des données (<see cref="ByUser"/>, <see cref="Dirty"/>).</summary>
    protected object Lock { get; } = new();

    /// <summary>Entrées de chaque compte (clé du compte → titre → entrée), sous <see cref="Lock"/>.</summary>
    protected Dictionary<string, Dictionary<string, TEntry>> ByUser { get; } = new(StringComparer.Ordinal);

    /// <summary>Changé depuis la dernière écriture (sous <see cref="Lock"/>).</summary>
    protected bool Dirty { get; set; }

    /// <summary>Oublie les comptes qui n'existent plus (seuls ceux de <paramref name="users"/> restent).</summary>
    /// <returns>Nombre de comptes oubliés.</returns>
    public int Retain(IReadOnlySet<string> users)
    {
        EnsureLoaded();
        lock (Lock)
        {
            var gone = ByUser.Keys.Where(u => !users.Contains(u) && !Reserved(u)).ToList();
            foreach (var u in gone)
            {
                ByUser.Remove(u);
            }

            Dirty |= gone.Count > 0;
            return gone.Count;
        }
    }

    /// <summary>Oublie tout pour un compte.</summary>
    public void Forget(string userKey)
    {
        EnsureLoaded();
        lock (Lock)
        {
            Dirty |= ByUser.Remove(userKey);
        }
    }

    /// <summary>Oublie tous les comptes (effacement demandé par l'administrateur) ; écrit tout de suite.</summary>
    /// <returns>Nombre de comptes oubliés.</returns>
    public int ForgetAll()
    {
        EnsureLoaded();
        int n;
        lock (Lock)
        {
            n = ByUser.Count;
            ByUser.Clear();
            Dirty = true;
        }

        Flush();
        return n;
    }

    /// <summary>Oublie les comptes donnés (effacement demandé par l'administrateur) ; écrit tout de suite.</summary>
    /// <returns>Nombre de comptes qui avaient des données.</returns>
    public int ForgetUsers(IEnumerable<string> userKeys)
    {
        EnsureLoaded();
        int n = 0;
        lock (Lock)
        {
            foreach (var u in userKeys)
            {
                n += ByUser.Remove(u) ? 1 : 0;
            }

            Dirty |= n > 0;
        }

        Flush();
        return n;
    }

    /// <summary>Écrit sur disque si nécessaire (atomique).</summary>
    public void Flush()
    {
        // une écriture à la fois, contenu compris (minuterie, arrêt, oubli d'un compte) : même fichier temporaire, et
        // jamais un contenu plus ancien écrit après un plus récent
        lock (_writeLock)
        {
            var path = _path();
            if (path is null)
            {
                return;
            }

            string json;
            lock (Lock)
            {
                if (!Dirty)
                {
                    return;
                }

                json = JsonSerializer.Serialize(ByUser);
                Dirty = false;
            }

            try
            {
                JsonFile.Write(path, json);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lock (Lock)
                {
                    Dirty = true;
                }

                _log.LogWarning(ex, "Reco+: could not write the {What}", _what);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Arrête la minuterie et écrit ce qui reste.</summary>
    /// <param name="disposing">Appel de <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _flush.Dispose();
            Flush();
        }
    }

    /// <summary>Clé qui n'est pas celle d'un compte (jamais oubliée par <see cref="Retain"/>).</summary>
    protected virtual bool Reserved(string key) => false;

    /// <summary>Entrée relue du fichier acceptable : un fichier modifié à la main ne fait rien passer d'invalide.</summary>
    protected abstract bool Keep(string key, TEntry entry);

    /// <summary>Lit le fichier au premier usage (une fois) ; illisible : on repart de zéro, et le journal le dit.</summary>
    protected void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        var path = _path();
        lock (Lock)
        {
            if (_loaded || path is null)
            {
                return;
            }

            _loaded = true;
            try
            {
                foreach (var (u, m) in JsonFile.Read<Dictionary<string, Dictionary<string, TEntry>>>(path, MaxBytes) ?? new())
                {
                    if (m is not null)
                    {
                        ByUser.TryAdd(u, m.Where(kv => kv.Value is not null && Keep(kv.Key, kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _log.LogWarning("Reco+: unreadable {What} file ({Type}), starting from scratch", _what, ex.GetType().Name);
            }
        }
    }
}
