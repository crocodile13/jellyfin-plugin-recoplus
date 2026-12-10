using Jellyfin.Plugin.RecoPlus.Configuration;
using RecoPlus.Engine;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>A row's size: one rule (its section's own size, otherwise the shared one, within 5 to 60), everywhere.</summary>
public class RowSizeTests
{
    [Fact]
    public void ARowShowsItsSectionsOwnSizeOtherwiseTheSharedOneWithinBounds()
    {
        Assert.Equal(12, new HomeSection { Size = 12 }.RowSize(20));
        Assert.Equal(20, new HomeSection().RowSize(20));                       // 0 = the shared size
        Assert.Equal(HomeSection.MaxRowSize, new HomeSection { Size = 500 }.RowSize(20));
        Assert.Equal(HomeSection.MinRowSize, new HomeSection().RowSize(1));
        Assert.Equal(12, new SectionSpec { Id = "s", Size = 12 }.RowSize(20));             // the spec of the computation: the same rule
        // the configuration's reading of a row (the preview and Home Screen Sections read it), a half of a split section too
        var c = new PluginConfiguration { SectionsVersion = 1, RowSize = 20, HomeSections = { new HomeSection { Id = "Perso1", Size = 8, Kind = KindFilter.Split }, new HomeSection { Id = "Perso2" } } };
        Assert.Equal(8, c.RowSizeOf("Perso1Films"));
        Assert.Equal(20, c.RowSizeOf("Perso2"));
        Assert.Equal(20, c.RowSizeOf("Unknown"));
    }
}
