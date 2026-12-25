using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

public sealed class LinuxPinnedScratchDirectoryTests
{
    [Fact]
    public void Listing_spill_stays_on_held_directory_when_its_name_is_replaced()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The held scratch fixture requires Linux ext4."); return; }
        string root = Path.Join("/tmp", "filecat-listing-scratch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string scratch = Path.Join(root, "scratch"), heldName = Path.Join(root, "held"), outside = Path.Join(root, "outside");
        try
        {
            Directory.CreateDirectory(scratch, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.CreateDirectory(outside);
            using var pinned = LinuxPinnedScratchDirectory.Open(scratch);
            using (var first = new EntryStore(pinned.HeldPath, 1))
            {
                first.Append(new EntryData("before.bin", EntryKind.File, 4));
                Assert.True(first.IsSpilled);
                Assert.Equal("before.bin", first[0].Name);
            }
            Assert.Empty(Directory.EnumerateFileSystemEntries(scratch));
            Directory.Move(scratch, heldName);
            Directory.CreateSymbolicLink(scratch, outside);
            Assert.Throws<IOException>(pinned.VerifyNamed);
            using (var second = new EntryStore(pinned.HeldPath, 1))
            {
                second.Append(new EntryData("after.bin", EntryKind.File, 5));
                Assert.True(second.IsSpilled);
                Assert.Equal("after.bin", second[0].Name);
                using var order = ExternalViewBuilder.Sort(second, 1, new SortSpec(), null,
                    pinned.HeldPath, CancellationToken.None);
                using var view = ExternalViewBuilder.BuildView(second, 1, order, null, true,
                    pinned.HeldPath, CancellationToken.None);
                Assert.Equal(0, view.GetStoreIndex(0));
                Assert.NotEmpty(Directory.EnumerateFileSystemEntries(heldName));
                Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
            }
            Assert.Empty(Directory.EnumerateFileSystemEntries(heldName));
            Assert.Throws<IOException>(() => LinuxPinnedScratchDirectory.Open(scratch));
            Assert.Throws<IOException>(pinned.RemoveEmptyNamed);
            Assert.Equal(outside, new DirectoryInfo(scratch).LinkTarget);
        }
        finally
        {
            if (new DirectoryInfo(scratch).LinkTarget is not null) File.Delete(scratch);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Empty_retirement_refuses_a_name_replaced_just_before_set_aside()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The held scratch fixture requires Linux ext4."); return; }
        string root = Path.Join("/tmp", "filecat-listing-retire-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string scratch = Path.Join(root, "scratch"), heldName = Path.Join(root, "held"), outside = Path.Join(root, "outside");
        try
        {
            Directory.CreateDirectory(scratch, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.CreateDirectory(outside);
            using var pinned = LinuxPinnedScratchDirectory.Open(scratch);
            Assert.Throws<IOException>(() => pinned.RemoveEmptyNamedCore(() =>
            {
                Directory.Move(scratch, heldName);
                Directory.CreateSymbolicLink(scratch, outside);
            }));
            Assert.Equal(outside, new DirectoryInfo(scratch).LinkTarget);
            Assert.True(Directory.Exists(heldName));
            Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        }
        finally
        {
            if (new DirectoryInfo(scratch).LinkTarget is not null) File.Delete(scratch);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Empty_held_scratch_can_be_retired_without_leaving_a_name()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The held scratch fixture requires Linux ext4."); return; }
        string root = Path.Join("/tmp", "filecat-listing-retire-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string scratch = Path.Join(root, "scratch");
            Directory.CreateDirectory(scratch, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var pinned = LinuxPinnedScratchDirectory.Open(scratch);
            pinned.RemoveEmptyNamed();
            Assert.False(Directory.Exists(scratch));
            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }
        finally { Directory.Delete(root); }
    }

    [Fact]
    public void New_session_scratch_is_created_under_a_held_parent()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The held scratch fixture requires Linux ext4."); return; }
        string root = Path.Join("/tmp", "filecat-listing-create-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            using var pinned = LinuxPinnedScratchDirectory.Create(root, "session");
            pinned.VerifyNamed();
            Assert.Equal(UnixFiles.Stat(Path.Join(root, "session"))?.Identity,
                UnixFiles.Stat(pinned.HeldPath, followLinks: true)?.Identity);
            pinned.RemoveEmptyNamed();
            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }
        finally { Directory.Delete(root); }
    }

    [Fact]
    public void Parent_swap_during_creation_does_not_write_through_the_replacement()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The held scratch fixture requires Linux ext4."); return; }
        string root = Path.Join("/tmp", "filecat-listing-create-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string parent = Path.Join(root, "parent"), moved = Path.Join(root, "moved"), outside = Path.Join(root, "outside");
        try
        {
            Directory.CreateDirectory(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.CreateDirectory(outside);
            Assert.Throws<IOException>(() => LinuxPinnedScratchDirectory.CreateCore(parent, "session", () =>
            {
                Directory.Move(parent, moved);
                Directory.CreateSymbolicLink(parent, outside);
            }));
            Assert.True(Directory.Exists(Path.Join(moved, "session")));
            Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        }
        finally
        {
            if (new DirectoryInfo(parent).LinkTarget is not null) File.Delete(parent);
            Directory.Delete(root, recursive: true);
        }
    }
}
