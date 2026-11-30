using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Secrets (clé API Jellyseerr, URL et jeton du webhook) dans un fichier à part, droits 600, jamais renvoyés par l'API
/// (seul l'état « défini / non défini » et les 4 derniers caractères sont exposés). La clé de Seerr et le jeton du webhook
/// sont liés à l'adresse pour laquelle ils ont été saisis (<see cref="GetFor"/>) : une adresse changée ensuite ne les
/// reçoit jamais tant qu'ils ne sont pas saisis à nouveau. Un secret enregistré avant ce lien (avant 1.4.0) se lie à la
/// première adresse avec laquelle il sert, celle qui était déjà enregistrée.
/// </summary>
public sealed class SecretStore
{
    /// <summary>Clé API Jellyseerr.</summary>
    public const string SeerrApiKey = "SeerrApiKey";

    /// <summary>URL du webhook.</summary>
    public const string WebhookUrl = "WebhookUrl";

    /// <summary>Jeton du webhook (Gotify).</summary>
    public const string WebhookToken = "WebhookToken";

    private static readonly string[] Known = { SeerrApiKey, WebhookUrl, WebhookToken };

    /// <summary>Suffixe de l'entrée qui retient l'adresse à laquelle un secret est lié.</summary>
    private const string BoundSuffix = "@url";
    private readonly ILogger<SecretStore> _log;
    private readonly object _lock = new();
    private Dictionary<string, string>? _cache;

    public SecretStore(ILogger<SecretStore> log) => _log = log;

    private static string PathOnDisk => Path.Combine(Plugin.Instance!.DataFolderPath, "secrets.json");

    /// <summary>Lit un secret (null si absent).</summary>
    public string? Get(string name)
    {
        lock (_lock)
        {
            Load();
            return _cache!.TryGetValue(name, out var v) && !string.IsNullOrEmpty(v) ? v : null;
        }
    }

    /// <summary>
    /// Secret à envoyer à <paramref name="url"/> : null s'il est absent ou lié à une autre adresse. Pas encore lié (secret
    /// d'avant 1.4.0, ou saisi sans adresse) : il se lie à l'adresse ENREGISTRÉE (URL de Seerr de la configuration, URL du
    /// webhook), et seulement si c'est celle demandée — jamais à une adresse saisie dans un formulaire ou un test.
    /// </summary>
    public string? GetFor(string name, string? url)
    {
        lock (_lock)
        {
            Load();
            if (!_cache!.TryGetValue(name, out var v) || string.IsNullOrEmpty(v))
            {
                return null;
            }

            if (_cache.TryGetValue(name + BoundSuffix, out var bound))
            {
                return SameUrl(bound, url) ? v : null;
            }

            var saved = SavedUrlOf(name);
            if (saved is null || !SameUrl(saved, url))
            {
                return null;
            }

            _cache[name + BoundSuffix] = saved.Trim();
            Write();
            return v;
        }
    }

    // sous le verrou : adresse enregistrée à laquelle un secret se rapporte
    private string? SavedUrlOf(string name) => name switch
    {
        SeerrApiKey => Plugin.Instance?.Configuration.SeerrUrl is { Length: > 0 } u ? u : null,
        WebhookToken => _cache!.TryGetValue(WebhookUrl, out var w) && !string.IsNullOrWhiteSpace(w) ? w : null,
        _ => null,
    };

    /// <summary>Le secret existe mais est lié à une autre adresse que <paramref name="url"/> (à saisir à nouveau).</summary>
    public bool BoundElsewhere(string name, string? url)
    {
        lock (_lock)
        {
            Load();
            return _cache!.ContainsKey(name) && _cache.TryGetValue(name + BoundSuffix, out var bound) && !SameUrl(bound, url);
        }
    }

    /// <summary>Même adresse (casse de l'hôte, barre finale et espaces ignorés ; requête et fragment ignorés).</summary>
    public static bool SameUrl(string? a, string? b)
    {
        static string? Norm(string? u)
            => Uri.TryCreate(u?.Trim().TrimEnd('/'), UriKind.Absolute, out var x) ? x.GetLeftPart(UriPartial.Path).TrimEnd('/').ToLowerInvariant() : null;
        return Norm(a) is { } na && na == Norm(b);
    }

    /// <summary>
    /// Écrit un secret (valeur vide = suppression), lié à <paramref name="boundTo"/> s'il est donné (sinon sans lien : il
    /// se liera à sa première adresse d'envoi). Écriture atomique, droits 600.
    /// </summary>
    public void Set(string name, string? value, string? boundTo = null)
    {
        if (Array.IndexOf(Known, name) < 0)
        {
            throw new ArgumentException("unknown secret", nameof(name));   // i18n:skip (interne)
        }

        lock (_lock)
        {
            Load();
            _cache!.Remove(name + BoundSuffix);
            if (string.IsNullOrWhiteSpace(value))
            {
                _cache!.Remove(name);
            }
            else
            {
                _cache![name] = value.Trim();
                if (!string.IsNullOrWhiteSpace(boundTo))
                {
                    _cache[name + BoundSuffix] = boundTo.Trim();
                }
            }

            Write();
        }
    }

    // sous le verrou
    private void Write()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOnDisk)!);
        var tmp = PathOnDisk + ".tmp";
        // créé directement en 600 (jamais lisible par d'autres, même un instant), puis remis en 600 s'il existait déjà
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var fs = new FileStream(tmp, options))
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            JsonSerializer.Serialize(fs, _cache);
        }

        File.Move(tmp, PathOnDisk, true);
    }

    /// <summary>État affichable (emballé) : « non défini » ou « défini (…1234) ».</summary>
    public string Describe(string name)
    {
        var v = Get(name);
        return v is null ? "non défini" : Texts.Pack("défini (…{0})", v.Length > 4 ? v[^4..] : "****");
    }

    private void Load()
    {
        if (_cache is not null)
        {
            return;
        }

        try
        {
            _cache = File.Exists(PathOnDisk)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(PathOnDisk)) ?? new()
                : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _log.LogWarning("Reco+: unreadable secrets file ({Type}), secrets treated as missing", ex.GetType().Name);
            _cache = new();
        }
    }
}
