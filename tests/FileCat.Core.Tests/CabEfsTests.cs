using FileCat.Core.Archives;
using FileCat.Core.Content;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class CabEfsTests
{
    [Fact]
    public void An_EFS_protected_cabinet_reads_forward_and_refuses_extraction_drag_and_a_disk_spool()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("FILECAT_TEST_EFS") != "1")
        {
            Assert.Skip("Requires a disposable Windows NTFS fixture with EFS enabled.");
            return;
        }
        using var fixture = new CabProviderFixture(CabFixtures.B0().Build());
        File.Encrypt(fixture.Path);
        CheckOutputs(fixture, "b.txt", "bravo"u8.ToArray());
    }

    [Fact]
    public void An_EFS_protected_later_cabinet_of_a_set_refuses_the_same()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("FILECAT_TEST_EFS") != "1")
        {
            Assert.Skip("Requires a disposable Windows NTFS fixture with EFS enabled.");
            return;
        }
        var parts = CabSetTests.SplitSet();
        using var fixture = new CabProviderFixture(parts[0], "part1.cab");
        File.WriteAllBytes(fixture.FileAt("part2.cab"), parts[1]);
        File.WriteAllBytes(fixture.FileAt("part3.cab"), parts[2]);
        File.Encrypt(fixture.FileAt("part3.cab"));
        CheckOutputs(fixture, "joined", CabMszipCodecTests.VectorBytes());
    }

    private static void CheckOutputs(CabProviderFixture fixture, string member, byte[] expected)
    {
        var item = new ItemRef(fixture.Root, member, EntryKind.File);
        var ct = TestContext.Current.CancellationToken;
        using var content = Assert.IsType<ProgressiveContent>(fixture.Archives.OpenContent(item));
        content.ForwardOnly();
        byte[] bytes = new byte[expected.Length];
        Assert.Equal(bytes.Length, content.Read(0, bytes));
        Assert.Equal(expected, bytes);
        foreach (var purpose in new[] { ContentOutputKind.Extraction, ContentOutputKind.Drag, ContentOutputKind.DiskCache })
            Assert.Throws<ArchiveWriteException>(() => ArchiveReadOperation.OpenContent(fixture.Archives, item,
                new ArchiveReadOperation(ct), purpose, out _));
        Assert.Throws<ArchiveWriteException>(() => fixture.Archives.OpenSpool(fixture.Root.WithPath(item.Name)));
        Assert.False(Directory.Exists(fixture.FileAt("spool")));
    }
}
