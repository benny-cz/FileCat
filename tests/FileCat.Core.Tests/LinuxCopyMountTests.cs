using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;

namespace FileCat.Core.Tests;

public sealed class LinuxCopyMountTests
{
    [Fact]
    public void Reviewed_destination_refuses_a_child_on_another_mount()
    {
        if (!OperatingSystem.IsLinux()) return;
        ulong? root = UnixFiles.LinuxMountId("/");
        ulong? proc = UnixFiles.LinuxMountId("/proc");
        Assert.NotNull(root);
        Assert.NotNull(proc);
        Assert.NotEqual(root, proc);

        var files = new PortableFileOperations();
        var review = DestinationPathReview.Capture("/", files, () => { });
        Assert.Equal(root, review.MountId);
        Assert.Equal(proc, SourcePathReview.Capture("/proc/version", files)?.MountId);
        var known = new Dictionary<string, FileIdentity>();
        Assert.Throws<IOException>(() => LinuxCopyArtifact.BindExistingDirectory(review, "/proc", known));
        Assert.Empty(known);
    }
}
