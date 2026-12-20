using System;
using Jellyfin.Plugin.RecoPlus.Integration;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// The Status tab's check of the web clients connected: a browser served the web client of an older Jellyfin gets empty
/// Home Screen Sections rows while the preview is full (issue #292: web 10.11.5, server 12.4).
/// </summary>
public class WebClientCheckTests
{
    private static readonly Version Server = new(12, 4, 0, 0);

    [Fact]
    public void AnOlderWebClientIsAFailedCheckThatNamesBothVersions()
    {
        var c = CompatibilityGuard.WebClient(Server, new (string?, string?)[] { ("Jellyfin Web", "10.11.5"), ("Jellyfin Web", "12.4.0") });
        Assert.NotNull(c);
        Assert.False(c!.Value.Ok);
        var detail = Texts.Render(c.Value.Detail, "en");
        Assert.Contains("10.11.5", detail, StringComparison.Ordinal);
        Assert.Contains("(12.4.0)", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("12.4.0,", detail, StringComparison.Ordinal);   // the up-to-date one is not named as older
    }

    [Fact]
    public void TheSameMinorVersionPassesWhateverItsPatch()
    {
        var c = CompatibilityGuard.WebClient(Server, new (string?, string?)[] { ("Jellyfin Web", "12.4.1"), ("Jellyfin Web", "12.4.0") });
        Assert.True(c!.Value.Ok);
        Assert.Equal("12.4.0, 12.4.1, as the server", Texts.Render(c.Value.Detail, "en"));
    }

    [Fact]
    public void WithoutABrowserThereIsNoLine()
    {
        // other clients announce their own versions (apps, Kodi…): only jellyfin-web follows the server's
        Assert.Null(CompatibilityGuard.WebClient(Server, new (string?, string?)[] { ("Jellyfin Android", "2.6.0"), ("Kodi", "1.0") }));
        Assert.Null(CompatibilityGuard.WebClient(Server, Array.Empty<(string?, string?)>()));
    }

    [Fact]
    public void AVersionThatDoesNotParseIsIgnoredAndAtMostThreeAreNamed()
    {
        Assert.Null(CompatibilityGuard.WebClient(Server, new (string?, string?)[] { ("Jellyfin Web", null), ("Jellyfin Web", "<b>x</b>"), ("Jellyfin Web", "") }));
        var many = CompatibilityGuard.WebClient(Server, new (string?, string?)[] { ("Jellyfin Web", "10.8.0"), ("Jellyfin Web", "10.9.0"), ("Jellyfin Web", "10.10.0"), ("Jellyfin Web", "10.11.0") });
        var detail = Texts.Render(many!.Value.Detail, "en");
        Assert.Contains("10.8.0, 10.9.0, 10.10.0,", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("10.11.0", detail, StringComparison.Ordinal);
    }
}
