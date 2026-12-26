using System.Diagnostics;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

/// <summary>
/// The Windows named-object launch guard and its account owner, in a session-local fixture scope (never the machine-wide
/// Global names). A second process is the crash harness, so markers are checked across real process lifetimes.
/// </summary>
public sealed class WindowsLaunchGuardTests
{
    private static string NewScope() => "t" + Guid.NewGuid().ToString("N");

    [Fact]
    public void A_marker_exists_while_its_guard_is_open_and_disappears_when_it_closes()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows named kernel objects."); return; }
        string scope = NewScope();
        using var observer = WindowsLaunchGuard.OpenFixture(scope, 1);
        var host = WindowsLaunchGuard.OpenFixture(scope, 2);
        Assert.True(observer.HasPeerMarker(1));
        Assert.True(observer.HasPeerMarker(2));
        Assert.False(observer.HasPeerMarker(3));
        host.Dispose();
        Assert.False(observer.HasPeerMarker(2));
        // The same marker number cannot be taken twice while it is held.
        var duplicate = Assert.Throws<IOException>(() => WindowsLaunchGuard.OpenFixture(scope, 1));
        Assert.Contains("marker already exists", duplicate.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_scan_waits_for_peers_then_holds_admission_so_new_hosts_refuse_until_it_ends()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows named kernel objects."); return; }
        string scope = NewScope();
        var scanner = WindowsLaunchGuard.OpenFixture(scope, 1);
        try
        {
            var peer = WindowsLaunchGuard.OpenFixture(scope, 2);
            Assert.False(scanner.TryEnterScan(() => [1, 2]));
            Assert.False(scanner.IsExclusive);
            peer.Dispose();
            Assert.True(scanner.TryEnterScan(() => [1, 2]));
            Assert.True(scanner.IsExclusive);
            var clock = Stopwatch.StartNew();
            var refusal = Assert.Throws<IOException>(() => WindowsLaunchGuard.OpenFixture(scope, 3));
            Assert.True(clock.Elapsed >= WindowsLaunchGuard.AdmissionWait - TimeSpan.FromMilliseconds(100), clock.Elapsed.ToString());
            Assert.Contains("scan owns machine launch admission", refusal.Message, StringComparison.Ordinal);
            // The scan owner's own work is admitted during its scan; startup writes are not.
            using (var work = ((ILaunchPermit)scanner).HoldOrdinaryWork()) work.Verify();
            Assert.Throws<IOException>(() => ((ILaunchPermit)scanner).WithOrdinaryStartupPermit(() => 0));
        }
        finally { scanner.Dispose(); }
        using var after = WindowsLaunchGuard.OpenFixture(scope, 3);
        Assert.True(after.HasPeerMarker(3));
    }

    [Fact]
    public void Ending_a_scan_lets_hosts_start_again_and_work_admitted_during_it_continues()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows named kernel objects."); return; }
        string scope = NewScope();
        using var scanner = WindowsLaunchGuard.OpenFixture(scope, 1);
        Assert.True(scanner.TryEnterScan(() => [1]));
        var work = ((ILaunchPermit)scanner).HoldOrdinaryWork();
        scanner.ExitScan();
        Assert.False(scanner.IsExclusive);
        work.Verify();
        using (WindowsLaunchGuard.OpenFixture(scope, 2)) Assert.True(scanner.HasPeerMarker(2));
        // Work admitted during the scan is still outstanding: a new scan waits for it.
        Assert.False(scanner.TryEnterScan(() => [1]));
        work.Dispose();
        Assert.True(scanner.TryEnterScan(() => [1]));
        scanner.ExitScan();
        scanner.ExitScan();
        Assert.Equal(7, ((ILaunchPermit)scanner).WithOrdinaryStartupPermit(() => 7));
        using var later = WindowsLaunchGuard.OpenFixture(scope, 2);
        Assert.False(scanner.TryEnterScan(() => [1, 2]));
    }

    [Fact]
    public void Launch_admission_scan_holds_exclude_peers_repeat_the_census_and_end_with_the_last_hold()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows named kernel objects."); return; }
        string scope = NewScope();
        string owner = AccountMutationCoordinator.FixtureWindowsOwnerName(NewScope());
        {
            bool? legacy = false;
            using var admission = LaunchAdmission.OpenWindowsFixture(WindowsLaunchGuard.OpenFixture(scope, 1), () => legacy, owner);
            admission.ScanInventory = () => [1, 2, 3, 4];
            // The startup claim is ordinary work admitted before any scan: no scan until startup completes.
            Assert.Null(admission.TryEnterScan(out LocalizedText? refusal));
            Assert.Contains("file changes in progress", refusal, StringComparison.Ordinal);
            admission.ReleaseStartupClaim();
            using (WindowsLaunchGuard.OpenFixture(scope, 2))
            {
                Assert.Null(admission.TryEnterScan(out refusal));
                Assert.Contains("Another FileCat window or terminal session is running", refusal, StringComparison.Ordinal);
            }
            legacy = true;
            Assert.Null(admission.TryEnterScan(out refusal));
            Assert.Contains("does not take part in the machine guard", refusal, StringComparison.Ordinal);
            Assert.False(admission.IsScanning);
            // The refused scan released admission again: a host can start.
            using (WindowsLaunchGuard.OpenFixture(scope, 3)) { }

            legacy = false;
            var first = admission.TryEnterScan(out refusal);
            Assert.NotNull(first);
            Assert.True(admission.IsScanning);
            legacy = null;
            Assert.Null(admission.TryEnterScan(out refusal));
            Assert.Contains("cannot tell", refusal, StringComparison.Ordinal);
            Assert.True(admission.IsScanning);
            legacy = false;
            var second = admission.TryEnterScan(out refusal);
            Assert.NotNull(second);
            Assert.Contains("scan owns machine launch admission",
                Assert.Throws<IOException>(() => WindowsLaunchGuard.OpenFixture(scope, 4)).Message, StringComparison.Ordinal);
            // The scan owner's own file changes go on while it scans.
            using (var lease = admission.MutationOwner.TryAcquire())
            {
                Assert.NotNull(lease);
                lease.Verify();
            }
            first!.Dispose();
            first.Dispose();
            Assert.True(admission.IsScanning);
            Assert.Throws<IOException>(() => WindowsLaunchGuard.OpenFixture(scope, 4));
            second!.Dispose();
            Assert.False(admission.IsScanning);
            using var later = WindowsLaunchGuard.OpenFixture(scope, 4);
            Assert.True(later.HasPeerMarker(1));
        }
    }

    [Fact]
    public void Ordinary_work_keeps_the_marker_past_disposal_and_blocks_the_same_process_scan()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows named kernel objects."); return; }
        string scope = NewScope();
        using var observer = WindowsLaunchGuard.OpenFixture(scope, 1);
        var host = WindowsLaunchGuard.OpenFixture(scope, 2);
        var lease = ((ILaunchPermit)host).HoldOrdinaryWork();
        Assert.False(host.TryEnterScan(() => [2]));
        host.Dispose();
        Assert.True(observer.HasPeerMarker(2));
        lease.Verify();
        lease.Dispose();
        Assert.False(observer.HasPeerMarker(2));
        Assert.Throws<IOException>(() => lease.Verify());
    }

    [Fact]
    public async Task A_separate_process_marker_counts_while_it_lives_and_a_scan_refuses_later_hosts_before_their_writes()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows named kernel objects."); return; }
        string scope = NewScope();
        string harness = Path.Join(AppContext.BaseDirectory, "FileCat.CoreCrashHarness.exe");
        Assert.True(File.Exists(harness), "The crash harness is required next to the tests.");
        string temp = Directory.CreateTempSubdirectory("filecat-winguard-").FullName;
        try
        {
            var holdStart = new ProcessStartInfo(harness)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, CreateNoWindow = true,
            };
            foreach (string argument in new[] { "--windows-guard-hold", scope, "4242" }) holdStart.ArgumentList.Add(argument);
            using var child = Process.Start(holdStart) ?? throw new IOException("The guard holder did not start.");
            try
            {
                string? ready = await child.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken)
                    .AsTask().WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
                Assert.Equal("GUARD_HELD", ready);
                using var scanner = WindowsLaunchGuard.OpenFixture(scope, 1);
                Assert.True(scanner.HasPeerMarker(4242));
                Assert.False(scanner.TryEnterScan(() => [1, 4242]));
                child.Kill(entireProcessTree: true);
                Assert.True(child.WaitForExit(10_000));
                Assert.False(scanner.HasPeerMarker(4242));
                Assert.True(scanner.TryEnterScan(() => [1, 4242]));
                string refusedFile = Path.Join(temp, "during-scan.txt");
                var refused = Probe(harness, scope, 4343, refusedFile);
                Assert.Equal(3, refused.ExitCode);
                Assert.Contains("GUARD_REFUSED", refused.Output, StringComparison.Ordinal);
                Assert.False(File.Exists(refusedFile));
            }
            finally
            {
                if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(10_000); }
            }
            string admittedFile = Path.Join(temp, "after-scan.txt");
            var admitted = Probe(harness, scope, 4343, admittedFile);
            Assert.Equal(0, admitted.ExitCode);
            Assert.Equal("ADMITTED", File.ReadAllText(admittedFile));
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public async Task The_account_owner_excludes_another_process_and_recovers_when_that_process_dies()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows named kernel objects."); return; }
        string scope = NewScope(), ownerScope = NewScope();
        string harness = Path.Join(AppContext.BaseDirectory, "FileCat.CoreCrashHarness.exe");
        var holdStart = new ProcessStartInfo(harness)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true,
        };
        foreach (string argument in new[] { "--windows-account-owner-hold", scope, "77", ownerScope }) holdStart.ArgumentList.Add(argument);
        using var child = Process.Start(holdStart) ?? throw new IOException("The owner holder did not start.");
        try
        {
            string? ready = await child.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken)
                .AsTask().WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            Assert.Equal("ACCOUNT_HELD", ready);
            using var machine = WindowsLaunchGuard.OpenFixture(scope, 1);
            using var owner = AccountMutationCoordinator.OpenWindowsAfterPermit(machine,
                AccountMutationCoordinator.FixtureWindowsOwnerName(ownerScope));
            Assert.Null(owner.TryAcquire());
            child.Kill(entireProcessTree: true);
            Assert.True(child.WaitForExit(10_000));
            using var lease = owner.TryAcquire();
            Assert.NotNull(lease);
            lease.Verify();
        }
        finally
        {
            if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(10_000); }
        }
    }

    [Fact]
    public void The_windows_account_owner_is_a_named_kernel_object_shared_by_coordinators()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows named kernel objects."); return; }
        Assert.StartsWith(@"Global\FileCat.AccountOwner.v1.S-1-", AccountMutationCoordinator.InstalledWindowsOwnerName,
            StringComparison.Ordinal);
        string scope = NewScope();
        string name = AccountMutationCoordinator.FixtureWindowsOwnerName(scope);
        using var machine = WindowsLaunchGuard.OpenFixture(scope, 1);
        Assert.Throws<ArgumentException>(() => AccountMutationCoordinator.OpenWindowsAfterPermit(machine, @"Global\Other"));
        using var first = AccountMutationCoordinator.OpenWindowsAfterPermit(machine, name);
        using var second = AccountMutationCoordinator.OpenWindowsAfterPermit(machine, name);
        using var other = AccountMutationCoordinator.OpenWindowsAfterPermit(machine,
            AccountMutationCoordinator.FixtureWindowsOwnerName(NewScope()));
        var lease = first.TryAcquire();
        Assert.NotNull(lease);
        // One coordinator holds several leases; another one (a second session) waits; another name is independent.
        using (var again = first.TryAcquire()) Assert.NotNull(again);
        Assert.Null(second.TryAcquire());
        using (var independent = other.TryAcquire()) Assert.NotNull(independent);
        lease.Verify();
        lease.Dispose();
        using var taken = second.TryAcquire();
        Assert.NotNull(taken);
        Assert.Null(first.TryAcquire());
    }

    [Fact]
    public void Launch_admission_refuses_an_uncoordinated_FileCat_after_its_grace_and_holds_the_startup_owner()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows named kernel objects."); return; }
        string scope = NewScope();
        string root = AccountMutationCoordinator.FixtureWindowsOwnerName(NewScope());
        {
            using var observer = WindowsLaunchGuard.OpenFixture(scope, 99);
            var refusal = Assert.Throws<IOException>(() => LaunchAdmission.OpenWindowsFixture(
                WindowsLaunchGuard.OpenFixture(scope, 1), () => true, root, censusGrace: TimeSpan.FromMilliseconds(300)));
            Assert.Contains("Another FileCat process is running", refusal.Message, StringComparison.Ordinal);
            // The refused start released its marker and never took the account owner.
            Assert.False(observer.HasPeerMarker(1));
            using (var probe = AccountMutationCoordinator.OpenWindowsAfterPermit(observer, root))
            using (var free = probe.TryAcquire()) Assert.NotNull(free);

            int censuses = 0;
            // A first census that takes longer than the grace refuses nobody by itself.
            using (var late = LaunchAdmission.OpenWindowsFixture(WindowsLaunchGuard.OpenFixture(scope, 1),
                () =>
                {
                    if (++censuses > 1) return false;
                    Thread.Sleep(300);
                    return true;
                }, root, censusGrace: TimeSpan.FromMilliseconds(200)))
                late.VerifyStartupClaim();
            Assert.Equal(2, censuses);

            censuses = 0;
            using var admitted = LaunchAdmission.OpenWindowsFixture(WindowsLaunchGuard.OpenFixture(scope, 1),
                () => ++censuses <= 2, root, censusGrace: TimeSpan.FromSeconds(5));
            Assert.Equal(3, censuses);
            Assert.True(observer.HasPeerMarker(1));
            admitted.VerifyStartupClaim();
            bool announced = false;
            var busy = Assert.Throws<IOException>(() => LaunchAdmission.OpenWindowsFixture(WindowsLaunchGuard.OpenFixture(scope, 2),
                () => false, root, ownerWait: TimeSpan.FromMilliseconds(600), waiting: () => announced = true));
            Assert.Contains("still changing files for this account", busy.Message, StringComparison.Ordinal);
            Assert.True(announced);
            Assert.False(observer.HasPeerMarker(2));
            admitted.ReleaseStartupClaim();
            using var second = LaunchAdmission.OpenWindowsFixture(WindowsLaunchGuard.OpenFixture(scope, 2), () => false, root);
            second.VerifyStartupClaim();
        }
    }

    private static (int ExitCode, string Output) Probe(string harness, string scope, int marker, string file)
    {
        var start = new ProcessStartInfo(harness)
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in new[] { "--windows-guard-probe", scope, marker.ToString(System.Globalization.CultureInfo.InvariantCulture), file })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("The guard probe did not start.");
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(30_000));
        return (process.ExitCode, output);
    }
}
