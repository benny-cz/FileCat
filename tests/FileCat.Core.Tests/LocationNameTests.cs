using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Network;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

/// <summary>
/// Places that have a name and no path: people type the name, in English or as FileCat shows it, and what is stored is
/// neither of them (<c>CONVERSION_RULES.md</c> §5, T-21). The Recycle Bin and the network of Windows are in
/// <c>FileCat.Platform.Windows.Tests</c>.
/// </summary>
public sealed class LocationNameTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void Drive_list_opens_by_its_name(string language)
    {
        using var scope = Loc.UseForTest(language);
        var provider = new ComputerProvider();
        var root = new Location(Schemes.Computer, "");
        // On Linux and macOS the list is shown as “Computer”, a name that opens nothing yet.
        string[] shown = OperatingSystem.IsWindows() ? [provider.GetDisplayPath(root)] : [];
        Opens(provider, root, [.. shown, "This PC", "this pc", " THIS PC ", "computer:", "Computer:"]);
        Refuses(provider, "This", "This PC 2", "");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void Network_opens_by_its_name(string language)
    {
        using var scope = Loc.UseForTest(language);
        var provider = new UnixNetworkProvider();
        var root = new Location(Schemes.Network, "");
        Opens(provider, root, provider.GetDisplayPath(root), "Network", "network", " NETWORK ", "network:", "Network:");
        Refuses(provider, "Networks", "Net", "");
    }

    [Fact]
    public void Stored_location_holds_the_scheme_not_the_name()
    {
        Assert.Equal(("computer", ""), Stored(new ComputerProvider(), "This PC"));
        Assert.Equal(("net", ""), Stored(new UnixNetworkProvider(), "Network"));
        Assert.Equal(("net", "smb://server/share"), Stored(new UnixNetworkProvider(), "smb://server/share"));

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
