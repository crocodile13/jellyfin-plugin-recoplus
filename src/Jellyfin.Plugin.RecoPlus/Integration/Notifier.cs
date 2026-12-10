using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RecoPlus.Configuration;
using Jellyfin.Plugin.RecoPlus.Data;
using MediaBrowser.Model.Activity;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Integration;

/// <summary>Alert shown as a banner on the configuration page (title and message packed: <see cref="Texts.Pack"/>).</summary>
public sealed record Alert(string Key, string Title, string Message, DateTime At);

/// <summary>
/// Warns the administrator when a part of the plugin turns itself off (version incompatibility, repeated errors):
/// Jellyfin's activity log, a red banner on the plugin's page, an optional webhook. The same alert is sent again only
/// once per 24 h.
/// </summary>
public sealed class Notifier
{
    /// <summary>Named HTTP client of the webhook (no redirect followed, see the service registration).</summary>
    public const string HttpName = "RecoPlusWebhook";

    private readonly IActivityManager _activity;
    private readonly IHttpClientFactory _http;
    private readonly SecretStore _secrets;
    private readonly ILogger<Notifier> _log;
    private readonly ConcurrentDictionary<string, Alert> _alerts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTime> _sent = new(StringComparer.Ordinal);

    public Notifier(IActivityManager activity, IHttpClientFactory http, SecretStore secrets, ILogger<Notifier> log)
    {
        _activity = activity;
        _http = http;
        _secrets = secrets;
        _log = log;
    }

    /// <summary>Active alerts (banner).</summary>
    public IReadOnlyList<Alert> Active => _alerts.Values.OrderBy(a => a.At).ToList();

    /// <summary>Removes an alert that no longer applies.</summary>
    public void Clear(string key) => _alerts.TryRemove(key, out _);

    /// <summary>Raises an alert (title and message packed or not: rendered in each recipient's language).</summary>
    public void Raise(string key, string title, string message)
    {
        _alerts[key] = new Alert(key, title, message, DateTime.UtcNow);
        _log.LogWarning("Reco+: {Title} — {Message}", Texts.Render(title, "en"), Texts.Render(message, "en"));
        if (_sent.TryGetValue(key, out var last) && DateTime.UtcNow - last < TimeSpan.FromHours(24))
        {
            return;
        }

        _sent[key] = DateTime.UtcNow;
        // activity log and webhook: the server's language (no known reader)
        var lang = I18n.Lang();
        _ = Task.Run(() => SendAsync(Texts.Render(title, lang), Texts.Render(message, lang)));
    }

    private async Task SendAsync(string title, string message)
    {
        try
        {
            await _activity.CreateAsync(new ActivityLog("Reco+ : " + title, "RecoPlusAlert", Guid.Empty)
            {
                Overview = message,
                ShortOverview = title,
                LogSeverity = LogLevel.Warning,
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (Faults.Contained(ex))
        {
            _log.LogWarning(ex, "Reco+: could not write to the activity log");
        }

        await SendWebhookAsync(title, message).ConfigureAwait(false);
    }

    /// <summary>Status returned by <see cref="SendWebhookAsync"/> when the webhook accepted the message.</summary>
    public const string Sent = "sent";

    /// <summary>HTTP header text: as is if it is ASCII, otherwise encoded « =?UTF-8?B?…?= » (RFC 2047).</summary>
    internal static string HeaderText(string s)
    {
        s = s.Replace('\r', ' ').Replace('\n', ' ');
        foreach (var ch in s)
        {
            if (ch > 126 || ch < 32)
            {
                return "=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(s)) + "?=";
            }
        }

        return s;
    }

    /// <summary>Sends to the configured webhook; returns the status (packed), for the « test » button.</summary>
    /// <param name="kindOverride">Values typed but not saved (« test » button); null = saved values.</param>
    public async Task<string> SendWebhookAsync(string title, string message, WebhookKind? kindOverride = null, string? urlOverride = null, string? tokenOverride = null)
    {
        var kind = kindOverride ?? Plugin.Instance?.Configuration.Webhook ?? WebhookKind.None;
        var url = string.IsNullOrWhiteSpace(urlOverride) ? _secrets.Get(SecretStore.WebhookUrl) : urlOverride.Trim();
        // the stored token goes only to the address it was typed for
        var token = string.IsNullOrWhiteSpace(tokenOverride) ? _secrets.GetFor(SecretStore.WebhookToken, url) : tokenOverride.Trim();
        if (kind == WebhookKind.None || url is null)
        {
            return Texts.Pack("no webhook configured");
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
        {
            return Texts.Pack("Invalid webhook URL");
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, uri);
            switch (kind)
            {
                case WebhookKind.Ntfy:
                    req.Content = new StringContent(message, Encoding.UTF8, "text/plain");
                    req.Headers.Add("Title", HeaderText("Reco+ : " + title)); // accents: encoded header (RFC 2047), understood by ntfy
                    req.Headers.Add("Priority", "high");
                    req.Headers.Add("Tags", "warning");
                    if (token is { } nt)
                    {
                        req.Headers.Add("Authorization", "Bearer " + nt);
                    }

                    break;
                case WebhookKind.Gotify:
                    req.Content = new StringContent(JsonSerializer.Serialize(new { title = "Reco+ : " + title, message, priority = 7 }), Encoding.UTF8, "application/json");
                    if (token is { } gt)
                    {
                        req.Headers.Add("X-Gotify-Key", gt);
                    }

                    break;
                case WebhookKind.Discord:
                    req.Content = new StringContent(JsonSerializer.Serialize(new { content = $"**Reco+ : {title}**\n{message}" }), Encoding.UTF8, "application/json");
                    break;
                default:
                    req.Content = new StringContent(JsonSerializer.Serialize(new { title = "Reco+ : " + title, message, level = "warning" }), Encoding.UTF8, "application/json");
                    break;
            }

            var http = _http.CreateClient(HttpName);
            http.Timeout = TimeSpan.FromSeconds(15);
            using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            // redirects not followed (the token would go with them): the final address is the one to store
            if ((int)res.StatusCode is >= 300 and < 400)
            {
                return Texts.Pack("the webhook redirects to another address: save the final address");
            }

            return res.IsSuccessStatusCode ? Sent : Texts.Pack("refused ({0})", (int)res.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or FormatException)
        {
            _log.LogWarning("Reco+: webhook failed ({Type})", ex.GetType().Name);
            return Texts.Pack("failed: {0}", ex.GetType().Name);
        }
    }
}
