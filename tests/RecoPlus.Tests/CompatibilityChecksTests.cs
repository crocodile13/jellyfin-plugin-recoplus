using System;
using System.Collections.Generic;
using System.Reflection;
using Jellyfin.Plugin.RecoPlus;
using Jellyfin.Plugin.RecoPlus.Integration;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>The compatibility checks, read by the Status tab while they run (start-up, « Check again »).</summary>
[Collection(nameof(OnePlugin))]   // the guard is a single one for the process
public class CompatibilityChecksTests
{
    /// <summary>A server that only knows its version.</summary>
    public class Host : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
            => method!.Name == "get_" + nameof(IServerApplicationHost.ApplicationVersion) ? new Version(12, 4, 0, 0) : throw new NotSupportedException(method.Name);
    }

    /// <summary>No service; each time the checks look for one, somebody reads the Status tab.</summary>
    private sealed class Reading : IServiceProvider
    {
        internal Action? Read { get; set; }

        public object? GetService(Type serviceType)
        {
            Read?.Invoke();
            return null;
        }
    }

    [Fact]
    public void TheStatusReadDuringTheChecksShowsTheLastFinishedOnes()
    {
        var config = I18n.ServerConfig;
        try
        {
            var services = new Reading();
            var guard = new CompatibilityGuard(new Notifier(null!, null!, null!, NullLogger<Notifier>.Instance), services, DispatchProxy.Create<IServerApplicationHost, Host>(), NullLogger<CompatibilityGuard>.Instance);
            var seen = new List<int>();
            I18n.ServerConfig = null;   // its reads of the language are not the checks'
            services.Read = () => seen.Add(guard.Checks.Count);
            guard.RunChecks();
            Assert.NotEmpty(seen);
            Assert.All(seen, n => Assert.Equal(0, n));   // nothing finished yet: no half list

            int all = guard.Checks.Count;
            Assert.True(all >= 7);
            seen.Clear();
            guard.RunChecks();
            Assert.NotEmpty(seen);
            Assert.All(seen, n => Assert.Equal(all, n));   // run again: the previous ones until the end
        }
        finally
        {
            I18n.ServerConfig = config;
        }
    }
}
