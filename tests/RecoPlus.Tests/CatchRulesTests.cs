using System;
using System.IO;
using System.Linq;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// The rule « errors filtered (catch … when), never swallowed wholesale » (code charter), checked: a catch of every
/// exception either filters (when) or throws again; a boundary that must contain any fault of the plugin says so with
/// <c>Faults.Contained</c>.
/// </summary>
public class CatchRulesTests
{
    [Fact]
    public void NoCatchSwallowsEveryExceptionUnfiltered()
    {
        var src = Path.Join(TextsTests.Root(), "src");
        var sep = Path.DirectorySeparatorChar;
        var bad = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}obj{sep}", StringComparison.Ordinal) && !f.Contains($"{sep}bin{sep}", StringComparison.Ordinal))
            .SelectMany(f =>
            {
                var lines = File.ReadAllLines(f);
                return lines.Select((line, i) => (line, i)).Where(x => IsCatchAll(x.line) && !x.line.Contains(" when (", StringComparison.Ordinal) && !Rethrows(lines, x.i))
                    .Select(x => $"{Path.GetRelativePath(src, f)}:{x.i + 1}");
            })
            .ToList();
        Assert.True(bad.Count == 0, "catch of every exception without a filter nor a rethrow:\n" + string.Join("\n", bad));
    }

    // « catch », « catch (Exception) », « catch (Exception ex) »: every exception
    private static bool IsCatchAll(string line)
    {
        var t = line.Trim();
        return t == "catch" || t.StartsWith("catch (Exception)", StringComparison.Ordinal) || t.StartsWith("catch (Exception ", StringComparison.Ordinal);
    }

    // the catch block (from its brace to the brace closing it, same indentation) throws again
    private static bool Rethrows(string[] lines, int at)
    {
        var indent = lines[at].Length - lines[at].TrimStart().Length;
        for (int i = at + 2; i < lines.Length; i++)
        {
            var l = lines[i];
            if (l.Trim() == "}" && l.Length - l.TrimStart().Length == indent)
            {
                return false;
            }

            if (l.TrimStart().StartsWith("throw", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
