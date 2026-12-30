using System;
using System.Collections.Generic;
using System.Linq;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>« Because you liked … » and « More like this »: the shared genres weigh, a common actor or director is not enough.</summary>
public class GenreAgreementTests
{
    private const double Now = 1_800_000_000;

    private static Title Movie(string id, string director, params string[] genres) => Tagged(id, director, Array.Empty<string>(), genres);

    private static Title Tagged(string id, string director, string[] tags, params string[] genres) => new()
    {
        Id = id, Name = id, Kind = TitleKind.Movie, Genres = genres, Tags = tags, Added = Now - (300 * Core.Day),
        People = new Dictionary<string, IReadOnlyList<string>> { ["Director"] = new[] { director }, ["Actor"] = new[] { "star of " + director } },
    };

    [Fact]
    public void ARareGenreInCommonCountsMoreAndTheGroupedGenresOfTheSeriesCountOneByOne()
    {
        var titles = Enumerable.Range(0, 40).Select(i => Movie("d" + i, "x" + i, i < 36 ? "Drama" : "Western", "Crime")).ToList();
        var g = new GenreAgreement(titles);
        Assert.Equal(1, g.Of(Movie("a", "x", "Drama", "Crime"), Movie("b", "y", "crime", "Drama")), 9);
        Assert.Equal(0, g.Of(Movie("a", "x", "Drama"), Movie("b", "y", "Western")));
        double drama = g.Of(Movie("a", "x", "Drama", "War"), Movie("b", "y", "Drama", "Music"));
        double western = g.Of(Movie("a", "x", "Western", "War"), Movie("b", "y", "Western", "Music"));
        Assert.True(western > drama && drama > 0, $"{western} {drama}");
        Assert.True(g.Of(Movie("a", "x", "Action"), Movie("b", "y", "Action & Adventure")) > 0);
        // the grouped genres stay in English on a server in another language, those of the movies do not
        Assert.True(g.Of(Movie("a", "x", "Aventure"), Movie("b", "y", "Action & Adventure")) > 0);
        Assert.True(g.Of(Movie("a", "x", "Guerre"), Movie("b", "y", "War & Politics")) > 0);
        Assert.True(g.Of(Movie("a", "x", "Science Fiction"), Movie("b", "y", "Sci-Fi & Fantasy")) > 0);
        Assert.Equal(GenreAgreement.Unknown, g.Of(Movie("a", "x"), Movie("b", "y", "Drama")));   // no genre known: neither for nor against
    }

    [Fact]
    public void TheWeightKeepsPartOfTheLikenessAndGrowsWithTheAgreement()
    {
        Assert.Equal(0.4 * GenreAgreement.Least, GenreAgreement.Weigh(0.4, 0), 12);
        Assert.Equal(0.4, GenreAgreement.Weigh(0.4, 1), 12);
        Assert.True(GenreAgreement.Weigh(0.4, 0.2) < GenreAgreement.Weigh(0.4, 0.6));
    }

    /// <summary>Eight films by the liked film's director: six thrillers like it, two family adventures; other films around.</summary>
    private static (Context Ctx, Dictionary<string, SparseVector> Vec, List<string> Cands) Filmography(string? saga = null)
    {
        var titles = Enumerable.Range(0, 6).Select(i => Movie("thriller" + i, "Same", "Crime", "Thriller"))
            .Concat(Enumerable.Range(0, 2).Select(i => Movie("family" + i, "Same", "Family", "Adventure")))
            .Concat(Enumerable.Range(0, 60).Select(i => Movie($"other{i:00}", "o" + i, i % 2 == 0 ? "Comedy" : "Family", i % 3 == 0 ? "Drama" : "Adventure")))
            .Append(Movie("liked", "Same", "Crime", "Thriller")).ToDictionary(t => t.Id, StringComparer.Ordinal);
        if (saga is not null)
        {
            // the sequel: same people, same genres and the same tags as the liked film
            var tags = Enumerable.Range(0, 60).Select(i => "tag" + i).ToArray();
            titles["liked"] = Tagged("liked", "Same", tags, "Crime", "Thriller");
            titles[saga] = Tagged(saga, "Same", tags, "Crime", "Thriller");
        }

        var h = new Dictionary<string, Interaction> { ["liked"] = new() { Title = "liked", Played = true, Completion = 1, Start = Now - (3 * Core.Day), Last = Now - (2 * Core.Day) } };
        var users = new Dictionary<string, Dictionary<string, Interaction>> { ["u"] = h };
        var ds = new Dataset { Titles = titles, Users = users, Now = Now };
        if (saga is not null)
        {
            ds.Collections["saga"] = new List<string> { "liked", saga };
        }

        ds.LinkCollections();
        var s = new EngineSettings();
        return (new Context(ds, Now, users, s), Core.BuildVectors(titles, s), titles.Keys.Where(k => k != "liked").OrderBy(k => k, StringComparer.Ordinal).ToList());
    }

    private static List<string> Because(Context ctx, Dictionary<string, SparseVector> vec, List<string> cands)
    {
        var sc = Recommender.Score(ctx, vec, "u", cands, ctx.P);
        var ordered = cands.OrderByDescending(c => sc[c]).ThenBy(c => c, StringComparer.Ordinal).ToList();
        var o = new RowOptions { Size = 10, Sections = new List<SectionSpec> { new() { Id = "ParceQue1", Anchored = true, MinTitles = 4 } } };
        var r = HomeRows.Allocate(ctx, vec, "u", new List<string>(), ordered, sc, o);
        Assert.Equal("liked", r.AnchorIds.GetValueOrDefault("ParceQue1"));
        return r.Rows["ParceQue1"];
    }

    [Fact]
    public void ADirectorInCommonWithoutAGenreInCommonIsNotEnoughForBecauseYouLiked()
    {
        var (ctx, vec, cands) = Filmography();
        // the content alone would take them: same director, same actor
        Assert.True(vec["liked"].Dot(vec["family0"]) > HomeRows.MinSimilarity);
        var row = Because(ctx, vec, cands);
        Assert.Equal(6, row.Count(x => x.StartsWith("thriller", StringComparison.Ordinal)));
        Assert.DoesNotContain(row, x => x.StartsWith("family", StringComparison.Ordinal));

        // nor to explain a title of another row
        var why = Reasons.For(ctx, vec, "u", new Dictionary<string, List<string>> { ["PourToi"] = new() { "thriller0", "family0" } }, new Dictionary<string, string>(), new Pins.Selection(new(), new()), _ => null);
        Assert.Contains("liked", why["thriller0"], StringComparison.Ordinal);
        Assert.False(why.ContainsKey("family0"));
    }

    [Fact]
    public void ASequelVeryCloseToTheLikedTitleDoesNotEmptyItsRow()
    {
        var (ctx, vec, cands) = Filmography("thriller0");
        double sequel = vec["liked"].Dot(vec["thriller0"]), rest = vec["liked"].Dot(vec["thriller1"]);
        Assert.True(rest < HomeRows.RelativeSimilarity * sequel, $"{rest} {sequel}");   // the bar set by the sequel would reject the others
        Assert.True(Because(ctx, vec, cands).Count >= 5);
    }
}
