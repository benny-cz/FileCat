using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed partial class MachineLaunchGuardTests
{
    [Fact]
    public async Task Separate_process_launch_and_scan_leases_refuse_in_both_orders_and_release_on_death()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux kernel flock guard."); return; }
        using var fixture = new Fixture();
        string harness = Path.Join(AppContext.BaseDirectory, "FileCat.CoreCrashHarness");
        Assert.True(File.Exists(harness), "The published Linux crash harness is required.");
        var holdStart = new ProcessStartInfo(harness)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        holdStart.ArgumentList.Add("--machine-guard-hold");
        holdStart.ArgumentList.Add(fixture.Root);
        using var child = Process.Start(holdStart) ?? throw new IOException("The guard holder did not start.");
        try
        {
            string? ready = await child.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken)
                .AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal("GUARD_HELD", ready);
            using (var scanner = fixture.Open())
            {
                Assert.False(scanner.TryEnterScan());
                child.Kill(entireProcessTree: true);
                Assert.True(child.WaitForExit(10_000));
                Assert.True(scanner.TryEnterScan());
                string marker = Path.Join(fixture.Root, "after-admission.txt");
                var refused = Probe(harness, fixture.Root, marker);
                Assert.Equal(3, refused.ExitCode);
                Assert.Contains("GUARD_REFUSED", refused.Output, StringComparison.Ordinal);
                Assert.False(File.Exists(marker));
            }
            string acceptedMarker = Path.Join(fixture.Root, "after-scan.txt");
            var admitted = Probe(harness, fixture.Root, acceptedMarker);
            Assert.Equal(0, admitted.ExitCode);
            Assert.Contains("GUARD_ADMITTED", admitted.Output, StringComparison.Ordinal);
            Assert.Equal("ADMITTED", File.ReadAllText(acceptedMarker));
        }
        finally
        {
            if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(10_000); }
        }
    }

    private static (int ExitCode, string Output) Probe(string harness, string root, string marker)
    {
        var start = new ProcessStartInfo(harness)
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("--machine-guard-probe");
        start.ArgumentList.Add(root);
        start.ArgumentList.Add(marker);
        using var process = Process.Start(start) ?? throw new IOException("The guard probe did not start.");
        try
        {
            Assert.True(process.WaitForExit(10_000), "The guard probe did not finish.");
            return (process.ExitCode, process.StandardOutput.ReadToEnd());
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); process.WaitForExit(10_000); }
        }
    }

    [Fact]
    public void Two_live_hosts_refuse_exclusive_scan_then_the_scan_refuses_a_later_launch()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux kernel flock guard."); return; }
        using var fixture = new Fixture();
        using var first = fixture.Open();
        using (var second = fixture.Open())
        {
            Assert.False(first.TryEnterScan());
            Assert.False(second.TryEnterScan());
        }
        Assert.True(first.TryEnterScan());
        Assert.True(first.IsExclusive);
        Assert.Throws<IOException>(() => fixture.Open());
    }

    [Fact]
    public void Ending_a_scan_returns_to_the_shared_lease_and_work_admitted_during_it_continues()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux kernel flock guard."); return; }
        using var fixture = new Fixture();
        using var scanner = fixture.Open();
        Assert.True(scanner.TryEnterScan());
        Assert.Throws<IOException>(() => fixture.Open());
        var work = scanner.HoldOrdinaryWork();
        work.Verify();
        Assert.Throws<IOException>(() => scanner.WithOrdinaryStartupPermit(() => 0));
        scanner.ExitScan();
        Assert.False(scanner.IsExclusive);
        work.Verify();
        using (var peer = fixture.Open())
        {
            Assert.False(peer.TryEnterScan());
            Assert.False(scanner.TryEnterScan());
        }
        // Work admitted during the scan is still outstanding: a new scan waits for it.
        Assert.False(scanner.TryEnterScan());
        work.Dispose();
        Assert.True(scanner.TryEnterScan());
        scanner.ExitScan();
        scanner.ExitScan();
        Assert.Equal(7, scanner.WithOrdinaryStartupPermit(() => 7));
        using var later = fixture.Open();
        Assert.False(later.TryEnterScan());
    }

    [Fact]
    public void Launch_admission_scan_holds_repeat_the_census_and_end_with_the_last_hold()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux kernel flock guard."); return; }
        using var fixture = new Fixture();
        string account = Path.Join(fixture.Root, "account");
        Directory.CreateDirectory(account, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        bool? legacy = false;
        using var admission = LaunchAdmission.OpenFixture(fixture.Open(), () => legacy, Path.Join(account, "filecat-mutation-v1"));
        Assert.Null(admission.TryEnterScan(out LocalizedText? refusal));
        Assert.Contains("file changes in progress", refusal, StringComparison.Ordinal);
        admission.ReleaseStartupClaim();
        using (fixture.Open())
        {
            Assert.Null(admission.TryEnterScan(out refusal));
            Assert.Contains("Another FileCat window or terminal session is running", refusal, StringComparison.Ordinal);
        }
        legacy = true;
        Assert.Null(admission.TryEnterScan(out refusal));
        Assert.Contains("does not take part in the machine guard", refusal, StringComparison.Ordinal);
        using (fixture.Open()) { }
        legacy = false;
        var first = admission.TryEnterScan(out refusal);
        Assert.NotNull(first);
        legacy = null;
        Assert.Null(admission.TryEnterScan(out refusal));
        Assert.Contains("cannot tell", refusal, StringComparison.Ordinal);
        legacy = false;
        var second = admission.TryEnterScan(out refusal);
        Assert.NotNull(second);
        Assert.Throws<IOException>(() => fixture.Open());
        using (var lease = admission.MutationOwner.TryAcquire())
        {
            Assert.NotNull(lease);
            lease.Verify();
        }
        first!.Dispose();
        Assert.True(admission.IsScanning);
        Assert.Throws<IOException>(() => fixture.Open());
        second!.Dispose();
        Assert.False(admission.IsScanning);
        using var later = fixture.Open();
    }

    [Fact]
    public void Replaced_or_missing_endpoint_never_grants_exclusive_scan()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux kernel flock guard."); return; }
        using var fixture = new Fixture();
        using var held = fixture.Open();
        File.Move(fixture.Active, fixture.Active + ".old");
        File.WriteAllBytes(fixture.Active, []);
        File.SetUnixFileMode(fixture.Active, UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        Assert.Throws<IOException>(() => held.TryEnterScan());
        Assert.False(held.IsExclusive);
        File.Delete(fixture.Active);
        Assert.Throws<IOException>(() => fixture.Open());
        Assert.False(File.Exists(fixture.Active));
        File.CreateSymbolicLink(fixture.Active, fixture.Active + ".old");
        Assert.Throws<IOException>(() => fixture.Open());
    }

    [Fact]
    public void Ordinary_work_keeps_the_kernel_lease_after_host_disposal_and_blocks_a_scan()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux kernel flock guard."); return; }
        using var fixture = new Fixture();
        using var host = fixture.Open();
        using var work = host.HoldOrdinaryWork();
        Assert.False(host.TryEnterScan());
        host.Dispose();
        work.Verify();
        using var peer = fixture.Open();
        Assert.False(peer.TryEnterScan());
        work.Dispose();
        Assert.True(peer.TryEnterScan());
    }

    [Fact]
    public void A_start_waits_out_another_hosts_brief_admission_and_refuses_a_lasting_one()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux kernel flock guard."); return; }
        if (!File.Exists("/usr/bin/flock")) { Assert.Skip("Needs util-linux flock."); return; }
        using var fixture = new Fixture();
        string admission = Path.Join(fixture.Root, "filecat-launch-v1.admission");
        Process Hold(string seconds)
        {
            var start = new ProcessStartInfo("/usr/bin/flock") { UseShellExecute = false };
            foreach (string argument in new[] { "-x", admission, "/bin/sleep", seconds }) start.ArgumentList.Add(argument);
            var holder = Process.Start(start)!;
            Assert.True(SpinWait.SpinUntil(() => File.ReadAllText("/proc/locks").Contains(" " + holder.Id + " ",
                StringComparison.Ordinal), TimeSpan.FromSeconds(10)));
            return holder;
        }

        // Another host's startup holds admission for a moment: this start waits for it instead of refusing.
        using (var brief = Hold("0.8"))
        {
            using var guard = fixture.Open(); // admission was held when this started (Hold saw the lock)
            using (guard.HoldOrdinaryWork()) Assert.False(guard.IsExclusive);
            brief.WaitForExit(10_000);
        }
        // A scan holds admission for its whole run: the start refuses after the admission wait.
        using var lasting = Hold("30");
        try
        {
            var clock = Stopwatch.StartNew();
            var refusal = Assert.Throws<IOException>(() => fixture.Open());
            Assert.True(clock.Elapsed >= MachineLaunchGuard.AdmissionWait, clock.ElapsedMilliseconds + " ms");
            Assert.Contains("owns machine launch admission", refusal.Message, StringComparison.Ordinal);
        }
        finally { lasting.Kill(entireProcessTree: true); lasting.WaitForExit(10_000); }
    }

    [Fact]
    public void Single_host_guard_excludes_native_peers_through_scan_transitions_and_work_drain()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux kernel flock guard."); return; }
        using var fixture = new Fixture();
        MachineLaunchGuard OpenSingleHost() => MachineLaunchGuard.OpenFixture(fixture.Root,
            UnixPermissions.CurrentUserId, singleHost: true);

        using (var native = fixture.Open())
        {
            // Each side's refusal names the other: an ordinary session blocks a single-host start, and the other way round.
            Assert.Equal(LaunchRefusalCause.OtherSessionsRunning,
                LaunchRefusal.CauseOf(Assert.Throws<IOException>(() => OpenSingleHost())));
            Assert.Throws<IOException>(() => AccountMutationCoordinator.OpenLinuxSingleHost(native));
        }

        using var single = OpenSingleHost();
        using var owner = AccountMutationCoordinator.OpenLinuxSingleHost(single);
        using (var startup = Assert.IsType<AccountMutationCoordinator.Lease>(owner.TryAcquire()))
        {
            startup.Verify();
            Assert.False(single.TryEnterScan());
        }
        Assert.True(single.TryEnterScan());
        single.ExitScan();
        Assert.False(single.IsExclusive);
        Assert.Equal(LaunchRefusalCause.SoleSessionRunning, LaunchRefusal.CauseOf(Assert.Throws<IOException>(() => fixture.Open())));
        Assert.Equal(LaunchRefusalCause.OtherSessionsRunning, LaunchRefusal.CauseOf(Assert.Throws<IOException>(() => OpenSingleHost())));

        using (var work = Assert.IsType<AccountMutationCoordinator.Lease>(owner.TryAcquire()))
        {
            single.Dispose();
            work.Verify();
            Assert.Throws<IOException>(() => fixture.Open());
        }
        using var next = fixture.Open();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_closed_guard_releases_its_lease_while_a_child_forked_meanwhile_still_shares_its_descriptor(bool singleHost)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux kernel flock guard."); return; }
        using var fixture = new Fixture();
        using var guard = MachineLaunchGuard.OpenFixture(fixture.Root, UnixPermissions.CurrentUserId, singleHost);
        // A child that another thread forks holds a copy of every descriptor until it execs; dup gives the same sharing.
        int copy = Dup(DescriptorOf(fixture.Active));
        Assert.True(copy >= 0, $"dup failed (errno {Marshal.GetLastPInvokeError()}).");
        try
        {
            guard.Dispose();
            // A single-host start needs the endpoint alone, so a lease of either kind left behind would refuse it.
            using var next = MachineLaunchGuard.OpenFixture(fixture.Root, UnixPermissions.CurrentUserId, singleHost: true);
        }
        finally { _ = CloseDescriptor(copy); }
    }

    /// <summary>The one descriptor this process holds on <paramref name="path"/>.</summary>
    private static int DescriptorOf(string path)
    {
        var target = UnixFiles.Stat(path) ?? throw new IOException("The endpoint is missing.");
        string[] entries = Directory.EnumerateFileSystemEntries("/proc/self/fd").ToArray();
        return Assert.Single(entries
            .Select(entry => (Fd: int.Parse(Path.GetFileName(entry), CultureInfo.InvariantCulture),
                Facts: UnixFiles.Stat(entry, followLinks: true)))
            .Where(item => item.Facts is { } facts && facts.Device == target.Device && facts.Inode == target.Inode)
            .Select(item => item.Fd));
    }

    [LibraryImport("libc", EntryPoint = "dup", SetLastError = true)]
    private static partial int Dup(int descriptor);
    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    private static partial int CloseDescriptor(int descriptor);

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("filecat-machine-guard-").FullName;
        internal string Root => _root;
        internal string Active => Path.Join(_root, "filecat-launch-v1.active");

        internal Fixture()
        {
            File.WriteAllBytes(Path.Join(_root, "filecat-launch-v1.admission"), []);
            File.WriteAllBytes(Active, []);
            foreach (string file in Directory.GetFiles(_root))
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                    UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }

        internal MachineLaunchGuard Open() => MachineLaunchGuard.OpenFixture(_root, UnixPermissions.CurrentUserId);
        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
