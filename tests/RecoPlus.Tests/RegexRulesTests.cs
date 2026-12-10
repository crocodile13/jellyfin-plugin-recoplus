using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// The rule « regular expressions with bounded quantifiers and a timeout » (CLAUDE.md, the outside is hostile), checked:
/// every regular expression is generated at build time, and each one has only bounded quantifiers or a timeout.
/// </summary>
public class RegexRulesTests
{
    [Fact]
    public void NoRegularExpressionIsBuiltAtRunTime()
    {
        var src = Path.Join(TextsTests.Root(), "src");
        var built = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => System.Text.RegularExpressions.Regex.IsMatch(x.line, @"new Regex\(|Regex\.(?:IsMatch|Match|Matches|Replace|Split)\(", RegexOptions.None, TimeSpan.FromSeconds(1)))
            .Select(x => $"{Path.GetRelativePath(src, x.f)}:{x.i + 1}")
            .ToList();
        Assert.Empty(built);
    }

    [Fact]
    public void EveryGeneratedRegularExpressionIsBoundedOrHasATimeout()
    {
        var assemblies = new[] { typeof(RecoPlus.Engine.HomeActivity).Assembly, typeof(Jellyfin.Plugin.RecoPlus.Data.LogTail).Assembly };
        var found = assemblies.SelectMany(a => a.GetTypes())
            .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttribute<GeneratedRegexAttribute>() is not null)
            .Select(m => (Name: $"{m.DeclaringType!.Name}.{m.Name}", Regex: (Regex)m.Invoke(null, null)!))
            .ToList();
        Assert.True(found.Count >= 5, $"{found.Count} generated regular expressions found");
        // an unbounded quantifier: *, + or {n,} not escaped (outside a character class, roughly; a false alarm asks for a timeout)
        var unbounded = new Regex(@"(?<!\\)(?:[*+]|\{\d+,\})", RegexOptions.None, TimeSpan.FromSeconds(1));
        var bad = found.Where(x => x.Regex.MatchTimeout == Regex.InfiniteMatchTimeout && unbounded.IsMatch(x.Regex.ToString()))
            .Select(x => x.Name).ToList();
        Assert.Empty(bad);
    }
}
