using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Serialization;
using Jellyfin.Plugin.RecoPlus.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Serialization;
using RecoPlus.Engine;
using Xunit;
using Host = Jellyfin.Plugin.RecoPlus.Plugin;

namespace RecoPlus.Tests;

/// <summary>Tests that create the plugin itself: its current instance is common to the whole process.</summary>
[CollectionDefinition(nameof(OnePlugin), DisableParallelization = true)]
public class OnePlugin
{
}

/// <summary>What starting with an unreadable file, and saving from the settings page, do to the settings.</summary>
[Collection(nameof(OnePlugin))]
public sealed class SavedByThePageTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("recoplus-page-").FullName;

    /// <summary>Every folder of the server: the test's.</summary>
    public class Paths : DispatchProxy
    {
        internal string Dir { get; set; } = string.Empty;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.ReturnType == typeof(string) ? Dir : null;
    }

    private sealed class Xml : IXmlSerializer
    {
        public object? DeserializeFromStream(Type type, Stream stream) => new XmlSerializer(type).Deserialize(stream);

        public void SerializeToStream(object obj, Stream stream) => new XmlSerializer(obj.GetType()).Serialize(stream, obj);

        public void SerializeToFile(object obj, string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var s = File.Create(file);
            SerializeToStream(obj, s);
        }

        public object? DeserializeFromFile(Type type, string file)
        {
            using var s = File.OpenRead(file);
            return DeserializeFromStream(type, s);
        }

        public object? DeserializeFromBytes(Type type, byte[] buffer)
        {
            using var s = new MemoryStream(buffer);
            return DeserializeFromStream(type, s);
        }
    }

    private Host Start()
    {
        var paths = DispatchProxy.Create<IApplicationPaths, Paths>();
        Assert.IsAssignableFrom<Paths>(paths).Dir = _dir;
        return new Host(paths, new Xml());
    }

    public void Dispose()
    {
        typeof(Host).GetProperty(nameof(Host.Instance))!.SetValue(null, null);   // the other tests run without a plugin
        Directory.Delete(_dir, true);
    }

    [Fact]
    public void LostSettingsAreRememberedUntilTheAdministratorSavesSome()
    {
        var file = Start().ConfigurationFilePath;
        Assert.False(Start().Configuration.SettingsLost);
        Assert.DoesNotContain("SettingsLost", File.ReadAllText(file), StringComparison.Ordinal);

        var good = File.ReadAllText(file);
        File.WriteAllText(file, good[..(good.Length / 2)]);   // an interrupted write
        Assert.True(Start().Configuration.SettingsLost);
        var p = Start();   // the default settings are readable: the file no longer says anything by itself
        Assert.True(p.Configuration.SettingsLost);

        p.SaveConfiguration();   // the plugin's own writes do not count
        Assert.True(Start().Configuration.SettingsLost);
        p.Configuration.CalibrationMethod = CalibrationMethod.ChoiceModel;
        p.UpdateConfiguration(p.Configuration);   // a calibration setting, saved alone: the settings are posted as found
        Assert.True(Start().Configuration.SettingsLost);
        p.Configuration.SettingsLost = false;
        p.UpdateConfiguration(p.Configuration);   // « Save » of the whole form
        Assert.False(Start().Configuration.SettingsLost);

        // or the administrator puts the file back
        File.WriteAllText(file, good[..(good.Length / 2)]);
        Assert.True(Start().Configuration.SettingsLost);
        File.WriteAllText(file, good);
        Assert.False(Start().Configuration.SettingsLost);
    }

    [Fact]
    public void APageLeftOpenSinceBeforeTheUpdateKeepsTheSettingsItKnew()
    {
        var p = Start();
        // what the page of 1.7.1 loaded: common rules, and sections without theirs
        var page = ConfigXml.Read(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "config-1.7.1.xml"))
            .Replace("<ListsLongAgoWatched>false<", "<ListsLongAgoWatched>true<", StringComparison.Ordinal)
            .Replace("<ProposeMarked>false</ProposeMarked>", "<ProposeMarked>true</ProposeMarked>", StringComparison.Ordinal));
        page.Engine.Saga = false;
        // its « Save » reads the server's settings first (today's, with today's marker) and writes its own over them
        var posted = ConfigXml.Read(ConfigXml.Write(p.Configuration));
        Assert.Equal(3, posted.SectionRulesVersion);
        (posted.HomeSections, posted.ProposeMarked, posted.ListsLongAgoWatched, posted.ListsLongAgoYears, posted.Engine.Saga)
            = (page.HomeSections, page.ProposeMarked, page.ListsLongAgoWatched, page.ListsLongAgoYears, page.Engine.Saga);
        p.UpdateConfiguration(posted);
        Assert.All(p.Configuration.HomeSections, s => Assert.Equal((true, true, false), (s.LongAgoWatched, s.ProposeMarked, s.Saga)));

        // today's page: nothing is changed on its way
        var section = p.Configuration.HomeSections.First();
        section.LongAgoWatched = false;
        var before = ConfigXml.Write(p.Configuration);
        p.UpdateConfiguration(p.Configuration);
        Assert.Equal(before, ConfigXml.Write(p.Configuration));
    }
}
