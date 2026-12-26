using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class LinuxEcryptfsSourceResolutionTests
{
    [Fact]
    public void Lower_source_accepts_only_a_pinned_final_absolute_symlink()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "Linux no-follow source opens are required.");
        if (!OperatingSystem.IsLinux()) return;

        string root = Path.Combine(Path.GetTempPath(), "filecat-ecryptfs-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string lower = Path.Combine(root, "lower");
            Directory.CreateDirectory(lower);
            string link = Path.Combine(root, "source");
            File.CreateSymbolicLink(link, lower);

            var source = LinuxEcryptfsStateBinding.OpenLowerSource(link);
            using (source.Lower)
            using (source.Link)
            {
                Assert.Equal(lower, source.Path);
                Assert.NotNull(source.Link);
                Assert.NotNull(source.LinkIdentity);
                Assert.NotNull(source.LinkMountId);
            }

            var direct = LinuxEcryptfsStateBinding.OpenLowerSource(lower);
            using (direct.Lower)
            {
                Assert.Equal(lower, direct.Path);
                Assert.Null(direct.Link);
            }

            string relative = Path.Combine(root, "relative");
            File.CreateSymbolicLink(relative, "lower");
            Assert.Throws<IOException>(() => LinuxEcryptfsStateBinding.OpenLowerSource(relative));

            string ancestor = Path.Combine(root, "ancestor");
            Directory.CreateSymbolicLink(ancestor, root);
            Assert.Throws<IOException>(() => LinuxEcryptfsStateBinding.OpenLowerSource(Path.Combine(ancestor, "lower")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
