using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// The library as one account may see it: its libraries and its parental control. The only place that reads titles for an
/// account (checked by a test): asked for given identifiers, Jellyfin applies the parental control but no longer the
/// account's libraries (LibraryManager.AddUserToQuery, 12.2 to 12.4), which must be put in the query first.
/// </summary>
public static class AccountTitles
{
    private static readonly BaseItemKind[] MoviesAndSeries = { BaseItemKind.Movie, BaseItemKind.Series };

    /// <summary>Movies and series the account can open (identifiers only: not whole objects).</summary>
    public static HashSet<string> Accessible(ILibraryManager lib, User user)
        => lib.GetItemIds(Query(lib, user, MoviesAndSeries)).Select(i => i.ToString("N")).ToHashSet(StringComparer.Ordinal);

    /// <summary>Those of the given titles the account can open.</summary>
    /// <param name="lib">Jellyfin's library.</param>
    /// <param name="user">The account (null: API key without an account, which sees everything, like in Jellyfin).</param>
    /// <param name="ids">Titles to read.</param>
    /// <param name="kinds">Kinds kept (movies and series when null).</param>
    /// <param name="parentId">Only under this folder or library (empty: everywhere).</param>
    public static Dictionary<Guid, BaseItem> Read(ILibraryManager lib, User? user, IReadOnlyCollection<Guid> ids, BaseItemKind[]? kinds = null, Guid parentId = default)
    {
        kinds ??= MoviesAndSeries;
        var wanted = ids.ToArray();
        if (wanted.Length > 0 && parentId != Guid.Empty)
        {
            // apart: a parent takes the place of the account's libraries in the query, and the request chooses it
            wanted = lib.GetItemIds(new InternalItemsQuery(user) { ItemIds = wanted, IncludeItemTypes = kinds, Recursive = true, ParentId = parentId }).ToArray();
        }

        if (wanted.Length == 0)
        {
            return new Dictionary<Guid, BaseItem>();   // no identifier would mean every title
        }

        var q = Query(lib, user, kinds);
        q.ItemIds = wanted;
        return lib.GetItemList(q).ToDictionary(i => i.Id);
    }

    private static InternalItemsQuery Query(ILibraryManager lib, User? user, BaseItemKind[] kinds)
    {
        var q = new InternalItemsQuery(user) { IncludeItemTypes = kinds, Recursive = true, IsVirtualItem = false };
        if (user is not null)
        {
            lib.ConfigureUserAccess(q, user);
        }

        return q;
    }
}
