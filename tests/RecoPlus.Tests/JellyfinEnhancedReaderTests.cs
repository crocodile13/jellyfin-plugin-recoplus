using System;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.RecoPlus.Data;
using RecoPlus.Engine;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace RecoPlus.Tests;

public class JellyfinEnhancedReaderTests
{
    private static readonly Guid Alice = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Bob = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private static string Dir()
    {
        var d = Path.Join(Path.GetTempPath(), "recoplus-je-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void ReadsGlobalHidesOfMoviesAndSeriesAndRatings()
    {
        var d = Dir();
        try
        {
            Directory.CreateDirectory(Path.Join(d, Alice.ToString("N")));
            // written by Newtonsoft (PascalCase), TMDb identifier as text or as a number depending on the versions
            File.WriteAllText(Path.Join(d, Alice.ToString("N"), "hidden-content.json"), @"{
              ""Items"": {
                ""a"": { ""ItemId"": ""11111111-1111-1111-1111-111111111111"", ""Type"": ""Movie"", ""TmdbId"": ""603"", ""HideScope"": ""global"" },
                ""b"": { ""ItemId"": """", ""Type"": ""Series"", ""TmdbId"": 1399 },
                ""c"": { ""ItemId"": ""22222222-2222-2222-2222-222222222222"", ""Type"": ""Episode"", ""TmdbId"": ""5"", ""HideScope"": ""global"" },
                ""d"": { ""ItemId"": ""33333333-3333-3333-3333-333333333333"", ""Type"": ""Series"", ""HideScope"": ""continuewatching"" }
              },
              ""Settings"": { ""Enabled"": true }
            }");
            File.WriteAllText(Path.Join(d, "reviews.json"), @"{ ""Reviews"": {
              ""x"": { ""UserId"": """ + Alice.ToString("N") + @""", ""TmdbId"": ""27205"", ""MediaType"": ""movie"", ""Rating"": 4.5 },
              ""y"": { ""UserId"": """ + Alice.ToString("N") + @""", ""TmdbId"": 1396, ""MediaType"": ""tv"", ""Rating"": 1 },
              ""z"": { ""UserId"": """ + Alice.ToString("N") + @""", ""TmdbId"": ""1"", ""MediaType"": ""movie"" },
              ""w"": { ""UserId"": ""cccccccccccccccccccccccccccccccc"", ""TmdbId"": ""2"", ""MediaType"": ""movie"", ""Rating"": 5 }
            } }");

            var r = new JellyfinEnhancedReader(d, NullLogger<JellyfinEnhancedReader>.Instance);
            var all = r.ReadAll(new[] { Alice, Bob });
            var a = all[Alice.ToString("N")];
            Assert.Equal(new[] { "11111111111111111111111111111111" }, a.HiddenItems.ToArray());
            Assert.Equal(new[] { "movie:603", "tv:1399" }, a.HiddenTmdb.OrderBy(x => x, StringComparer.Ordinal).ToArray());
            Assert.Equal(4.5, a.Ratings["movie:27205"]);
            Assert.Equal(1.0, a.Ratings["tv:1396"]);
            Assert.False(a.Ratings.ContainsKey("movie:1"), "review without a rating ignored");
            Assert.Empty(all[Bob.ToString("N")].HiddenItems);
            Assert.Contains("2 titres masqués", Texts.Render(r.State, "fr"), StringComparison.Ordinal);
            Assert.Contains("2 hidden titles", Texts.Render(r.State, "en"), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(d, true);
        }
    }

    [Fact]
    public void BrokenOrMissingFilesNeverThrow()
    {
        var d = Dir();
        try
        {
            Directory.CreateDirectory(Path.Join(d, Alice.ToString("N")));
            File.WriteAllText(Path.Join(d, Alice.ToString("N"), "hidden-content.json"), "{ \"Items\": [ oups");
            var r = new JellyfinEnhancedReader(d, NullLogger<JellyfinEnhancedReader>.Instance);
            var all = r.ReadAll(new[] { Alice });
            Assert.Empty(all[Alice.ToString("N")].HiddenItems);
            Assert.Contains("illisible", Texts.Render(r.State, "fr"), StringComparison.Ordinal);

            var none = new JellyfinEnhancedReader(Path.Join(d, "absent"), NullLogger<JellyfinEnhancedReader>.Instance);
            Assert.Empty(none.ReadAll(new[] { Alice }));
            Assert.Contains("absent", Texts.Render(none.State, "fr"), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(d, true);
        }
    }
}
