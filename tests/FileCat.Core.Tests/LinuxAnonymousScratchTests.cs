using FileCat.Core.FileSystem;

namespace FileCat.Core.Tests;

public sealed class LinuxAnonymousScratchTests
{
    [Fact]
    public void Scratch_stage_has_no_name_and_refuses_a_link_or_shared_directory()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The unnamed scratch fixture requires Linux ext4."); return; }
        string root = Path.Join("/tmp", "filecat-anonymous-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string privateFolder = Path.Join(root, "private"), link = Path.Join(root, "linked"), shared = Path.Join(root, "shared");
            Directory.CreateDirectory(privateFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.CreateDirectory(shared);
            File.SetUnixFileMode(shared, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute);
            Directory.CreateSymbolicLink(link, privateFolder);
            using (var stage = LinuxAnonymousScratch.Open(privateFolder))
            {
                Assert.True(UnixFiles.Stat(stage) is { IsRegular: true, LinkCount: 0 });
                RandomAccess.Write(stage, "held bytes"u8, 0);
                byte[] read = new byte[10];
                Assert.Equal(10, RandomAccess.Read(stage, read, 0));
                Assert.Equal("held bytes"u8.ToArray(), read);
                Assert.Empty(Directory.EnumerateFileSystemEntries(privateFolder));
            }
            Assert.Empty(Directory.EnumerateFileSystemEntries(privateFolder));
            Assert.Throws<IOException>(() => LinuxAnonymousScratch.Open(link));
            Assert.Throws<IOException>(() => LinuxAnonymousScratch.Open(shared));
            Assert.Empty(Directory.EnumerateFileSystemEntries(shared));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
