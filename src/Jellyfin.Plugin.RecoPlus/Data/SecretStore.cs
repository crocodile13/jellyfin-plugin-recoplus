using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Secrets (Jellyseerr API key, webhook URL and token) in a separate file, mode 600, never sent back by the API (only
/// the « set / not set » state and the last 4 characters are exposed). The Seerr key and the webhook token are bound to
/// the address they were typed for (<see cref="GetFor"/>): an address changed afterwards never gets them until they are
/// typed again. A secret stored before this binding (before 1.4.0) binds to the first address it serves, the one that was
/// already stored.
/// </summary>
public sealed class SecretStore
{
    /// <summary>Jellyseerr API key.</summary>
    public const string SeerrApiKey = "SeerrApiKey";

    /// <summary>Webhook URL.</summary>
    public const string WebhookUrl = "WebhookUrl";

    /// <summary>Webhook token (Gotify).</summary>
    public const string WebhookToken = "WebhookToken";

    /// <summary>Name of the file, in the plugin's folder.</summary>
    internal const string FileName = "secrets.json";

    private static readonly string[] Known = { SeerrApiKey, WebhookUrl, WebhookToken };

    /// <summary>Suffix of the entry that remembers the address a secret is bound to.</summary>
    private const string BoundSuffix = "@url";
    private readonly ILogger<SecretStore> _log;
    private readonly Func<string> _path;
    private readonly object _lock = new();
    private Dictionary<string, string>? _cache;

    public SecretStore(ILogger<SecretStore> log)
        : this(log, () => Path.Join(Plugin.Instance!.DataFolderPath, FileName))
    {
    }

    /// <summary>A store whose file is at <paramref name="path"/> (tests).</summary>
    internal SecretStore(ILogger<SecretStore> log, Func<string> path) => (_log, _path) = (log, path);

    private string PathOnDisk => _path();

    /// <summary>Reads a secret (null if missing).</summary>
    public string? Get(string name)
    {
        lock (_lock)
        {
            Load();
            return _cache!.TryGetValue(name, out var v) && !string.IsNullOrEmpty(v) ? v : null;
        }
    }

    /// <summary>
    /// Secret to send to <paramref name="url"/>: null if it is missing or bound to another address. Not bound yet (secret
    /// from before 1.4.0, or typed without an address): it binds to the STORED address (Seerr URL of the configuration,
    /// webhook URL), and only if it is the one asked — never to an address typed in a form or a test.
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

            // the binding of a secret saved before 1.4.0, derived from the configuration: kept in memory even if the disk
            // refuses it now (it is written with the next successful write), never an error for the reader
            _cache[name + BoundSuffix] = saved.Trim();
            try
            {
                Write(_cache);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning("Reco+: could not write the binding of a secret ({Type}), kept in memory", ex.GetType().Name);
            }

            return v;
        }
    }

    // under the lock: stored address a secret relates to
    private string? SavedUrlOf(string name) => name switch
    {
        SeerrApiKey => Plugin.Instance?.Configuration.SeerrUrl is { Length: > 0 } u ? u : null,
        WebhookToken => _cache!.TryGetValue(WebhookUrl, out var w) && !string.IsNullOrWhiteSpace(w) ? w : null,
        _ => null,
    };

    /// <summary>The secret exists but is bound to another address than <paramref name="url"/> (to type again).</summary>
    public bool BoundElsewhere(string name, string? url)
    {
        lock (_lock)
        {
            Load();
            return _cache!.ContainsKey(name) && _cache.TryGetValue(name + BoundSuffix, out var bound) && !SameUrl(bound, url);
        }
    }

    /// <summary>Same address (host case, trailing slash and spaces ignored; query and fragment ignored).</summary>
    public static bool SameUrl(string? a, string? b)
    {
        static string? Norm(string? u)
            => Uri.TryCreate(u?.Trim().TrimEnd('/'), UriKind.Absolute, out var x) ? x.GetLeftPart(UriPartial.Path).TrimEnd('/').ToLowerInvariant() : null;
        return Norm(a) is { } na && na == Norm(b);
    }

    /// <summary>
    /// Writes a secret (empty value = removal), bound to <paramref name="boundTo"/> if given (otherwise unbound: it will
    /// bind to its first sending address). Atomic write, mode 600.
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
            // written first, kept in memory only once on disk: a failed write leaves both as they were, and goes up
            var next = new Dictionary<string, string>(_cache!, StringComparer.Ordinal);
            // a token from before 1.4.0 (not bound yet) belongs to the webhook address it was sent to so far, not to a new one
            if (name == WebhookUrl && next.ContainsKey(WebhookToken) && !next.ContainsKey(WebhookToken + BoundSuffix) && SavedUrlOf(WebhookToken) is { } sent)
            {
                next[WebhookToken + BoundSuffix] = sent.Trim();
            }

            next.Remove(name + BoundSuffix);
            if (string.IsNullOrWhiteSpace(value))
            {
                next.Remove(name);
            }
            else
            {
                next[name] = value.Trim();
                if (!string.IsNullOrWhiteSpace(boundTo))
                {
                    next[name + BoundSuffix] = boundTo.Trim();
                }
            }

            Write(next);
            _cache = next;
        }
    }

    // under the lock
    // reported to WriteFailures like every file of the plugin (the data folder alert)
    private void Write(Dictionary<string, string> content)
    {
        try
        {
            JsonFile.Clear(PathOnDisk);
            WriteFile(content);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WriteFailures.Report(PathOnDisk, ex);
            throw;
        }

        WriteFailures.Report(PathOnDisk, null);
    }

    private void WriteFile(Dictionary<string, string> content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOnDisk)!);
        var tmp = PathOnDisk + ".tmp";
        // created directly in 600 (never readable by others, even for an instant), then set to 600 again if it already existed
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

            JsonSerializer.Serialize(fs, content);
            fs.Flush(flushToDisk: true);   // on disk before the rename (JsonFile.Write)
        }

        File.Move(tmp, PathOnDisk, true);
    }

    /// <summary>Displayable state (packed): « not set » or « set (…1234) ».</summary>
    public string Describe(string name)
    {
        var v = Get(name);
        return v is null ? "not set" : Texts.Pack("set (…{0})", v.Length > 4 ? v[^4..] : "****");
    }

    private void Load()
    {
        if (_cache is not null)
        {
            return;
        }

        try
        {
            _cache = JsonFile.Read<Dictionary<string, string>>(PathOnDisk, 1024 * 1024) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _log.LogWarning("Reco+: unreadable secrets file ({Type}), kept as .unreadable, secrets treated as missing", ex.GetType().Name);
            _cache = new();
        }
    }
}
