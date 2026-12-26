using System.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.State;
using static FileCat.Core.State.LinuxLegacyProcessCensus;

namespace FileCat.Core.Tests;

/// <summary>The paired-deployment launch rule: refuse only when a FileCat that is not a cooperating peer is found.</summary>
public sealed class LinuxPairedCensusTests
{
    private const uint Me = 1000, Other = 0;

    [Fact]
    public void Lock_holders_match_device_and_inode_and_ignore_waiters()
    {
        string[] locks =
        [
            "1: FLOCK  ADVISORY  READ  4242 00:1a:2087 0 EOF",
            "1: -> FLOCK  ADVISORY  WRITE 5151 00:1a:2087 0 EOF",
            "2: POSIX  ADVISORY  WRITE 777 08:02:2087 0 EOF",
            "3: FLOCK  ADVISORY  READ  888 00:1a:9999 0 EOF",
            "4: OFDLCK ADVISORY  READ  -1 00:1a:2087 0 EOF",
            "garbage",
        ];
        var holders = LockHolders(locks, (0x0UL << 32) | 0x1a, 2087);
        Assert.Equal([4242], holders.Order());
    }

    [Fact]
    public void A_non_cooperating_FileCat_refuses_and_peers_or_their_workers_do_not()
    {
        var host = new CensusProcess(100, 1, Me, "filecat-tui", ["/usr/bin/filecat-tui"], true);
        var worker = new CensusProcess(101, 100, Me, "FileCat", ["/usr/lib/filecat/FileCat", "--archive-worker"], true);
        var otherShell = new CensusProcess(200, 1, Other, "systemd", ["/sbin/init"], null);
        var developerDotnet = new CensusProcess(300, 1, Me, "dotnet", ["/usr/bin/dotnet", "build"], false);
        Assert.False(Decide([host, worker, otherShell, developerDotnet], new HashSet<int> { 100 }, Me));

        var legacy = new CensusProcess(400, 1, Me, "FileCat", ["/opt/filecat/FileCat"], true);
        Assert.True(Decide([host, legacy], new HashSet<int> { 100 }, Me));
        var managedLegacy = new CensusProcess(401, 1, Me, "dotnet", ["dotnet", "/opt/filecat/FileCat.dll"], false);
        Assert.True(Decide([managedLegacy], new HashSet<int>(), Me));
        var renamedOwn = new CensusProcess(402, 1, Me, "renamed", ["/tmp/renamed"], true);
        Assert.True(Decide([renamedOwn], new HashSet<int>(), Me));
        var otherAccountLegacy = new CensusProcess(403, 1, Other, "FileCat", ["/opt/filecat/FileCat"], null);
        Assert.True(Decide([otherAccountLegacy], new HashSet<int>(), Me));

        var matches = new List<int>();
        Assert.True(Decide([legacy, otherAccountLegacy], new HashSet<int>(), Me,
            (pid, _, reason) => { if (reason == "match") matches.Add(pid); }));
        Assert.Equal([400, 403], matches);
    }

    [Fact]
    public void An_unreadable_image_is_judged_by_name_and_entry_arguments_for_any_account()
    {
        var otherRenamed = new CensusProcess(500, 1, Other, "renamed", ["/opt/renamed"], null);
        var userManager = new CensusProcess(501, 1, Me, "systemd", ["/usr/lib/systemd/systemd", "--user"], null);
        Assert.False(Decide([otherRenamed, userManager], new HashSet<int>(), Me));
        var unreadableEntry = new CensusProcess(502, 1, Me, "x", ["/opt/filecat/filecat-tui"], null);
        Assert.True(Decide([unreadableEntry], new HashSet<int>(), Me));
    }

    [Fact]
    public void Real_proc_finds_a_FileCat_named_process_and_recognizes_one_under_a_guard_holder()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot) { Assert.Skip("Linux /proc census as an ordinary account."); return; }
        if (!File.Exists("/usr/bin/flock")) { Assert.Skip("Needs util-linux flock."); return; }
        string root = Directory.CreateTempSubdirectory("filecat-paired-census-").FullName;
        try
        {
            string guardRoot = Path.Join(root, "guard");
            Directory.CreateDirectory(guardRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (string leaf in new[] { "filecat-launch-v1.admission", "filecat-launch-v1.active" })
            {
                File.WriteAllText(Path.Join(guardRoot, leaf), "");
                File.SetUnixFileMode(Path.Join(guardRoot, leaf), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            string fake = Path.Join(root, "FileCat");
            File.Copy("/bin/sleep", fake);
            File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var guard = MachineLaunchGuard.OpenFixture(guardRoot, UnixPermissions.CurrentUserId);

            using (var legacy = Process.Start(new ProcessStartInfo(fake, "30") { UseShellExecute = false })!)
            {
                try
                {
                    var reasons = new List<string>();
                    var all = new List<string>();
                    bool? found = null;
                    bool seen = SpinWait.SpinUntil(() =>
                    {
                        reasons.Clear();
                        all.Clear();
                        found = LegacyFileCatRunning(guard, (pid, name, reason) =>
                        {
                            all.Add(pid + " " + name + ": " + reason);
                            if (pid == legacy.Id) reasons.Add(reason);
                        });
                        return found == true && reasons.Contains("match");
                    }, TimeSpan.FromSeconds(10));
                    Assert.True(seen, $"The FileCat process {legacy.Id} was not observed as a match (alive={!legacy.HasExited}, census={found}): {string.Join("; ", all)}");
                }
                finally { legacy.Kill(entireProcessTree: true); legacy.WaitForExit(10_000); }
            }

            var start = new ProcessStartInfo("/usr/bin/flock") { UseShellExecute = false };
            foreach (string argument in new[] { "-s", Path.Join(guardRoot, "filecat-launch-v1.active"), fake, "30" })
                start.ArgumentList.Add(argument);
            using var peer = Process.Start(start)!;
            try
            {
                var seen = new Dictionary<int, (string Name, string Reason)>();
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    seen.Clear();
                    bool? result = LegacyFileCatRunning(guard, (pid, name, reason) => seen[pid] = (name, reason));
                    // The runner may have another uncoordinated FileCat. Its match makes the overall
                    // census true, but our guarded child must still be recognized as a peer.
                    return result is not null && seen.Any(pair => pair.Value.Reason == "cooperating peer" && IsOurPeer(pair.Key));
                }, TimeSpan.FromSeconds(10)), string.Join("; ", seen.Select(pair => pair.Key + " " + pair.Value.Name + "=" + pair.Value.Reason)));
            }
            finally { peer.Kill(entireProcessTree: true); peer.WaitForExit(10_000); }

            bool IsOurPeer(int pid)
            {
                try { return File.ReadAllText($"/proc/{pid}/cmdline").Contains(fake, StringComparison.Ordinal); }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
