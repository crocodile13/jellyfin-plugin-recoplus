using System;
using MediaBrowser.Model.Configuration;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus;

/// <summary>Language of the plugin's interface.</summary>
public enum UiLanguage
{
    /// <summary>Jellyfin's: the reader's interface language, otherwise the server's.</summary>
    System,

    /// <summary>French.</summary>
    French,

    /// <summary>Anglais.</summary>
    English,

    /// <summary>German (added at the end: the stored values of the others do not change).</summary>
    German,

    /// <summary>Espagnol.</summary>
    Spanish
}

/// <summary>Choice of the texts' language (see <see cref="Texts"/>): the plugin's setting, otherwise Jellyfin's language.</summary>
public static class I18n
{
    /// <summary>Jellyfin server configuration, read on demand (null before startup and in tests).</summary>
    public static Func<ServerConfiguration?>? ServerConfig { get; set; }

    private static ServerConfiguration? Server()
    {
        try
        {
            return ServerConfig?.Invoke();
        }
        catch (InvalidOperationException)
        {
            return null;   // server configuration not ready yet
        }
    }

    /// <summary>
    /// « fr », « en », « de » or « es »: the language imposed by the plugin's setting, otherwise the requesting client's
    /// (Jellyfin interface language, browser), otherwise the server's interface language; English for any other.
    /// </summary>
    public static string Lang(string? client = null)
        => (Plugin.Instance?.Configuration.Language ?? UiLanguage.System) switch
        {
            UiLanguage.French => "fr",
            UiLanguage.English => "en",
            UiLanguage.German => "de",
            UiLanguage.Spanish => "es",
            _ => Texts.Normalize(!string.IsNullOrWhiteSpace(client) ? client : Server()?.UICulture),
        };

    /// <summary>Preferred language (e.g. « fr ») and country (e.g. « FR ») of the server's metadata; null if unknown.</summary>
    public static (string? Language, string? Country) Metadata()
    {
        var c = Server();
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        return (Clean(c?.PreferredMetadataLanguage), Clean(c?.MetadataCountryCode));
    }

    /// <summary>Text (packed or not) in the language of <paramref name="lang"/>.</summary>
    public static string R(string? packed, string lang) => Texts.Render(packed, lang);
}
