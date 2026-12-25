using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Platform.Windows.Tests;

/// <summary>
/// The Recycle Bin and the network open by the name that FileCat shows and by the English one, and what is stored is
/// neither of them (<c>docs/design/localization/CONVERSION_RULES.md</c> §5, T-21).
/// </summary>
public sealed class LocationNameTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void Recycle_Bin_opens_by_its_name(string language)
    {
        using var scope = Loc.UseForTest(language);
        var provider = new RecycleBinProvider(() => []);
        Opens(provider, new Location(Schemes.RecycleBin, ""),
            provider.GetDisplayPath(new Location(Schemes.RecycleBin, "")), "Recycle Bin", "recycle bin", " RECYCLE BIN ", "shell:RecycleBinFolder", "SHELL:recyclebinfolder");
        Refuses(provider, "Recycle", "Bin", "Trash", "");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void Network_opens_by_its_name(string language)
    {
        using var scope = Loc.UseForTest(language);
        var provider = new NetworkShareProvider();
        Opens(provider, new Location(Schemes.Network, ""),
            provider.GetDisplayPath(new Location(Schemes.Network, "")), "Network", "network", " NETWORK ", "network:", "Network:");
        Refuses(provider, "Networks", "Net", "");
    }

    [Fact]
    public void Stored_location_holds_the_scheme_not_the_name()
    {
        Assert.Equal(("bin", ""), Stored(new RecycleBinProvider(() => []), "Recycle Bin"));
        Assert.Equal(("net", ""), Stored(new NetworkShareProvider(), "Network"));

        static (string Scheme, string Path) Stored(ResourceProvider provider, string typed)
        {
            Assert.True(provider.TryParse(typed, null, out var location));
            return (location!.Scheme, location.Path);
        }
    }

    private static void Opens(ResourceProvider provider, Location expected, params string[] typed)
    {
        foreach (string text in typed)
        {
            Assert.True(provider.TryParse(text, null, out var location), $"“{text}” opens nothing.");
            Assert.Equal(expected, location);
        }
    }

    private static void Refuses(ResourceProvider provider, params string[] typed)
    {
        foreach (string text in typed)
        {
            Assert.False(provider.TryParse(text, null, out var location), $"“{text}” opens a place.");
            Assert.Null(location);
        }
    }
}
