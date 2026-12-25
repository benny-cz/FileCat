using FileCat.Core.FileSystem;

namespace FileCat.Core.Tests;

/// <summary>
/// The mount point that holds a path, by name from the kernel's mount table (the terminal's per-mount check lanes; review
/// round 3, M4): never by touching the path, which a mount that stopped answering would hang. Since 1.1.0 it is a Linux
/// or macOS path's device key, the I/O lane of its listings and background work (docs/design/FILECAT_PER_MOUNT_QUEUES.md).
/// </summary>
public sealed class MountPointsTests
{
    private static MountTable FromMountInfo(string mountInfo) => new(() => MountPoints.ParseMountInfo(mountInfo), ignoreCase: false);

    private static MountTable FromPoints(params string[] points) =>
        new(() => [.. points.Select(point => new MountEntry(point))], ignoreCase: false);

    [Fact]
    public void The_longest_mount_point_above_a_path_is_chosen_by_whole_names()
    {
        string[] mounts = ["/", "/mnt", "/mnt/nfs", "/home", "/mnt/nfs2/"];
        Assert.Equal("/mnt/nfs", MountPoints.LongestPrefix(mounts, "/mnt/nfs/a/b"));
        Assert.Equal("/mnt/nfs", MountPoints.LongestPrefix(mounts, "/mnt/nfs"));
        Assert.Equal("/mnt/nfs2", MountPoints.LongestPrefix(mounts, "/mnt/nfs2/x"));
        Assert.Equal("/mnt", MountPoints.LongestPrefix(mounts, "/mnt/nfs-other/x"));
        Assert.Equal("/", MountPoints.LongestPrefix(mounts, "/tmp/x"));
        Assert.Equal("/", MountPoints.LongestPrefix([], "/tmp/x"));
    }

    [Fact]
    public void Mountinfo_lines_give_their_mount_points_with_octal_escapes_decoded()
    {
        string text = "22 1 8:1 / / rw,relatime shared:1 - ext4 /dev/sda1 rw\n" +
            "40 22 0:35 / /mnt/my\\040share rw,relatime - nfs host:/x rw\n" +
            "41 22 0:36 / /mnt/caf\\303\\251 rw - tmpfs tmpfs rw\n";
        var mounts = MountPoints.ParseMountInfo(text);
        Assert.Equal(["/", "/mnt/my share", "/mnt/caf" + (char)0x00E9], mounts.Select(mount => mount.Point));
        Assert.Equal(["ext4", "nfs", "tmpfs"], mounts.Select(mount => mount.Type));
    }

    [Fact]
    public void A_path_here_is_held_by_a_mount_point_above_it_or_by_none_on_windows()
    {
        if (OperatingSystem.IsWindows()) { Assert.Null(MountPoints.Containing(@"C:\x")); return; }
        string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd('/');
        string? mount = MountPoints.Containing(temp);
        Assert.NotNull(mount);
        Assert.True(mount == "/" || temp == mount || temp.StartsWith(mount + "/", StringComparison.Ordinal), mount);
        // A mount point every system has, so the table was read: an unreadable one falls back to "/" (review round 4, #12).
        if (OperatingSystem.IsLinux()) Assert.Equal("/proc", MountPoints.Containing("/proc/self/status"));
        if (OperatingSystem.IsMacOS()) Assert.Equal("/dev", MountPoints.Containing("/dev/null"));
    }

    [Fact]
    public void Nested_mounts_key_a_path_by_the_deepest_one_above_it()
    {
        var table = FromPoints("/", "/mnt", "/mnt/a", "/mnt/a/b", "/home");
        Assert.Equal("/mnt/a/b", table.KeyFor("/mnt/a/b/c/d.txt"));
        Assert.Equal("/mnt/a/b", table.KeyFor("/mnt/a/b"));
        Assert.Equal("/mnt/a/b", table.KeyFor("/mnt/a/b/"));
        // A sibling that shares the first letters is not inside the mount.
        Assert.Equal("/mnt/a", table.KeyFor("/mnt/a/bc"));
        Assert.Equal("/mnt/a", table.KeyFor("/mnt/a"));
        Assert.Equal("/mnt", table.KeyFor("/mnt/x"));
        Assert.Equal("/home", table.KeyFor("/home/u/docs"));
        Assert.Equal("/", table.KeyFor("/var/tmp"));
        Assert.Equal("/", table.KeyFor("/"));
        Assert.Equal("/mnt/a", table.MountOf("/mnt/a/bc"));
    }

    [Fact]
    public void Bind_mounts_and_mounts_stacked_on_one_point_are_keyed_by_where_they_are_mounted()
    {
        // A bind mount repeats a file system (the same device, 8:1) at another point, a folder's or a single file's; a
        // second mount over /mnt/stack hides the first. Each mount point is one lane, whatever it shows.
        var table = FromMountInfo(
            "22 1 8:1 / / rw,relatime shared:1 - ext4 /dev/sda1 rw\n" +
            "50 22 8:1 /srv/data /mnt/data rw,relatime shared:1 - ext4 /dev/sda1 rw\n" +
            "51 22 8:1 /etc/hosts /tmp/hosts rw,relatime - ext4 /dev/sda1 rw\n" +
            "60 22 0:40 / /mnt/stack rw - tmpfs tmpfs rw\n" +
            "61 60 0:41 / /mnt/stack rw - tmpfs tmpfs rw\n");
        Assert.Equal("/mnt/data", table.KeyFor("/mnt/data/reports/q4.txt"));
        // The same files by their own path are on the root mount: two lanes for one file system, never one lane for two.
        Assert.Equal("/", table.KeyFor("/srv/data/reports/q4.txt"));
        Assert.Equal("/tmp/hosts", table.KeyFor("/tmp/hosts"));
        Assert.Equal("/", table.KeyFor("/tmp/hostsfile"));
        Assert.Equal("/mnt/stack", table.KeyFor("/mnt/stack/x"));
        Assert.Equal(4, table.Snapshot().Count);
    }

    [Fact]
    public void Mount_points_with_spaces_tabs_backslashes_and_utf8_bytes_match_the_paths_they_hold()
    {
        var table = FromMountInfo(
            "22 1 8:1 / / rw - ext4 /dev/sda1 rw\n" +
            "40 22 0:35 / /mnt/my\\040share rw - nfs host:/x rw\n" +
            "41 22 0:36 / /mnt/tab\\011name rw - tmpfs tmpfs rw\n" +
            "42 22 0:37 / /mnt/back\\134slash rw - tmpfs tmpfs rw\n" +
            "43 22 0:38 / /media/u/caf\\303\\251\\040disk rw - vfat /dev/sdb1 rw\n" +
            // A name whose backslash is not an escape stays as written.
            "44 22 0:39 / /mnt/odd\\9 rw - tmpfs tmpfs rw\n");
        Assert.Equal("/mnt/my share", table.KeyFor("/mnt/my share/a b/c"));
        Assert.Equal("/", table.KeyFor("/mnt/my"));
        Assert.Equal("/mnt/tab\tname", table.KeyFor("/mnt/tab\tname/x"));
        Assert.Equal("/mnt/back\\slash", table.KeyFor("/mnt/back\\slash/f"));
        Assert.Equal("/media/u/caf" + (char)0x00E9 + " disk", table.KeyFor("/media/u/caf" + (char)0x00E9 + " disk/DCIM"));
        Assert.Equal("/mnt/odd\\9", table.KeyFor("/mnt/odd\\9/x"));
    }

    [Fact]
    public void An_unreadable_table_keys_every_path_on_the_root()
    {
        Assert.Equal("/", new MountTable(() => null, ignoreCase: false).KeyFor("/mnt/nfs/a"));
        Assert.Equal("/", new MountTable(() => throw new IOException("EMFILE"), ignoreCase: false).KeyFor("/mnt/nfs/a"));
        Assert.Equal("/", new MountTable(() => throw new UnauthorizedAccessException(), ignoreCase: false).MountOf("/mnt/nfs/a"));
        // A table without the root line still keys the rest of the paths on "/".
        Assert.Equal("/", FromPoints("/mnt/nfs").KeyFor("/home/u"));
    }

    [Fact]
    public void A_relative_or_dotted_path_is_keyed_by_the_place_it_names()
    {
        var table = FromPoints("/", "/mnt/a", "/mnt/b");
        Assert.Equal("/mnt/b", table.KeyFor("/mnt/a/../b/x"));
        Assert.Equal("/mnt/a", table.KeyFor("/mnt//a/./x"));
        Assert.Equal("/mnt/a", table.KeyFor("//mnt/a"));
        Assert.Equal("/", table.KeyFor("/mnt/a/.."));
        Assert.Equal("/mnt/b", table.KeyFor("/mnt/a/x/../../b/."));
        Assert.Equal("/", table.KeyFor("/../../mnt"));
        Assert.Equal("/mnt/a", table.KeyFor("/../mnt/a"));
        Assert.Equal("/", table.KeyFor("relative/mnt/a"));
        Assert.Equal("/", table.KeyFor(""));
        // Names that only start with dots are names.
        Assert.Equal("/", table.KeyFor("/mnt/a/../.b"));
        Assert.Equal("/mnt/a", table.KeyFor("/mnt/a/..b"));
    }

    [Fact]
    public void Macos_names_match_in_any_case_and_either_unicode_form()
    {
        string composed = "/Volumes/Caf" + (char)0x00E9;
        string decomposed = "/Volumes/Cafe" + (char)0x0301;
        var mac = new MountTable(() => [new("/"), new("/Volumes/Backup"), new(composed)], ignoreCase: true);
        Assert.Equal("/Volumes/Backup", mac.KeyFor("/volumes/BACKUP/x"));
        Assert.Equal(composed, mac.KeyFor(decomposed + "/x"));
        Assert.Equal(composed, mac.KeyFor(composed.ToLowerInvariant() + "/x"));
        // Linux names are exact.
        var linux = new MountTable(() => [new("/"), new("/mnt/Backup")], ignoreCase: false);
        Assert.Equal("/", linux.KeyFor("/mnt/backup/x"));
        Assert.Equal("/mnt/Backup", linux.KeyFor("/mnt/Backup/x"));
    }

    [Fact]
    public void Each_share_on_a_gvfs_mount_is_a_lane_of_its_own()
    {
        const string gvfs = "/run/user/1000/gvfs";
        var table = FromMountInfo("22 1 8:1 / / rw - ext4 /dev/sda1 rw\n" +
            "90 30 0:52 / /run/user/1000/gvfs rw,nosuid,nodev,relatime - fuse.gvfsd-fuse gvfsd-fuse rw,user_id=1000,group_id=1000\n");
        string first = gvfs + "/smb-share:server=nas,share=media";
        string second = gvfs + "/smb-share:server=nas,share=backup";
        Assert.Equal(first, table.KeyFor(first + "/films/a.mkv"));
        Assert.Equal(first, table.KeyFor(first));
        Assert.Equal(second, table.KeyFor(second + "/x"));
        Assert.Equal(gvfs, table.KeyFor(gvfs));
        Assert.Equal(gvfs, table.MountOf(first + "/films"));
        // A share's rows get the one key the share's first row made.
        Assert.Same(table.KeyFor(first + "/a"), table.KeyFor(first + "/b/c"));
    }

    [Fact]
    public void The_table_is_read_once_then_again_off_the_asking_thread_when_two_seconds_old()
    {
        long now = 1_000;
        int reads = 0;
        string[] mounts = ["/", "/mnt/a"];
        var queued = new List<Action>();
        var table = new MountTable(() => { reads++; return [.. mounts.Select(point => new MountEntry(point))]; }, ignoreCase: false,
            clock: () => now, schedule: queued.Add);
        Assert.Equal("/mnt/a", table.KeyFor("/mnt/a/x"));
        Assert.Equal(1, reads);
        mounts = ["/", "/mnt/a", "/mnt/a/x"];
        now += MountTable.RefreshMilliseconds - 1;
        Assert.Equal("/mnt/a", table.KeyFor("/mnt/a/x"));
        Assert.Empty(queued);
        now += 1;
        // Stale: the lookups answer from the table they have, and only one re-read is asked for, not run on this thread.
        for (int i = 0; i < 5; i++) Assert.Equal("/mnt/a", table.KeyFor("/mnt/a/x"));
        Assert.Single(queued);
        Assert.Equal(1, reads);
        queued[0]();
        Assert.Equal(2, reads);
        Assert.Equal("/mnt/a/x", table.KeyFor("/mnt/a/x/y"));
        Assert.Single(queued);
    }

    [Fact]
    public void A_failed_re_read_keeps_the_table_read_before_it()
    {
        long now = 0;
        MountEntry[]? mounts = [new("/"), new("/mnt/nfs")];
        var table = new MountTable(() => mounts, ignoreCase: false, clock: () => now, schedule: work => work());
        Assert.Equal("/mnt/nfs", table.KeyFor("/mnt/nfs/a"));
        // Unreadable for a moment (out of descriptors, say): the paths stay on the lanes they had.
        mounts = null;
        now += MountTable.RefreshMilliseconds;
        Assert.Equal("/mnt/nfs", table.KeyFor("/mnt/nfs/a"));
        Assert.Equal("/mnt/nfs", table.KeyFor("/mnt/nfs/a"));
        // Read again with the mount gone: work asked for from then on is on the root (the lookup that finds the table
        // stale still answers from it); work already queued keeps the key it was queued with.
        mounts = [new("/")];
        now += MountTable.RefreshMilliseconds;
        Assert.Equal("/mnt/nfs", table.KeyFor("/mnt/nfs/a"));
        Assert.Equal("/", table.KeyFor("/mnt/nfs/a"));
    }

    [Fact]
    public void A_lookup_makes_no_string()
    {
        var table = new MountTable(() => [.. Enumerable.Range(0, 2000).Select(i => new MountEntry("/srv/vol" + i)), new("/"), new("/mnt/a")],
            ignoreCase: false, clock: static () => 0);
        const string path = "/mnt/a/deep/folder/with/many/names/file.txt";
        string key = table.KeyFor(path);
        for (int i = 0; i < 100; i++) _ = table.KeyFor(path);
        long allocated = long.MaxValue;
        for (int sample = 0; sample < 3; sample++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10_000; i++) _ = table.KeyFor(path);
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        Assert.Equal("/mnt/a", key);
        // GetDeviceKey runs per drawn row on the UI thread. Measure a stable table and ignore tiered-JIT noise.
        Assert.True(allocated < 1024, $"{allocated} bytes allocated by 10,000 lookups");
    }

    [Fact]
    public void A_device_key_is_the_paths_mount_on_linux_and_macos_and_unchanged_on_windows()
    {
        Assert.Equal("local", PathUtil.GetDeviceKey("relative/path"));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("C:", PathUtil.GetDeviceKey(@"c:\Users\x"));
            Assert.Equal(@"\\SERVER", PathUtil.GetDeviceKey(@"\\server\share\x"));
            Assert.Equal("D:", PathUtil.GetDeviceKey("D:/data"));
            return;
        }
        string temp = Path.GetFullPath(Path.GetTempPath());
        Assert.Equal(MountPoints.Containing(temp), PathUtil.GetDeviceKey(temp));
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal("/proc", PathUtil.GetDeviceKey("/proc/self/status"));
            Assert.Equal("/proc", PathUtil.GetDeviceKey("/tmp/../proc/self"));
            // A Unix path that starts with two separators is the same place as with one, not a server.
            Assert.Equal("/proc", PathUtil.GetDeviceKey("//proc/self"));
        }
        if (OperatingSystem.IsMacOS()) Assert.Equal("/dev", PathUtil.GetDeviceKey("/dev/null"));
    }

    [Fact]
    public void A_volumes_device_key_is_its_mount_by_whole_names()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Unix mount points."); return; }
        var files = new PortableFileOperations();
        string temp = Path.GetFullPath(Path.GetTempPath());
        Assert.Equal(PathUtil.GetDeviceKey(temp), files.GetVolumeInfo(temp).DeviceKey);
        string mount = OperatingSystem.IsLinux() ? "/proc" : "/dev";
        Assert.Equal(mount, files.GetVolumeInfo(mount + "/self").DeviceKey);
        // A folder whose name only starts with a mount point's is not on that mount (it was, by prefix, before 1.1.0).
        Assert.Equal("/", files.GetVolumeInfo(mount + "-filecat-not-a-mount/x").DeviceKey);
    }
}
