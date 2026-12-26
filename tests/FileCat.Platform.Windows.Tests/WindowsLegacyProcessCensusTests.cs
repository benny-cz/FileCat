using System.Diagnostics;
using FileCat.Core.State;
using Xunit;
using Census = FileCat.Platform.Windows.WindowsLegacyProcessCensus;
using Entry = FileCat.Platform.Windows.WindowsLegacyProcessCensus.CensusProcess;

namespace FileCat.Platform.Windows.Tests;

/// <summary>The Windows paired-deployment census: its rule on synthetic inventories and on real renamed processes.</summary>
public sealed class WindowsLegacyProcessCensusTests(ITestOutputHelper output)
{
    private static Entry Process(int pid, string name, int parent = 1000, long started = 100, bool? own = true,
        string? command = "", bool? image = false) => new(pid, parent, started, name, own, command, image);

    [Fact]
    public void An_uncoordinated_FileCat_is_found_and_a_marker_holder_or_its_worker_is_a_peer()
    {
        var host = Process(10, "FileCat.exe", started: 100);
        var worker = Process(11, "FileCat.exe", parent: 10, started: 200);
        var terminal = Process(12, "filecat-tui.exe", started: 150);
        Assert.True(Census.Decide([host, worker, terminal], _ => false));
        Assert.False(Census.Decide([host, worker, terminal], pid => pid is 10 or 12));
        // Only the host holds a marker: its worker is a peer, the separate terminal is not.
        Assert.True(Census.Decide([host, worker, terminal], pid => pid == 10));
    }

    [Fact]
    public void A_parent_that_started_after_its_child_is_a_reused_ID_and_not_a_peer()
    {
        var orphan = Process(11, "FileCat.exe", parent: 10, started: 200);
        var reusedParent = Process(10, "filecat-tui.exe", started: 300);
        Assert.True(Census.Decide([orphan, reusedParent], pid => pid == 10));
    }

    [Fact]
    public void A_peer_is_recognized_within_four_parent_generations_and_not_beyond()
    {
        var chain = new List<Entry> { Process(100, "host.exe", started: 1) };
        for (int i = 1; i <= 5; i++) chain.Add(Process(100 + i, i == 5 ? "FileCat.exe" : "helper.exe", parent: 100 + i - 1, started: 1 + i));
        // The FileCat process at depth 5 is too far from the marker holder.
        Assert.True(Census.Decide(chain, pid => pid == 100));
        Assert.False(Census.Decide(chain, pid => pid == 101));
    }

    [Fact]
    public void Images_names_and_managed_commands_identify_FileCat_and_unreadable_identities_are_judged_by_name()
    {
        Assert.True(Census.Decide([Process(20, "renamed.exe", image: true)], _ => false));
        Assert.True(Census.Decide([Process(21, "dotnet.exe", command: "dotnet C:\\apps\\FileCat.dll")], _ => false));
        Assert.True(Census.Decide([Process(22, "dotnet.exe", own: null, command: "\"dotnet\" exec x\\filecat-tui.dll", image: null)], _ => false));
        Assert.False(Census.Decide([Process(23, "dotnet.exe", command: "dotnet build")], _ => false));
        // A process whose command line or image cannot be read is judged by name alone: not a find.
        var judged = new List<string>();
        Assert.False(Census.Decide([Process(24, "dotnet.exe", own: null, command: null, image: null)], _ => false,
            (_, _, why) => judged.Add(why)));
        Assert.False(Census.Decide([Process(25, "tool.exe", image: null)], _ => false, (_, _, why) => judged.Add(why)));
        Assert.Equal(2, judged.Count(why => why.EndsWith("judged by name", StringComparison.Ordinal)));
        Assert.True(Census.Decide([Process(29, "FileCat.exe", image: null)], _ => false));
        // A paired archive worker from another account can hide its image. Its name must still cause a refusal if its
        // guard-holding parent is gone; a live marked parent makes it a cooperating peer.
        Assert.True(Census.Decide([Process(30, "filecat-archive-worker.exe", own: null, image: null)], _ => false));
        Assert.False(Census.Decide([Process(31, "filecat-tui.exe", started: 100),
            Process(30, "filecat-archive-worker.exe", parent: 31, started: 200, own: null, image: null)], pid => pid == 31));
        Assert.False(Census.Decide([Process(26, "svchost.exe", own: null, command: null, image: null)], _ => false));
        Assert.True(Census.Decide([Process(27, "FILECAT.EXE", own: null, command: null, image: null)], _ => false));
        // A FileCat match is decisive even when something else is unknown; a peer is never a match.
        Assert.True(Census.Decide([Process(24, "dotnet.exe", own: null, command: null, image: null), Process(27, "FileCat.exe")], _ => false));
        Assert.False(Census.Decide([Process(28, "renamed.exe", image: true)], pid => pid == 28));
        // This process itself is never judged.
        Assert.False(Census.Decide([Process(Environment.ProcessId, "FileCat.exe")], _ => false));
    }

    [Fact]
    public void A_PE_image_is_judged_by_the_binding_in_its_writable_data_and_anything_else_falls_back()
    {
        string harness = Path.Join(AppContext.BaseDirectory, "FileCat.CoreCrashHarness.exe");
        if (!File.Exists(harness)) { Assert.Skip("The Windows crash harness apphost is required."); return; }
        byte[] original = File.ReadAllBytes(harness);
        byte[] own = "FileCat.CoreCrashHarness.dll\0"u8.ToArray();
        int binding = original.AsSpan().IndexOf(own);
        Assert.True(binding > 0, "The harness apphost binds its own entry assembly.");
        Assert.False(FileCatProcessImage.IsFileCatPeAppHost(new MemoryStream(original)));

        // The same apphost bound to FileCat.dll, as a renamed FileCat launcher is.
        byte[] renamed = (byte[])original.Clone();
        renamed.AsSpan(binding, own.Length).Clear();
        "FileCat.dll\0"u8.CopyTo(renamed.AsSpan(binding));
        Assert.True(FileCatProcessImage.IsFileCatPeAppHost(new MemoryStream(renamed)));
        renamed.AsSpan(binding, own.Length).Clear();
        "sub\\filecat-tui.dll\0"u8.CopyTo(renamed.AsSpan(binding));
        Assert.True(FileCatProcessImage.IsFileCatPeAppHost(new MemoryStream(renamed)));

        // Not a PE image, or a section past the end: the caller falls back to the whole-file scan.
        Assert.Null(FileCatProcessImage.IsFileCatPeAppHost(new MemoryStream("#!/bin/sh\n"u8.ToArray())));
        Assert.Null(FileCatProcessImage.IsFileCatPeAppHost(new MemoryStream(original.AsSpan(0, binding).ToArray())));
    }

    [Fact]
    public void The_kernel_snapshot_lists_this_process_with_its_parent_and_start()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows process list."); return; }
        var snapshot = Census.Snapshot();
        var me = Assert.Single(snapshot, entry => entry.Pid == Environment.ProcessId);
        using var current = System.Diagnostics.Process.GetCurrentProcess();
        Assert.Equal(Path.GetFileName(Environment.ProcessPath), me.Name, ignoreCase: true);
        Assert.Equal(current.StartTime.ToUniversalTime(), DateTime.FromFileTimeUtc(me.CreateTime), TimeSpan.FromSeconds(1));
        Assert.Contains(snapshot, entry => entry.Pid == me.ParentPid);
        Assert.Contains(snapshot, entry => entry.Pid == 4);
        output.WriteLine($"{snapshot.Count} processes");
    }

    [Fact]
    public void Renamed_live_processes_are_matched_until_they_or_their_parent_hold_a_marker()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows process census."); return; }
        string scope = "c" + Guid.NewGuid().ToString("N");
        string temp = Directory.CreateTempSubdirectory("filecat-census-").FullName;
        Process? parent = null;
        try
        {
            // A renamed shell (filecat-tui.exe) runs a renamed ping (FileCat.exe): two FileCat-named processes, parent and child.
            string child = Path.Join(temp, "FileCat.exe");
            string shell = Path.Join(temp, "filecat-tui.exe");
            File.Copy(Path.Join(Environment.SystemDirectory, "PING.EXE"), child);
            File.Copy(Path.Join(Environment.SystemDirectory, "cmd.exe"), shell);
            var start = new ProcessStartInfo(shell) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (string argument in new[] { "/d", "/c", child, "-n", "120", "127.0.0.1" }) start.ArgumentList.Add(argument);
            parent = System.Diagnostics.Process.Start(start) ?? throw new IOException("The renamed shell did not start.");
            int childPid = WaitForChild(parent.Id, "FileCat.exe");
            // Windows process IDs are multiples of four, so an odd marker number names no process. This test process is
            // the renamed shell's parent and must not be the peer that makes it cooperate.
            using var observer = WindowsLaunchGuard.OpenFixture(scope, 1);

            var verdicts = Run(observer);
            Assert.Equal("match", verdicts.GetValueOrDefault(parent.Id));

            // The renamed shell holds a marker: it is a peer, and so is its FileCat-named child.
            using (WindowsLaunchGuard.OpenFixture(scope, parent.Id))
            {
                verdicts = Run(observer);
                Assert.Equal("cooperating peer", verdicts.GetValueOrDefault(parent.Id));
                Assert.Equal("cooperating peer", verdicts.GetValueOrDefault(childPid));
            }
            verdicts = Run(observer);
            Assert.Equal("match", verdicts.GetValueOrDefault(parent.Id));
            Assert.Equal("match", verdicts.GetValueOrDefault(childPid));
        }
        finally
        {
            if (parent is { HasExited: false }) { parent.Kill(entireProcessTree: true); parent.WaitForExit(10_000); }
            parent?.Dispose();
            for (int attempt = 0; attempt < 20 && Directory.Exists(temp); attempt++)
            {
                try { Directory.Delete(temp, recursive: true); }
                catch (UnauthorizedAccessException) { Thread.Sleep(250); }
                catch (IOException) { Thread.Sleep(250); }
            }
        }
    }

    /// <summary>Every FileCat process the census judged, with its verdict.</summary>
    private Dictionary<int, string> Run(WindowsLaunchGuard guard)
    {
        var verdicts = new Dictionary<int, string>();
        var clock = Stopwatch.StartNew();
        bool? result = Census.LegacyFileCatRunning(guard, (pid, name, reason) =>
        {
            verdicts[pid] = reason;
            output.WriteLine($"{pid} {name}: {reason}");
        });
        output.WriteLine($"census {result} in {clock.ElapsedMilliseconds} ms");
        return verdicts;
    }

    private static int WaitForChild(int parent, string name)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(20))
        {
            foreach (var entry in Census.Snapshot())
                if (entry.ParentPid == parent && entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return entry.Pid;
            Thread.Sleep(100);
        }
        throw new TimeoutException("The renamed child did not start.");
    }
}
