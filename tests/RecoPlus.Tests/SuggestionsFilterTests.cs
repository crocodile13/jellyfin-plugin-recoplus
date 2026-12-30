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
}
