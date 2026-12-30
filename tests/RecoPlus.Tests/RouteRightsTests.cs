using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Jellyfin.Plugin.RecoPlus.Api;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// Who may call each route of the plugin: the administrator, unless it is named here. A new route is the administrator's
/// until someone decides otherwise, and the integration test tries each one with an ordinary account.
/// </summary>
public class RouteRightsTests
{
    private static readonly string[] Everyone = { "GET client.js", "GET ui.js" };

    private static readonly string[] Accounts =
    {
        "GET Extended", "GET I18n", "GET Me", "GET UserPage", "POST Client", "POST Impressions", "POST Me", "POST Request",
    };

    private static (string Route, MethodInfo Method)[] Routes()
        => typeof(RecoControllerBase).Assembly.GetTypes().Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>().Select(a => (a.HttpMethods.Single() + " " + a.Template, m)))
            .OrderBy(x => x.Item1, StringComparer.Ordinal).ToArray();

    [Fact]
    public void EveryRouteIsTheAdministratorsUnlessNamed()
    {
        Assert.Equal(Everyone, Routes().Where(r => r.Method.GetCustomAttribute<AllowAnonymousAttribute>() is not null).Select(r => r.Route));
        Assert.Equal(Accounts, Routes().Where(r => r.Method.GetCustomAttribute<AllowAnonymousAttribute>() is null
            && r.Method.GetCustomAttributes<AuthorizeAttribute>().All(a => a.Policy != Policies.RequiresElevation)).Select(r => r.Route));
        Assert.All(Routes().Where(r => Accounts.Contains(r.Route)), r => Assert.NotEmpty(r.Method.GetCustomAttributes<AuthorizeAttribute>()));
    }

    [Fact]
    public void TheIntegrationTestTriesEveryRouteWithAnOrdinaryAccount()
    {
        var file = File.ReadAllText(Path.Join(AppContext.BaseDirectory, "rights.py"));
        string List(string name) => file[file.IndexOf(name + " = [", StringComparison.Ordinal)..].Split("]", 2)[0];
        var (admin, account) = (List("ADMIN_ROUTES"), List("USER_ROUTES"));
        string[] Missing(string list, Func<string, bool> which)
            => Routes().Select(r => r.Route).Where(which).Where(r => !list.Contains("(\"" + r.Replace(" ", "\", \"/RecoPlus/", StringComparison.Ordinal) + "\")", StringComparison.Ordinal)).ToArray();
        Assert.Empty(Missing(admin, r => !Accounts.Contains(r) && !Everyone.Contains(r)));
        Assert.Empty(Missing(account, r => Accounts.Contains(r)));
    }
}
