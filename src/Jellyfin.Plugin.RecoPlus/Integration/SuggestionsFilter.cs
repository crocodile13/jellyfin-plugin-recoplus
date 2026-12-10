using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.RecoPlus.Service;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Integration;

/// <summary>
/// Replaces the answer of /Items/Suggestions and /Users/{id}/Suggestions (random in Jellyfin) with the account's list.
/// Placed as close as possible to the action: the other plugins' filters (Jellyfin Enhanced's hidden content…) keep
/// applying to our answer. Cases not covered (requested types other than films/series, no account, list not ready, part
/// turned off): Jellyfin's real action runs.
/// </summary>
public sealed class SuggestionsFilter : IAsyncActionFilter, IOrderedFilter
{
    /// <summary>Actions intercepted.</summary>
    public static readonly string[] Actions = { "GetSuggestions", "GetSuggestionsLegacy" };

    private readonly RecoService _reco;
    private readonly ILibraryManager _lib;
    private readonly IUserManager _users;
    private readonly IDtoService _dto;

    public SuggestionsFilter(RecoService reco, ILibraryManager lib, IUserManager users, IDtoService dto)
    {
        _reco = reco;
        _lib = lib;
        _users = users;
        _dto = dto;
    }

    /// <summary>Very high order: runs last before the action, hence wrapped by the other plugins' filters.</summary>
    public int Order => int.MaxValue - 100;

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.ActionDescriptor is ControllerActionDescriptor d
            && d.ControllerName == "Suggestions"
            && Array.IndexOf(Actions, d.ActionName) >= 0
            && CompatibilityGuard.Allowed(Feature.Suggestions))
        {
            try
            {
                var result = TryAnswer(context);
                if (result is not null)
                {
                    context.Result = new OkObjectResult(result);
                    return;
                }
            }
            catch (Exception ex) when (Faults.Contained(ex))
            {
                CompatibilityGuard.Instance?.ReportError(Feature.Suggestions, ex);
            }
        }

        await next().ConfigureAwait(false);
    }

    /// <summary>
    /// Titles put in front of a use: every pinned title with a section that carries them (« For you ») and the « Because »
    /// categories (as before 1.4.0); with another section, only the requests that just arrived: a new episode or the next
    /// part of a saga do not pass the filters of a section that did not choose them. Arrived request turned off for this
    /// use (<paramref name="arrivedFirst"/>): never in front.
    /// </summary>
    public static IReadOnlyList<string> PinsFor(UserRecs r, bool wholeList, bool arrivedFirst)
        => (wholeList ? r.Pinned : r.PinnedArrived).Where(id => arrivedFirst || !r.PinnedArrived.Contains(id)).ToList();

    /// <summary>
    /// A section's titles for a use (library only): the presented list (<paramref name="ranked"/>, ranking section with
    /// pinned titles and no filter); another section = its own computation (<see cref="UserRecs.Feeds"/>); null = no Reco+
    /// answer (Jellyfin, or not computed yet).
    /// </summary>
    public static IReadOnlyList<string>? Feed(UserRecs r, string section, bool ranked)
        => section == Configuration.PluginConfiguration.JellyfinAnswers ? null
            : ranked ? r.Ranked
            : r.Feeds.TryGetValue(section, out var f) && f.Count > 0 ? f : null;

    private static T? Arg<T>(ActionExecutingContext c, string name)
        => c.ActionArguments.TryGetValue(name, out var v) && v is T t ? t : default;

    private QueryResult<BaseItemDto>? TryAnswer(ActionExecutingContext c)
    {
        // same account resolution as Jellyfin: userId parameter, otherwise the session's account
        var userId = Arg<Guid?>(c, "userId") ?? (c.ActionArguments.TryGetValue("userId", out var raw) && raw is Guid g ? g : (Guid?)null);
        if (userId is null || userId == Guid.Empty)
        {
            var claim = c.HttpContext.User.FindFirst("Jellyfin-UserId")?.Value;
            userId = Guid.TryParse(claim, out var cu) ? cu : null;
        }

        if (userId is null)
        {
            return null;
        }

        // an account reads only its own suggestions, unless administrator (like Jellyfin)
        var callerClaim = c.HttpContext.User.FindFirst("Jellyfin-UserId")?.Value;
        bool isAdmin = c.HttpContext.User.IsInRole("Administrator");
        if (Guid.TryParse(callerClaim, out var caller) && caller != userId && !isAdmin)
        {
            return null; // Jellyfin will answer (and refuse) itself
        }

        var user = _users.GetUserById(userId.Value);
        var r = user is null ? null : _reco.For(user.Id);
        if (user is null || r is null)
        {
            return null;
        }

        var types = Arg<BaseItemKind[]>(c, "type") ?? Array.Empty<BaseItemKind>();
        if (types.Any(t => t is not (BaseItemKind.Movie or BaseItemKind.Series)))
        {
            return null; // episodes, music…: not our department
        }

        var mediaTypes = Arg<MediaType[]>(c, "mediaType") ?? Array.Empty<MediaType>();
        if (mediaTypes.Any(m => m != MediaType.Video))
        {
            return null;
        }

        int start = Math.Max(0, Arg<int?>(c, "startIndex") ?? 0);
        int limit = Math.Clamp(Arg<int?>(c, "limit") ?? 20, 1, 500);
        var kinds = types.Length > 0 ? types : new[] { BaseItemKind.Movie, BaseItemKind.Series };
        var lib = _reco.Library;
        bool Wanted(string id) => types.Length == 0 || lib is null || !lib.Titles.TryGetValue(id, out var t)
            || Array.IndexOf(types, t.Kind == TitleKind.Movie ? BaseItemKind.Movie : BaseItemKind.Series) >= 0;
        // the section chosen (General tab): « For you » = the ranked list; another, computed alone for this use; not computed
        // yet (cache from before the choice): Jellyfin answers until the next computation
        var cfg = Plugin.Instance?.Configuration;
        var section = cfg?.SuggestionsFeed() ?? HomeRows.PourToi;
        var feed = Feed(r, section, cfg?.ReadsRankedList(section) ?? section == HomeRows.PourToi);
        if (feed is null)
        {
            return null;
        }

        var ordered = PinsFor(r, cfg?.PinsWholeList(section) ?? true, cfg?.SuggestionsArrivedFirst ?? true).Concat(feed).Distinct().Where(Wanted).Select(x => Guid.ParseExact(x, "N")).ToArray();

        // the list was computed on the titles the account can access: only the requested page is read again (plus a margin for
        // a title removed or no longer accessible since), not the whole list; the total counts the identifiers
        int margin = Math.Max(10, limit / 2);
        var window = ordered.Skip(start).Take(limit + margin).ToArray();
        var allowed = window.Length == 0 ? new Dictionary<Guid, BaseItem>() : _lib.GetItemList(new InternalItemsQuery(user)
        {
            ItemIds = window,
            IncludeItemTypes = kinds,
            Recursive = true,
            IsVirtualItem = false,
        }).ToDictionary(i => i.Id);
        var page = window.Where(allowed.ContainsKey).Select(x => allowed[x]).Take(limit).ToList();
        var dtos = _dto.GetBaseItemDtos(page, new DtoOptions(), user);
        return new QueryResult<BaseItemDto>(start, page.Count < limit ? start + page.Count : ordered.Length, dtos);
    }
}
