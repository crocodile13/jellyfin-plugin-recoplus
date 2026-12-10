using System;
using System.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Api;

/// <summary>What every controller of the plugin shares: the calling account and the language of the answer.</summary>
public abstract class RecoControllerBase : ControllerBase
{
    protected Guid? CurrentUser => Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var g) ? g : null;

    private string? _lang;

    /// <summary>
    /// Language of the answer's texts (« fr », « en »): the plugin's setting, otherwise the one the client gives (parameter
    /// <c>lang</c>: language of the Jellyfin interface), otherwise its browser's preferred one (Accept-Language), otherwise
    /// the server's.
    /// </summary>
    protected string Lang => _lang ??= I18n.Lang(ClientLanguage(Request));

    internal static string? ClientLanguage(HttpRequest req)
    {
        if (req.Query.TryGetValue("lang", out var q) && !string.IsNullOrWhiteSpace(q.ToString()))
        {
            return q.ToString().Length <= 35 ? q.ToString() : null;
        }

        var accept = req.GetTypedHeaders().AcceptLanguage;
        return accept?.Where(a => (a.Quality ?? 1) > 0 && a.Value.HasValue && a.Value.Value != "*")
            .OrderByDescending(a => a.Quality ?? 1).Select(a => a.Value.Value).FirstOrDefault();
    }

    /// <summary>Text (packed or not) rendered in the answer's language.</summary>
    protected string L(string? text) => Texts.Render(text, Lang);

    /// <summary>Error or status message (packed or not), rendered in the answer's language.</summary>
    protected object Msg(string text) => new { message = L(text) };
}
