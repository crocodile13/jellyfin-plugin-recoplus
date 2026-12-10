using System.Collections.Generic;
using System.IO;
using Jellyfin.Plugin.RecoPlus.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>Erasing an account's data: reported done only once it is on disk.</summary>
public class AccountDataTests
{
    [Fact]
    public void AnErasureTheDiskRefusesIsNotReportedAsWritten()
    {
        var dir = Directory.CreateTempSubdirectory("recoplus-erase-").FullName;
        try
        {
            var blocked = Path.Join(dir, "data");
            using var impressions = new ImpressionStore(() => Path.Join(blocked, "affichages.json"), NullLogger<ImpressionStore>.Instance);
            using var activity = new ActivityStore(() => null, NullLogger<ActivityStore>.Instance);
            using var ledger = new RecoLedger(() => null, NullLogger<RecoLedger>.Instance);
            using var history = new HistoryStore(NullLogger<HistoryStore>.Instance);
            var data = new AccountData(activity, impressions, ledger, history, new UserPrefsStore(() => null, NullLogger<UserPrefsStore>.Instance));
            Assert.Equal(AccountData.Kinds, data.ErasableKinds);   // the page offers what the server erases, one store each
            const double Now = 1_800_000_000;
            impressions.Record("u", new[] { "0123456789abcdef0123456789abcdef" }, null, Now);
            var kinds = new HashSet<string> { "impressions" };

            // a file takes the data folder's place: erased in memory, but not on disk, and said so
            File.WriteAllText(blocked, "not a folder");
            Assert.Equal((1, false), data.Erase(kinds, new[] { "u" }));
            Assert.Empty(impressions.For("u", Now));

            // the folder writable again: the next erasure (nothing left) writes what was pending
            File.Delete(blocked);
            Assert.Equal((0, true), data.Erase(kinds, new[] { "u" }));
            Assert.DoesNotContain("0123456789abcdef", File.ReadAllText(Path.Join(blocked, "affichages.json")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
