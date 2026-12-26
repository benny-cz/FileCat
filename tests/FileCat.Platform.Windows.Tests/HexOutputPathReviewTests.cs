using System.Text.Json;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;

namespace FileCat.Platform.Windows.Tests;

public sealed class HexOutputPathReviewTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Linux_reviewed_output_refuses_a_replaced_parent_without_writing_either_directory(bool patch)
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "This native output check needs Linux ext4.");
        string root = Directory.CreateTempSubdirectory("filecat-hex-output-").FullName;
        string source = Path.Join(root, "source.bin");
        string selected = Directory.CreateDirectory(Path.Join(root, "selected")).FullName;
        string moved = Path.Join(root, "moved");
        string target = Path.Join(selected, patch ? "change.json" : "copy.bin");
        File.WriteAllBytes(source, [0x41, 0x42, 0x43]);
        try
        {
            using var file = new ProtectedHexFile(source);
            using var overlay = new HexPatchOverlay(file);
            overlay.Write(1, [0xEE]);
            using var review = patch ? HexPatchExport.Prepare(file, overlay, target)
                : HexSaveAs.Prepare(file, overlay, target);
            Assert.NotNull(review.ReviewedDestination);
            Directory.Move(selected, moved);
            Directory.CreateDirectory(selected);
            var error = Assert.Throws<IOException>(() =>
            {
                if (patch) HexPatchExport.Export(review, TestContext.Current.CancellationToken);
                else HexSaveAs.CreateNew(review, TestContext.Current.CancellationToken);
            });
            Assert.Contains("reviewed output directory changed", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(Directory.EnumerateFileSystemEntries(selected));
            Assert.Empty(Directory.EnumerateFileSystemEntries(moved));
            Assert.Equal(new byte[] { 0x41, 0x42, 0x43 }, File.ReadAllBytes(source));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Linux_patch_export_claims_only_the_reviewed_name_with_exact_ranges()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "This native output check needs Linux ext4.");
        string root = Directory.CreateTempSubdirectory("filecat-hex-patch-").FullName;
        string source = Path.Join(root, "source.bin");
        string output = Directory.CreateDirectory(Path.Join(root, "output")).FullName;
        string patch = Path.Join(output, "change.json");
        File.WriteAllBytes(source, [0x41, 0x42, 0x43]);
        try
        {
            using var file = new ProtectedHexFile(source);
            using var overlay = new HexPatchOverlay(file);
            overlay.Write(1, [0xEE]);
            using var review = HexPatchExport.Prepare(file, overlay, patch);
            Assert.Equal(1, HexPatchExport.Export(review, TestContext.Current.CancellationToken));
            using var json = JsonDocument.Parse(File.ReadAllBytes(patch));
            var range = Assert.Single(json.RootElement.GetProperty("ranges").EnumerateArray());
            Assert.Equal(1, range.GetProperty("offset").GetInt64());
            Assert.Equal("Qg==", range.GetProperty("originalBase64").GetString());
            Assert.Equal("7g==", range.GetProperty("replacementBase64").GetString());
            Assert.Single(Directory.EnumerateFileSystemEntries(output));
            Assert.Equal(new byte[] { 0x41, 0x42, 0x43 }, File.ReadAllBytes(source));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Linux_save_as_never_publishes_when_the_source_origin_mark_cannot_be_copied()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "This native output check needs Linux ext4.");
        string root = Directory.CreateTempSubdirectory("filecat-hex-origin-").FullName;
        string source = Path.Join(root, "source.bin");
        string output = Directory.CreateDirectory(Path.Join(root, "output")).FullName;
        string copy = Path.Join(output, "copy.bin");
        File.WriteAllBytes(source, [0x41, 0x42, 0x43]);
        try
        {
            // A present but unusable origin value must not produce an unmarked edited derivative.
            Assert.True(Xattr.Set(source, UnixFileOperations.OriginAttribute, " "));
            using var file = new ProtectedHexFile(source);
            using var overlay = new HexPatchOverlay(file);
            overlay.Write(1, [0xEE]);
            var error = Assert.Throws<IOException>(() =>
                HexSaveAs.CreateNew(file, overlay, copy, TestContext.Current.CancellationToken));
            Assert.Contains("origin mark could not be kept", error.Message, StringComparison.Ordinal);
            Assert.Empty(Directory.EnumerateFileSystemEntries(output));
            Assert.Equal(new byte[] { 0x41, 0x42, 0x43 }, File.ReadAllBytes(source));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
