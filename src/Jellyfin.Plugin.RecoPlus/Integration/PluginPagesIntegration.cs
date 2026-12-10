using System;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.RecoPlus.Service;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Integration;

/// <summary>
/// « Reco+ » page in each user's menu, through Plugin Pages (if installed): their own settings, those the administrator
/// opens to them. Declared by reflection (no compile dependency), as Home Screen Sections does for its own:
/// <c>PluginInterface.RegisterPage(JObject)</c>, Plugin Pages 3 or later. Plugin Pages loads the page
/// (<c>RecoPlus/UserPage</c>) with the user's session and asks <see cref="IsEnabled"/> whether to show it. Unexpected
/// shape: nothing is declared, the status says so.
/// </summary>
public sealed class PluginPagesIntegration : BackgroundService
{
    /// <summary>Identifier of the page at Plugin Pages.</summary>
    public const string PageId = "Jellyfin.Plugin.RecoPlus";

    private readonly ILogger<PluginPagesIntegration> _log;

    public PluginPagesIntegration(ILogger<PluginPagesIntegration> log) => _log = log;

    private static int _registered;   // 0: not tried yet; 1: page declared; 2: Plugin Pages missing or declaration refused

    /// <summary>
    /// The users page exists: declared to Plugin Pages (after the attempt), or Plugin Pages loaded while the declaration has
    /// not been tried yet (first seconds after startup). Kept once the attempt is made: read at each computation and each
    /// home screen.
    /// </summary>
    public static bool Available => Volatile.Read(ref _registered) switch
    {
        1 => true,
        2 => false,
        _ => AssemblyLoadContext.All.SelectMany(c => c.Assemblies).Any(a => a.GetName().Name == "Jellyfin.Plugin.PluginPages"),
    };

    /// <summary>Readable status (packed: translated when shown).</summary>
    public static string State { get; private set; } = "not attempted";

    /// <summary>
    /// Called by Plugin Pages at each menu: the page appears only if Reco+ is on and the administrator opens at least one
    /// setting to users.
    /// </summary>
    public static bool IsEnabled(string id)
        => Plugin.Instance?.Configuration is { } c && UserPagePolicy.Open(c);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // as for Home Screen Sections: the other plugins are loaded and started
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false);
        Register();
    }

    private void Register()
    {
        var asm = AssemblyLoadContext.All.SelectMany(c => c.Assemblies).FirstOrDefault(a => a.GetName().Name == "Jellyfin.Plugin.PluginPages");
        if (asm is null)
        {
            State = "Plugin Pages not installed";
            Volatile.Write(ref _registered, 2);
            return;
        }

        try
        {
            var iface = asm.GetType("Jellyfin.Plugin.PluginPages.PluginInterface");
            var register = iface?.GetMethod("RegisterPage", BindingFlags.Public | BindingFlags.Static);
            var jobjType = register?.GetParameters().FirstOrDefault()?.ParameterType;
            var parse = jobjType?.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, new[] { typeof(string) });
            if (register is null || jobjType is null || parse is null || register.GetParameters().Length != 1)
            {
                throw new InvalidOperationException("PluginInterface.RegisterPage(JObject) not found");   // i18n:skip (another plugin's method name)
            }

            // the address starts with « / »: Plugin Pages adds the server's base path itself
            var payload = JsonSerializer.Serialize(new
            {
                Id = PageId,
                Url = "/RecoPlus/UserPage",
                DisplayText = "Reco+",
                Icon = "style",
                IsEnabledAssembly = typeof(PluginPagesIntegration).Assembly.FullName,
                IsEnabledClass = nameof(PluginPagesIntegration),
                IsEnabledMethod = nameof(IsEnabled),
            });
            register.Invoke(null, new[] { parse.Invoke(null, new object[] { payload }) });
            State = Texts.Pack("“Reco+” page registered in the users' menu");
            Volatile.Write(ref _registered, 1);
            _log.LogInformation("Reco+: user page registered with Plugin Pages");
        }
        catch (Exception ex) when (ex is TargetInvocationException or TargetException or InvalidOperationException or InvalidCastException or ArgumentException or MissingMethodException or MemberAccessException)
        {
            State = Texts.Pack("failed: {0}", (ex.InnerException ?? ex).Message);
            Volatile.Write(ref _registered, 2);
            _log.LogWarning("Reco+: could not register the user page with Plugin Pages ({Msg})", (ex.InnerException ?? ex).Message);
        }
    }
}
