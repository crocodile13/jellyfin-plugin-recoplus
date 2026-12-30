using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;
using Jellyfin.Plugin.RecoPlus.Configuration;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>A settings file Jellyfin cannot read is repaired or set aside before Jellyfin replaces it by the default settings.</summary>
public sealed class StoredSettingsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("recoplus-settings-").FullName;

    private string File1 => Path.Join(_dir, "Jellyfin.Plugin.RecoPlus.xml");

    public void Dispose() => Directory.Delete(_dir, true);

    // as Jellyfin's serializer: an XmlTextReader, which refuses the characters XML forbids
    private static PluginConfiguration Read(string path)
    {
        using var s = File.OpenRead(path);
        using var r = new XmlTextReader(s) { WhitespaceHandling = WhitespaceHandling.Significant, Normalization = true, XmlResolver = null };
        return (PluginConfiguration)new XmlSerializer(typeof(PluginConfiguration)).Deserialize(r)!;
    }

    private static string Written(Action<PluginConfiguration> change)
    {
        var c = new PluginConfiguration { SeerrUrl = "http://seerr:5055", RowSize = 14 };
        c.AddNewPresets(fresh: true);
        change(c);
        // as Jellyfin's serializer: an XmlTextWriter, which writes a forbidden character as a reference without a word
        using var s = new MemoryStream();
        using var w = new XmlTextWriter(s, new System.Text.UTF8Encoding(false)) { Formatting = Formatting.Indented };
        new XmlSerializer(typeof(PluginConfiguration)).Serialize(w, c);
        w.Flush();
        return System.Text.Encoding.UTF8.GetString(s.ToArray());
    }

    private StoredSettings.State Check() => StoredSettings.Check(File1, p => Read(p));

    [Fact]
    public void AForbiddenCharacterInATitleNoLongerCostsEverySetting()
    {
        File.WriteAllText(File1, Written(c => c.HomeSections[0].Title = "My\u000B row \U0001F600\u0001 &amp; \u00e9"));
        Assert.ThrowsAny<InvalidOperationException>(() => Read(File1));   // what Jellyfin meets: default settings, saved over the file
        Assert.Equal(StoredSettings.State.Cleaned, Check());
        var c = Read(File1);
        Assert.Equal(("http://seerr:5055", 14), (c.SeerrUrl, c.RowSize));
        Assert.Equal("My row \U0001F600 &amp; \u00e9", c.HomeSections[0].Title);
        Assert.Equal(StoredSettings.State.Fine, Check());
        Assert.Single(Directory.GetFiles(_dir));                          // nothing left beside it
    }

    [Fact]
    public void AFileThatCannotBeReadIsSetAsideWhole()
    {
        Assert.Equal(StoredSettings.State.Fine, Check());                 // no file yet: a new installation
        var broken = Written(_ => { }).Replace("<RowSize>14</RowSize>", "<RowSize>fourteen</RowSize>", StringComparison.Ordinal);
        File.WriteAllText(File1, broken);
        Assert.Equal(StoredSettings.State.SetAside, Check());
        Assert.False(File.Exists(File1));                                 // Jellyfin then writes the default settings there
        Assert.Equal(broken, File.ReadAllText(File1 + ".unreadable"));
    }

    [Fact]
    public void ARealFileIsLeftAsItIs()
    {
        foreach (var name in new[] { "config-1.4.0.xml", "config-1.7.1.xml" })
        {
            var text = File.ReadAllText(Path.Join(AppContext.BaseDirectory, name));
            File.WriteAllText(File1, text);
            Assert.Equal(StoredSettings.State.Fine, Check());
            Assert.Equal(text, File.ReadAllText(File1));
            Assert.Equal(text, StoredSettings.Clean(text));
        }

        Assert.Equal("a&#x9;b&#10;c&#128512;", StoredSettings.Clean("a&#x9;b&#10;c&#128512;&#xB;&#1;&#xFFFF;\uFFFF"));
    }

    [Fact]
    public void NumbersThatAreNoneGoBackToTheirDefault()
    {
        var c = new PluginConfiguration();
        var d = new EngineSettings();
        (c.Engine.WQuality, c.Engine.HalfLifeDays, c.Engine.Neural) = (double.NaN, 123, new[] { 1, double.PositiveInfinity });
        c.HomeSections = new List<HomeSection> { HomeSection.Preset(HomeRows.PourToi), HomeSection.Preset(HomeRows.Tendances) };
        c.HomeSections[1].TasteShare = double.NegativeInfinity;
        var back = ConfigXml.Read(ConfigXml.Write(c));
        Assert.True(double.IsNaN(back.Engine.WQuality));   // Jellyfin stores and reads them without a word
        Assert.True(StoredSettings.RepairNumbers(back));
        Assert.False(StoredSettings.RepairNumbers(back), "nothing left to repair");
        Assert.Equal((d.WQuality, 123, null, new HomeSection().TasteShare), (back.Engine.WQuality, back.Engine.HalfLifeDays, back.Engine.Neural, back.HomeSections[1].TasteShare));
        Assert.True(System.Text.Json.JsonSerializer.Serialize(back).Length > 1000);   // throws on such a number
    }
}
