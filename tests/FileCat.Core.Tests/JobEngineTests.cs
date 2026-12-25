using FileCat.Core.Compare;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Selection;

namespace FileCat.Core.Tests;

public sealed class JobEngineTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly ProviderRegistry _providers = new();
    private readonly JobManager _jobs;
    private readonly string _src;
    private readonly string _dst;

    public JobEngineTests()
    {
        _providers.Register(new LocalFileSystemProvider());
        _jobs = new JobManager(new ReviewedReplacementTestFiles(), _providers, Path.Combine(_dir.Path, "journal"));
        _src = _dir.Dir("src");
        _dst = _dir.Dir("dst");
    }

    public void Dispose() => _dir.Dispose();

    private static ItemRef Item(string path) =>
        ItemRef.ForFileSystemPath(path, Directory.Exists(path) ? EntryKind.Directory : EntryKind.File);

    private static async Task<Job> WaitAsync(Job job, int timeoutMs = 15000)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!job.State.IsFinished())
        {
            if (clock.ElapsedMilliseconds > timeoutMs) throw new TimeoutException($"Job still {job.State}");
            await Task.Delay(10);
        }
        return job;
    }

    private Job Submit(JobKind kind, IEnumerable<string> sources, string? dest = null, Action<TransferOptions>? configure = null, string? newName = null)
    {
        var options = new TransferOptions();
        configure?.Invoke(options);
        return _jobs.Submit(new JobRequest
        {
            Kind = kind,
            Sources = sources.Select(Item).ToList(),
            Destination = dest is null ? null : Location.FileSystem(dest),
            Options = options,
            NewName = newName,
        });
    }

    [Fact]
    public async Task Reviewed_root_contents_copy_uses_explicit_folder_name_without_touching_source()
    {
        string proof = Path.Combine(_src, "proof.txt");
        File.WriteAllText(proof, "owned drive-root copy proof");
        string before = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(proof)));
        var root = new ItemRef(Location.FileSystem(_src), string.Empty, EntryKind.Directory);
        var job = await WaitAsync(_jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [root], Destination = Location.FileSystem(_dst), NewName = "Drive X",
        }));
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(["Drive X"], Directory.GetDirectories(_dst).Select(Path.GetFileName));
        string copied = Path.Combine(_dst, "Drive X", "proof.txt");
        Assert.True(File.Exists(copied));
        Assert.Equal(before, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(proof))));
        Assert.Equal(before, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(copied))));
    }

    [Fact]
    public void Queue_move_only_changes_eligible_queued_order_and_preserves_sync_plan_steps()
    {
        _jobs.MaxConcurrent = 0; // Hold all requests in the queue without relying on timing or a large file.
        string[] paths = Enumerable.Range(0, 3).Select(i => Path.Combine(_src, $"q{i}.txt")).ToArray();
        foreach (string path in paths) File.WriteAllText(path, path);
        var first = Submit(JobKind.Copy, [paths[0]], _dst);
        var second = Submit(JobKind.Copy, [paths[1]], _dst);
        var third = Submit(JobKind.Copy, [paths[2]], _dst);
        Assert.All([first, second, third], job => Assert.Equal(JobState.Queued, job.State));
        Assert.False(_jobs.CanMoveEarlier(first));
        Assert.Equal([second, third], _jobs.MovableQueuedJobs().OrderBy(job => job.QueueOrder));
        Assert.False(_jobs.MoveInQueue(first, -1));
        Assert.True(_jobs.CanMoveEarlier(third));
        Assert.True(_jobs.MoveInQueue(third, -1));
        Assert.Equal([first, third, second], _jobs.Jobs.OrderBy(job => job.QueueOrder));
        Assert.True(_jobs.MoveInQueue(third, -1));
        Assert.False(_jobs.CanMoveEarlier(third));
        Assert.False(_jobs.MoveInQueue(third, -1));

        var group = _jobs.SubmitSyncGroup([new JobRequest
        {
            Kind = JobKind.Copy, Sources = [Item(paths[0])], Destination = Location.FileSystem(_dst), Mode = QueueMode.Queue,
        }], _src, _dst, LocalizedText.Foreign("Reviewed transfer"));
        var step = Assert.Single(group.Steps);
        Assert.Equal(JobState.Queued, step.State);
        Assert.False(_jobs.CanMoveEarlier(step));
        Assert.DoesNotContain(step, _jobs.MovableQueuedJobs());
        int order = step.QueueOrder;
        Assert.False(_jobs.MoveInQueue(step, -1));
        Assert.Equal(order, step.QueueOrder);

        first.Cancel();
        Assert.True(first.State.IsFinished());
        Assert.False(_jobs.CanMoveEarlier(first));
        Assert.False(_jobs.MoveInQueue(first, -1));
        Assert.Equal([third, first, second, step], _jobs.Jobs.OrderBy(job => job.QueueOrder));
    }

    /// <summary>
    /// Schedule runs on the submitting thread and on each finishing job's thread at once. Every submitted job must
    /// complete and create exactly one directory. JobChanged can also report other changes while the state is Running.
    /// </summary>
    [Fact]
    public async Task Jobs_submitted_while_others_finish_each_start_once()
    {
        var jobs = new System.Collections.Concurrent.ConcurrentBag<Job>();
        await Parallel.ForAsync(0, 120, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = TestContext.Current.CancellationToken }, (i, _) =>
        {
            jobs.Add(_jobs.Submit(new JobRequest { Kind = JobKind.CreateDirectory, Sources = [], Destination = Location.FileSystem(_dst), NewName = $"d{i:D3}" }));
            return ValueTask.CompletedTask;
        });
        // A busy machine only takes longer (CI took 16 s where a desktop takes 1); a queued job with nothing running and
        // nothing finishing was lost by the scheduler.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int lastFinished = -1;
        var lastProgress = TimeSpan.Zero;
        while (true)
        {
            var states = jobs.Select(j => j.State).ToList();
            int finished = states.Count(s => s.IsFinished());
            if (finished == states.Count) break;
            if (finished != lastFinished) (lastFinished, lastProgress) = (finished, clock.Elapsed);
            if (!states.Any(s => s.IsActive()) && clock.Elapsed - lastProgress > TimeSpan.FromSeconds(5))
                Assert.Fail($"The scheduler lost a job: {states.Count(s => s == JobState.Queued)} queued, none running, {finished} of {states.Count} finished.");
            Assert.True(clock.Elapsed < TimeSpan.FromMinutes(3), $"Only {finished} of {states.Count} finished in 3 minutes.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        Assert.All(jobs, j => Assert.True(j.State == JobState.Completed, $"{j.Title}: {j.State} {string.Join("; ", j.Issues.Select(i => i.Message))}"));
        Assert.All(jobs, j => Assert.NotNull(j.StartedUtc));
        Assert.Equal(120, Directory.GetDirectories(_dst).Length);
    }

    [Fact]
    public void Huge_job_uses_bounded_overlap_scopes_and_recovery_source_sample()
    {
        var sources = Enumerable.Range(0, 5000)
            .Select(i => ItemRef.ForFileSystemPath(Path.Combine(_src, $"f{i:0000}.txt"), EntryKind.File)).ToArray();
        var request = new JobRequest { Kind = JobKind.Copy, Sources = sources, Destination = Location.FileSystem(_dst) };
        var (title, device, reads, writes) = _jobs.Describe(request);
        Assert.Single(reads);
        Assert.Single(writes);
        Assert.Equal(_src, reads[0]);
        Assert.Equal(_dst, writes[0]);
        var job = new Job(request, title, device, reads, writes);
        using (JobJournal.Create(Path.Combine(_dir.Path, "journal"), job)) { }
        var interrupted = Assert.Single(JournalRecovery.Scan(Path.Combine(_dir.Path, "journal")));
        Assert.Equal(5000, interrupted.SourceCount);
        Assert.Equal(64, interrupted.Sources.Count);

        // The durable manifest lists every source; a close retains it until an owned retention pass.
        Assert.True(interrupted.SourcesKnown);
        var all = JournalRecovery.LoadSources(interrupted);
        Assert.Equal(sources.Select(s => s.FileSystemPath), all);
        JournalRecovery.Close(interrupted, LocalizedText.Rendered("test"));
        Assert.True(File.Exists(interrupted.ManifestPath));
        Assert.Empty(JournalRecovery.Scan(Path.Combine(_dir.Path, "journal")));
    }

    [Fact]
    public void A_job_still_running_is_not_interrupted_even_to_another_FileCat()
    {
        // Release plan DPI P04: a second FileCat on the same profile (--new-instance, one window per profile turned off,
        // or a first one not answering) scanned the journals at its start and showed a running job as interrupted, with
        // its partial files offered for deletion and its renames for finishing.
        var request = new JobRequest { Kind = JobKind.Copy, Sources = [ItemRef.ForFileSystemPath(Path.Combine(_src, "a.txt"), EntryKind.File)], Destination = Location.FileSystem(_dst) };
        var job = new Job(request, LocalizedText.Rendered("Copy"), "device", [_src], [_dst]);
        string journals = Path.Combine(_dir.Path, "journal-live");
        using (var live = JobJournal.Create(journals, job))
        {
            live.StagingDirectory(_dst);
            live.Intent("copy", Path.Combine(_src, "a.txt"), Path.Combine(_dst, "a.txt"), Path.Combine(_dst, ".fc-live-1.tmp"));
            Assert.Empty(JournalRecovery.Scan(journals));
            Assert.Single(Directory.GetFiles(journals, "job-*.fcj")); // nor pruned
        }
        // Its writer gone without an end record (a crash): now it is interrupted.
        Assert.Single(JournalRecovery.Scan(journals));
    }

    [Fact]
    public async Task A_finished_job_keeps_no_manifest_and_a_torn_manifest_is_not_trusted()
    {
        var files = Enumerable.Range(0, 100).Select(i =>
        {
            var p = Path.Combine(_src, $"m{i:000}.txt");
            File.WriteAllText(p, "x");
            return p;
        }).ToList();
        var job = await WaitAsync(Submit(JobKind.Copy, files, _dst));
        Assert.Equal(JobState.Completed, job.State);
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir.Path, "journal"), "*.sources"));

        // A manifest cut short by a crash does not stand in for the selection.
        var request = new JobRequest { Kind = JobKind.Copy, Sources = files.Select(Item).ToList(), Destination = Location.FileSystem(_dst) };
        var (title, device, reads, writes) = _jobs.Describe(request);
        var crashed = new Job(request, title, device, reads, writes);
        var journalDir = Path.Combine(_dir.Path, "journal-torn");
        using (JobJournal.Create(journalDir, crashed)) { }
        var manifest = Assert.Single(Directory.GetFiles(journalDir, "*.sources"));
        File.WriteAllLines(manifest, File.ReadLines(manifest).Take(70).ToList());
        var interrupted = Assert.Single(JournalRecovery.Scan(journalDir));
        Assert.Null(JournalRecovery.LoadSources(interrupted));
    }
    [Fact]
    public async Task Copies_tree_and_leaves_no_staged_files()
    {
        File.WriteAllText(Path.Combine(_src, "a.txt"), "alpha");
        Directory.CreateDirectory(Path.Combine(_src, "sub", "deep"));
        File.WriteAllText(Path.Combine(_src, "sub", "deep", "b.bin"), new string('x', 100_000));
        Directory.CreateDirectory(Path.Combine(_src, "empty"));
        var job = await WaitAsync(Submit(JobKind.Copy, [_src], _dst));
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("alpha", File.ReadAllText(Path.Combine(_dst, "src", "a.txt")));
        Assert.Equal(100_000, new FileInfo(Path.Combine(_dst, "src", "sub", "deep", "b.bin")).Length);
        Assert.True(Directory.Exists(Path.Combine(_dst, "src", "empty")));
        Assert.Empty(Directory.GetFiles(_dst, JournalRecovery.StagedPrefix + "*", SearchOption.AllDirectories));
        Assert.Equal([0], job.CompletedRootIndices);
    }

    [Theory]
    [InlineData(ConflictPolicy.Skip, "old", 1)]
    [InlineData(ConflictPolicy.Replace, "new", 1)]
    [InlineData(ConflictPolicy.KeepBothRenameIncoming, "old", 2)]
    [InlineData(ConflictPolicy.KeepBothRenameExisting, "new", 2)]
    public async Task Conflict_policies(ConflictPolicy policy, string expectedContent, int expectedFiles)
    {
        var s = Path.Combine(_src, "f.txt");
        File.WriteAllText(s, "new");
        File.WriteAllText(Path.Combine(_dst, "f.txt"), "old");
        var job = await WaitAsync(Submit(JobKind.Copy, [s], _dst, o => o.Conflicts = policy));
        Assert.Equal(expectedContent, File.ReadAllText(Path.Combine(_dst, "f.txt")));
        Assert.Equal(expectedFiles, Directory.GetFiles(_dst).Length);
        Assert.True(job.State is JobState.Completed or JobState.CompletedWithIssues);
    }

    [Fact]
    public async Task Ask_policy_waits_for_a_decision_and_apply_to_all_is_job_scoped()
    {
        for (int i = 0; i < 3; i++)
        {
            File.WriteAllText(Path.Combine(_src, $"f{i}.txt"), "new");
            File.WriteAllText(Path.Combine(_dst, $"f{i}.txt"), "old");
        }
        int asked = 0;
        _jobs.DecisionRequested += d =>
        {
            Interlocked.Increment(ref asked);
            d.Resolve(new Decision(DecisionAction.Replace, ApplyToAll: true));
        };
        var job = await WaitAsync(Submit(JobKind.Copy, Directory.GetFiles(_src), _dst));
        Assert.Equal(1, asked);
        Assert.All(Directory.GetFiles(_dst), f => Assert.Equal("new", File.ReadAllText(f)));
        Assert.Equal(JobState.Completed, job.State);
    }

    [Fact]
    public async Task Folder_cannot_be_copied_into_itself()
    {
        var inner = Directory.CreateDirectory(Path.Combine(_src, "inner")).FullName;
        var job = await WaitAsync(Submit(JobKind.Copy, [_src], inner));
        Assert.Equal(JobState.Failed, job.State);
        Assert.False(Directory.Exists(Path.Combine(inner, "src")));
    }

    [Fact]
    public async Task Same_volume_move_merges_folders_and_can_be_undone()
    {
        Directory.CreateDirectory(Path.Combine(_src, "m"));
        File.WriteAllText(Path.Combine(_src, "m", "one.txt"), "1");
        Directory.CreateDirectory(Path.Combine(_dst, "m"));
        File.WriteAllText(Path.Combine(_dst, "m", "two.txt"), "2");
        var job = await WaitAsync(Submit(JobKind.Move, [Path.Combine(_src, "m")], _dst));
        Assert.Equal(JobState.Completed, job.State);
        Assert.True(File.Exists(Path.Combine(_dst, "m", "one.txt")));
        Assert.True(File.Exists(Path.Combine(_dst, "m", "two.txt")));
        Assert.False(Directory.Exists(Path.Combine(_src, "m")));
        Assert.True(job.CanUndo);
        var report = UndoService.Undo(job, new PortableFileOperations());
        Assert.Contains(report, r => r.StartsWith("Restored"));
        Assert.True(File.Exists(Path.Combine(_src, "m", "one.txt")));
    }

    [Fact]
    public async Task Permanent_delete_removes_tree()
    {
        Directory.CreateDirectory(Path.Combine(_src, "t", "u"));
        File.WriteAllText(Path.Combine(_src, "t", "u", "x.txt"), "x");
        var ro = Path.Combine(_src, "t", "ro.txt");
        File.WriteAllText(ro, "r");
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        _jobs.DecisionRequested += d => d.Resolve(new Decision(DecisionAction.Proceed, true));
        var job = await WaitAsync(Submit(JobKind.Delete, [Path.Combine(_src, "t")]));
        Assert.Equal(JobState.Completed, job.State);
        Assert.False(Directory.Exists(Path.Combine(_src, "t")));
    }

    [Fact]
    public async Task Delete_of_a_directory_link_never_touches_the_target()
    {
        var target = _dir.Dir("target");
        File.WriteAllText(Path.Combine(target, "keep.txt"), "keep");
        var link = Path.Combine(_src, "link");
        try { Directory.CreateSymbolicLink(link, target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; } // no privilege on this machine
        var job = await WaitAsync(Submit(JobKind.Delete, [link]));
        Assert.Equal(JobState.Completed, job.State);
        Assert.False(Directory.Exists(link));
        Assert.True(File.Exists(Path.Combine(target, "keep.txt")));
    }

    /// <summary>File operations that call one folder a mount point, as a drive mounted inside a folder is on Linux and macOS.</summary>
    /// <summary>As a bind mount: the folder at <paramref name="mountPoint"/> is the folder <paramref name="mounted"/>.</summary>
    private sealed class BindMountedAt(string mountPoint, string mounted) : ReviewedReplacementTestFiles
    {
        public override string? GetFileIdentity(string path) =>
            base.GetFileIdentity(string.Equals(Path.GetFullPath(path), mountPoint, StringComparison.Ordinal) ? mounted : path);
    }

    /// <summary>
    /// A bind mount shows the source folder under a second path, which neither the paths nor their final paths reveal:
    /// copying the source there copies it into itself, so the copy is refused by the folders' identities.
    /// </summary>
    [Fact]
    public async Task Folder_cannot_be_copied_into_itself_under_another_path()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Bind mounts and device-inode identities are Linux and macOS.");
        string view = _dir.Dir("view");
        File.WriteAllText(Path.Combine(_src, "a.txt"), "a");
        var jobs = new JobManager(new BindMountedAt(Path.GetFullPath(view), _src), _providers, Path.Combine(_dir.Path, "journal-bind"));
        var job = await WaitAsync(jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [Item(_src)], Destination = Location.FileSystem(view), Options = new TransferOptions(),
        }));
        Assert.Equal(JobState.Failed, job.State);
        Assert.False(Directory.Exists(Path.Combine(view, "src")));
        Assert.Contains(job.Issues, i => i.Message.ToString().StartsWith("A folder cannot be copied or moved into itself", StringComparison.Ordinal));
    }

    /// <summary>
    /// The same with a real bind mount (gated): FILECAT_TEST_BIND_MOUNT names a folder whose "view" folder is a bind mount
    /// of its "data" folder (Linux as root: mount --bind folder/data folder/view).
    /// </summary>
    [Fact]
    public async Task A_folder_is_not_copied_into_itself_through_a_real_bind_mount()
    {
        string folder = Environment.GetEnvironmentVariable("FILECAT_TEST_BIND_MOUNT") ?? "";
        if (folder.Length == 0) Assert.Skip("Set FILECAT_TEST_BIND_MOUNT to a folder whose \"view\" folder is a bind mount of its \"data\" folder.");
        string data = Path.Combine(folder, "data"), view = Path.Combine(folder, "view");
        var files = new UnixFileOperations();
        Assert.Equal(files.GetFileIdentity(data), files.GetFileIdentity(view));
        // A fresh folder each run: the mount may hold an earlier run's items.
        string name = "sub-" + Guid.NewGuid().ToString("N")[..8];
        string sub = Directory.CreateDirectory(Path.Combine(data, name)).FullName;
        File.WriteAllText(Path.Combine(sub, "b.txt"), "b");
        Assert.NotNull(SyncPlanner.Overlap(data, Path.Combine(view, name), files.GetFinalPath, files.GetFileIdentity));
        var jobs = new JobManager(files, _providers, Path.Combine(_dir.Path, "journal-bind-real"));
        var job = await WaitAsync(jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [Item(sub)], Destination = Location.FileSystem(Path.Combine(view, name)),
            Options = new TransferOptions(),
        }));
        Assert.Equal(JobState.Failed, job.State);
        Assert.False(Directory.Exists(Path.Combine(sub, name)));
        Assert.Equal(["b.txt"], Directory.GetFileSystemEntries(sub).Select(Path.GetFileName));
    }

    private sealed class MountedAt(string mountPoint) : PortableFileOperations, IFileSystemOperations
    {
        bool IFileSystemOperations.IsMountPoint(string path) => string.Equals(Path.GetFullPath(path), mountPoint, StringComparison.Ordinal);
    }

    /// <summary>
    /// A permanent delete of a folder stops at a folder inside it where another file system is mounted (a drive, a share,
    /// a bind mount, which on Linux and macOS is an ordinary directory): it says so, deletes the rest, and leaves the
    /// mounted volume and the folders above it (found reviewing V23 B01; rm -r would empty the volume).
    /// </summary>
    [Fact]
    public async Task A_permanent_delete_never_reaches_into_a_file_system_mounted_inside()
    {
        string doomed = Path.Combine(_src, "doomed"), mount = Path.Combine(doomed, "usb");
        Directory.CreateDirectory(Path.Combine(doomed, "sub"));
        Directory.CreateDirectory(mount);
        File.WriteAllText(Path.Combine(doomed, "a.txt"), "a");
        File.WriteAllText(Path.Combine(doomed, "sub", "b.txt"), "b");
        File.WriteAllText(Path.Combine(mount, "on-the-stick.txt"), "keep");
        var jobs = new JobManager(new MountedAt(Path.GetFullPath(mount)), _providers, Path.Combine(_dir.Path, "journal-mounted"));
        var job = await WaitAsync(jobs.Submit(new JobRequest { Kind = JobKind.Delete, Sources = [Item(doomed)] }));
        Assert.True(File.Exists(Path.Combine(mount, "on-the-stick.txt")));
        Assert.False(File.Exists(Path.Combine(doomed, "a.txt")) || Directory.Exists(Path.Combine(doomed, "sub")));
        Assert.True(Directory.Exists(doomed));
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Contains(job.Issues, i => i.Path == mount && i.Message.ToString().StartsWith("Another file system is mounted here", StringComparison.Ordinal));
    }

    /// <summary>
    /// The same with a real mount (gated): FILECAT_TEST_MOUNT_INSIDE names a folder whose "mnt" folder has a file system
    /// mounted on it, holding a file "on-the-mount.txt" (Linux as root: mount -t tmpfs none folder/mnt).
    /// </summary>
    [Fact]
    public async Task A_permanent_delete_stops_at_a_real_mount_inside()
    {
        string folder = Environment.GetEnvironmentVariable("FILECAT_TEST_MOUNT_INSIDE") ?? "";
        if (folder.Length == 0) Assert.Skip("Set FILECAT_TEST_MOUNT_INSIDE to a folder with a file system mounted at its \"mnt\" folder.");
        string mount = Path.Combine(folder, "mnt");
        Assert.True(File.Exists(Path.Combine(mount, "on-the-mount.txt")), "Put on-the-mount.txt on the mounted file system.");
        File.WriteAllText(Path.Combine(folder, "beside.txt"), "x");
        var job = await WaitAsync(Submit(JobKind.Delete, [folder]));
        Assert.True(File.Exists(Path.Combine(mount, "on-the-mount.txt")));
        Assert.False(File.Exists(Path.Combine(folder, "beside.txt")));
        Assert.Contains(job.Issues, i => i.Path == mount && i.Message.ToString().StartsWith("Another file system is mounted here", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancel_leaves_no_partial_destination()
    {
        var big = Path.Combine(_src, "big.bin");
        using (var fs = new FileStream(big, FileMode.Create)) fs.SetLength(200L * 1024 * 1024);
        var job = Submit(JobKind.Copy, [big], _dst, o => o.RateLimit = 5 * 1024 * 1024);
        await CancelAfterFirstProgress(job);
        Assert.Equal(JobState.Canceled, job.State);
        Assert.False(File.Exists(Path.Combine(_dst, "big.bin")));
        Assert.Empty(Directory.GetFiles(_dst));
        Assert.True(File.Exists(big));
    }

    [Fact]
    public async Task Cancellation_fixture_reports_startup_error_and_retires_its_job()
    {
        string source = Path.Combine(_src, "refused.txt");
        File.WriteAllText(source, "preserve the fixture source");
        var jobs = new JobManager(new RefusingFixtureCopy(), _providers, Path.Combine(_dir.Path, "refused-journal"));
        var job = jobs.Submit(new JobRequest { Kind = JobKind.Copy, Sources = [Item(source)], Destination = Location.FileSystem(_dst) });
        var error = await Assert.ThrowsAsync<IOException>(() => CancelAfterFirstProgress(job));
        Assert.Contains("Controlled fixture copy startup failure", error.Message);
        Assert.Equal(JobState.Canceled, job.State);
        Assert.Empty(Directory.GetFiles(_dst));
        Assert.Equal("preserve the fixture source", File.ReadAllText(source));
    }

    private sealed class RefusingFixtureCopy : PortableFileOperations
    {
        public override void CopyFile(string source, string destination, FileCopyOptions options, CopyProgressCallback? progress, CancellationToken ct)
            => throw new IOException("Controlled fixture copy startup failure.");
    }

    private static async Task CancelAfterFirstProgress(Job job)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while (job.BytesDone == 0 && !job.State.IsFinished())
            {
                if (job.Decision is { } decision)
                    throw new IOException($"The cancellation fixture could not start copying: {decision.Request.Message}");
                if (started.Elapsed > TimeSpan.FromSeconds(30))
                    throw new TimeoutException($"The cancellation fixture made no copy progress; job is {job.State}.");
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }
            Assert.True(job.BytesDone > 0, $"The copy finished without reaching the cancellation checkpoint: {job.State}.");
        }
        finally
        {
            job.Cancel();
            await WaitAsync(job);
        }
    }

    [Fact]
    public async Task Overlapping_job_waits_for_the_first()
    {
        var big = Path.Combine(_src, "big.bin");
        using (var fs = new FileStream(big, FileMode.Create)) fs.SetLength(60L * 1024 * 1024);
        var first = Submit(JobKind.Copy, [big], _dst, o => o.RateLimit = 40 * 1024 * 1024);
        var second = Submit(JobKind.Delete, [big]);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Queued, second.State);
        Assert.Same(first, second.WaitingFor);
        await WaitAsync(first);
        await WaitAsync(second);
        Assert.True(File.Exists(Path.Combine(_dst, "big.bin")));
        Assert.False(File.Exists(big));
    }

    [Fact]
    public async Task Canceling_a_queued_job_finishes_it_at_once()
    {
        var big = Path.Combine(_src, "big.bin");
        using (var fs = new FileStream(big, FileMode.Create)) fs.SetLength(60L * 1024 * 1024);
        var finished = new List<Job>();
        _jobs.JobFinished += j => { lock (finished) finished.Add(j); };
        var first = Submit(JobKind.Copy, [big], _dst, o => o.RateLimit = 10 * 1024 * 1024);
        var second = Submit(JobKind.Delete, [big]);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Queued, second.State);
        second.Cancel();
        Assert.Equal(JobState.Canceled, second.State);
        lock (finished) Assert.Contains(second, finished);
        Assert.False(first.State.IsFinished());
        first.Cancel();
        await WaitAsync(first);
        Assert.True(File.Exists(big));
    }

    [Fact]
    public async Task Filtered_copy_transfers_only_matches()
    {
        File.WriteAllText(Path.Combine(_src, "a.cs"), "a");
        File.WriteAllText(Path.Combine(_src, "b.txt"), "b");
        Directory.CreateDirectory(Path.Combine(_src, "d"));
        File.WriteAllText(Path.Combine(_src, "d", "c.cs"), "c");
        var job = await WaitAsync(Submit(JobKind.Copy, [_src], _dst, o => o.Filter = Mask.Parse("*.cs")));
        Assert.True(File.Exists(Path.Combine(_dst, "src", "a.cs")));
        Assert.True(File.Exists(Path.Combine(_dst, "src", "d", "c.cs")));
        Assert.False(File.Exists(Path.Combine(_dst, "src", "b.txt")));
        Assert.NotEqual(JobState.Failed, job.State);
    }

    /// <summary>
    /// A folder listed before a matching file (NTFS lists "a" before "z.cs"; ext4 in any order) once made its parent
    /// implicitly, and the parent's own step then failed on "already exists" and waited for an answer.
    /// </summary>
    [Fact]
    public async Task Filtered_copy_makes_each_folder_once_whatever_the_listing_order()
    {
        Directory.CreateDirectory(Path.Combine(_src, "a", "deeper"));
        File.WriteAllText(Path.Combine(_src, "a", "deeper", "c.cs"), "c");
        File.WriteAllText(Path.Combine(_src, "z.cs"), "z");
        var stamp = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        Directory.SetLastWriteTimeUtc(Path.Combine(_src, "a"), stamp);
        var job = await WaitAsync(Submit(JobKind.Copy, [_src], _dst, o => o.Filter = Mask.Parse("*.cs")));
        Assert.Equal(JobState.Completed, job.State);
        Assert.True(File.Exists(Path.Combine(_dst, "src", "z.cs")));
        Assert.True(File.Exists(Path.Combine(_dst, "src", "a", "deeper", "c.cs")));
        // A folder made on behalf of what is inside it still gets its own times.
        Assert.Equal(stamp, Directory.GetLastWriteTimeUtc(Path.Combine(_dst, "src", "a")));
    }

    [Fact]
    public async Task Create_and_rename_record_undo()
    {
        var mk = await WaitAsync(_jobs.Submit(new JobRequest { Kind = JobKind.CreateDirectory, Destination = Location.FileSystem(_dst), NewName = Path.Combine("new", "nested") }));
        Assert.True(Directory.Exists(Path.Combine(_dst, "new", "nested")));
        UndoService.Undo(mk, new PortableFileOperations());
        Assert.False(Directory.Exists(Path.Combine(_dst, "new")));

        var f = Path.Combine(_src, "Name.txt");
        File.WriteAllText(f, "n");
        var rn = await WaitAsync(Submit(JobKind.Rename, [f], newName: "name.txt"));
        Assert.Equal(JobState.Completed, rn.State);
        Assert.Contains("name.txt", Directory.GetFiles(_src).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Journal_records_end_and_detects_interrupted_jobs()
    {
        File.WriteAllText(Path.Combine(_src, "a.txt"), "a");
        await WaitAsync(Submit(JobKind.Copy, [Path.Combine(_src, "a.txt")], _dst));
        var journalDir = Path.Combine(_dir.Path, "journal");
        Assert.Empty(JournalRecovery.Scan(journalDir));

        // Simulate a crash: a journal with an open publish intent and a leftover staged file.
        var staged = Path.Combine(_dst, JournalRecovery.StagedPrefix + "abcdef12-1.tmp");
        File.WriteAllText(staged, "partial");
        // A leftover of an earlier version, which staged with ".~fc-", is found in the staging folder too.
        var legacy = Path.Combine(_dst, JournalRecovery.LegacyStagedPrefix + "abcdef12-2.tmp");
        File.WriteAllText(legacy, "partial");
        var path = Path.Combine(journalDir, "job-20260101000000-abcdef12.fcj");
        string Line(string json) => $"{Crc32.HashToUInt32(System.Text.Encoding.UTF8.GetBytes(json)):x8} {json}\n";
        var completed = string.Concat(Enumerable.Range(2, 500).Select(n =>
            Line($"{{\"t\":\"intent\",\"n\":{n},\"op\":\"copy\",\"path\":\"f{n}\"}}") +
            Line($"{{\"t\":\"done\",\"n\":{n},\"outcome\":\"Committed\"}}")));
        File.WriteAllText(path,
            Line("{\"t\":\"begin\",\"id\":\"abcdef12\",\"kind\":\"Copy\",\"title\":\"Copy x\",\"created\":\"2026-01-01T00:00:00Z\",\"sources\":[\"a\"]}") +
            Line($"{{\"t\":\"stagedir\",\"path\":{System.Text.Json.JsonSerializer.Serialize(_dst)}}}") +
            Line($"{{\"t\":\"intent\",\"n\":1,\"op\":\"publish\",\"path\":\"a\",\"target\":\"b\",\"staged\":{System.Text.Json.JsonSerializer.Serialize(staged)}}}") +
            completed +
            "deadbeef {\"t\":\"done\",\"n\":1}\n"); // torn/corrupt tail must be ignored
        var interrupted = Assert.Single(JournalRecovery.Scan(journalDir));
        Assert.Single(interrupted.OpenIntents);
        Assert.Equal(500, interrupted.CompletedSteps);
        Assert.Contains(staged, JournalRecovery.FindStagedLeftovers(interrupted));
        Assert.Contains(legacy, JournalRecovery.FindStagedLeftovers(interrupted));
        // A damaged record remains evidence. The claim cannot certify a safe closure from this history.
        Assert.False(JournalRecovery.TryClose(interrupted, LocalizedText.Rendered("cleaned")));
        Assert.Single(JournalRecovery.Scan(journalDir));
    }

    [Fact]
    public void Extracted_member_names_are_validated()
    {
        Assert.NotNull(SafeNames.Validate("../evil"));
        Assert.NotNull(SafeNames.Validate("a/b"));
        Assert.NotNull(SafeNames.Validate("file.txt:stream"));
        Assert.NotNull(SafeNames.Validate(".."));
        Assert.Null(SafeNames.Validate("ok.txt"));
    }

    [Fact]
    public async Task Captured_selection_runs_by_position_after_the_listing_moved_on()
    {
        File.WriteAllText(Path.Combine(_src, "a.txt"), "a");
        File.WriteAllText(Path.Combine(_src, "b.txt"), "b");
        var store = new EntryStore();
        store.Append([new EntryData("a.txt", EntryKind.File, 1), new EntryData("missing.txt", EntryKind.File, 1), new EntryData("b.txt", EntryKind.File, 1)]);
        var snapshot = new SelectionSnapshot(_providers.Get(Schemes.FileSystem), Location.FileSystem(_src), store, [2, 1, 0]);
        store.Dispose(); // the listing navigated away; the lease keeps the capture readable
        var job = await WaitAsync(_jobs.Submit(new JobRequest { Kind = JobKind.Copy, Sources = snapshot, Destination = Location.FileSystem(_dst) }));
        Assert.Equal([0, 2], job.CompletedRootIndices);
        Assert.Equal([1], job.FailedRootIndices);
        Assert.Equal("b", File.ReadAllText(Path.Combine(_dst, "b.txt")));
        Assert.Equal(Location.FileSystem(_src), Assert.Single(ItemSources.Parents(snapshot)!));
        snapshot.Release();
        Assert.Throws<ObjectDisposedException>(() => store[0]);
        Assert.Throws<ObjectDisposedException>(() => snapshot[0]);
        Assert.Equal(1, snapshot.GetStoreIndex(1)); // positions stay mappable for unmarking
    }

    [Fact]
    public async Task Result_items_recreate_relative_folders_unless_flattened()
    {
        var deep = Directory.CreateDirectory(Path.Combine(_src, "x", "y")).FullName;
        File.WriteAllText(Path.Combine(deep, "r.txt"), "r");
        var item = new ItemRef(Location.FileSystem(deep), "r.txt", EntryKind.File) { RelativeFolder = Path.Combine("x", "y") };
        Assert.Equal(item, new ItemRef(Location.FileSystem(deep), "r.txt", EntryKind.File)); // not part of identity
        await WaitAsync(_jobs.Submit(new JobRequest { Kind = JobKind.Copy, Sources = [item], Destination = Location.FileSystem(_dst) }));
        Assert.True(File.Exists(Path.Combine(_dst, "x", "y", "r.txt")));
        var flat = Path.Combine(_dir.Path, "flat");
        await WaitAsync(_jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [item], Destination = Location.FileSystem(flat), Options = new TransferOptions { Flatten = true },
        }));
        Assert.True(File.Exists(Path.Combine(flat, "r.txt")));
    }

    [Fact]
    public async Task Unrecyclable_items_are_left_alone_or_deleted_by_consent_with_positions()
    {
        // The portable layer has no Recycle Bin on Windows, so every item is classified as unrecyclable.
        if (!OperatingSystem.IsWindows()) Assert.Skip("The Recycle Bin's classification of items is Windows'.");
        var files = Enumerable.Range(0, 3).Select(i => Path.Combine(_src, $"u{i}.txt")).ToList();
        foreach (var f in files) File.WriteAllText(f, "u");
        var kept = await WaitAsync(Submit(JobKind.Recycle, files));
        Assert.Equal([0, 1, 2], kept.FailedRootIndices);
        Assert.All(files, f => Assert.True(File.Exists(f)));
        Assert.Equal(3, kept.ItemsTotal);
        var deleted = await WaitAsync(Submit(JobKind.Recycle, files, configure: o => o.PermanentlyDeleteUnrecyclable = true));
        Assert.Equal([0, 1, 2], deleted.CompletedRootIndices);
        Assert.All(files, f => Assert.False(File.Exists(f)));
    }

    [Fact]
    public void Undo_is_not_recorded_partially_for_huge_operations()
    {
        var request = new JobRequest { Kind = JobKind.Move, Sources = [Item(_src)], Destination = Location.FileSystem(_dst) };
        var job = new Job(request, LocalizedText.Rendered("Move"), "local", [], []);
        for (int i = 0; i <= Job.UndoLimit; i++) job.AddUndo(new UndoStep(UndoKind.MoveBack, "a", "b", 0, 0));
        Assert.True(job.UndoTruncated);
        Assert.Empty(job.UndoSteps);
        job.AddUndo(new UndoStep(UndoKind.MoveBack, "a", "b", 0, 0));
        Assert.Empty(job.UndoSteps);
    }
}
