using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace Jellyfin.Plugin.RecoPlus.Integration;

/// <summary>
/// The door other plugins open to be told something (Home Screen Sections' sections, Plugin Pages' pages): a static method
/// taking one <c>JObject</c>, called by reflection (no compile dependency, theirs is loaded apart).
/// </summary>
internal static class PluginInterfaces
{
    /// <summary>
    /// Calls <paramref name="method"/> of <paramref name="type"/> with each payload, given as JSON. The overload is the one that
    /// takes a single object readable from a text: another one added later does not get in the way.
    /// </summary>
    /// <exception cref="InvalidOperationException">The method does not exist in this form.</exception>
    public static Action<object> Door(Assembly asm, string type, string method)
    {
        const BindingFlags Open = BindingFlags.Public | BindingFlags.Static;
        var found = (asm.GetType(type)?.GetMethods(Open) ?? Array.Empty<MethodInfo>())
            .Where(m => m.Name == method && m.GetParameters().Length == 1)
            .Select(m => (Call: m, Parse: m.GetParameters()[0].ParameterType.GetMethod("Parse", Open, new[] { typeof(string) })))
            .FirstOrDefault(x => x.Parse is not null);
        if (found.Parse is not { } parse)
        {
            throw new InvalidOperationException($"{type.Split('.').Last()}.{method}(JObject) not found");   // i18n:skip (another plugin's method name)
        }

        return payload => found.Call.Invoke(null, new[] { parse.Invoke(null, new object[] { JsonSerializer.Serialize(payload) }) });
    }
}
