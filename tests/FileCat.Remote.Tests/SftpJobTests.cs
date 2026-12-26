using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Remote.Sftp;

namespace FileCat.Remote.Tests;

public sealed class SftpJobTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "filecat-remote-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeSftpServer _server = new();
    private readonly ScriptedInteraction _ui = new() { HostKeyAnswer = HostKeyDecision.AcceptOnce };
    private readonly RemoteProfile _profile = new() { Name = "Test", Host = "files.example", User = "user" };
    private readonly SftpConnections _connections;
    private readonly SftpProvider _sftp;
    private readonly MarkingOps _ops = new();
    private readonly JobManager _jobs;
    private readonly string _local;

    /// <summary>Records download marks (the portable file system has no Mark-of-the-Web).</summary>
    private sealed class MarkingOps : PortableFileOperations
    {
        public Dictionary<string, string> Marks { get; } = [];
        public Action<string, string>? AfterMove { get; set; }
        public bool ReportEncryptedOpenedSource { get; set; }
        public string? ReportOpenedSourceIdentity { get; set; }
        public override FileAttributes GetOpenedFileAttributes(Microsoft.Win32.SafeHandles.SafeFileHandle file) =>
            base.GetOpenedFileAttributes(file) | (ReportEncryptedOpenedSource ? FileAttributes.Encrypted : 0);
        public override string? GetOpenedFileIdentity(Microsoft.Win32.SafeHandles.SafeFileHandle file) =>
            ReportOpenedSourceIdentity ?? base.GetOpenedFileIdentity(file);
        public override string? ReadOriginMark(string path) => Marks.GetValueOrDefault(path);
        public override bool WriteOriginMark(string path, string mark)
        {
            Marks[path] = mark;
            return true;
        }

        // Like an alternate data stream, the mark moves with the file.
        public override void Move(string source, string destination, bool replaceExisting, bool writeThrough = false)
        {
            base.Move(source, destination, replaceExisting, writeThrough);
            if (Marks.Remove(source, out var m)) Marks[destination] = m;
            AfterMove?.Invoke(source, destination);
        }
    }

    public SftpJobTests()
    {
        _local = Directory.CreateDirectory(Path.Combine(_dir, "local")).FullName;
        _connections = new SftpConnections(id => id == _profile.Id ? _profile : null, new FakeConnector(_server),
            new HostKeyTrust(Path.Combine(_dir, "known_hosts"), []), new SessionSecretStore(), _ui);
        for (int i = 0; i < 20; i++) _ui.Secrets.Enqueue("secret");
        _sftp = new SftpProvider(_connections, () => [_profile], p => p);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        providers.Register(_sftp);
        SftpJobs.Register();
        _jobs = new JobManager(_ops, providers, Path.Combine(_dir, "journal"));
    }

    public void Dispose()
    {
        _connections.Dispose();
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    private Location Remote(string path) => SftpProvider.At(_profile, path);

    private ItemRef RemoteItem(string folder, string name, EntryKind kind = EntryKind.File) => new(Remote(folder), name, kind);

    private string LocalFile(string relative, string content)
    {
        string path = Path.Combine(_local, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private async Task<Job> RunAsync(JobRequest request, DecisionAction answer = DecisionAction.Skip)
    {
        var job = _jobs.Submit(request);
        while (!job.State.IsFinished())
        {
            job.Decision?.Resolve(new Decision(answer));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        return job;
    }

    private IEnumerable<string> Names(string folder) => _server.Lookup(folder, true)!.Children.Keys;

    [Fact]
    public async Task Windows_publication_keeps_a_read_handle_that_excludes_exclusive_source_open()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "This is the Windows source-sharing boundary.");
        string source = LocalFile("held-publish.txt", "source content");
        _server.Dir("/up");
        bool exclusiveRefused = false;
        _server.AfterRename = () =>
        {
            try
            {
                using var exclusive = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) { exclusiveRefused = true; }
        };
        var job = await RunAsync(new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
            Destination = Remote("/up"),
        });
        Assert.Equal(JobState.Completed, job.State);
        Assert.True(exclusiveRefused);
        Assert.Equal("source content", _server.Read("/up/held-publish.txt"));
    }

    [Theory]
    [InlineData(VerifyMode.Native)]
    [InlineData(VerifyMode.ReadBack)]
    public async Task A_late_efs_flip_with_unchanged_size_and_time_keeps_the_remote_stage_unpublished(VerifyMode verify)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Opened-file EFS attributes are a Windows output boundary.");
        string source = LocalFile("late-efs.bin", "stable payload");
        long length = new FileInfo(source).Length;
        DateTime modified = File.GetLastWriteTimeUtc(source);
        _server.Dir("/up");
        int flips = 0;
        _server.BeforeStat = path =>
        {
            if (!path.StartsWith("/up/.fc-", StringComparison.Ordinal)) return;
            _ops.ReportEncryptedOpenedSource = true;
            flips++;
            _server.BeforeStat = null;
        };
        var job = await RunAsync(new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
            Destination = Remote("/up"),
            Options = new TransferOptions { Verify = verify },
        });
        Assert.Equal(1, flips);
        Assert.Equal(length, new FileInfo(source).Length);
        Assert.Equal(modified, File.GetLastWriteTimeUtc(source));
        Assert.Empty(Names("/up"));
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains("EFS-protected without a matching approval", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_late_opened_source_identity_change_keeps_the_remote_stage_unpublished()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Opened-file identity is checked at the Windows output boundary.");
        string source = LocalFile("late-identity.bin", "stable payload");
        _ops.ReportOpenedSourceIdentity = "reviewed-file";
        _server.Dir("/up");
        _server.BeforeStat = path =>
        {
            if (!path.StartsWith("/up/.fc-", StringComparison.Ordinal)) return;
            _ops.ReportOpenedSourceIdentity = "replacement-file";
            _server.BeforeStat = null;
        };
        var job = await RunAsync(new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
            Destination = Remote("/up"),
        });
        Assert.Empty(Names("/up"));
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains("changed identity", StringComparison.Ordinal));
    }

    /// <summary>"Resume where safe" (P6): a dropped upload continues where the server's copy ends, once it is checked.</summary>
    [Fact]
    public async Task A_dropped_upload_continues_after_its_partial_copy_is_checked()
    {
        var data = new byte[5 * 1024 * 1024 + 99];
        new Random(8).NextBytes(data);
        string big = Path.Combine(_local, "big.bin");
        File.WriteAllBytes(big, data);
        _server.Dir("/up");
        _server.DropAfterBytes = 2 * 1024 * 1024 + 17;
        var job = _jobs.Submit(new JobRequest { Kind = JobKind.Copy, Sources = [ItemRef.ForFileSystemPath(big, EntryKind.File)], Destination = Remote("/up") });
        int asked = 0;
        while (!job.State.IsFinished())
        {
            if (job.Decision is { Task.IsCompleted: false } d)
            {
                asked++;
                _server.Down = false; // the connection is back
                d.Resolve(new Decision(DecisionAction.Retry));
            }
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.Equal(1, asked);
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(data, _server.Lookup("/up/big.bin", true)!.Data);
        Assert.Equal([2L * 1024 * 1024 + 17], _server.WritesAt);
        Assert.Contains(job.Issues, i => i.Message.ToString().Contains("continued at", StringComparison.Ordinal));
        Assert.Equal(["big.bin"], Names("/up")); // no temporary file left
        Assert.Equal(data.Length, job.BytesDone);
    }

    [Theory]
    [InlineData(DecisionAction.CancelJob)]
    [InlineData(DecisionAction.Skip)]
    public async Task Declining_a_dropped_upload_reports_a_stage_the_server_refuses_to_delete(DecisionAction action)
    {
        string source = LocalFile("cancel.bin", new string('s', 2 * 1024 * 1024));
        _server.Dir("/up");
        _server.DropAfterBytes = 128 * 1024;
        var job = _jobs.Submit(new JobRequest
        {
            Kind = JobKind.Move,
            Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
            Destination = Remote("/up"),
        });
        try
        {
            for (int i = 0; i < 500 && job.Decision is not { Task.IsCompleted: false }; i++)
                await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.True(job.Decision is { Task.IsCompleted: false }, "The dropped upload did not reach a pending decision.");
            string stage = Assert.Single(Names("/up"));
            Assert.StartsWith(".fc-", stage, StringComparison.Ordinal);
            Assert.NotEmpty(_server.Lookup("/up/" + stage, true)!.Data);

            _server.Down = false;
            _server.RefuseStageDelete = true;
            if (action == DecisionAction.CancelJob) job.Cancel();
            else job.Decision!.Resolve(new Decision(action));
            for (int i = 0; i < 500 && !job.State.IsFinished(); i++)
                await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.Equal(action == DecisionAction.CancelJob ? JobState.Canceled : JobState.Failed, job.State);
            Assert.Equal([stage], Names("/up"));
            Assert.False(_server.Exists("/up/cancel.bin"));
            Assert.Equal(2 * 1024 * 1024, new FileInfo(source).Length);
            Assert.Contains(job.Issues, issue => issue.Path == "/up/" + stage &&
                issue.Message.ToString().Contains("partial copy is left on the server", StringComparison.Ordinal));
            if (action == DecisionAction.Skip)
                Assert.Contains(job.Issues, issue => issue.Outcome == StepOutcome.Skipped);
        }
        finally
        {
            _server.Down = false;
            if (!job.State.IsFinished()) job.Cancel();
            for (int i = 0; i < 500 && !job.State.IsFinished(); i++)
                await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Retrying_a_changed_move_after_stage_cleanup_is_refused_reports_both_versions()
    {
        string source = LocalFile("changed-retry.bin", new string('o', 2 * 1024 * 1024));
        _server.Dir("/up");
        _server.DropAfterBytes = 128 * 1024;
        var job = _jobs.Submit(new JobRequest
        {
            Kind = JobKind.Move,
            Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
            Destination = Remote("/up"),
        });
        try
        {
            for (int i = 0; i < 500 && job.Decision is not { Task.IsCompleted: false }; i++)
                await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.True(job.Decision is { Task.IsCompleted: false });
            string stage = Assert.Single(Names("/up"));
            Assert.StartsWith(".fc-", stage, StringComparison.Ordinal);
            byte[] oldPrefix = _server.Lookup("/up/" + stage, true)!.Data.ToArray();
            Assert.NotEmpty(oldPrefix);

            _server.Down = false;
            _server.RefuseStageDelete = true;
            byte[] changed = Enumerable.Repeat((byte)'n', 2 * 1024 * 1024).ToArray();
            File.WriteAllBytes(source, changed);
            File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddMinutes(2));
            job.Decision!.Resolve(new Decision(DecisionAction.Retry));
            for (int i = 0; i < 1000 && !job.State.IsFinished(); i++)
                await Task.Delay(10, TestContext.Current.CancellationToken);

            Assert.Equal(JobState.CompletedWithIssues, job.State);
            Assert.False(File.Exists(source));
            Assert.Equal(changed, _server.Lookup("/up/changed-retry.bin", true)!.Data);
            Assert.Equal(oldPrefix, _server.Lookup("/up/" + stage, true)!.Data);
            Assert.Contains(job.Issues, issue => issue.Path == "/up/" + stage &&
                issue.Message.ToString().Contains("partial copy is left on the server", StringComparison.Ordinal));
            Assert.Equal(2, Names("/up").Count());
        }
        finally
        {
            _server.Down = false;
            _server.RefuseStageDelete = false;
            if (!job.State.IsFinished()) job.Cancel();
        }
    }

    [Fact]
    public async Task A_dropped_upload_whose_source_changed_starts_again()
    {
        string big = Path.Combine(_local, "big.bin");
        File.WriteAllBytes(big, new byte[3 * 1024 * 1024]);
        _server.Dir("/up");
        _server.DropAfterBytes = 1024 * 1024;
        var job = _jobs.Submit(new JobRequest { Kind = JobKind.Copy, Sources = [ItemRef.ForFileSystemPath(big, EntryKind.File)], Destination = Remote("/up") });
        var changed = Enumerable.Repeat((byte)7, 3 * 1024 * 1024).ToArray();
        while (!job.State.IsFinished())
        {
            if (job.Decision is { Task.IsCompleted: false } d)
            {
                File.WriteAllBytes(big, changed); // edited while the connection was down
                File.SetLastWriteTimeUtc(big, DateTime.UtcNow.AddMinutes(1));
                _server.Down = false;
                d.Resolve(new Decision(DecisionAction.Retry));
            }
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(changed, _server.Lookup("/up/big.bin", true)!.Data);
        Assert.Empty(_server.WritesAt); // nothing was continued: the whole file went again
        Assert.Equal(["big.bin"], Names("/up"));
    }

    [Fact]
    public async Task A_move_from_the_server_keeps_same_metadata_replacement_and_all_originals()
    {
        // A remote pathname and its size/time cannot bind a later delete to the bytes downloaded.
        var original = new Dictionary<string, string> { ["/src/m/a.txt"] = "a", ["/src/m/b.txt"] = "b", ["/src/m/sub/c.txt"] = "c" };
        foreach (var (path, content) in original) _server.File(path, content);
        // When the second file is read, the first is already copied: it changes on the server, and a new file appears.
        var read = new List<string>();
        _server.OnRead = path =>
        {
            read.Add(path);
            if (read.Count != 2) return;
            _server.OnRead = null;
            _server.File("/src/m/late.txt", "appeared during the move");
            DateTime modified = _server.Lookup(read[0], false)!.Modified;
            _server.File(read[0], "x"); // same length and timestamp as the downloaded "a"
            Assert.Equal(modified, _server.Lookup(read[0], false)!.Modified);
        };
        string dest = Directory.CreateDirectory(Path.Combine(_dir, "moved")).FullName;
        var job = await RunAsync(new JobRequest { Kind = JobKind.Move, Sources = [RemoteItem("/src", "m", EntryKind.Directory)], Destination = Location.FileSystem(dest) });
        Assert.True(job.State.IsFinished());
        foreach (var (path, content) in original) Assert.Equal(content, File.ReadAllText(Path.Combine(dest, path["/src/".Length..])));
        foreach (var (path, content) in original.Where(p => p.Key != read[0])) Assert.Equal(content, _server.Read(path));
        Assert.Equal("appeared during the move", _server.Read("/src/m/late.txt"));
        Assert.Equal("x", _server.Read(read[0]));
        Assert.NotNull(_server.Lookup("/src/m", false));
        Assert.Equal(JobState.CompletedWithIssues, job.State);
        Assert.Contains(job.Issues, i => i.Message.ToString().Contains("server original was kept", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_server_to_local_move_with_no_post_open_revision_keeps_its_source()
    {
        _server.File("/src/no-revision.txt", "exact A");
        _server.NoStatAfterOpen.Add("/src/no-revision.txt");
        string dest = Directory.CreateDirectory(Path.Combine(_dir, "no-revision")).FullName;
        var job = await RunAsync(new JobRequest
        {
            Kind = JobKind.Move,
            Sources = [RemoteItem("/src", "no-revision.txt")],
            Destination = Location.FileSystem(dest),
        });
        Assert.Equal("exact A", File.ReadAllText(Path.Combine(dest, "no-revision.txt")));
        Assert.Equal("exact A", _server.Read("/src/no-revision.txt"));
        Assert.Equal(JobState.CompletedWithIssues, job.State);
        Assert.Contains(job.Issues, i => i.Message.ToString().Contains("server original was kept", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Remote_folder_copy_refuses_a_linked_local_destination_child()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("The Windows destination-link boundary is under test.");
        _server.File("/src/folder/inside.txt", "remote bytes");
        string dest = Directory.CreateDirectory(Path.Combine(_dir, "linked-destination")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(_dir, "outside-destination")).FullName;
        string marker = Path.Combine(outside, "marker.txt");
        File.WriteAllText(marker, "outside marker");
        try { Directory.CreateSymbolicLink(Path.Combine(dest, "folder"), outside); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Creating an owned directory link is unavailable: " + ex.GetType().Name);
        }
        var job = await RunAsync(new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [RemoteItem("/src", "folder", EntryKind.Directory)],
            Destination = Location.FileSystem(dest),
        });
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal("outside marker", File.ReadAllText(marker));
        Assert.False(File.Exists(Path.Combine(outside, "inside.txt")));
        Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains("link", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_held_source_touched_while_its_copy_is_checked_is_kept()
    {
        // A Low of the review of 67b3d66a: the last check before deleting the held source compared its size and identity
        // but not its time, so a program that still had it open could rewrite it in place, at the same size, unnoticed.
        string file = LocalFile("held-time.txt", "same bytes");
        _server.Dir("/up");
        _server.OnRead = path =>
        {
            if (path != "/up/held-time.txt") return;
            _server.OnRead = null;
            File.SetLastWriteTimeUtc(Directory.GetFiles(_local, ".FileCat-move-hold-*").Single(), DateTime.UtcNow.AddMinutes(5));
        };
        var job = await RunAsync(new JobRequest { Kind = JobKind.Move, Sources = [ItemRef.ForFileSystemPath(file, EntryKind.File)], Destination = Remote("/up") });
        Assert.True(job.State.IsFinished());
        Assert.Equal("same bytes", File.ReadAllText(file));
        Assert.Contains(job.Issues, i => i.Message.ToString().Contains("could not be proven identical", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_moved_folder_is_checked_with_one_listing_and_its_verification_is_counted()
    {
        // Review finding R-M3: checking each moved file listed the whole destination folder again (O(N²) for N files),
        // and read both copies again with no verification progress, pause or speed limit.
        for (int i = 0; i < 40; i++) LocalFile($"batch/f{i:00}.txt", $"file {i}");
        _server.Dir("/up");
        var job = await RunAsync(new JobRequest
        {
            Kind = JobKind.Move, Sources = [ItemRef.ForFileSystemPath(Path.Combine(_local, "batch"), EntryKind.Directory)], Destination = Remote("/up"),
        });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Issues.Select(i => i.Message)));
        Assert.False(Directory.Exists(Path.Combine(_local, "batch")));
        Assert.Equal(40, Names("/up/batch").Count());
        Assert.InRange(_server.Listings.GetValueOrDefault("/up/batch"), 1, 4);
        Assert.Equal(job.VerifyBytesTotal, job.VerifyBytesDone);
        Assert.True(job.VerifyBytesTotal >= 2 * Enumerable.Range(0, 40).Sum(i => $"file {i}".Length));
    }

    [Fact]
    public async Task Jobs_list_a_folder_whole_beyond_the_limit_for_a_folder_shown()
    {
        // Review finding R-M9: jobs used the 20,000-entry listing limit for a folder shown, so any copy, move or delete
        // in a larger remote folder failed.
        _server.ShownListingLimit = 20;
        for (int i = 0; i < 30; i++) _server.File($"/up/old{i:00}.txt", "old");
        for (int i = 0; i < 30; i++) _server.File($"/big/item{i:00}.txt", "item");
        string a = LocalFile("a.txt", "uploaded");
        var move = await RunAsync(new JobRequest
        {
            Kind = JobKind.Move, Sources = [ItemRef.ForFileSystemPath(a, EntryKind.File)], Destination = Remote("/up"),
        });
        Assert.True(move.State == JobState.Completed, string.Join("; ", move.Issues.Select(i => i.Message)));
        Assert.False(File.Exists(a));
        Assert.Equal("uploaded", _server.Read("/up/a.txt"));
        Assert.Equal(31, Names("/up").Count());
        string dest = Directory.CreateDirectory(Path.Combine(_dir, "down")).FullName;
        var copy = await RunAsync(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [RemoteItem("/", "big", EntryKind.Directory)], Destination = Location.FileSystem(dest),
        });
        Assert.True(copy.State == JobState.Completed, string.Join("; ", copy.Issues.Select(i => i.Message)));
        Assert.Equal(30, Directory.GetFiles(Path.Combine(dest, "big")).Length);
    }

    [Fact]
    public async Task A_keep_both_move_to_the_server_removes_its_source_once_the_renamed_copy_is_checked()
    {
        // Review finding R-M1: the copy went up as "a (2).txt", but the check before deleting the source read "a.txt",
        // another file, so the source was never removed (here the other file even has the same size).
        _server.File("/up/a.txt", "existing");
        string a = LocalFile("a.txt", "uploaded");
        var job = await RunAsync(new JobRequest
        {
            Kind = JobKind.Move, Sources = [ItemRef.ForFileSystemPath(a, EntryKind.File)], Destination = Remote("/up"),
            Options = new TransferOptions { Conflicts = ConflictPolicy.KeepBothRenameIncoming },
        });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Issues.Select(i => i.Message)));
        Assert.False(File.Exists(a));
        Assert.Equal("existing", _server.Read("/up/a.txt"));
        Assert.Equal("uploaded", _server.Read("/up/a (2).txt"));
        Assert.Equal(["a (2).txt", "a.txt"], Names("/up"));
    }

    [Fact]
    public async Task A_move_to_the_server_keeps_a_source_that_changed_during_the_upload()
    {
        // Release plan DPI P01: the local source went once its copy was published, even if it changed meanwhile.
        string file = LocalFile("draft.txt", "first version");
        _server.Dir("/up");
        _server.DuringUpload = () => File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(5)); // saved again meanwhile
        var job = await RunAsync(new JobRequest { Kind = JobKind.Move, Sources = [ItemRef.ForFileSystemPath(file, EntryKind.File)], Destination = Remote("/up") });
        Assert.True(job.State.IsFinished());
        Assert.True(File.Exists(file));
        Assert.Equal("first version", File.ReadAllText(file));
        Assert.False(_server.Exists("/up/draft.txt"));
        Assert.Empty(Names("/up"));
        Assert.Contains(job.Issues, i => i.Message.ToString().Contains("source changed during uploading", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("replacement-before-hold")]
    [InlineData("rewrite-before-hold")]
    [InlineData("replacement-after-hold")]
    public async Task A_local_move_never_deletes_bytes_that_were_not_published(string change)
    {
        const string original = "source-A";
        const string replacement = "source-B";
        string file = LocalFile("local-move.txt", original);
        DateTime stamp = File.GetLastWriteTimeUtc(file);
        _server.Dir("/up");
        if (change == "replacement-after-hold")
        {
            _ops.AfterMove = (source, held) =>
            {
                if (source != file || !Path.GetFileName(held).StartsWith(".FileCat-move-hold-", StringComparison.Ordinal)) return;
                _ops.AfterMove = null;
                File.WriteAllText(file, replacement);
                File.SetLastWriteTimeUtc(file, stamp);
            };
        }
        else
        {
            _server.AfterRename = () =>
            {
                if (change == "replacement-before-hold")
                {
                    File.Move(file, file + ".saved");
                    File.WriteAllText(file, replacement);
                }
                else File.WriteAllText(file, replacement);
                File.SetLastWriteTimeUtc(file, stamp);
            };
        }
        var job = await RunAsync(new JobRequest { Kind = JobKind.Move,
            Sources = [ItemRef.ForFileSystemPath(file, EntryKind.File)], Destination = Remote("/up") });
        Assert.Equal(original, _server.Read("/up/local-move.txt"));
        Assert.Equal(replacement, File.ReadAllText(file));
        Assert.DoesNotContain(Directory.GetFiles(_local), p => Path.GetFileName(p).StartsWith(".FileCat-move-hold-", StringComparison.Ordinal));
        if (change != "replacement-after-hold")
            Assert.Contains(job.Issues, i => i.Outcome == StepOutcome.PartiallyApplied);
    }

    [Fact]
    public async Task A_move_killed_while_its_source_is_held_gets_the_source_back_and_never_offers_to_delete_it()
    {
        // Review finding R-H1: the original, held under another name while its published copy is verified, was journaled
        // as a staged partial file, and interrupted-job review offered to delete it.
        const string original = "the only local copy";
        string file = LocalFile("held-at-kill.txt", original);
        _server.Dir("/up");
        string journals = Path.Combine(_dir, "journal"), atKill = Directory.CreateDirectory(Path.Combine(_dir, "journal-at-kill")).FullName;
        string? held = null;
        _ops.AfterMove = (source, to) =>
        {
            if (source != file || !Path.GetFileName(to).StartsWith(".FileCat-move-hold-", StringComparison.Ordinal)) return;
            _ops.AfterMove = null;
            held = to;
            // The journal as a kill right now would leave it.
            foreach (string journal in Directory.GetFiles(journals, "job-*.fcj"))
            {
                using var from = new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var copy = File.Create(Path.Combine(atKill, Path.GetFileName(journal)));
                from.CopyTo(copy);
            }
        };
        var job = await RunAsync(new JobRequest { Kind = JobKind.Move,
            Sources = [ItemRef.ForFileSystemPath(file, EntryKind.File)], Destination = Remote("/up") });
        Assert.Equal(JobState.Completed, job.State);
        Assert.NotNull(held);

        // The disk as the kill left it: the original only under its hold name.
        File.WriteAllText(held!, original);
        var interrupted = Assert.Single(JournalRecovery.Scan(atKill));
        Assert.DoesNotContain(held!, JournalRecovery.FindStagedLeftovers(interrupted), StringComparer.OrdinalIgnoreCase);
        var hold = Assert.Single(JournalRecovery.FindRenameLeftovers(interrupted));
        Assert.Equal(held, hold.Via);
        Assert.Empty(JournalRecovery.FinishRenames([hold], out int finished));
        Assert.Equal(1, finished);
        Assert.Equal(original, File.ReadAllText(file));
        Assert.False(File.Exists(held));
    }

    [Fact]
    public async Task A_dropped_upload_starts_again_where_the_server_will_not_continue_it()
    {
        // Release issue I47: ProFTPD refused APPE after a break, and every Retry was refused the same way.
        var data = new byte[3 * 1024 * 1024 + 5];
        new Random(4).NextBytes(data);
        string big = Path.Combine(_local, "big.bin");
        File.WriteAllBytes(big, data);
        _server.Dir("/up");
        _server.ContinuesUploads = false;
        _server.DropAfterBytes = 2 * 1024 * 1024 + 17;
        var job = _jobs.Submit(new JobRequest { Kind = JobKind.Copy, Sources = [ItemRef.ForFileSystemPath(big, EntryKind.File)], Destination = Remote("/up") });
        int asked = 0;
        while (!job.State.IsFinished())
        {
            if (job.Decision is { Task.IsCompleted: false } d)
            {
                asked++;
                _server.Down = false;
                d.Resolve(new Decision(DecisionAction.Retry));
            }
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.Equal(1, asked); // the break only: the refusal to continue is not a question
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(data, _server.Lookup("/up/big.bin", true)!.Data);
        Assert.Contains(job.Issues, i => i.Message.ToString().Contains("went again from the start: the server does not continue uploads", StringComparison.Ordinal));
        Assert.Equal(["big.bin"], Names("/up")); // the partial copy went
    }

    [Fact]
    public async Task A_refusal_that_ends_its_own_sentence_is_reported_with_one_period()
    {
        // I654's pattern: FluentFTP's "FTP continues a file only at its end." gained FileCat's period, "end..".
        var data = new byte[3 * 1024 * 1024 + 5];
        new Random(5).NextBytes(data);
        string big = Path.Combine(_local, "big.bin");
        File.WriteAllBytes(big, data);
        _server.Dir("/up");
        _server.ContinuesUploads = false;
        _server.ContinueRefusal = "FTP continues a file only at its end.";
        _server.DropAfterBytes = 2 * 1024 * 1024 + 17;
        var job = _jobs.Submit(new JobRequest { Kind = JobKind.Copy, Sources = [ItemRef.ForFileSystemPath(big, EntryKind.File)], Destination = Remote("/up") });
        while (!job.State.IsFinished())
        {
            if (job.Decision is { Task.IsCompleted: false } d)
            {
                _server.Down = false;
                d.Resolve(new Decision(DecisionAction.Retry));
            }
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.Equal(JobState.Completed, job.State);
        var restarted = Assert.Single(job.Issues, i => i.Message.ToString().Contains("went again from the start", StringComparison.Ordinal));
        Assert.Equal("The upload was interrupted and went again from the start: FTP continues a file only at its end.", restarted.Message);
    }

    [Fact]
    public async Task Uploads_keep_modified_times_and_say_so_where_the_server_does_not()
    {
        // Release issue I43: vsftpd has no MFMT, so FileCat sent no time, and every upload silently showed its arrival.
        var when = new DateTime(2020, 2, 2, 2, 2, 2, DateTimeKind.Utc);
        foreach (string f in new[] { LocalFile("t/a.txt", "a"), LocalFile("t/b.txt", "b") }) File.SetLastWriteTimeUtc(f, when);
        var tree = ItemRef.ForFileSystemPath(Path.Combine(_local, "t"), EntryKind.Directory);
        _server.Dir("/up");

        var kept = await RunAsync(new JobRequest { Kind = JobKind.Copy, Sources = [tree], Destination = Remote("/up") });
        Assert.Equal(JobState.Completed, kept.State);
        Assert.Equal(when, _server.Lookup("/up/t/a.txt", followFinal: false)!.Modified);
        Assert.DoesNotContain(kept.Issues, i => i.Message.ToString().Contains("modified time", StringComparison.Ordinal));

        _server.KeepsTimes = false;
        _server.Dir("/up2");
        var lost = await RunAsync(new JobRequest { Kind = JobKind.Copy, Sources = [tree], Destination = Remote("/up2") });
        Assert.Equal(JobState.Completed, lost.State);
        var note = Assert.Single(lost.Issues, i => i.Message.ToString().Contains("modified time", StringComparison.Ordinal));
        Assert.Equal(IssueSeverity.Info, note.Severity);
        Assert.Contains("2 uploaded files", note.Message, StringComparison.Ordinal);

        // Times not to be kept: none is sent, so the server's own stands, and nothing is said about it.
        _server.KeepsTimes = true;
        _server.Dir("/up3");
        var asIs = await RunAsync(new JobRequest { Kind = JobKind.Copy, Sources = [tree], Destination = Remote("/up3"), Options = new TransferOptions { PreserveTimestamps = false } });
        Assert.Equal(JobState.Completed, asIs.State);
        Assert.NotEqual(when, _server.Lookup("/up3/t/a.txt", followFinal: false)!.Modified);
        Assert.DoesNotContain(asIs.Issues, i => i.Message.ToString().Contains("modified time", StringComparison.Ordinal));
    }

    [Theory]
    // Release issue I39: at 100 ms a continued SFTP upload writes 0.3 MB/s, a new one 5.7 MB/s (measured in the lab).
    [InlineData(48_000_000L, 128_000_000L, 5.7, 100, true, true)] // a third on the server, a slow link: starting again wins
    [InlineData(126_000_000L, 128_000_000L, 5.7, 100, true, false)] // nearly all there already: continuing wins
    [InlineData(48_000_000L, 128_000_000L, 60.0, 1, true, false)] // a LAN: continuing at 32 MB/s wins
    [InlineData(48_000_000L, 128_000_000L, 5.7, 100, false, false)] // FTP appends at full speed: always continue
    public void An_interrupted_upload_starts_again_only_where_that_is_quicker(long start, long size, double freshMBps, int roundTripMs, bool oneAtATime, bool anew)
    {
        long freshBytes = (long)(freshMBps * 1_000_000 * 10);
        Assert.Equal(anew, SftpUploadExecutor.QuickerAnew(start, size, freshBytes, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(roundTripMs), oneAtATime));
        // Without a measured pace (under a second), never.
        Assert.False(SftpUploadExecutor.QuickerAnew(start, size, freshBytes, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(roundTripMs), oneAtATime));
    }

    private string BigFile(int length, int seed, out byte[] data)
    {
        data = new byte[length];
        new Random(seed).NextBytes(data);
        string big = Path.Combine(_local, "big.bin");
        File.WriteAllBytes(big, data);
        return big;
    }

    /// <summary>The upload's partial copy on the server (its hidden temporary name).</summary>
    private FakeSftpServer.Node Partial(string folder) => _server.Lookup(folder, true)!.Children.Values.Single(n => n.Name.StartsWith(".fc-", StringComparison.Ordinal));

    /// <summary>Drops the upload part way; while it is down, <paramref name="meanwhile"/> runs, then the user retries.</summary>
    private async Task<Job> DroppedUploadAsync(string big, Action meanwhile, VerifyMode verify)
    {
        _server.Dir("/up");
        _server.DropAfterBytes = 2 * 1024 * 1024 + 17;
        var job = _jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(big, EntryKind.File)],
            Destination = Remote("/up"),
            Options = new TransferOptions { Verify = verify },
        });
        bool once = false;
        while (!job.State.IsFinished())
        {
            if (job.Decision is { Task.IsCompleted: false } d)
            {
                if (!once) meanwhile();
                once = true;
                _server.Down = false;
                d.Resolve(new Decision(DecisionAction.Retry));
            }
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        return job;
    }

    [Fact]
    public async Task A_dropped_upload_whose_partial_copy_changed_at_its_end_starts_again()
    {
        // Release plan V08: "alter resume tails". The check of the last 64 KiB sees it, and the whole file goes again.
        string big = BigFile(5 * 1024 * 1024, 10, out var data);
        var job = await DroppedUploadAsync(big, () => Partial("/up").Data[^1] ^= 0xFF, VerifyMode.Native);
        Assert.Equal(JobState.Completed, job.State);
        Assert.Empty(_server.WritesAt);
        Assert.Equal(data, _server.Lookup("/up/big.bin", true)!.Data);
        Assert.Equal(["big.bin"], Names("/up"));
    }

    [Fact]
    public async Task A_resumed_upload_whose_partial_copy_changed_earlier_is_caught_by_read_back()
    {
        // "…and earlier content": a byte before the checked tail cannot be seen by the resume's check, so the upload
        // continues; reading the copy back before it is published catches it, and nothing takes the name.
        string big = BigFile(5 * 1024 * 1024, 11, out _);
        var job = await DroppedUploadAsync(big, () => Partial("/up").Data[100] ^= 0xFF, VerifyMode.ReadBack);
        Assert.Equal([2L * 1024 * 1024 + 17], _server.WritesAt);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Contains(job.Issues, i => i.Message.ToString().Contains("Read-back verification found different content on the server", StringComparison.Ordinal));
        Assert.Empty(Names("/up"));
    }

    [Fact]
    public async Task Read_back_verification_catches_bytes_the_server_stored_differently()
    {
        // Release V08: "read back and compare content" was ignored for uploads, so a copy the server stored wrongly
        // passed its size check and was published.
        string big = BigFile(3 * 1024 * 1024, 12, out _);
        _server.Dir("/up");
        _server.CorruptAt = 1_000_000;
        var job = await RunAsync(new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(big, EntryKind.File)],
            Destination = Remote("/up"),
            Options = new TransferOptions { Verify = VerifyMode.ReadBack },
        });
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Contains(job.Issues, i => i.Severity == IssueSeverity.Error && i.Message.ToString().Contains("Read-back verification found different content on the server", StringComparison.Ordinal));
        Assert.Empty(Names("/up")); // nothing published, and the temporary copy is gone
    }

    [Fact]
    public async Task Read_back_verification_passes_a_faithful_upload_and_counts_both_readings()
    {
        string big = BigFile(3 * 1024 * 1024 + 3, 13, out var data);
        _server.Dir("/up");
        var job = await RunAsync(new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(big, EntryKind.File)],
            Destination = Remote("/up"),
            Options = new TransferOptions { Verify = VerifyMode.ReadBack },
        });
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(data, _server.Lookup("/up/big.bin", true)!.Data);
        Assert.Equal(2L * data.Length, job.VerifyBytesDone);
        Assert.Equal(job.VerifyBytesTotal, job.VerifyBytesDone);
    }

    [Fact]
    public async Task Uploads_publish_files_and_folders_through_temporary_names()
    {
        string a = LocalFile("a.txt", "alpha");
        LocalFile("tree/b.txt", "beta");
        LocalFile("tree/deep/c.txt", "gamma");
        File.SetLastWriteTimeUtc(a, new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        _server.Dir("/up");
        var job = await RunAsync(new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(a, EntryKind.File), ItemRef.ForFileSystemPath(Path.Combine(_local, "tree"), EntryKind.Directory)],
            Destination = Remote("/up"),
        });
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("alpha", _server.Read("/up/a.txt"));
        Assert.Equal("gamma", _server.Read("/up/tree/deep/c.txt"));
        Assert.Equal(new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc), _server.Lookup("/up/a.txt", true)!.Modified);
        Assert.Equal(["a.txt", "tree"], Names("/up"));
        Assert.Equal("alpha".Length + "beta".Length + "gamma".Length, job.BytesDone);
        Assert.True(File.Exists(a));
    }

    [Fact]
    public async Task An_upload_takes_its_name_only_once_its_bytes_and_time_are_on_the_server()
    {
        // Release issue I42 moved the time and the size question into the upload itself; the copy still waits under its
        // temporary name until both are answered.
        var when = new DateTime(2023, 4, 5, 6, 7, 8, DateTimeKind.Utc);
        string a = LocalFile("staged.txt", "staged content");
        File.SetLastWriteTimeUtc(a, when);
        _server.Dir("/up");
        var seen = new List<string>();
        _server.BeforeStat = path =>
        {
            if (!RemotePath.Name(path).StartsWith(JournalRecovery.StagedPrefix, StringComparison.Ordinal)) return;
            var stage = _server.Lookup(path, followFinal: false)!;
            seen.Add($"{_server.Exists("/up/staged.txt")} {Encoding.UTF8.GetString(stage.Data)} {stage.Modified:O}");
        };
        var job = await RunAsync(new JobRequest { Kind = JobKind.Copy, Sources = [ItemRef.ForFileSystemPath(a, EntryKind.File)], Destination = Remote("/up") });
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal([$"False staged content {when:O}"], seen);
        Assert.Equal(["staged.txt"], Names("/up"));
        Assert.Equal(when, _server.Lookup("/up/staged.txt", true)!.Modified);
    }

    [Fact]
    public async Task A_server_that_keeps_fewer_bytes_than_sent_gets_nothing_published()
    {
        string a = LocalFile("short.bin", new string('x', 10_000));
        _server.Dir("/up");
        _server.KeepsOnly = 4096;
        var job = await RunAsync(new JobRequest { Kind = JobKind.Copy, Sources = [ItemRef.ForFileSystemPath(a, EntryKind.File)], Destination = Remote("/up") });
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Contains(job.Issues, i => i.Message.ToString().Contains($"The server holds {4096:N0} bytes of the {10_000:N0} sent, so the copy was not published.", StringComparison.Ordinal));
        Assert.Empty(Names("/up")); // nothing under the name, and the temporary copy is gone
        Assert.Equal(0, job.ItemsDone);
    }

    [Fact]
    public async Task Replacing_is_atomic_where_the_server_can_and_explained_where_it_cannot()
    {
        string a = LocalFile("a.txt", "new");
        _server.File("/up/a.txt", "old");
        var request = new JobRequest
        {
            Kind = JobKind.Copy, Sources = [ItemRef.ForFileSystemPath(a, EntryKind.File)], Destination = Remote("/up"),
            Options = new TransferOptions { Conflicts = ConflictPolicy.Replace },
        };
        Assert.Equal(JobState.Completed, (await RunAsync(request)).State);
        Assert.Equal("new", _server.Read("/up/a.txt"));

        _server.PosixRename = false;
        File.WriteAllText(a, "newer");
        var job = await RunAsync(request);
        Assert.Equal("newer", _server.Read("/up/a.txt"));
        Assert.Contains(job.Issues, i => i.Message.ToString().Contains("cannot replace a file in one step", StringComparison.Ordinal));
        Assert.Equal(["a.txt"], Names("/up"));

        var skip = await RunAsync(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [ItemRef.ForFileSystemPath(a, EntryKind.File)], Destination = Remote("/up"),
            Options = new TransferOptions { Conflicts = ConflictPolicy.KeepBothRenameIncoming },
        });
        Assert.Equal(JobState.Completed, skip.State);
        Assert.Equal(["a (2).txt", "a.txt"], Names("/up"));
    }

    [Fact]
    public async Task Replacing_a_link_replaces_the_link_itself_never_its_target()
    {
        _server.File("/data/target.txt", "keep me");
        _server.Link("/up/a.txt", "/data/target.txt");
        string a = LocalFile("a.txt", "uploaded");
        var job = await RunAsync(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [ItemRef.ForFileSystemPath(a, EntryKind.File)], Destination = Remote("/up"),
            Options = new TransferOptions { Conflicts = ConflictPolicy.Replace },
        });
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("keep me", _server.Read("/data/target.txt"));
        Assert.Null(_server.Lookup("/up/a.txt", false)!.LinkTarget);
        Assert.Equal("uploaded", _server.Read("/up/a.txt"));
    }

    [Fact]
    public async Task A_move_deletes_the_source_only_after_its_copy_is_published()
    {
        string a = LocalFile("m/a.txt", "moved");
        _server.Dir("/up");
        var job = await RunAsync(new JobRequest { Kind = JobKind.Move, Sources = [ItemRef.ForFileSystemPath(Path.Combine(_local, "m"), EntryKind.Directory)], Destination = Remote("/up") });
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("moved", _server.Read("/up/m/a.txt"));
        Assert.False(Directory.Exists(Path.Combine(_local, "m")));

        // The server goes away: nothing is published, so the source stays.
        string b = LocalFile("b.txt", "stays");
        using (_connections.Lease(_profile.Id, TestContext.Current.CancellationToken)) { }
        _server.Down = true;
        var failed = await RunAsync(new JobRequest { Kind = JobKind.Move, Sources = [ItemRef.ForFileSystemPath(b, EntryKind.File)], Destination = Remote("/up") });
        Assert.NotEqual(JobState.Completed, failed.State);
        Assert.True(File.Exists(b));
        _server.Down = false;
        Assert.DoesNotContain(Names("/up"), n => n.StartsWith(JournalRecovery.StagedPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Same_server_moves_rename_and_never_overwrite()
    {
        _server.File("/src/a.txt", "a");
        _server.File("/src/sub/b.txt", "b");
        _server.File("/dst/taken.txt", "taken");
        _server.File("/src/taken.txt", "mine");
        var job = await RunAsync(new JobRequest
        {
            Kind = JobKind.Move,
            Sources = [RemoteItem("/src", "a.txt"), RemoteItem("/src", "sub", EntryKind.Directory), RemoteItem("/src", "taken.txt")],
            Destination = Remote("/dst"),
        });
        Assert.Equal(JobState.CompletedWithIssues, job.State);
        Assert.Equal("a", _server.Read("/dst/a.txt"));
        Assert.Equal("b", _server.Read("/dst/sub/b.txt"));
        Assert.Equal("taken", _server.Read("/dst/taken.txt"));
        Assert.Equal("mine", _server.Read("/src/taken.txt"));
        Assert.Equal(0, _server.Connects - 1);

        var into = await RunAsync(new JobRequest { Kind = JobKind.Move, Sources = [RemoteItem("/dst", "sub", EntryKind.Directory)], Destination = Remote("/dst/sub") });
        Assert.Contains(into.Issues, i => i.Message.ToString().Contains("into itself", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Deleting_empties_folders_bottom_up_and_removes_links_themselves()
    {
        _server.File("/keep/target.txt", "keep");
        _server.File("/gone/one.txt", "1");
        _server.File("/gone/deep/two.txt", "2");
        _server.Link("/gone/link-to-keep", "/keep");
        _server.File("/lone.txt", "x");
        var job = await RunAsync(new JobRequest { Kind = JobKind.Delete, Sources = [RemoteItem("/", "gone", EntryKind.Directory), RemoteItem("/", "lone.txt"), RemoteItem("/", "missing.txt")] });
        Assert.Equal(JobState.Completed, job.State);
        Assert.False(_server.Exists("/gone"));
        Assert.False(_server.Exists("/lone.txt"));
        Assert.Equal("keep", _server.Read("/keep/target.txt"));
        Assert.Contains(job.Issues, i => i.Message.ToString().Contains("already gone", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Rename_and_new_folder_work_and_refuse_taken_names()
    {
        _server.File("/r/a.txt", "a");
        _server.File("/r/b.txt", "b");
        Assert.Equal(JobState.Completed, (await RunAsync(new JobRequest { Kind = JobKind.Rename, Sources = [RemoteItem("/r", "a.txt")], NewName = "c.txt" })).State);
        Assert.Equal("a", _server.Read("/r/c.txt"));
        var taken = await RunAsync(new JobRequest { Kind = JobKind.Rename, Sources = [RemoteItem("/r", "c.txt")], NewName = "b.txt" });
        Assert.Equal(JobState.Failed, taken.State);
        Assert.Equal("b", _server.Read("/r/b.txt"));
        Assert.Equal(JobState.Completed, (await RunAsync(new JobRequest { Kind = JobKind.CreateDirectory, Destination = Remote("/r"), NewName = "made" })).State);
        Assert.True(_server.Lookup("/r/made", false)!.IsDirectory);
        Assert.Equal(JobState.Failed, (await RunAsync(new JobRequest { Kind = JobKind.CreateDirectory, Destination = Remote("/r"), NewName = "made" })).State);
    }

    [Fact]
    public async Task Reviewed_remote_delete_and_rename_keep_a_replacement_that_changed_after_selection()
    {
        var old = _server.File("/r/selected.txt", "old");
        var selected = new ItemRef(Remote("/r"), "selected.txt", EntryKind.File, old.Data.Length, old.Modified.Ticks);
        _server.File("/r/selected.txt", "replacement bytes");

        var deletion = await RunAsync(new JobRequest { Kind = JobKind.Delete, Sources = [selected] });
        Assert.Equal(JobState.Failed, deletion.State);
        Assert.Contains(deletion.Issues, issue => issue.Message.ToString().Contains("changed since it was selected", StringComparison.Ordinal));
        Assert.Equal("replacement bytes", _server.Read("/r/selected.txt"));

        var rename = await RunAsync(new JobRequest { Kind = JobKind.Rename, Sources = [selected], NewName = "renamed.txt" });
        Assert.Equal(JobState.Failed, rename.State);
        Assert.Contains(rename.Issues, issue => issue.Message.ToString().Contains("changed since it was selected", StringComparison.Ordinal));
        Assert.Equal("replacement bytes", _server.Read("/r/selected.txt"));
        Assert.Null(_server.Lookup("/r/renamed.txt", false));
    }

    [Fact]
    public async Task Links_are_not_renamed_moved_or_set_aside_where_the_server_may_rename_their_targets()
    {
        // Release issue I46: ProFTPD's SFTP renamed and moved a link's target instead of the link.
        _server.RenamesLinksThemselves = false;
        _server.File("/r/target.txt", "keep");
        _server.Link("/r/link.txt", "/r/target.txt");
        _server.Dir("/r/into");
        var rename = await RunAsync(new JobRequest { Kind = JobKind.Rename, Sources = [RemoteItem("/r", "link.txt")], NewName = "renamed.txt" });
        var move = await RunAsync(new JobRequest { Kind = JobKind.Move, Sources = [RemoteItem("/r", "link.txt")], Destination = Remote("/r/into") });
        string b = LocalFile("link.txt", "uploaded");
        var aside = await RunAsync(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [ItemRef.ForFileSystemPath(b, EntryKind.File)], Destination = Remote("/r"),
            Options = new TransferOptions { Conflicts = ConflictPolicy.KeepBothRenameExisting },
        });
        Assert.All(new[] { rename, move, aside }, j => Assert.Contains(j.Issues, i => i.Message.ToString().Contains("it is a link", StringComparison.Ordinal)));
        Assert.Equal(JobState.Failed, rename.State);
        Assert.Equal(JobState.Failed, move.State);
        // Nothing moved: the link and its target are where they were.
        Assert.Equal("/r/target.txt", _server.Lookup("/r/link.txt", followFinal: false)!.LinkTarget);
        Assert.Equal("keep", _server.Read("/r/target.txt"));
        Assert.Null(_server.Lookup("/r/renamed.txt", false));
        Assert.Null(_server.Lookup("/r/into/link.txt", false));
        // A file is renamed as before.
        Assert.Equal(JobState.Completed, (await RunAsync(new JobRequest { Kind = JobKind.Rename, Sources = [RemoteItem("/r", "target.txt")], NewName = "t2.txt" })).State);
    }

    /// <summary>
    /// "Only files matching" moves only those: the others stay where they were, with their folders, in both directions;
    /// a move the executor cannot filter (a rename on the server) is refused before anything changes.
    /// </summary>
    [Fact]
    public async Task A_filtered_move_moves_only_the_matching_files_and_keeps_the_rest()
    {
        var logs = new TransferOptions { Filter = Core.Selection.Mask.Parse("*.log") };
        LocalFile("f/a.log", "a");
        LocalFile("f/b.txt", "b");
        LocalFile("f/sub/c.log", "c");
        _server.Dir("/up");
        var up = await RunAsync(new JobRequest { Kind = JobKind.Move, Sources = [ItemRef.ForFileSystemPath(Path.Combine(_local, "f"), EntryKind.Directory)], Destination = Remote("/up"), Options = logs });
        Assert.Equal("a", _server.Read("/up/f/a.log"));
        Assert.Equal("c", _server.Read("/up/f/sub/c.log"));
        Assert.False(_server.Exists("/up/f/b.txt"));
        Assert.False(File.Exists(Path.Combine(_local, "f", "a.log")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(_local, "f", "b.txt")));
        Assert.NotEqual(JobState.Failed, up.State);

        _server.File("/m2/logs/x.log", "x");
        _server.File("/m2/logs/y.txt", "y");
        string dest = Directory.CreateDirectory(Path.Combine(_dir, "down")).FullName;
        await RunAsync(new JobRequest { Kind = JobKind.Move, Sources = [RemoteItem("/m2", "logs", EntryKind.Directory)], Destination = Location.FileSystem(dest), Options = logs });
        Assert.Equal("x", File.ReadAllText(Path.Combine(dest, "logs", "x.log")));
        Assert.False(File.Exists(Path.Combine(dest, "logs", "y.txt")));
        // The folder holds a file the filter left out, so it stays on the server, with that file.
        Assert.Equal("y", _server.Read("/m2/logs/y.txt"));

        _server.File("/src2/keep.txt", "k");
        var refused = await RunAsync(new JobRequest { Kind = JobKind.Move, Sources = [RemoteItem("/", "src2", EntryKind.Directory)], Destination = Remote("/up"), Options = logs });
        Assert.Contains(refused.Issues, i => i.Message.ToString().Contains("Only files matching", StringComparison.Ordinal));
        Assert.Equal("k", _server.Read("/src2/keep.txt"));
        Assert.False(_server.Exists("/up/src2"));
    }

    [Fact]
    public async Task Moving_to_a_local_folder_keeps_server_originals_and_reports_partial_move()
    {
        _server.File("/m/whole/a.txt", "a");
        _server.File("/m/whole/deep/b.txt", "b");
        _server.File("/m/single.txt", "s");
        _server.File("/m/blocked.txt", "remote");
        string dest = Directory.CreateDirectory(Path.Combine(_dir, "moved")).FullName;
        File.WriteAllText(Path.Combine(dest, "blocked.txt"), "local");
        var job = await RunAsync(new JobRequest
        {
            Kind = JobKind.Move,
            Sources = [RemoteItem("/m", "whole", EntryKind.Directory), RemoteItem("/m", "single.txt"), RemoteItem("/m", "blocked.txt")],
            Destination = Location.FileSystem(dest),
            Options = new TransferOptions { Conflicts = ConflictPolicy.Skip },
        });
        Assert.Equal("b", File.ReadAllText(Path.Combine(dest, "whole", "deep", "b.txt")));
        Assert.Equal("s", File.ReadAllText(Path.Combine(dest, "single.txt")));
        Assert.True(_server.Exists("/m/whole"));
        Assert.Equal("s", _server.Read("/m/single.txt"));
        // Skipped because of a conflict: it stays on the server, and the local file is untouched.
        Assert.Equal("remote", _server.Read("/m/blocked.txt"));
        Assert.Equal("local", File.ReadAllText(Path.Combine(dest, "blocked.txt")));
        Assert.Equal(JobState.CompletedWithIssues, job.State);
    }

    [Fact]
    public async Task Downloads_arrive_complete_and_marked_as_coming_from_the_server()
    {
        _server.File("/d/one.txt", "first");
        _server.File("/d/sub/two.txt", "second");
        _server.Link("/d/loop", "/d");
        string dest = Directory.CreateDirectory(Path.Combine(_dir, "down")).FullName;
        var job = await RunAsync(new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [RemoteItem("/", "d", EntryKind.Directory)],
            Destination = Location.FileSystem(dest),
        });
        Assert.Equal("first", File.ReadAllText(Path.Combine(dest, "d", "one.txt")));
        Assert.Equal("second", File.ReadAllText(Path.Combine(dest, "d", "sub", "two.txt")));
        Assert.False(Directory.Exists(Path.Combine(dest, "d", "loop")));
        Assert.Contains("ZoneId=3", _ops.Marks[Path.Combine(dest, "d", "one.txt")]);
        Assert.Contains("HostUrl=sftp://files.example/", _ops.Marks[Path.Combine(dest, "d", "one.txt")]);
        Assert.Contains(job.Issues, i => i.Message.ToString().Contains("not followed", StringComparison.Ordinal));
        Assert.Empty(Directory.GetFiles(dest, JournalRecovery.StagedPrefix + "*", SearchOption.AllDirectories));
    }
}
