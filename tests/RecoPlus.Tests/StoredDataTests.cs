using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Jellyfin.Plugin.RecoPlus.Data;
using Microsoft.Extensions.Logging.Abstractions;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>What Reco+ keeps on disk: never lost to a file the system refuses, never kept longer than its account.</summary>
public sealed class StoredDataTests : IDisposable
{
    private const double Now = 1_800_000_000;
    private const string Title = "0123456789abcdef0123456789abcdef";
    private readonly string _dir = Directory.CreateTempSubdirectory("recoplus-stored-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private string At(string name) => Path.Join(_dir, name);

    private static string Account() => Guid.NewGuid().ToString("N");

    // a file the system refuses to read (a backup restored under another user); false: this user reads everything (root), or Windows
    private static bool Refuse(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return false;
        }

        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            File.ReadAllText(path);
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    [Fact]
    public void AFileTheSystemRefusesIsSetAsideNeverReplaced()
    {
        var path = At("secrets.json");
        SecretStore Store() => new(NullLogger<SecretStore>.Instance, () => path);
        Store().Set(SecretStore.SeerrApiKey, "seerr-key", "http://seerr:5055");
        if (OperatingSystem.IsWindows() || !Refuse(path))
        {
            return;
        }

        Store().Set(SecretStore.WebhookUrl, "https://ntfy.example/topic");
        Assert.DoesNotContain("seerr-key", File.ReadAllText(path));
        File.SetUnixFileMode(path + ".unreadable", UnixFileMode.UserRead);
        Assert.Contains("seerr-key", File.ReadAllText(path + ".unreadable"));
    }

    [Fact]
    public void AFileThatCannotEvenBeMovedBlocksTheWriteUntilItCan()
    {
        var path = At("store.json");
        File.WriteAllText(path, "{ not json");
        Directory.CreateDirectory(path + ".unreadable");   // its place is taken
        Assert.ThrowsAny<JsonException>(() => JsonFile.Read<Dictionary<string, int>>(path, 100));
        Assert.Throws<IOException>(() => JsonFile.Write(path, new Dictionary<string, int> { ["a"] = 1 }));
        Assert.Equal("{ not json", File.ReadAllText(path));
        Directory.Delete(path + ".unreadable");
        JsonFile.Write(path, new Dictionary<string, int> { ["a"] = 1 });
        Assert.Equal("{ not json", File.ReadAllText(path + ".unreadable"));
        Assert.Equal(1, JsonFile.Read<Dictionary<string, int>>(path, 100)!["a"]);
    }

    [Fact]
    public void AFullFileForgetsItsOldestEntriesAndIsReadBack()
    {
        var path = At("affichages.json");
        string first = Account(), second = Account();
        string Id(int i) => i.ToString("x32", System.Globalization.CultureInfo.InvariantCulture);
        using (var store = new ImpressionStore(() => path, NullLogger<ImpressionStore>.Instance) { Budget = 20_000 })
        {
            for (int i = 0; i < 400; i++)
            {
                store.Record(i % 2 == 0 ? first : second, new[] { Id(i) }, null, Now + i);
            }

            Assert.True(store.Flush());
        }

        Assert.InRange(new FileInfo(path).Length, 10_000, 20_000);
        using var again = new ImpressionStore(() => path, NullLogger<ImpressionStore>.Instance);
        var left = again.For(first, Now + 400).Keys.Concat(again.For(second, Now + 400).Keys).ToHashSet();
        Assert.Contains(Id(399), left);
        Assert.DoesNotContain(Id(0), left);
        // the most recent ones, whoever they belong to
        Assert.Equal(Enumerable.Range(400 - left.Count, left.Count).Select(Id).ToHashSet(), left);
    }

    [Fact]
    public void AHandEditedActivityFileLosesOnlyItsBadEntries()
    {
        var path = At("activite.json");
        string Event(string item) => "{\"T\":1,\"Kind\":\"shown\",\"Row\":\"PourToi\",\"Pos\":1,\"Item\":" + item + "}";
        File.WriteAllText(path, "{\"a\":{\"k\":" + Event("null") + "},\"b\":{\"k\":" + Event("\"x\"") + "}}");
        using var store = new ActivityStore(() => path, NullLogger<ActivityStore>.Instance);
        var read = store.Snapshot();
        Assert.Empty(read["a"]);
        Assert.Single(read["b"]);
    }

    [Fact]
    public void ATokenFromBefore140StaysWithTheAddressItWasSentTo()
    {
        var path = At("secrets.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new Dictionary<string, string> { ["WebhookUrl"] = "https://gotify.example/message", ["WebhookToken"] = "old-token" }));
        var store = new SecretStore(NullLogger<SecretStore>.Instance, () => path);
        Assert.Null(store.GetFor(SecretStore.WebhookToken, "https://typed-in-a-test.example/message"));   // not bound yet: never to an address only typed
        Assert.DoesNotContain("typed-in-a-test", File.ReadAllText(path), StringComparison.Ordinal);
        store.Set(SecretStore.WebhookUrl, "https://other.example/message");   // the token field left blank
        Assert.True(store.BoundElsewhere(SecretStore.WebhookToken, store.Get(SecretStore.WebhookUrl)));
        Assert.Null(store.GetFor(SecretStore.WebhookToken, "https://other.example/message"));
        store.Set(SecretStore.WebhookUrl, "https://gotify.example/message");
        Assert.Equal("old-token", store.GetFor(SecretStore.WebhookToken, "https://gotify.example/message"));
    }

    [Fact]
    public void WhatIsTooOldLeavesTheFileForEveryAccount()
    {
        string idle = Account(), active = Account();
        const string Old = "fedcba9876543210fedcba9876543210";
        using (var store = new ImpressionStore(() => At("affichages.json"), NullLogger<ImpressionStore>.Instance))
        {
            store.Record(idle, new[] { Old }, null, Now);
            store.Record(active, new[] { Title }, null, Now + (400 * Core.Day));
            store.ForgetBefore(Now + Core.Day);
        }

        var text = File.ReadAllText(At("affichages.json"));
        Assert.DoesNotContain(Old, text, StringComparison.Ordinal);
        Assert.Contains(Title, text, StringComparison.Ordinal);

        using (var ledger = new RecoLedger(() => At("propositions.json"), NullLogger<RecoLedger>.Instance))
        {
            ledger.Record(idle, new Dictionary<string, List<string>> { ["PourToi"] = new() { Old } }, _ => true, Now);
            ledger.ForgetBefore(Now + Core.Day);
        }

        Assert.DoesNotContain(Old, File.ReadAllText(At("propositions.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void ADeletedAccountIsForgottenEverywhereCopiesSetAsideIncluded()
    {
        string gone = Account(), stays = Account();
        using var impressions = new ImpressionStore(() => At("affichages.json"), NullLogger<ImpressionStore>.Instance);
        using var activity = new ActivityStore(() => At("activite.json"), NullLogger<ActivityStore>.Instance);
        using var ledger = new RecoLedger(() => At("propositions.json"), NullLogger<RecoLedger>.Instance);
        using var history = new HistoryStore(NullLogger<HistoryStore>.Instance);
        using var prefs = new UserPrefsStore(() => At("preferences.json"), NullLogger<UserPrefsStore>.Instance) { SaveInterval = TimeSpan.Zero };
        var data = new AccountData(activity, impressions, ledger, history, prefs) { Folder = () => _dir };
        foreach (var u in new[] { gone, stays })
        {
            impressions.Record(u, new[] { Title }, null, Now);
            ledger.Record(u, new Dictionary<string, List<string>> { ["PourToi"] = new() { Title } }, _ => true, Now);
            prefs.SetActivity(u, false);
        }

        File.WriteAllText(At("activite.json.unreadable"), gone);
        File.WriteAllText(At("secrets.json.unreadable"), "a key");
        data.Forget(gone);
        var texts = Directory.GetFiles(_dir).ToDictionary(f => Path.GetFileName(f)!, File.ReadAllText);
        Assert.DoesNotContain(texts, f => f.Value.Contains(gone, StringComparison.Ordinal));
        Assert.All(new[] { "affichages.json", "propositions.json", "preferences.json" }, f => Assert.Contains(stays, texts[f], StringComparison.Ordinal));
        Assert.Contains("secrets.json.unreadable", texts.Keys);   // no account's data: left to the administrator

        // left alone at a computation for a while, then erased like the rest
        File.WriteAllText(At("activite.json.unreadable"), gone);
        data.Retain(new HashSet<string> { stays });
        Assert.True(File.Exists(At("activite.json.unreadable")));
        File.SetLastWriteTimeUtc(At("activite.json.unreadable"), DateTime.UtcNow.AddDays(-AccountData.SetAsideDays - 1));
        data.Retain(new HashSet<string> { stays });
        Assert.False(File.Exists(At("activite.json.unreadable")));
    }
}
