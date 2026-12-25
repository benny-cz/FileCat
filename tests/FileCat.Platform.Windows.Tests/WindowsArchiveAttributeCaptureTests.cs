using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Platform.Windows.Archives;

namespace FileCat.Platform.Windows.Tests;

public sealed class WindowsArchiveAttributeCaptureTests
{
    private static string Sha(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    [Theory]
    [InlineData(0x01)] [InlineData(0x02)] [InlineData(0x04)]
    [InlineData(0x20)] [InlineData(0x27)] [InlineData(0x00)]
    public void Capture_reads_the_four_attributes_through_the_open_handle(int bits)
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows native capture.");
        string root = Path.Combine(Path.GetTempPath(), "filecat-cab-attributes", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "input");
        try
        {
            File.WriteAllBytes(path, [1]);
            File.SetAttributes(path, (FileAttributes)(bits == 0 ? (int)FileAttributes.Normal : bits | (int)FileAttributes.NotContentIndexed));
            using var directory = WindowsArchiveDirectory.Open(root);
            using var file = directory.OpenSource("input");
            var observation = ((IArchiveRetainedFile)file).Observe(TestContext.Current.CancellationToken);
            Assert.Equal(bits, observation.DosAttributes);
            Assert.Equal(bits, observation.Input(1).DosAttributes);
        }
        finally
        {
            if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void The_attributes_are_those_of_the_captured_handle_not_of_a_later_path_lookup()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows native capture.");
        string root = Path.Combine(Path.GetTempPath(), "filecat-cab-attributes", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "input");
        try
        {
            File.WriteAllBytes(path, [1, 2, 3]);
            File.SetAttributes(path, FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.Archive);
            using var directory = WindowsArchiveDirectory.Open(root);
            using var file = directory.OpenSource("input");
            var observed = ((IArchiveRetainedFile)file).Observe(TestContext.Current.CancellationToken);
            Assert.Equal(0x23, observed.DosAttributes);
            File.SetAttributes(path, FileAttributes.Normal);
            Assert.Equal(0x23, observed.DosAttributes);
            Assert.Equal(0, ((IArchiveRetainedFile)file).Observe(TestContext.Current.CancellationToken).DosAttributes);
        }
        finally
        {
            if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void A_reviewed_CAB_edit_projects_read_only_and_hidden_bits_to_null()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows native capture.");
        string root = Path.Combine(Path.GetTempPath(), "filecat-cab-attributes", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "edit");
        var ct = TestContext.Current.CancellationToken;
        try
        {
            File.WriteAllBytes(path, [1, 2, 3]);
            File.SetAttributes(path, FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.Archive);
            using var directory = WindowsArchiveDirectory.Open(root);
            using var ordinary = new ArchiveCapturedInputs();
            directory.CaptureSource(ordinary, 1, "edit", ct); ordinary.Seal(ct);
            Assert.Equal(0x23, Assert.Single(ordinary.Inputs).DosAttributes);
            using var projected = new ArchiveCapturedInputs();
            projected.SetCabEditDescriptor(new(new(new string('A', 64), "member", ArchiveMemberType.File, 0), 3, Sha([1, 2, 3])));
            directory.CaptureSource(projected, 1, "edit", ct); projected.Seal(ct);
            Assert.Null(Assert.Single(projected.Inputs).DosAttributes);
            Assert.Null(projected.Bindings[1].Reviewed.DosAttributes);
            projected.Bindings[1].File.Review(projected.Bindings[1].Reviewed, ct);
        }
        finally
        {
            if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
    }
}
