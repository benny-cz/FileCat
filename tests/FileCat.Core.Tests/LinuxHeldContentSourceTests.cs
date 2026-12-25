using System.Text;
using FileCat.Core.FileSystem;

namespace FileCat.Core.Tests;

public sealed class LinuxHeldContentSourceTests
{
    [Fact]
    public void ReadDescriptorKeepsSelectedInodeWhenNameIsReplaced()
    {
        if (!OperatingSystem.IsLinux()) return;
        string root = Path.Combine(Path.GetTempPath(), "filecat-held-content-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string path = Path.Join(root, "selected.txt");
            File.WriteAllText(path, "original bytes", new UTF8Encoding(false));
            using var source = LinuxHeldContentSource.Open(path);
            Assert.True(source.IsStillNamed());
            string moved = Path.Join(root, "moved.txt");
            File.Move(path, moved);
            File.WriteAllText(path, "replacement", new UTF8Encoding(false));
            Assert.False(source.IsStillNamed());
            byte[] data = new byte[32];
            int read = source.Read(0, data);
            Assert.Equal("original bytes", Encoding.UTF8.GetString(data.AsSpan(0, read)));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void RefusesLinkComponentsAndNonRegularLeaf()
    {
        if (!OperatingSystem.IsLinux()) return;
        string root = Path.Combine(Path.GetTempPath(), "filecat-held-content-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string directory = Path.Join(root, "directory");
            Directory.CreateDirectory(directory);
            string path = Path.Join(directory, "selected.txt");
            File.WriteAllText(path, "data");
            string linkedFile = Path.Join(directory, "link.txt");
            File.CreateSymbolicLink(linkedFile, path);
            Assert.Throws<IOException>(() => LinuxHeldContentSource.Open(linkedFile));
            string linkedParent = Path.Join(root, "linked-parent");
            Directory.CreateSymbolicLink(linkedParent, directory);
            Assert.Throws<IOException>(() => LinuxHeldContentSource.Open(Path.Join(linkedParent, "selected.txt")));
            Assert.Throws<IOException>(() => LinuxHeldContentSource.Open(directory));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void RevisionDetectsSameSizeRewriteWithRestoredModificationTime()
    {
        if (!OperatingSystem.IsLinux()) return;
        string root = Path.Combine(Path.GetTempPath(), "filecat-held-content-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string path = Path.Join(root, "file.txt");
            File.WriteAllText(path, "first", new UTF8Encoding(false));
            using var source = LinuxHeldContentSource.Open(path);
            var before = source.GetRevision();
            DateTime modified = File.GetLastWriteTimeUtc(path);
            File.WriteAllText(path, "later", new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(path, modified);
            Assert.NotEqual(before, source.GetRevision());
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
