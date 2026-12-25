using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Network;
using FileCat.Core.Platform;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

/// <summary>What changes for FileCat inside its own Flatpak, where only files are the system's.</summary>
public sealed class FlatpakSandboxTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly IDisposable _sandbox = FlatpakSandbox.Assume(true);

    public void Dispose()
    {
        _sandbox.Dispose();
        _dir.Dispose();
    }

    [Theory]
    [InlineData("/usr", "/usr")]
    [InlineData("/etc/ssh", "/etc")]
    [InlineData("/var/log", "/var")]
    [InlineData("/run/user/1000", "/run")]
    [InlineData("/tmp", "/tmp")]
    [InlineData("/", null)]
    [InlineData("/home/ann/src", null)]
    [InlineData("/usrlocal", null)]
    [InlineData("/opt/tool", null)]
    [InlineData("/mnt/data", null)]
    [InlineData("/var/home/ann", null)] // the home folder of an image-based system
    [InlineData("/var/home/ann/Documents", null)]
    [InlineData("/run/media/ann/USB", null)]
    [InlineData("/run/user/1000/gvfs/smb-share:server=nas,share=films", null)]
    [InlineData("/run/user/1000/doc/1a2b", null)]
    [InlineData("/var/mnt/tools", null)] // the system's /mnt on such a system
    [InlineData("/var/media", null)]
    [InlineData("/var/cache/fontconfig", "/var")] // Flatpak mounts the app's own folders here
    [InlineData("/var/tmp", "/var")]
    [InlineData("/var/mntother", "/var")]
    public void A_folder_of_the_sandbox_says_that_it_is_not_the_systems(string path, string? named)
    {
        string[] mounts = ["/", "/var/home", "/var/mnt", "/var/media", "/var/cache", "/var/config", "/var/data", "/var/tmp", "/run/media"];
        string MountOf(string of) => MountPoints.LongestPrefix(mounts, of);
        string? note = FlatpakSandbox.OwnFolderNote(path, "/var/home/ann", MountOf);
        if (named is null) Assert.Null(note);
        else Assert.Equal($"FileCat's Flatpak has a {named} of its own: this is not the system's.", note);
        using (FlatpakSandbox.Assume(false)) Assert.Null(FlatpakSandbox.OwnFolderNote(path, "/var/home/ann", MountOf));
    }

    [Fact]
    public async Task A_listing_of_such_a_folder_carries_the_note()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("Flatpak is Linux's.");
        var sink = new NoteSink();
        await new LocalFileSystemProvider().EnumerateAsync(Location.FileSystem("/usr"), sink, TestContext.Current.CancellationToken);
        Assert.Equal(["FileCat's Flatpak has a /usr of its own: this is not the system's."], sink.Notes);
        Assert.True(sink.Entries > 0);
    }

    [Fact]
    public void The_desktops_own_folders_come_from_its_own_settings()
    {
        string config = _dir.Dir("config"), desktop = _dir.Dir("Plocha");
        File.WriteAllText(Path.Combine(config, "user-dirs.dirs"),
            $"# made by the desktop\nXDG_DESKTOP_DIR=\"{desktop}\"\nXDG_DOCUMENTS_DIR=\"$HOME/filecat-no-such-folder\"\n");
        // Flatpak sets these two; nothing outside this class reads them.
        Environment.SetEnvironmentVariable("HOST_XDG_CONFIG_HOME", config);
        Environment.SetEnvironmentVariable("HOST_XDG_DATA_HOME", _dir.Dir("data"));
        try
        {
            Assert.Equal(config, FlatpakSandbox.DesktopConfigHome);
            Assert.Equal(Path.Combine(_dir.Path, "data"), FlatpakSandbox.DesktopDataHome);
            if (Path.IsPathFullyQualified(desktop)) Assert.Equal(desktop, FlatpakSandbox.UserFolder(Environment.SpecialFolder.DesktopDirectory));
            // As .NET answers: nothing for a folder that is not there.
            Assert.Equal("", FlatpakSandbox.UserFolder(Environment.SpecialFolder.MyDocuments));
            using (FlatpakSandbox.Assume(false))
            {
                Assert.Equal(Environment.GetEnvironmentVariable("XDG_DATA_HOME"), FlatpakSandbox.DesktopDataHome);
                Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), FlatpakSandbox.UserFolder(Environment.SpecialFolder.MyDocuments));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOST_XDG_CONFIG_HOME", null);
            Environment.SetEnvironmentVariable("HOST_XDG_DATA_HOME", null);
        }
    }

    [Fact]
    public void Trash_goes_to_the_desktops_own_and_never_to_a_part_of_a_volume()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("Flatpak is Linux's.");
        // The home trash is the desktop's, not one in the app's folder, where XDG_DATA_HOME points.
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Environment.SetEnvironmentVariable("HOST_XDG_DATA_HOME", null);
        Assert.Equal(Path.Combine(home, ".local", "share", "Trash"), UnixTrash.For(Path.Combine(home, "no-such-file"))?.Root);

        // One folder of the system's volume, bound to its own place by the sandbox; whole volumes; a Btrfs subvolume.
        var mounts = MountPoints.ParseMountInfo("""
            500 480 8:2 / / rw,relatime - tmpfs tmpfs rw
            501 500 8:2 /opt /opt rw,relatime master:1 - ext4 /dev/sda2 rw
            502 500 8:17 / /mnt/data rw,relatime master:2 - xfs /dev/sdb1 rw
            503 500 0:44 /@photos /mnt/photos rw,relatime - btrfs /dev/sdc1 rw,subvol=/@photos
            504 500 0:44 /@photos/2026 /srv/photos rw,relatime - btrfs /dev/sdc1 rw,subvol=/@photos
            """.ReplaceLineEndings("\n"));
        ulong? Inode(string point) => point == "/mnt/photos" ? 256ul : 1042ul;
        Assert.Equal([("/", true), ("/opt", false), ("/mnt/data", true), ("/mnt/photos", true), ("/srv/photos", false)],
            mounts.Select(mount => (mount.Point, MountPoints.IsWholeVolume(mount, Inode))));
        Assert.True(MountPoints.IsWholeVolume("/proc"));
        Assert.False(MountPoints.IsWholeVolume("/no-such-mount"));
    }

    [Theory]
    [InlineData("/home/ann", "/home")]
    [InlineData("/home/ann", "/home/ann")]
    [InlineData("/var/home/ann", "/var/home")] // an image-based system
    [InlineData("/var/home/ann", "/var/home/ann")]
    [InlineData("/srv/ann", "/")] // in no mount of its own
    public void Computer_lists_the_mount_with_the_home_folder_wherever_it_is(string homeFolder, string home)
    {
        // The sandbox's mounts: single folders of the system's volume, whole volumes, and what is nobody's volume.
        string[] mounts = ["/app", "/dev/shm", "/media", "/mnt", "/proc", "/run/media", "/usr", "/var/cache", "/var/mnt"];
        string[] volumes = ["/", "/mnt/usb", "/run/media/ann/disk", "/var/mnt/data"];
        Assert.Equal(volumes.Append(home).Distinct().Order(StringComparer.Ordinal),
            ComputerProvider.SandboxRoots([.. mounts.Concat(volumes).Append(home).Distinct().Order(StringComparer.Ordinal)], homeFolder,
                root => volumes.Contains(root) || root == "/proc"));
    }

    [Fact]
    public void Computer_lists_the_mount_with_the_home_folder_also_when_HOME_names_it_through_a_link()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/dev/shm")) Assert.Skip("This needs a second volume to link to.");
        using var own = new TempDir();
        string other = Path.Combine("/dev/shm", "filecat-home-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(other);
        try
        {
            string link = Path.Combine(own.Path, "home");
            File.CreateSymbolicLink(link, other);
            Assert.Equal(["/", "/dev/shm"], ComputerProvider.SandboxRoots(["/", "/dev/shm", "/usr"], link, _ => false));
        }
        finally { Directory.Delete(other); }
    }

    [Fact]
    public async Task Computer_lists_the_volume_with_the_home_folder_and_a_root_without_a_size()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("Flatpak is Linux's.");
        var drives = await new ComputerProvider().QueryDrivesAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var root = Assert.Single(drives, drive => drive.RootPath == "/");
        Assert.Equal(("FileCat's Flatpak", -1L), (root.Label, root.TotalBytes)); // its size would be the memory's
        string? home = MountPoints.Containing(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        Assert.Contains(drives, drive => drive.RootPath == home);
        Assert.All(drives, drive => Assert.True(drive.RootPath == "/" || drive.RootPath == home || MountPoints.IsWholeVolume(drive.RootPath)));
    }

    [Fact]
    public async Task What_needs_the_systems_programs_or_accounts_is_off_with_a_reason()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("Flatpak is Linux's.");
        var shell = Assert.IsType<FlatpakShellServices>(new PortablePlatform().Shell);
        Assert.Null(shell.FileApplications);
        Assert.True(shell.AsksForProgram);
        Assert.Equal("Terminals are unavailable in FileCat's Flatpak, which cannot start the system's programs.",
            Assert.Throws<IOException>(() => shell.OpenTerminal("/", "")).Message);
        Assert.Throws<IOException>(() => shell.RunInTerminal("/", "true", ""));

        var ownership = new UnixOwnership();
        Assert.False(ownership.IsSupported);
        Assert.Contains("every other account as nobody", ownership.ReadOwner("/").Reason);

        // Never the runtime's own gio or smbclient: a server that would answer is not asked.
        string advice = (await Assert.ThrowsAsync<IOException>(() => SmbTools.ListSharesAsync("127.0.0.1", null, TestContext.Current.CancellationToken))).Message;
        Assert.Contains("Open the share in your desktop's file manager", advice);
        Assert.Equal(advice, (await Assert.ThrowsAsync<IOException>(() =>
            SmbTools.MountWithGvfsAsync("127.0.0.1", "films", null, TestContext.Current.CancellationToken))).Message);

        using (FlatpakSandbox.Assume(false))
        {
            Assert.IsType<PortableShellServices>(new PortablePlatform().Shell);
            Assert.Equal(new UnixOwnership().IsSupported, System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64);
        }
    }

    [Fact]
    public void Running_copies_share_one_folder()
    {
        string runtime = _dir.Dir("runtime");
        string? Variable(string name) => name switch { "XDG_RUNTIME_DIR" => runtime, "FLATPAK_ID" => "eu.filecat.FileCat", _ => null };
        Assert.Null(FlatpakSandbox.FindSharedRuntimeFolder(Variable));
        string shared = _dir.Dir("runtime/app/eu.filecat.FileCat");
        Assert.Equal(Path.GetFullPath(shared), Path.GetFullPath(FlatpakSandbox.FindSharedRuntimeFolder(Variable)!));
        Assert.Null(FlatpakSandbox.FindSharedRuntimeFolder(name => name == "FLATPAK_ID" ? null : Variable(name)));
    }

    private sealed class NoteSink : IEnumerationSink
    {
        public List<string> Notes { get; } = [];
        public int Entries { get; private set; }
        public void AddBatch(ReadOnlySpan<EntryData> entries) => Entries += entries.Length;
        public void ReportIssue(LocalizedText message) => Notes.Add("issue: " + message);
        public void ReportNote(LocalizedText message) => Notes.Add(message.ToString());
    }
}
