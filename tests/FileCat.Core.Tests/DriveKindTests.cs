using FileCat.Core.FileSystem;
using FileCat.Core.Localization;

namespace FileCat.Core.Tests;

/// <summary>What a drive is: code decides by the kind, rows show its words (rule T-01 of <c>CONVERSION_RULES.md</c> §5).</summary>
public sealed class DriveKindTests
{
    [Theory]
    [InlineData(DriveType.Unknown, DriveKind.Unknown, "Unknown")]
    [InlineData(DriveType.NoRootDirectory, DriveKind.NoRootDirectory, "No root directory")]
    [InlineData(DriveType.Removable, DriveKind.Removable, "Removable")]
    [InlineData(DriveType.Fixed, DriveKind.Fixed, "Fixed")]
    [InlineData(DriveType.Network, DriveKind.Network, "Network")]
    [InlineData(DriveType.CDRom, DriveKind.CDRom, "CD-ROM")]
    [InlineData(DriveType.Ram, DriveKind.Ram, "RAM disk")]
    [InlineData((DriveType)99, DriveKind.Unknown, "Unknown")]
    public void Producer_sets_the_value(DriveType system, DriveKind kind, string words)
    {
        Assert.Equal(kind, ComputerProvider.KindOf(system));
        Assert.Equal(words, Drive(Path.GetTempPath(), kind).DriveType);
    }

    [Fact]
    public async Task Producer_says_why_nothing_is_known()
    {
        using var release = new ManualResetEventSlim();
        string slow = Path.GetTempPath(), failing = AppContext.BaseDirectory;
        var provider = new Drives(
            (slow, () => { release.Wait(TimeSpan.FromSeconds(30)); return Drive(slow, DriveKind.Network); }),
            (failing, () => throw new IOException("The device is not ready.")));

        var drives = await provider.QueryDrivesAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        release.Set();

        Assert.Equal([DriveKind.NotResponding, DriveKind.Unavailable], drives.Select(d => d.Kind));
        Assert.Equal(["Not responding", "Unavailable"], drives.Select(d => d.DriveType));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public async Task Consumer_decides_by_the_value(string language)
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Only Linux and macOS have mount points in memory, which the list leaves out.");
        using var scope = Loc.UseForTest(language);
        string disk = AppContext.BaseDirectory, memory = Path.GetTempPath();
        var provider = new Drives(
            ("/", () => Drive("/", DriveKind.Ram)),
            (disk, () => Drive(disk, DriveKind.Fixed)),
            (memory, () => Drive(memory, DriveKind.Ram)));

        var drives = await provider.QueryDrivesAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(["/", disk], drives.Select(d => d.RootPath));
    }

    private static DriveTag Drive(string root, DriveKind kind) => new(root, null, kind, null, 1, 2, true);

    private sealed class Drives(params (string Root, Func<DriveTag> Query)[] drives) : ComputerProvider
    {
        protected override IReadOnlyList<string> GetDriveRoots() => [.. drives.Select(d => d.Root)];

        protected override DriveTag QueryDrive(string root) => drives.Single(d => d.Root == root).Query();
    }
}
