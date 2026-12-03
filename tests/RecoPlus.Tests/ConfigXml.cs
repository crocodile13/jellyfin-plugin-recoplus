using System.IO;
using System.Xml.Serialization;
using Jellyfin.Plugin.RecoPlus.Configuration;

namespace RecoPlus.Tests;

/// <summary>La configuration telle que Jellyfin l'enregistre (XML) : lue et réécrite comme par le serveur.</summary>
internal static class ConfigXml
{
    /// <summary>Configuration relue d'un XML enregistré.</summary>
    public static PluginConfiguration Read(string xml)
    {
        using var r = new StringReader(xml);
        return (PluginConfiguration)new XmlSerializer(typeof(PluginConfiguration)).Deserialize(r)!;
    }

    /// <summary>XML écrit pour une configuration.</summary>
    public static string Write(PluginConfiguration c)
    {
        using var w = new StringWriter();
        new XmlSerializer(typeof(PluginConfiguration)).Serialize(w, c);
        return w.ToString();
    }
}
