using FileCat.Core.FileSystem;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class LinuxGuardedPrivateDirectoriesTests
{
    [Fact]
    public void Guarded_default_layout_resolves_inside_an_isolated_home()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The guarded layout requires Linux."); return; }
        string? isolatedHome = Environment.GetEnvironmentVariable("FILECAT_TEST_GUARDED_DEFAULT_ROOT");
        if (isolatedHome is null)
        { Assert.Skip("Run this fixture with a disposable HOME and FILECAT_TEST_GUARDED_DEFAULT_ROOT."); return; }
        Assert.True(Path.IsPathFullyQualified(isolatedHome));
        var paths = AppPaths.ResolveGuardedLinux("guarded-default-test");
        foreach (string folder in new[] { paths.SettingsDirectory, paths.LocalDirectory,
            paths.JournalDirectory, paths.ListingScratchDirectory })
        {
            Assert.StartsWith(isolatedHome + '/', folder, StringComparison.Ordinal);
            Assert.Equal(0x1c0u, UnixFiles.Stat(folder)?.Mode);
        }
        Assert.NotEqual(paths.SettingsDirectory, paths.LocalDirectory);
    }

    [Fact]
    public void Guarded_data_layout_creates_private_state_under_the_selected_root()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The guarded layout requires Linux."); return; }
        string root = Path.Join("/tmp", "filecat-guarded-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var paths = AppPaths.ResolveGuardedLinux("guarded-test", root);
            foreach (string folder in new[] { paths.SettingsDirectory, paths.LocalDirectory,
                paths.JournalDirectory, paths.LogDirectory, paths.CacheDirectory, paths.TempDirectory,
                paths.WorkspacesDirectory, paths.ListingScratchDirectory, paths.HexRecoveryDirectory })
            {
                Assert.True(Directory.Exists(folder));
                Assert.Equal(0x1c0u, UnixFiles.Stat(folder)?.Mode);
                Assert.StartsWith(root + '/', folder, StringComparison.Ordinal);
            }
            Assert.Empty(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void A_swapped_parent_does_not_redirect_startup_directory_creation()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The guarded layout requires Linux."); return; }
        string root = Path.Join("/tmp", "filecat-guarded-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string parent = Path.Join(root, "parent"), moved = Path.Join(root, "moved"), outside = Path.Join(root, "outside");
        try
        {
            Directory.CreateDirectory(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.CreateDirectory(outside);
            Assert.ThrowsAny<IOException>(() => LinuxGuardedPrivateDirectories.Ensure(Path.Join(parent, "child"),
                creating =>
                {
                    if (creating != Path.Join(parent, "child")) return;
                    Directory.Move(parent, moved);
                    Directory.CreateSymbolicLink(parent, outside);
                }));
            Assert.True(Directory.Exists(Path.Join(moved, "child")));
            Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        }
        finally
        {
            if (new DirectoryInfo(parent).LinkTarget is not null) File.Delete(parent);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void A_link_in_an_existing_state_path_refuses_without_writing_its_target()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The guarded layout requires Linux."); return; }
        string root = Path.Join("/tmp", "filecat-guarded-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string outside = Path.Join(root, "outside"), link = Path.Join(root, "link");
        try
        {
            Directory.CreateDirectory(outside);
            Directory.CreateSymbolicLink(link, outside);
            Assert.ThrowsAny<IOException>(() => LinuxGuardedPrivateDirectories.Ensure(Path.Join(link, "child")));
            Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        }
        finally
        {
            File.Delete(link);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void A_cooperating_creation_of_the_same_private_leaf_is_accepted()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The guarded layout requires Linux."); return; }
        string root = Path.Join("/tmp", "filecat-guarded-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string child = Path.Join(root, "child");
            LinuxGuardedPrivateDirectories.Ensure(child, creating =>
            {
                if (creating == child)
                    Directory.CreateDirectory(child, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                        UnixFileMode.UserExecute);
            });
            Assert.Equal(0x1c0u, UnixFiles.Stat(child)?.Mode);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
