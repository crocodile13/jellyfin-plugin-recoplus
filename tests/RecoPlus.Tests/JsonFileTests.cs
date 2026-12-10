using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Jellyfin.Plugin.RecoPlus.Data;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>The plugin's own files: a file that cannot be read is set aside, never destroyed by the next write.</summary>
public class JsonFileTests
{
    [Fact]
    public void AFileTooLargeOrUnreadableIsSetAsideNotOverwritten()
    {
        var dir = Directory.CreateTempSubdirectory("recoplus-json-").FullName;
        try
        {
            var path = Path.Join(dir, "store.json");
            Assert.Null(JsonFile.Read<Dictionary<string, int>>(path, 100));            // missing: the default
            JsonFile.Write(path, new Dictionary<string, int> { ["a"] = 1 });
            Assert.Equal(1, JsonFile.Read<Dictionary<string, int>>(path, 100)!["a"]);

            // over its size bound: set aside, the error goes up, the store starts from scratch and writes anew
            File.WriteAllText(path, "{\"big\":" + new string('1', 200) + "}");
            Assert.Throws<IOException>(() => JsonFile.Read<Dictionary<string, int>>(path, 100));
            Assert.False(File.Exists(path));
            Assert.Contains("big", File.ReadAllText(path + ".unreadable"));
            JsonFile.Write(path, new Dictionary<string, int>());
            Assert.Contains("big", File.ReadAllText(path + ".unreadable"));           // kept: the new write did not destroy it

            // malformed: the same
            File.WriteAllText(path, "{ not json");
            Assert.ThrowsAny<JsonException>(() => JsonFile.Read<Dictionary<string, int>>(path, 100));
            Assert.Equal("{ not json", File.ReadAllText(path + ".unreadable"));

            // the place to set it aside is taken (here by a folder): the error says so, never « set aside »
            File.Delete(path + ".unreadable");
            Directory.CreateDirectory(path + ".unreadable");
            File.WriteAllText(path, "{ not json");
            var e = Assert.ThrowsAny<JsonException>(() => JsonFile.Read<Dictionary<string, int>>(path, 100));
            Assert.Contains("could not be set aside", e.Message);
            Assert.True(File.Exists(path));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
