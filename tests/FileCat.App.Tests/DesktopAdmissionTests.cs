using Avalonia.Headless.XUnit;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.App.Services;

namespace FileCat.App.Tests;

public sealed class DesktopAdmissionTests
{
    [Theory]
    [InlineData("/opt/filecat/", false, "Repair or reinstall")]
    [InlineData("/usr/lib/filecat/", true, "AppImage launch guard")]
    [InlineData("/home/user/unpacked-filecat/", false, "sudo ./install-launch-guard.sh")]
    public void Linux_startup_repair_text_matches_the_package(string path, bool appImage, string expected)
    {
        var package = StartupRefusalAlert.LinuxPackage(path, appImage);
        Assert.Contains(expected, StartupRefusalAlert.Format(LaunchRefusal.Error(LaunchRefusalCause.MissingEndpoint, LocalizedText.Rendered("guard")), package));
    }

    [Theory]
    [InlineData((int)LaunchRefusalCause.HostServiceMissing, "Install the filecat-flatpak-bridge package, as root")]
    [InlineData((int)LaunchRefusalCause.HostServiceOutdated, "Update the filecat-flatpak-bridge package, as root")]
    [InlineData((int)LaunchRefusalCause.FlatpakOutdated, "flatpak update")]
    [InlineData((int)LaunchRefusalCause.HostKernelOutdated, "Linux 6.5 or later")]
    [InlineData((int)LaunchRefusalCause.HostServiceFailed, "journalctl -u filecat-account-bridge")]
    [InlineData((int)LaunchRefusalCause.HostServiceCrowded, "Start FileCat again")]
    [InlineData((int)LaunchRefusalCause.CensusIncomplete, "journalctl -u filecat-account-bridge")]
    [InlineData((int)LaunchRefusalCause.UnverifiableEndpoint, "Reinstall the filecat-flatpak-bridge package, as root")]
    [InlineData((int)LaunchRefusalCause.LegacyPeer, "Close older or unguarded FileCat processes")]
    [InlineData((int)LaunchRefusalCause.SoleSessionRunning, "elevated filecat-tui session")]
    public void The_Flatpak_names_the_step_for_each_refusal(int cause, string expected)
    {
        string text = StartupRefusalAlert.Format(LaunchRefusal.Error((LaunchRefusalCause)cause, LocalizedText.Rendered("raw failure")), StartupRefusalAlert.Package.Flatpak);
        Assert.StartsWith("FileCat did not start. No FileCat profile was opened. ", text);
        Assert.Contains(expected, text);
        Assert.DoesNotContain("install-launch-guard.sh", text);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Refused_unix_start_keeps_its_diagnostic_and_exit_code(bool gui, bool presenterFails)
    {
        var text = StartupRefusalAlert.Format(LaunchRefusal.Error(LaunchRefusalCause.MissingEndpoint, LocalizedText.Rendered("missing endpoint")),
            StartupRefusalAlert.Package.LinuxTarball);
        List<string> errors = [], alerts = [];
        Assert.Equal(1, StartupRefusalAlert.Refuse(text, error => errors.Add(error), () => gui, message =>
        {
            alerts.Add(message);
            if (presenterFails) throw new InvalidOperationException("Display went away.");
        }));
        Assert.Equal(text.ToString(), Assert.Single(errors));
        Assert.Contains("sudo ./install-launch-guard.sh", text);
        if (gui) Assert.Equal(text.ToString(), Assert.Single(alerts));
        else Assert.Empty(alerts);
    }

    [Fact]
    public void A_refusal_on_Windows_is_shown_where_nothing_reads_the_error_output()
    {
        using var file = new MemoryStream();
        Assert.True(DesktopAdmission.IsErrorOutputRead(isRedirected: true, file)); // a test, a script
        Assert.False(DesktopAdmission.IsErrorOutputRead(isRedirected: false, file)); // a console
        Assert.False(DesktopAdmission.IsErrorOutputRead(isRedirected: true, Stream.Null)); // the desktop, the Start menu
    }

    [Theory]
    [InlineData((int)LaunchRefusalCause.LegacyPeer, "outside the machine launch guard")]
    [InlineData((int)LaunchRefusalCause.CensusIncomplete, "could not verify the other processes")]
    [InlineData((int)LaunchRefusalCause.ScanBusy, "live device scan")]
    [InlineData((int)LaunchRefusalCause.SessionBusy, "still changing files for this account")]
    [InlineData((int)LaunchRefusalCause.SoleSessionRunning, "elevated filecat-tui session (filecat-tui-admin)")]
    [InlineData((int)LaunchRefusalCause.OtherSessionsRunning, "Close them in every account")]
    [InlineData((int)LaunchRefusalCause.MissingOrInaccessibleEndpoint, "missing or inaccessible")]
    public void Startup_text_keeps_distinct_causes(int cause, string expected)
    {
        Assert.Contains(expected, StartupRefusalAlert.Format(LaunchRefusal.Error((LaunchRefusalCause)cause, LocalizedText.Rendered("raw failure")),
            StartupRefusalAlert.Package.MacApplication));
    }

    [Fact]
    public void A_start_refused_by_another_session_says_who_holds_it_without_naming_locks()
    {
        // RC test, 18 December 2026: a start from the menu while filecat-tui-admin ran said "Another FileCat session is
        // using the startup or mutation lease", which named a lock and implied the session would end by itself.
        foreach (var cause in Enum.GetValues<LaunchRefusalCause>())
        {
            string text = StartupRefusalAlert.Format(LaunchRefusal.Error(cause, LocalizedText.Rendered("raw failure")), StartupRefusalAlert.Package.LinuxInstalled);
            Assert.DoesNotContain("lease", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("mutation", text, StringComparison.OrdinalIgnoreCase);
        }
        Assert.NotEqual(StartupRefusalAlert.Format(LaunchRefusal.Error(LaunchRefusalCause.SoleSessionRunning, LocalizedText.Rendered("raw")),
                StartupRefusalAlert.Package.LinuxInstalled),
            StartupRefusalAlert.Format(LaunchRefusal.Error(LaunchRefusalCause.SessionBusy, LocalizedText.Rendered("raw")), StartupRefusalAlert.Package.LinuxInstalled));
    }

    [Fact]
    public void Missing_linux_guard_directory_has_an_actionable_startup_refusal()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux machine guard path."); return; }
        using var fixture = new Fixture();
        string missing = Path.Join(fixture.Root, "not-installed");
        var refusal = Assert.Throws<IOException>(() => MachineLaunchGuard.OpenFixture(missing, UnixPermissions.CurrentUserId));
        Assert.Equal(LaunchRefusalCause.MissingOrInaccessibleEndpoint, LaunchRefusal.CauseOf(refusal));
        string message = StartupRefusalAlert.Format(refusal, StartupRefusalAlert.Package.LinuxTarball);
        Assert.Contains("missing or inaccessible", message);
        Assert.Contains("sudo ./install-launch-guard.sh", message);
        Assert.DoesNotContain("copy destination", message);
        Assert.False(Directory.Exists(missing));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void Legacy_peer_or_unknown_census_refuses_before_creating_the_account_root(bool? peer)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux machine and account claims."); return; }
        using var fixture = new Fixture();
        Assert.Throws<IOException>(() => DesktopAdmission.OpenFixture(fixture.OpenGuard(), () => peer,
            fixture.AccountRoot));
        Assert.False(Directory.Exists(fixture.AccountRoot));
    }

    [Fact]
    public void Startup_claim_serializes_account_writes_then_releases_without_dropping_machine_admission()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux machine and account claims."); return; }
        using var fixture = new Fixture();
        using var admission = DesktopAdmission.OpenFixture(fixture.OpenGuard(), () => false, fixture.AccountRoot);
        admission.VerifyStartupClaim();
        Assert.True(Directory.Exists(fixture.AccountRoot));
        using var peerGuard = fixture.OpenGuard();
        using var peerOwner = AccountMutationCoordinator.OpenAfterPermit(peerGuard, fixture.AccountRoot);
        Assert.Null(peerOwner.TryAcquire());

        admission.ReleaseStartupClaim();
        using var peer = peerOwner.TryAcquire();
        Assert.NotNull(peer);
        peer.Verify();
        Assert.False(peerGuard.TryEnterScan());
    }

    [Fact]
    public void Installed_owner_reads_linux_live_devices_only_through_the_exclusive_claim()
    {
        // Terminal gate 1: the installed Linux desktop reads a live device again, through the reader that holds the kernel's
        // exclusive claim, so that no file system on the device can be mounted while it is read.
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux live-device route."); return; }
        using var fixture = new Fixture();
        using var admission = DesktopAdmission.OpenFixture(fixture.OpenGuard(), () => false, fixture.AccountRoot);
        var paths = AppPaths.Resolve(dataRoot: Path.Join(fixture.Root, "profile"));
        using var services = AppServices.CreateForPathsWithMutationOwner(paths, admission.MutationOwner);
        var open = services.Recovery.OpenDevice;
        Assert.NotNull(open);
        // A regular image stands in for the device here (Linux ignores O_EXCL on a regular file); a block device is claimed.
        string image = Path.Join(fixture.Root, "device.img");
        File.WriteAllBytes(image, new byte[4096]);
        using var source = open(image, "fixture", CancellationToken.None);
        Assert.True(Assert.IsAssignableFrom<FileCat.Recovery.IExclusiveDeviceClaim>(source).HoldsExclusiveClaim);
        Assert.Equal(4096, source.Length);
    }

    [Fact]
    public void A_linux_scan_hold_keeps_every_cooperating_start_out_until_it_ends()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux machine guard."); return; }
        using var fixture = new Fixture();
        using var admission = DesktopAdmission.OpenFixture(fixture.OpenGuard(), () => false, fixture.AccountRoot);
        // Startup's own account claim is a file change in progress: no scan until it ends.
        Assert.Null(admission.TryEnterScan(out LocalizedText? refusal));
        Assert.Contains("file changes in progress", refusal, StringComparison.Ordinal);
        admission.ReleaseStartupClaim();
        using (var hold = admission.TryEnterScan(out refusal))
        {
            Assert.NotNull(hold);
            Assert.Null(refusal);
            // A FileCat 1.1 window or terminal session started now is refused before it writes anything.
            Assert.Throws<IOException>(() => fixture.OpenGuard());
        }
        using var later = fixture.OpenGuard();
    }

    [Fact]
    public void Windows_desktop_admission_holds_the_owner_and_scans_only_without_peers()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows named kernel objects."); return; }
        string scope = "d" + Guid.NewGuid().ToString("N");
        string root = AccountMutationCoordinator.FixtureWindowsOwnerName("o" + Guid.NewGuid().ToString("N"));
        {
            using var observer = WindowsLaunchGuard.OpenFixture(scope, 9);
            Assert.Throws<IOException>(() => DesktopAdmission.OpenWindowsFixture(WindowsLaunchGuard.OpenFixture(scope, 1),
                () => null, root, () => [1, 9]));
            Assert.False(observer.HasPeerMarker(1));

            using var admission = DesktopAdmission.OpenWindowsFixture(WindowsLaunchGuard.OpenFixture(scope, 1), () => false,
                root, () => [1, 9]);
            admission.VerifyStartupClaim();
            Assert.Null(admission.TryEnterScan(out LocalizedText? refusal));
            admission.ReleaseStartupClaim();
            Assert.Null(admission.TryEnterScan(out refusal));
            Assert.Contains("Another FileCat window or terminal session is running", refusal, StringComparison.Ordinal);
            observer.Dispose();
            using (var hold = admission.TryEnterScan(out refusal))
            {
                Assert.NotNull(hold);
                Assert.Throws<IOException>(() => WindowsLaunchGuard.OpenFixture(scope, 2));
                using var lease = admission.MutationOwner.TryAcquire();
                Assert.NotNull(lease);
            }
            using var later = WindowsLaunchGuard.OpenFixture(scope, 2);
            Assert.True(later.HasPeerMarker(1));
        }
    }

    [Fact]
    public void Mac_desktop_admission_refuses_legacy_peers_then_holds_startup_and_exclusive_scan()
    {
        if (!OperatingSystem.IsMacOS() || ProcessAuthority.IsElevatedOrRoot)
        { Assert.Skip("An ordinary macOS account is required."); return; }
        using var fixture = new MacFixture();
        Assert.Throws<IOException>(() => DesktopAdmission.OpenMacFixture(fixture.Open(), () => true,
            censusGrace: TimeSpan.FromMilliseconds(20)));
        Assert.All(Directory.GetFiles(fixture.Root), path => Assert.Equal(0, new FileInfo(path).Length));

        using var admission = DesktopAdmission.OpenMacFixture(fixture.Open(), () => false);
        admission.VerifyStartupClaim();
        Assert.Null(admission.TryEnterScan(out LocalizedText? refusal));
        Assert.Contains("file changes in progress", refusal, StringComparison.Ordinal);
        admission.ReleaseStartupClaim();
        using var scan = admission.TryEnterScan(out refusal);
        Assert.NotNull(scan);
        Assert.Null(refusal);
        Assert.All(Directory.GetFiles(fixture.Root), path => Assert.Equal(0, new FileInfo(path).Length));
    }

    [Fact]
    public void Installed_mac_desktop_admission_enters_the_shared_machine_guard_without_writing_its_endpoints()
    {
        if (!OperatingSystem.IsMacOS() || ProcessAuthority.IsElevatedOrRoot ||
            Environment.GetEnvironmentVariable("FILECAT_TEST_INSTALLED_MAC_GUARD") != "1")
        { Assert.Skip("Opt in on a Mac with the root-owned launch guard installed and no FileCat peers."); return; }

        using var admission = DesktopAdmission.TryOpenInstalled(out var refusal);
        Assert.Null(refusal);
        Assert.NotNull(admission);
        admission.VerifyStartupClaim();
        admission.ReleaseStartupClaim();
        using var scan = admission.TryEnterScan(out var scanRefusal);
        Assert.NotNull(scan);
        Assert.Null(scanRefusal);
        Assert.Equal(0, new FileInfo(Path.Join(MacLaunchGuard.InstalledRoot, MacLaunchGuard.AdmissionName)).Length);
        Assert.Equal(0, new FileInfo(Path.Join(MacLaunchGuard.InstalledRoot, MacLaunchGuard.PeersName)).Length);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("filecat-desktop-admission-").FullName;
        internal string Root => _root;
        internal string AccountRoot => Path.Join(_root, "account", "filecat-mutation-v1");

        internal Fixture()
        {
            foreach (string leaf in new[] { "filecat-launch-v1.admission", "filecat-launch-v1.active" })
            {
                string path = Path.Join(_root, leaf);
                File.WriteAllBytes(path, []);
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                    UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(AccountRoot)!,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        internal MachineLaunchGuard OpenGuard() => MachineLaunchGuard.OpenFixture(_root, UnixPermissions.CurrentUserId);
        public void Dispose() => Directory.Delete(_root, recursive: true);
    }

    private sealed class MacFixture : IDisposable
    {
        private readonly string _top = Directory.CreateTempSubdirectory("filecat-mac-desktop-admission-").FullName;
        internal string Root { get; }

        internal MacFixture()
        {
            Root = Path.Join(UnixFiles.RealPath(_top) ?? _top, "launch-v1");
            Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            foreach (string leaf in new[] { MacLaunchGuard.AdmissionName, MacLaunchGuard.PeersName })
            {
                string path = Path.Join(Root, leaf);
                File.WriteAllBytes(path, []);
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                    UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            }
        }

        internal MacLaunchGuard Open() => MacLaunchGuard.OpenFixture(Root, UnixPermissions.CurrentUserId,
            Environment.ProcessId);

        public void Dispose() => Directory.Delete(_top, recursive: true);
    }

    /// <summary>
    /// RC rehearsal, 17 December 2026: the startup refusal window's application was "Avalonia Application" to AT-SPI and
    /// the desktop; it names itself FileCat as the main application does.
    /// </summary>
    [AvaloniaFact]
    public void The_refusal_window_application_names_itself_FileCat()
    {
        var application = new FileCat.App.StartupRefusalAlert.RefusalApplication("refused");
        application.Initialize();
        Assert.Equal("FileCat", application.Name);
        // Fluent, and on Linux the style that leaves no class name for AT-SPI to read.
        Assert.Equal(OperatingSystem.IsLinux() ? 2 : 1, application.Styles.Count);
    }

    /// <summary>
    /// The trusted signature keys' folder is its user's alone on Linux and macOS: created with the process umask it was
    /// group-writable (0775) in 1.1.1 and the 1.2.0 rehearsal (18 December 2026).
    /// </summary>
    [AvaloniaFact]
    public void The_trusted_keys_folder_is_created_for_its_user_alone()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Unix folder modes."); return; }
        string root = Path.Combine(Path.GetTempPath(), "filecat-keys-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AppPaths.Resolve(overrideRoot: Path.Combine(root, "state"));
            using (AppServices.CreateForPaths(paths))
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(paths.KeysDirectory));
        }
        finally { try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }
}
