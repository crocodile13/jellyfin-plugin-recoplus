using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.RecoPlus.Integration;

/// <summary>
/// Adds the client script tag (titles of the « Because … » rows, showings, titles outside the library) to index.html at
/// request time, without writing to the web folder (same method as Jellyfin Enhanced). Inactive when the plugin is off.
/// Any error: the original page is served as is.
/// </summary>
public sealed class ScriptInjection : IStartupFilter
{
    private const string Marker = "RecoPlus/client.js";

    // version in the URL: a cache in front of Jellyfin (or the browser's) cannot keep the old script after an update
    private static readonly string Version = Uri.EscapeDataString(typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "0");
    private readonly ILogger<ScriptInjection> _log;

    public ScriptInjection(ILogger<ScriptInjection> log) => _log = log;

    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(InvokeAsync);
        next(app);
    };

    private static bool IsIndex(string? p)
        => p is not null && (p.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase)
                             || p.EndsWith("/web/", StringComparison.OrdinalIgnoreCase)
                             || p.EndsWith("/web", StringComparison.OrdinalIgnoreCase));

    private async Task InvokeAsync(HttpContext ctx, Func<Task> next)
    {
        if (!HttpMethods.IsGet(ctx.Request.Method) || !IsIndex(ctx.Request.Path.Value) || !CompatibilityGuard.Allowed(Feature.ClientScript))
        {
            await next().ConfigureAwait(false);
            return;
        }

        ctx.Request.Headers.Remove("Accept-Encoding");
        ctx.Request.Headers.Remove("Range");
        ctx.Request.Headers.Remove("If-Range");
        ctx.Request.Headers.Remove("If-None-Match");
        ctx.Request.Headers.Remove("If-Modified-Since");
        var original = ctx.Response.Body;
        using var buffer = new MemoryStream();
        ctx.Response.Body = buffer;
        try
        {
            await next().ConfigureAwait(false);
        }
        catch
        {
            ctx.Response.Body = original;
            throw;
        }

        ctx.Response.Body = original;
        buffer.Position = 0;
        bool html = ctx.Response.StatusCode == 200 && (ctx.Response.ContentType?.Contains("text/html", StringComparison.OrdinalIgnoreCase) ?? false);
        if (!html)
        {
            await buffer.CopyToAsync(original).ConfigureAwait(false);
            return;
        }

        string page = Encoding.UTF8.GetString(buffer.ToArray());
        try
        {
            int close = page.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
            if (close >= 0 && page.IndexOf(Marker, StringComparison.Ordinal) < 0)
            {
                page = page[..close] + "<script defer src=\"../" + Marker + "?v=" + Version + "\"></script>\n" + page[close..];   // i18n:skip
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning("Reco+: could not inject the script ({Msg}), original page served", ex.Message);
        }

        var bytes = Encoding.UTF8.GetBytes(page);
        ctx.Response.ContentType = "text/html;charset=utf-8";
        ctx.Response.ContentLength = bytes.Length;
        ctx.Response.Headers.Remove("ETag");
        ctx.Response.Headers.Remove("Last-Modified");
        ctx.Response.Headers.Remove("Accept-Ranges");
        // without an ETag or a date, a browser could keep the old page (hence the old script) after an update, until its
        // cache was cleared (issue #50): the rewritten page is checked again at each load
        ctx.Response.Headers["Cache-Control"] = "no-cache";
        await original.WriteAsync(bytes).ConfigureAwait(false);
    }
}
