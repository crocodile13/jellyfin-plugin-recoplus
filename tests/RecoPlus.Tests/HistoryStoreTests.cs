using System;
using System.Collections.Generic;
using Jellyfin.Plugin.RecoPlus.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>First plays recorded by Reco+: personal data, forgotten with the account or on request.</summary>
public class HistoryStoreTests
{
    [Fact]
    public void FirstPlaysAreForgottenForDeletedOrErasedAccounts()
    {
        using var store = new HistoryStore(NullLogger<HistoryStore>.Instance);
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), title = Guid.NewGuid();
        foreach (var u in new[] { a, b, c })
        {
            store.Record(u, title, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }

        // a deleted account (not among the existing ones): forgotten
        Assert.Equal(1, store.Retain(new HashSet<string> { a.ToString("N"), b.ToString("N") }));
        Assert.Equal(0, store.First(c, title));
        Assert.NotEqual(0, store.First(a, title));
        // erasure asked for one account, then for all
        Assert.Equal(1, store.ForgetUsers(new[] { a.ToString("N") }));
        Assert.Equal(0, store.First(a, title));
        Assert.NotEqual(0, store.First(b, title));
        Assert.Equal(1, store.ForgetAll());
        Assert.Equal(0, store.First(b, title));
    }
}
