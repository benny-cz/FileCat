using System.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Core.Threading;

namespace FileCat.Core.Tests;

/// <summary>
/// Per-mount I/O lanes on Linux and macOS (docs/design/FILECAT_PER_MOUNT_QUEUES.md): work on a mount that stops answering
/// holds only that mount's lane, never another mount's listings and background work.
/// </summary>
public sealed class PerMountQueueTests(ITestOutputHelper output)
{
    private const string MountInfo =
        "22 1 8:1 / / rw,relatime shared:1 - ext4 /dev/sda1 rw\n" +
        "40 22 0:35 / /mnt/a rw,relatime shared:20 - nfs4 server:/export/a rw\n" +
        "41 22 0:36 / /mnt/b rw,relatime shared:21 - fuse.sshfs user@host:/b rw\n";

    [Fact]
    public async Task Work_blocked_on_one_mount_delays_neither_another_mount_nor_the_root()
    {
        var mounts = new MountTable(() => MountPoints.ParseMountInfo(MountInfo), ignoreCase: false);
        string a = mounts.KeyFor("/mnt/a/projects"), b = mounts.KeyFor("/mnt/b/photos"), home = mounts.KeyFor("/home/u/docs");
        Assert.Equal(["/mnt/a", "/mnt/b", "/"], new[] { a, b, home });
        var ct = TestContext.Current.CancellationToken;
        // No replacement workers while the test runs: what a stopped mount holds, it holds.
        using var io = new DeviceIoScheduler(hangThreshold: TimeSpan.FromMinutes(10));
        using var release = new ManualResetEventSlim();
        int started = 0;
        // More blocked calls than the lane has workers: on one lane for every mount, nothing else would run.
        var blocked = Enumerable.Range(0, io.MaxThreadsPerDevice * 2).Select(_ => io.Run(a, IoPriority.Interactive, _ =>
        {
            Interlocked.Increment(ref started);
            if (!release.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("The blocked call was not released.");
        }, ct)).ToArray();
        try
        {
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref started) == io.ThreadsPerDevice, TimeSpan.FromSeconds(5)));
            var watch = Stopwatch.StartNew();
            Assert.Equal(1, await io.Run(b, IoPriority.Background, _ => 1, ct).WaitAsync(TimeSpan.FromSeconds(5), ct));
            Assert.Equal(2, await io.Run(home, IoPriority.Interactive, _ => 2, ct).WaitAsync(TimeSpan.FromSeconds(5), ct));
            output.WriteLine($"Other lanes answered in {watch.ElapsedMilliseconds} ms while {io.ThreadsPerDevice} calls held {a}.");
            // The blocked mount's own next call waits behind its blocked calls.
            var same = io.Run(a, IoPriority.Interactive, _ => 3, ct);
            await Task.Delay(300, ct);
            Assert.False(same.IsCompleted);
            Assert.Equal(io.ThreadsPerDevice, Volatile.Read(ref started));
            release.Set();
            Assert.Equal(3, await same.WaitAsync(TimeSpan.FromSeconds(10), ct));
            await Task.WhenAll(blocked).WaitAsync(TimeSpan.FromSeconds(10), ct);
        }
        finally { release.Set(); }
    }

    /// <summary>
    /// Real mounts, by the kernel's table: with every worker of the temporary folder's mount held, as by calls a stopped
    /// server never answers, a folder in /dev/shm (a mount of its own on Linux) still lists through ListingModel.
    /// </summary>
    [Fact]
    public async Task A_folder_on_another_mount_lists_while_the_temp_mounts_workers_are_held()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Needs a second writable mount: /dev/shm on Linux."); return; }
        using var temp = new TempDir();
        temp.File("a.txt");
        string tempKey = PathUtil.GetDeviceKey(temp.Path);
        if (PathUtil.GetDeviceKey("/dev/shm/x") != "/dev/shm" || tempKey == "/dev/shm")
        {
            Assert.Skip("/dev/shm is not a mount of its own here.");
            return;
        }
        string shm = Path.Join("/dev/shm", "filecat-per-mount-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(shm);
        try
        {
            for (int i = 0; i < 5; i++) File.WriteAllText(Path.Join(shm, $"f{i}.txt"), "x");
            var ct = TestContext.Current.CancellationToken;
            using var ui = new TestDispatcher();
            using var io = new DeviceIoScheduler(hangThreshold: TimeSpan.FromMinutes(10));
            var providers = new ProviderRegistry();
            providers.Register(new LocalFileSystemProvider());
            using var release = new ManualResetEventSlim();
            int started = 0;
            var held = Enumerable.Range(0, io.ThreadsPerDevice).Select(_ => io.Run(tempKey, IoPriority.Interactive, _ =>
            {
                Interlocked.Increment(ref started);
                if (!release.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("The held call was not released.");
            }, ct)).ToArray();
            try
            {
                Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref started) == io.ThreadsPerDevice, TimeSpan.FromSeconds(5)));
                var waiting = await ui.InvokeAsync(() => new ListingModel(providers, io, ui));
                await ui.InvokeAsync(() => waiting.Load(Location.FileSystem(temp.Path)));
                var other = await ui.InvokeAsync(() => new ListingModel(providers, io, ui));
                await ui.InvokeAsync(() => other.Load(Location.FileSystem(shm)));
                await ui.WaitUntilAsync(() => other.State == ListingState.Complete, timeoutMs: 5_000);
                // Five files and the parent row.
                Assert.Equal(6, await ui.InvokeAsync(() => other.VisibleCount));
                Assert.Equal(ListingState.Loading, await ui.InvokeAsync(() => waiting.State));
                release.Set();
                await ui.WaitUntilAsync(() => waiting.State == ListingState.Complete, timeoutMs: 10_000);
                await ui.InvokeAsync(waiting.Dispose);
                await ui.InvokeAsync(other.Dispose);
            }
            finally
            {
                release.Set();
                await Task.WhenAll(held).WaitAsync(TimeSpan.FromSeconds(10), ct);
            }
        }
        finally { Directory.Delete(shm, recursive: true); }
    }

    /// <summary>
    /// A real mount that stopped answering (a FUSE server or WebDAV server stopped with SIGSTOP by the harness): another
    /// local folder lists at once while the stalled mount's listings wait. Run by
    /// eng/validation/per-mount-queues/stalled-mount-*.sh, which sets FILECAT_TEST_STALLED_FOLDER (a folder on the stopped
    /// mount), FILECAT_TEST_LOCAL_FOLDER (a folder on another mount) and FILECAT_TEST_STALLED_RESUME (the command that lets
    /// the server go on). FILECAT_TEST_STALLED_KEYING=root keys every local path "/" as before 1.1.0, to show what
    /// per-mount keys change: the other folder then waits until the scheduler gives up on the stalled calls.
    /// </summary>
    [Fact]
    public async Task A_stalled_mount_holds_only_its_own_listings()
    {
        string? stalled = Environment.GetEnvironmentVariable("FILECAT_TEST_STALLED_FOLDER");
        string? local = Environment.GetEnvironmentVariable("FILECAT_TEST_LOCAL_FOLDER");
        string? resume = Environment.GetEnvironmentVariable("FILECAT_TEST_STALLED_RESUME");
        if (OperatingSystem.IsWindows() || stalled is null || local is null || resume is null)
        {
            Assert.Skip("Needs a stalled mount from eng/validation/per-mount-queues (FILECAT_TEST_STALLED_FOLDER and friends).");
            return;
        }
        int count = int.TryParse(Environment.GetEnvironmentVariable("FILECAT_TEST_STALLED_LISTINGS"), out int n) ? n : 3;
        bool rootKeyed = Environment.GetEnvironmentVariable("FILECAT_TEST_STALLED_KEYING") == "root";
        var ct = TestContext.Current.CancellationToken;
        LocalFileSystemProvider provider = rootKeyed ? new RootKeyedProvider() : new LocalFileSystemProvider();
        output.WriteLine($"keying: {(rootKeyed ? "every local path on \"/\", as before 1.1.0" : "per mount")}");
        output.WriteLine($"stalled folder {stalled}: device key {provider.GetDeviceKey(Location.FileSystem(stalled))}");
        output.WriteLine($"local folder {local}: device key {provider.GetDeviceKey(Location.FileSystem(local))}");
        using var ui = new TestDispatcher();
        // The defaults FileCat runs with: two workers per lane, more only after a call is 8 s overdue.
        using var io = new DeviceIoScheduler();
        var providers = new ProviderRegistry();
        providers.Register(provider);
        var waiting = new List<ListingModel>();
        bool resumed = false;
        try
        {
            for (int i = 0; i < count; i++)
            {
                var listing = await ui.InvokeAsync(() => new ListingModel(providers, io, ui));
                waiting.Add(listing);
                await ui.InvokeAsync(() => listing.Load(Location.FileSystem(stalled)));
            }
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            bool allWaiting = await ui.InvokeAsync(() => waiting.All(l => l.State == ListingState.Loading));
            output.WriteLine($"after 2 s, the {count} listings of the stalled mount still load: {allWaiting}");
            Assert.True(allWaiting, "The mount answered: it was not stalled, so this run shows nothing.");

            var other = await ui.InvokeAsync(() => new ListingModel(providers, io, ui));
            var watch = Stopwatch.StartNew();
            await ui.InvokeAsync(() => other.Load(Location.FileSystem(local)));
            long listedAfter = -1;
            try
            {
                await ui.WaitUntilAsync(() => other.State == ListingState.Complete, timeoutMs: 30_000);
                listedAfter = watch.ElapsedMilliseconds;
            }
            catch (TimeoutException) { }
            int rows = await ui.InvokeAsync(() => other.VisibleCount);
            bool stillWaiting = await ui.InvokeAsync(() => waiting.All(l => l.State == ListingState.Loading));
            output.WriteLine(listedAfter < 0 ? "the local folder did not list within 30 s"
                : $"the local folder listed in {listedAfter} ms ({rows} rows); the stalled listings still load: {stillWaiting}");

            resumed = Resume(resume);
            var resumeWatch = Stopwatch.StartNew();
            await ui.WaitUntilAsync(() => waiting.All(l => l.State != ListingState.Loading), timeoutMs: 60_000);
            output.WriteLine($"after the server went on, the stalled listings finished in {resumeWatch.ElapsedMilliseconds} ms");

            await ui.InvokeAsync(other.Dispose);
            if (rootKeyed)
            {
                // One lane for every local path: the other folder waited behind the stalled calls.
                Assert.True(listedAfter is < 0 or >= 5_000, $"The other folder listed in {listedAfter} ms on the shared lane.");
                return;
            }
            Assert.NotEqual(PathUtil.GetDeviceKey(stalled), PathUtil.GetDeviceKey(local));
            Assert.InRange(listedAfter, 0, 2_000);
            Assert.True(stillWaiting, "A stalled listing finished before the server went on.");
        }
        finally
        {
            if (!resumed) Resume(resume);
            foreach (var listing in waiting) await ui.InvokeAsync(listing.Dispose);
        }
    }

    /// <summary>The local provider as it keyed paths before 1.1.0 on Linux and macOS: every path on the one device "/".</summary>
    private sealed class RootKeyedProvider : LocalFileSystemProvider
    {
        public override string GetDeviceKey(Location location) => "/";
    }

    private bool Resume(string command)
    {
        using var process = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", command]) { UseShellExecute = false })!;
        bool exited = process.WaitForExit(TimeSpan.FromSeconds(20));
        output.WriteLine($"resume command exited: {exited}, code {(exited ? process.ExitCode : -1)}");
        return exited && process.ExitCode == 0;
    }
}
