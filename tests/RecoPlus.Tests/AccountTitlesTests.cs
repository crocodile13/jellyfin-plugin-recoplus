using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RecoPlus.Data;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>An account gets only titles of its own libraries, whatever is asked for.</summary>
public class AccountTitlesTests
{
    private static readonly Guid Open = Guid.NewGuid(), Closed = Guid.NewGuid();
    private static readonly Movie Mine = new() { Id = Guid.NewGuid(), ParentId = Open }, Hidden = new() { Id = Guid.NewGuid(), ParentId = Closed };

    /// <summary>Jellyfin's rule (LibraryManager, 12.2 to 12.4): the account's libraries are added only to a query without
    /// identifiers nor libraries; a parent replaces them.</summary>
    public class Library : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var q = (InternalItemsQuery)args![0]!;
            switch (method!.Name)
            {
                case nameof(ILibraryManager.ConfigureUserAccess):
                    AddUser(q);
                    return null;
                case nameof(ILibraryManager.GetItemIds):
                    return Found(q).Select(i => i.Id).ToList();
                case nameof(ILibraryManager.GetItemList):
                    return Found(q);
                default:
                    throw new NotSupportedException(method.Name);
            }
        }

        private static void AddUser(InternalItemsQuery q)
        {
            if (q.User is not null && q.ItemIds.Length == 0 && q.ParentId == Guid.Empty && q.TopParentIds.Length == 0)
            {
                q.TopParentIds = new[] { Open };
            }
        }

        private static List<BaseItem> Found(InternalItemsQuery q)
        {
            if (q.ParentId != Guid.Empty)
            {
                q.TopParentIds = new[] { q.ParentId };
            }

            AddUser(q);
            return new BaseItem[] { Mine, Hidden }
                .Where(i => (q.ItemIds.Length == 0 || q.ItemIds.Contains(i.Id)) && (q.TopParentIds.Length == 0 || q.TopParentIds.Contains(i.ParentId))).ToList();
        }
    }

    private static readonly ILibraryManager Lib = DispatchProxy.Create<ILibraryManager, Library>();
    private static readonly User Account = new("u", "DefaultAuthenticationProvider", "DefaultPasswordResetProvider");
    private static readonly Guid[] Both = { Mine.Id, Hidden.Id };

    [Fact]
    public void TitlesOfAClosedLibraryAreNotGivenToTheAccount()
    {
        Assert.Equal(new[] { Mine.Id }, AccountTitles.Read(Lib, Account, Both).Keys);
        Assert.Equal(new[] { Mine.Id.ToString("N") }, AccountTitles.Accessible(Lib, Account));
        // the check can fail: asked as before, Jellyfin gives both
        Assert.Equal(2, Lib.GetItemList(new InternalItemsQuery(Account) { ItemIds = Both }).Count);
    }

    [Fact]
    public void AClosedLibraryAskedForByItsIdentifierGivesNothing()
    {
        Assert.Empty(AccountTitles.Read(Lib, Account, Both, new[] { BaseItemKind.Movie }, Closed));
        Assert.Equal(new[] { Mine.Id }, AccountTitles.Read(Lib, Account, Both, new[] { BaseItemKind.Movie }, Open).Keys);
    }

    [Fact]
    public void NoIdentifierGivesNothingAndNoAccountSeesEverything()
    {
        Assert.Empty(AccountTitles.Read(Lib, Account, Array.Empty<Guid>()));
        Assert.Empty(AccountTitles.Read(Lib, Account, new[] { Hidden.Id }, null, Open));
        Assert.Equal(2, AccountTitles.Read(Lib, null, Both).Count);
    }

    [Fact]
    public void NothingElseReadsTheLibraryForAnAccount()
    {
        var src = Path.Join(TextsTests.Root(), "src", "Jellyfin.Plugin.RecoPlus");
        var bad = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f) != "AccountTitles.cs" && File.ReadAllText(f).Contains("new InternalItemsQuery(", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(src, f)).ToList();
        Assert.True(bad.Count == 0, "titles read for an account outside AccountTitles: " + string.Join(", ", bad));
    }
}
