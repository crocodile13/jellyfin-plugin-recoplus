using System.IO;
using System.Xml.Serialization;
using Jellyfin.Plugin.RecoPlus.Configuration;

namespace RecoPlus.Tests;

/// <summary>The configuration as Jellyfin stores it (XML): read and written again as by the server.</summary>
internal static class ConfigXml
{
    /// <summary>Configuration read back from a stored XML.</summary>
    public static PluginConfiguration Read(string xml)
    {
        using var r = new StringReader(xml);
        return (PluginConfiguration)new XmlSerializer(typeof(PluginConfiguration)).Deserialize(r)!;
    }

    /// <summary>XML written for a configuration.</summary>
    public static string Write(PluginConfiguration c)
    {
        using var w = new StringWriter();
        new XmlSerializer(typeof(PluginConfiguration)).Serialize(w, c);
        return w.ToString();
    }
}
