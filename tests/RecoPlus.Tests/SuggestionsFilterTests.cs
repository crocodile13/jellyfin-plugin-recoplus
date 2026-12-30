using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Claims;
using Jellyfin.Plugin.RecoPlus.Integration;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>The suggestions are answered by Jellyfin when nobody asks for them.</summary>
public class SuggestionsFilterTests
{
    /// <summary>Jellyfin's rule: looking for the empty identifier throws.</summary>
    public class Users : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
            => method!.Name != nameof(IUserManager.GetUserById) ? throw new NotSupportedException(method.Name)
                : (Guid)args![0]! == Guid.Empty ? throw new ArgumentException("Guid can't be empty", nameof(args)) : null;
    }

    [Fact]
    public void AnApiKeyWithoutAnAccountIsLeftToJellyfin()
    {
        // an API key carries the empty identifier: five errors in ten minutes turned the suggestions off for everyone
        var filter = new SuggestionsFilter(null!, null!, DispatchProxy.Create<IUserManager, Users>(), null!);
        var who = new ClaimsIdentity(new[] { new Claim("Jellyfin-UserId", Guid.Empty.ToString("N")), new Claim(ClaimTypes.Role, "Administrator") }, "key");
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(who) };
        var asked = new ActionExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), new List<IFilterMetadata>(), new Dictionary<string, object?>(), new object());
        Assert.Null(filter.TryAnswer(asked));
        asked.ActionArguments["userId"] = Guid.Empty;
        Assert.Null(filter.TryAnswer(asked));
    }

    /// <summary>The accounts, noting who is looked for.</summary>
    public class WatchedUsers : DispatchProxy
    {
        internal List<Guid> Asked { get; } = new();

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Asked.Add((Guid)args![0]!);
            return null;
        }
    }

    [Fact]
    public void AnAccountCannotReadTheSuggestionsOfAnother()
    {
        Guid me = Guid.NewGuid(), other = Guid.NewGuid();
        foreach (var (role, whose, answered) in new[] { ("User", me, true), ("User", other, false), ("Administrator", other, true) })
        {
            var users = DispatchProxy.Create<IUserManager, WatchedUsers>();
            var who = new ClaimsIdentity(new[] { new Claim("Jellyfin-UserId", me.ToString("N")), new Claim(ClaimTypes.Role, role) }, "token");
            var asked = new ActionExecutingContext(new ActionContext(new DefaultHttpContext { User = new ClaimsPrincipal(who) }, new RouteData(), new ActionDescriptor()),
                new List<IFilterMetadata>(), new Dictionary<string, object?> { ["userId"] = whose }, new object());
            Assert.Null(new SuggestionsFilter(null!, null!, users, null!).TryAnswer(asked));
            // left to Jellyfin, which refuses, before this account's list is even looked for
            Assert.Equal(answered ? new[] { whose } : Array.Empty<Guid>(), Assert.IsAssignableFrom<WatchedUsers>(users).Asked);
        }
    }

    [Fact]
    public void NothingToOfferIsLeftToJellyfin()
    {
        var r = new Jellyfin.Plugin.RecoPlus.Service.UserRecs();
        Assert.Null(SuggestionsFilter.Feed(r, "PourToi", ranked: true));
        r.Pinned.Add("a");
        Assert.NotNull(SuggestionsFilter.Feed(r, "PourToi", ranked: true));
    }
}
