using System;
using System.Linq;
using System.Text;
using Jellyfin.Plugin.RecoPlus.Data;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>A cache written within its budget: the newest entries kept, the oldest left out first.</summary>
public class CacheBudgetTests
{
    private sealed record Page(int Id, DateTime At, string Body);

    [Fact]
    public void ACacheOverItsBudgetKeepsItsNewestEntries()
    {
        var t0 = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var pages = Enumerable.Range(0, 1000).Select(i => new Page(i, t0.AddMinutes(i), new string('x', 1000))).ToList();
        // within its budget: everything, and the JSON written is that of every page
        var (all, json) = JsonFile.Newest(pages, p => p.At, 10_000_000);
        Assert.Equal(1000, all.Count);
        Assert.Equal(1000, json.Split("\"Id\"").Length - 1);
        // over it: under the budget, the newest only, and not much fewer than fit
        var (kept, small) = JsonFile.Newest(pages, p => p.At, 200_000);
        Assert.True(Encoding.UTF8.GetByteCount(small) <= 200_000);
        Assert.Equal(Enumerable.Range(1000 - kept.Count, kept.Count).Reverse(), kept.Select(p => p.Id));
        Assert.InRange(kept.Count, 150, 200);
    }
}
