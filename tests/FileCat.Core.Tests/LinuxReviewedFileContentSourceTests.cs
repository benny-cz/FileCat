using FileCat.Core.FileSystem;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

public sealed class LinuxReviewedFileContentSourceTests
{
    [Fact]
    public void Same_bytes_and_timestamp_at_a_replaced_path_do_not_pass_the_reviewed_open()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("A held Linux source requires Linux."); return; }
        using var temp = new TempDir("/tmp");
        string path = temp.File("source.bin", "ORIGINAL");
        var files = new UnixFileOperations();
        var review = Assert.IsType<SourcePathReview>(SourcePathReview.Capture(path, files));
        string kept = Path.Join(temp.Path, "kept.bin");
        File.Move(path, kept);
        File.WriteAllText(path, "ORIGINAL");
        File.SetLastWriteTimeUtc(path, review.Info.ModifiedUtc);

        Assert.Throws<IOException>(() => new LinuxReviewedFileContentSource(path, review, files));
        Assert.Equal("ORIGINAL", File.ReadAllText(kept));
        Assert.Equal("ORIGINAL", File.ReadAllText(path));
    }

    [Fact]
    public void A_held_source_refuses_a_later_path_substitution_before_any_more_bytes_are_read()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("A held Linux source requires Linux."); return; }
        using var temp = new TempDir("/tmp");
        string path = temp.File("source.bin", "ORIGINAL");
        var files = new UnixFileOperations();
        var review = Assert.IsType<SourcePathReview>(SourcePathReview.Capture(path, files));
        using var source = new LinuxReviewedFileContentSource(path, review, files);
        Span<byte> first = stackalloc byte[1];
        Assert.Equal(1, source.Read(0, first));
        Assert.Equal((byte)'O', first[0]);

        string kept = Path.Join(temp.Path, "kept.bin");
        File.Move(path, kept);
        File.WriteAllText(path, "IMPOSTOR");
        File.SetLastWriteTimeUtc(path, review.Info.ModifiedUtc);

        Assert.Throws<IOException>(() => source.GetRevision());
        Assert.Equal("ORIGINAL", File.ReadAllText(kept));
        Assert.Equal("IMPOSTOR", File.ReadAllText(path));
    }
}
