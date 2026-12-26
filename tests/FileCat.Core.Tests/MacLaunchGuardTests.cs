using System.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

/// <summary>
/// The macOS launch guard on private fixture endpoints (never the installed root). fcntl markers belong to processes, so
/// other hosts are the crash harness in child processes; the census rule itself is checked everywhere.
/// </summary>
public sealed class MacLaunchGuardTests
{
    [Fact]
    public async Task A_marker_counts_while_its_process_lives_and_a_scan_refuses_until_it_ends()
    {
        if (!OperatingSystem.IsMacOS()) { Assert.Skip("macOS fcntl and flock guard."); return; }
        using var fixture = new Fixture();
        using var child = Start("--mac-guard-hold", fixture.Root, "77");
        try
        {
            Assert.Equal("GUARD_HELD", await ReadyAsync(child));
            using var scanner = fixture.Open(1);
            Assert.True(scanner.HasPeerMarker(77));
            Assert.False(scanner.HasPeerMarker(78));
            Assert.False(scanner.TryEnterScan());
            // A second host with the same marker number refuses before its write.
            string twin = Path.Join(fixture.Outside, "twin.txt");
            var duplicate = Probe(fixture.Root, 77, twin);
            Assert.Equal(3, duplicate.ExitCode);
            Assert.Contains("already held", duplicate.Output, StringComparison.Ordinal);
            Assert.False(File.Exists(twin));
            child.Kill(entireProcessTree: true);
            Assert.True(child.WaitForExit(10_000));
            Assert.False(scanner.HasPeerMarker(77));
            Assert.True(scanner.TryEnterScan());
            string refusedFile = Path.Join(fixture.Outside, "during-scan.txt");
            var refused = Probe(fixture.Root, 5, refusedFile);
            Assert.Equal(3, refused.ExitCode);
            Assert.Contains("scan owns machine launch admission", refused.Output, StringComparison.Ordinal);
            Assert.False(File.Exists(refusedFile));
            scanner.ExitScan();
            string admittedFile = Path.Join(fixture.Outside, "after-scan.txt");
            var admitted = Probe(fixture.Root, 5, admittedFile);
            Assert.Equal(0, admitted.ExitCode);
            Assert.Equal("ADMITTED", File.ReadAllText(admittedFile));
        }
        finally
        {
            if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(10_000); }
        }
    }

    [Fact]
    public void Work_admitted_during_a_scan_continues_after_it_and_holds_off_the_next_scan()
    {
        if (!OperatingSystem.IsMacOS()) { Assert.Skip("macOS fcntl and flock guard."); return; }
        using var fixture = new Fixture();
        using var scanner = fixture.Open(1);
        Assert.True(scanner.TryEnterScan());
        Assert.True(scanner.IsExclusive);
        var work = ((ILaunchPermit)scanner).HoldOrdinaryWork();
        work.Verify();
        Assert.Throws<IOException>(() => ((ILaunchPermit)scanner).WithOrdinaryStartupPermit(() => 0));
        scanner.ExitScan();
        Assert.False(scanner.IsExclusive);
        work.Verify();
        Assert.False(scanner.TryEnterScan());
        work.Dispose();
        Assert.True(scanner.TryEnterScan());
        scanner.ExitScan();
        scanner.ExitScan();
        Assert.Equal(7, ((ILaunchPermit)scanner).WithOrdinaryStartupPermit(() => 7));
    }

    [Fact]
    public async Task The_account_owner_is_a_lock_another_process_waits_for_until_its_holder_ends()
    {
        if (!OperatingSystem.IsMacOS()) { Assert.Skip("macOS fcntl and flock guard."); return; }
        using var fixture = new Fixture();
        using var child = Start("--mac-account-owner-hold", fixture.Root, "77");
        try
        {
            Assert.Equal("ACCOUNT_HELD", await ReadyAsync(child));
            using var host = fixture.Open(1);
            using var owner = AccountMutationCoordinator.OpenMacAfterPermit(host);
            Assert.Null(owner.TryAcquire());
            child.Kill(entireProcessTree: true);
            Assert.True(child.WaitForExit(10_000));
            using var lease = owner.TryAcquire();
            Assert.NotNull(lease);
            lease.Verify();
            // One process holds several leases; the endpoints were only read.
            using (var second = owner.TryAcquire()) Assert.NotNull(second);
            Assert.All(Directory.GetFiles(fixture.Root), file => Assert.Equal(0, new FileInfo(file).Length));
        }
        finally
        {
            if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(10_000); }
        }
    }

    [Fact]
    public void Unsafe_or_missing_endpoints_refuse_before_anything_is_held()
    {
        if (!OperatingSystem.IsMacOS()) { Assert.Skip("macOS fcntl and flock guard."); return; }
        using var fixture = new Fixture();
        string peers = Path.Join(fixture.Root, MacLaunchGuard.PeersName);
        File.SetUnixFileMode(peers, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead |
            UnixFileMode.GroupWrite | UnixFileMode.OtherRead);
        Assert.Throws<IOException>(() => fixture.Open(1));
        File.SetUnixFileMode(peers, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        using (fixture.Open(1)) { }
        File.Delete(peers);
        Assert.Contains("missing or inaccessible", Assert.Throws<IOException>(() => fixture.Open(1)).Message, StringComparison.Ordinal);
        File.CreateSymbolicLink(peers, Path.Join(fixture.Root, MacLaunchGuard.AdmissionName));
        Assert.Throws<IOException>(() => fixture.Open(1));
        File.Delete(peers);
        File.WriteAllBytes(peers, []);
        // Another owner than expected (the installed endpoints are root's).
        Assert.Throws<IOException>(() => MacLaunchGuard.OpenFixture(fixture.Root, UnixPermissions.CurrentUserId + 1, 1));
        Assert.Contains("not installed", Assert.Throws<IOException>(() =>
            MacLaunchGuard.OpenFixture(Path.Join(fixture.Root, "absent"), UnixPermissions.CurrentUserId, 1)).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Launch_admission_takes_the_owner_after_a_clear_census_and_scans_with_it()
    {
        if (!OperatingSystem.IsMacOS()) { Assert.Skip("macOS fcntl and flock guard."); return; }
        using var fixture = new Fixture();
        Assert.Throws<IOException>(() => LaunchAdmission.OpenMacFixture(fixture.Open(1), () => true,
            censusGrace: TimeSpan.FromMilliseconds(200)));
        bool? legacy = false;
        using var admission = LaunchAdmission.OpenMacFixture(fixture.Open(1), () => legacy);
        admission.VerifyStartupClaim();
        Assert.Null(admission.TryEnterScan(out LocalizedText? refusal));
        Assert.Contains("file changes in progress", refusal, StringComparison.Ordinal);
        admission.ReleaseStartupClaim();
        legacy = true;
        Assert.Null(admission.TryEnterScan(out refusal));
        Assert.Contains("does not take part in the machine guard", refusal, StringComparison.Ordinal);
        legacy = false;
        using (var hold = admission.TryEnterScan(out refusal))
        {
            Assert.NotNull(hold);
            Assert.True(admission.IsScanning);
            using var lease = admission.MutationOwner.TryAcquire();
            Assert.NotNull(lease);
        }
        Assert.False(admission.IsScanning);
    }

    [Fact]
    public void The_census_rule_finds_FileCat_by_image_name_or_managed_entry_and_passes_cooperating_peers()
    {
        static MacLegacyProcessCensus.CensusProcess P(int pid, string name, int parent = 1, long started = 100,
            bool own = true, bool? image = false, IReadOnlyList<string>? arguments = null) =>
            new(pid, parent, started, name, own, image, arguments);
        Assert.True(MacLegacyProcessCensus.Decide([P(20, "renamed", image: true)], _ => false));
        Assert.True(MacLegacyProcessCensus.Decide([P(21, "FileCat", image: null)], _ => false));
        Assert.True(MacLegacyProcessCensus.Decide([P(22, "FILECAT-TUI", own: false, image: null)], _ => false));
        Assert.True(MacLegacyProcessCensus.Decide([P(23, "dotnet", arguments: ["/apps/FileCat.dll"])], _ => false));
        Assert.False(MacLegacyProcessCensus.Decide([P(24, "dotnet", arguments: ["build"])], _ => false));
        // Unreadable images and arguments are judged by name alone: not a find.
        Assert.False(MacLegacyProcessCensus.Decide([P(25, "dotnet", own: false, image: null)], _ => false));
        Assert.False(MacLegacyProcessCensus.Decide([P(26, "tool", image: null)], _ => false));
        // A peer, and its helper within four generations started no earlier, are not finds.
        Assert.False(MacLegacyProcessCensus.Decide([P(30, "FileCat")], pid => pid == 30));
        var chain = new[] { P(100, "host", started: 10), P(101, "FileCat", parent: 100, started: 20) };
        Assert.False(MacLegacyProcessCensus.Decide(chain, pid => pid == 100));
        var reused = new[] { P(100, "host", started: 30), P(101, "FileCat", parent: 100, started: 20) };
        Assert.True(MacLegacyProcessCensus.Decide(reused, pid => pid == 100));
        Assert.False(MacLegacyProcessCensus.Decide([P(Environment.ProcessId, "FileCat")], _ => false));
    }

    [Fact]
    public void A_real_census_runs_and_sees_this_process_as_itself()
    {
        if (!OperatingSystem.IsMacOS()) { Assert.Skip("macOS libproc."); return; }
        using var fixture = new Fixture();
        using var guard = fixture.Open(1);
        var seen = new List<(int Pid, string Name, string Why)>();
        var clock = Stopwatch.StartNew();
        bool? found = MacLegacyProcessCensus.LegacyFileCatRunning(guard, (pid, name, why) => seen.Add((pid, name, why)));
        TestContext.Current.SendDiagnosticMessage($"census {found} in {clock.ElapsedMilliseconds} ms; " +
            string.Join("; ", seen.Take(20).Select(s => $"{s.Pid} {s.Name}: {s.Why}")));
        Assert.NotNull(found);
        Assert.DoesNotContain(seen, s => s.Pid == Environment.ProcessId);
    }

    private static Process Start(params string[] arguments)
    {
        var start = HarnessStart(arguments);
        start.RedirectStandardInput = true;
        return Process.Start(start) ?? throw new IOException("The guard holder did not start.");
    }

    private static ProcessStartInfo HarnessStart(string[] arguments)
    {
        string apphost = Path.Join(AppContext.BaseDirectory, "FileCat.CoreCrashHarness");
        var start = File.Exists(apphost) ? new ProcessStartInfo(apphost) : new ProcessStartInfo(Environment.ProcessPath!)
        {
            ArgumentList = { Path.Join(AppContext.BaseDirectory, "FileCat.CoreCrashHarness.dll") },
        };
        start.UseShellExecute = false;
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }

    private static async Task<string?> ReadyAsync(Process child) =>
        await child.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

    private static (int ExitCode, string Output) Probe(string root, long marker, string file)
    {
        using var process = Process.Start(HarnessStart(["--mac-guard-probe", root,
            marker.ToString(System.Globalization.CultureInfo.InvariantCulture), file])) ??
            throw new IOException("The guard probe did not start.");
        try
        {
            Assert.True(process.WaitForExit(20_000), "The guard probe did not finish.");
            return (process.ExitCode, process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd());
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); process.WaitForExit(10_000); }
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _top = Directory.CreateTempSubdirectory("filecat-mac-guard-").FullName;
        internal string Root { get; }
        internal string Outside { get; }

        internal Fixture()
        {
            // The guard pins its directory by its canonical path; macOS temporary folders sit behind the /var link.
            string top = UnixFiles.RealPath(_top) ?? _top;
            Root = Path.Join(top, "launch-v1");
            Outside = Path.Join(top, "outside");
            Directory.CreateDirectory(Outside);
            Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            foreach (string leaf in new[] { MacLaunchGuard.AdmissionName, MacLaunchGuard.PeersName })
            {
                string path = Path.Join(Root, leaf);
                File.WriteAllBytes(path, []);
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            }
        }

        internal MacLaunchGuard Open(long marker) => MacLaunchGuard.OpenFixture(Root, UnixPermissions.CurrentUserId, marker);
        public void Dispose() => Directory.Delete(_top, recursive: true);
    }
}
