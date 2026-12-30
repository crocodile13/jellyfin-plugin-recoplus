using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.RecoPlus.Data;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>The home activity's export names nobody and copies nothing typed by hand.</summary>
public class ActivityExportTests
{
    [Fact]
    public void NoAccountNorTypedTextIsInTheExport()
    {
        var a = new HomeSection { Id = "s1", Title = "Alice's row", TitleMovies = "Movies for Alice", TitleSeries = "Series for Alice", Tags = new() { "alice-list" }, Libraries = new() { "Alice's films" }, Genres = new() { "Drama" } };
        var b = new HomeSection { Id = "s2", ExcludeTags = new() { "Alice-List" } };
        var json = Encoding.UTF8.GetString(ActivityExport.Write(
            new Dictionary<string, List<HomeActivity.Event>> { ["0123456789abcdef0123456789abcdef"] = new() { new() { Kind = "shown", Row = "s1", Item = "t1", Fp = "f1", T = 5 } }, [HomeActivity.Anonymous] = new() },
            new Dictionary<string, (string, string, double)> { ["f1"] = ("s1", JsonSerializer.Serialize(a), 1), ["f2"] = ("s2", JsonSerializer.Serialize(b), 2), ["f3"] = ("s3", "{\"alice\":", 3) },
            10));
        Assert.DoesNotContain("alice", json, System.StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0123456789abcdef", json, System.StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(json);
        var settings = doc.RootElement.GetProperty("settings");
        Assert.Equal("Drama", settings.GetProperty("f1").GetProperty("settings").GetProperty("Genres")[0].GetString());
        // the same tag has the same number in both settings
        Assert.Equal(settings.GetProperty("f1").GetProperty("settings").GetProperty("Tags")[0].GetString(), settings.GetProperty("f2").GetProperty("settings").GetProperty("ExcludeTags")[0].GetString());
        Assert.Equal("t1", doc.RootElement.GetProperty("accounts").GetProperty("u01")[0].GetProperty("Item").GetString());
        Assert.True(doc.RootElement.GetProperty("accounts").TryGetProperty("totals", out _));
    }
}
