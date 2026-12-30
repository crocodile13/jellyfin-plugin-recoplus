using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.RecoPlus;
using Jellyfin.Plugin.RecoPlus.Integration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// What runs alone never stops the server: a fault escaping a timer ends the process, one escaping a background service stops
/// Jellyfin (.NET's defaults).
/// </summary>
public class FaultsTests
{
    [Fact]
    public void ATimerGoesOnAfterAFault()
    {
        using var again = new CountdownEvent(2);
        using var timer = Faults.Repeat(
            () =>
            {
                if (!again.IsSet)
                {
                    again.Signal();
                }

                // what a value that is not a number does to a file: System.Text.Json refuses to write it
                throw new ArgumentException("infinity cannot be written as JSON");
            },
            NullLogger.Instance, TimeSpan.Zero, TimeSpan.FromMilliseconds(5));
        Assert.True(again.Wait(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void NoTimerIsCreatedElsewhere()
    {
        var root = Path.Join(TextsTests.Root(), "src", "Jellyfin.Plugin.RecoPlus");
        var bare = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal) && Path.GetFileName(f) != "Faults.cs")
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"new\s+(System\.Threading\.)?Timer\s*\("));
        Assert.Empty(bare);
    }

    [Fact]
    public async Task ABackgroundStepIsContainedButNotTheShutdown()
    {
        using var stop = new CancellationTokenSource();
        Assert.True(await Faults.StepAsync(() => Task.CompletedTask, NullLogger.Instance, stop.Token));
        Assert.False(await Faults.StepAsync(() => throw new NotSupportedException(), NullLogger.Instance, stop.Token));
        // a network call giving up on its own: not the shutdown, contained too
        Assert.False(await Faults.StepAsync(() => throw new TaskCanceledException(), NullLogger.Instance, stop.Token));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Faults.StepAsync(() => Task.FromCanceled(stop.Token), NullLogger.Instance, stop.Token));
    }

    /// <summary>What a plugin receives: read from a text, as Newtonsoft's <c>JObject</c>.</summary>
    public sealed class Payload
    {
        public string Text { get; private init; } = string.Empty;

        public static Payload Parse(string text) => new() { Text = text };
    }

    /// <summary>Another plugin's interface, with an overload added by a later version.</summary>
    public static class PluginInterface
    {
        public static string? Received { get; private set; }

        public static void RegisterPage(Payload page, bool hidden) => throw new InvalidOperationException("the wrong one" + page.Text + hidden);

        public static void RegisterPage(string page) => throw new InvalidOperationException("the wrong one" + page);

        public static void RegisterPage(Payload page) => Received = page.Text;

        public static void RegisterText(string page) => Received = page;
    }

    [Fact]
    public void AnotherPluginsInterfaceIsFoundAmongItsOverloads()
    {
        var type = typeof(PluginInterface).FullName!;
        PluginInterfaces.Door(typeof(FaultsTests).Assembly, type, "RegisterPage")(new { Id = "x" });
        Assert.Equal("{\"Id\":\"x\"}", PluginInterface.Received);
        foreach (var (t, m) in new[] { (type, "RegisterText"), (type, "Missing"), ("Nowhere.PluginInterface", "RegisterPage") })
        {
            Assert.Throws<InvalidOperationException>(() => PluginInterfaces.Door(typeof(FaultsTests).Assembly, t, m));
        }
    }
}
