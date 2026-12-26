using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Platform.Windows.Tests;

/// <summary>
/// The removals of an explicitly reviewed deletion on Windows (the terminal's delete review): each acts only while the
/// reviewed name still holds the reviewed object, removes links as links, and never follows one. The Recycle Bin cases
/// use this user's bin on the test folder's drive only for the test's own items, which they restore or purge.
/// </summary>
public sealed class WindowsIdentifiedRemovalTests : IDisposable
{
    private sealed class DividedVolumeView(string sourceDirectory) : WindowsFileOperations
    {
        public override string GetVolumeRoot(string path) =>
            string.Equals(Path.GetFullPath(path), sourceDirectory, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFullPath(path).StartsWith(sourceDirectory + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) ? "source-volume" : "destination-volume";
    }

    private sealed class LateReplacementTarget(string target) : WindowsFileOperations
    {
        public override BoundMove? MoveIdentifiedReviewed(string source, string destination, string expectedIdentity,
            string expectedSourceParent, string expectedDestinationParent, CancellationToken ct,
            ReviewedMoveContent? content = null)
        {
            File.WriteAllText(target, "late occupant");
            return base.MoveIdentifiedReviewed(source, destination, expectedIdentity, expectedSourceParent,
                expectedDestinationParent, ct, content);
        }
    }

    private readonly string _root;
    private readonly WindowsFileOperations _ops = new();

    public WindowsIdentifiedRemovalTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "filecat-identified", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        // Junctions first, as links (a recursive delete treats one as a volume mount point and is refused without
        // elevation); then read-only marks, so that the rest goes.
        var items = new DirectoryInfo(_root).EnumerateFileSystemInfos("*",
            new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).ToList();
        foreach (var item in items)
        {
            try
            {
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if (item is DirectoryInfo) Directory.Delete(item.FullName);
                    else File.Delete(item.FullName);
                }
                else if ((item.Attributes & FileAttributes.ReadOnly) != 0) item.Attributes &= ~FileAttributes.ReadOnly;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string Identity(string path) => _ops.GetFileIdentity(path) ?? throw new InvalidOperationException("No identity for " + path);

    private BoundMove Move(string source, string destination, string identity, string sourceParent, string destinationParent) =>
        _ops.MoveIdentifiedReviewed(source, destination, identity, sourceParent, destinationParent, CancellationToken.None)
        ?? throw new InvalidOperationException("The local move backend was unavailable.");

    [Fact]
    public void Only_the_native_windows_adapter_advertises_reviewed_parent_bound_moves()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound move.");
        Assert.True(_ops.SupportsReviewedMoveWithParents);
        Assert.False(new PortableFileOperations().SupportsReviewedMoveWithParents);
    }

    [Fact]
    public async Task Shared_reviewed_move_job_renames_the_exact_windows_file_and_commits_its_journal()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound move.");
        string source = FileIn(_root, "job-source.bin", "A\0a");
        string target = Path.Combine(_root, "job-target.bin");
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.File);
        var sourceReview = SourcePathReview.Capture(source, _ops)!;
        var destinationReview = DestinationPathReview.Capture(_root, _ops, () => { });
        Assert.Equal(Identity(_root), sourceReview.ParentIdentity);
        Assert.Equal(Identity(_root), destinationReview.Identity);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        string journals = Folder("move-journals");
        var jobs = new JobManager(_ops, providers, journals);
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Move,
            Sources = [selected],
            Destination = Location.FileSystem(_root),
            NewName = Path.GetFileName(target),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview> { [selected] = sourceReview },
            ExpectedDestinationPath = destinationReview,
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished()) await Task.Delay(20, limit.Token);
        Assert.True(job.State == JobState.Completed,
            "Reviewed rename ended " + job.State + ": " + string.Join(" | ", job.Issues.Select(issue => issue.Message)));
        Assert.False(File.Exists(source));
        Assert.Equal("A\0a", File.ReadAllText(target));
        Assert.Equal(sourceReview.Identity, Identity(target));
        var journal = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        Assert.Contains(journal, record => record.Type == "intent" && record.Get("op") == "move");
        Assert.Equal("Completed", journal[^1].Get("state"));
    }

    [Theory]
    [InlineData(ConflictPolicy.Skip)]
    [InlineData(ConflictPolicy.KeepBothRenameIncoming)]
    [InlineData(ConflictPolicy.KeepBothRenameExisting)]
    public async Task Reviewed_windows_rename_conflict_keeps_the_existing_target(ConflictPolicy policy)
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound move.");
        string source = FileIn(_root, "incoming.txt", "incoming");
        string target = FileIn(_root, "occupied.txt", "existing");
        string sourceIdentity = Identity(source), targetIdentity = Identity(target);
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.File);
        var sourceReview = SourcePathReview.Capture(source, _ops)!;
        var destinationReview = DestinationPathReview.Capture(_root, _ops, () => { });
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        string journals = Folder("conflict-journals");
        var jobs = new JobManager(_ops, providers, journals);
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Move,
            Sources = [selected],
            Destination = Location.FileSystem(_root),
            NewName = Path.GetFileName(target),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview> { [selected] = sourceReview },
            ExpectedDestinationPath = destinationReview,
            Options = new TransferOptions { Conflicts = policy },
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished()) await Task.Delay(20, limit.Token);
        var journal = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        if (policy == ConflictPolicy.KeepBothRenameIncoming)
        {
            Assert.Equal("existing", File.ReadAllText(target));
            Assert.Equal(JobState.Completed, job.State);
            Assert.False(File.Exists(source));
            Assert.Contains(Directory.GetFiles(_root, "occupied*"), file =>
                file != target && File.ReadAllText(file) == "incoming");
            Assert.Contains(journal, record => record.Type == "done" && record.Get("outcome") == "Committed");
        }
        else if (policy == ConflictPolicy.KeepBothRenameExisting)
        {
            Assert.Equal(JobState.Completed, job.State);
            Assert.False(File.Exists(source));
            Assert.Equal("incoming", File.ReadAllText(target));
            Assert.Equal(sourceIdentity, Identity(target));
            string retained = Assert.Single(Directory.GetFiles(_root, "occupied*"), file => file != target);
            Assert.Equal("existing", File.ReadAllText(retained));
            Assert.Equal(targetIdentity, Identity(retained));
            Assert.Contains(journal, record => record.Type == "intent" && record.Get("op") == "rename-existing" &&
                record.Get("target") == retained);
            Assert.Equal(2, journal.Count(record => record.Type == "done" && record.Get("outcome") == "Committed"));
        }
        else
        {
            Assert.Equal("existing", File.ReadAllText(target));
            Assert.NotEqual(JobState.Completed, job.State);
            Assert.Equal("incoming", File.ReadAllText(source));
            Assert.DoesNotContain(journal, record => record.Type == "done" && record.Get("outcome") == "Committed");
        }
    }

    [Fact]
    public async Task Reviewed_windows_keep_existing_refuses_changed_bytes_after_the_conflict_question()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound move.");
        string source = FileIn(_root, "question-source.txt", "incoming");
        string target = FileIn(_root, "question-target.txt", "existing");
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.File);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        string journals = Folder("question-journals");
        var jobs = new JobManager(_ops, providers, journals);
        jobs.DecisionRequested += decision =>
        {
            DateTime oldTime = File.GetLastWriteTimeUtc(target);
            File.WriteAllText(target, "altered!");
            File.SetLastWriteTimeUtc(target, oldTime);
            decision.Resolve(new Decision(DecisionAction.KeepBothRenameExisting));
        };
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Move,
            Sources = [selected],
            Destination = Location.FileSystem(_root),
            NewName = Path.GetFileName(target),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview> { [selected] = SourcePathReview.Capture(source, _ops)! },
            ExpectedDestinationPath = DestinationPathReview.Capture(_root, _ops, () => { }),
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished()) await Task.Delay(20, limit.Token);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal("incoming", File.ReadAllText(source));
        Assert.Equal("altered!", File.ReadAllText(target));
        Assert.DoesNotContain(Directory.GetFiles(_root, "question-target*"), file => file != target);
        var journal = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        Assert.Contains(journal, record => record.Type == "intent" && record.Get("op") == "rename-existing");
        Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains("bytes or metadata changed", StringComparison.Ordinal));
        Assert.DoesNotContain(journal, record => record.Type == "done" && record.Get("outcome") == "Committed");
    }

    [Fact]
    public async Task Reviewed_windows_keep_existing_retains_the_old_file_when_incoming_publication_fails()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound move.");
        string source = FileIn(_root, "retained-source.txt", "incoming");
        string target = FileIn(_root, "retained-target.txt", "old bytes");
        string oldIdentity = Identity(target);
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.File);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        string journals = Folder("retained-journals");
        var jobs = new JobManager(_ops, providers, journals);
        WindowsFileOperations.BeforeIdentifiedMove.Value = path =>
        {
            if (PathUtil.SafetyComparer.Equals(path, source)) throw new IOException("Injected incoming rename failure");
        };
        try
        {
            var job = jobs.Submit(new JobRequest
            {
                Kind = JobKind.Move,
                Sources = [selected],
                Destination = Location.FileSystem(_root),
                NewName = Path.GetFileName(target),
                ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                    { [selected] = SourcePathReview.Capture(source, _ops)! },
                ExpectedDestinationPath = DestinationPathReview.Capture(_root, _ops, () => { }),
                Options = new TransferOptions { Conflicts = ConflictPolicy.KeepBothRenameExisting },
            });
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!job.State.IsFinished()) await Task.Delay(20, limit.Token);
            Assert.NotEqual(JobState.Completed, job.State);
            Assert.Equal("incoming", File.ReadAllText(source));
            Assert.False(File.Exists(target));
            string retained = Assert.Single(Directory.GetFiles(_root, "retained-target*"));
            Assert.Equal("old bytes", File.ReadAllText(retained));
            Assert.Equal(oldIdentity, Identity(retained));
            var journal = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
            Assert.Contains(journal, record => record.Type == "intent" && record.Get("op") == "rename-existing" &&
                record.Get("target") == retained);
            Assert.Single(journal, record => record.Type == "done" && record.Get("outcome") == "Committed");
            Assert.Contains(journal, record => record.Type == "done" && record.Get("outcome") == "CanceledBeforeChange");
        }
        finally { WindowsFileOperations.BeforeIdentifiedMove.Value = null; }
    }

    [Fact]
    public async Task Reviewed_windows_f6_replace_publishes_the_exact_source_and_commits_its_journal()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound replacement.");
        string from = Folder("replace-from"), to = Folder("replace-to");
        string source = FileIn(from, "item.txt", "incoming\0bytes");
        string target = FileIn(to, "item.txt", "old\0bytes");
        string incomingIdentity = Identity(source);
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.File);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        string journals = Folder("replace-journals");
        var jobs = new JobManager(_ops, providers, journals);
        bool answered = false;
        jobs.DecisionRequested += decision =>
        {
            answered = true;
            decision.Resolve(new Decision(DecisionAction.Replace));
        };
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Move,
            Sources = [selected],
            Destination = Location.FileSystem(to),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, _ops)! },
            ExpectedDestinationPath = DestinationPathReview.Capture(to, _ops, () => { }),
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished()) await Task.Delay(20, limit.Token);
        Assert.True(answered);
        Assert.True(job.State == JobState.Completed,
            "Reviewed replacement ended " + job.State + ": " + string.Join(" | ", job.Issues.Select(issue => issue.Message)));
        Assert.False(File.Exists(source));
        Assert.Equal("incoming\0bytes", File.ReadAllText(target));
        Assert.Equal(incomingIdentity, Identity(target));
        Assert.Empty(Directory.GetFiles(to, ".filecat-replaced-*.bak"));
        var journal = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        Assert.Contains(journal, record => record.Type == "intent" && record.Get("op") == "move-replace");
        Assert.Contains(journal, record => record.Type == "done" && record.Get("outcome") == "Committed");
        Assert.Equal("Completed", journal[^1].Get("state"));
    }

    [Fact]
    public async Task Reviewed_windows_replace_records_recovery_when_a_late_target_blocks_publication_and_restore()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound replacement.");
        string from = Folder("late-replace-from"), to = Folder("late-replace-to");
        string source = FileIn(from, "item.txt", "incoming");
        string target = FileIn(to, "item.txt", "old target");
        var files = new LateReplacementTarget(target);
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.File);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        string journals = Folder("late-replace-journals");
        var jobs = new JobManager(files, providers, journals);
        jobs.DecisionRequested += decision => decision.Resolve(new Decision(DecisionAction.Replace));
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Move,
            Sources = [selected],
            Destination = Location.FileSystem(to),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, files)! },
            ExpectedDestinationPath = DestinationPathReview.Capture(to, files, () => { }),
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished()) await Task.Delay(20, limit.Token);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal("incoming", File.ReadAllText(source));
        Assert.Equal("late occupant", File.ReadAllText(target));
        string recovery = Assert.Single(Directory.GetFiles(to, ".filecat-replaced-*.bak"));
        Assert.Equal("old target", File.ReadAllText(recovery));
        Assert.Contains(job.Issues, issue => issue.Path == recovery && issue.Outcome == StepOutcome.PartiallyApplied);
        var journal = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        Assert.Contains(journal, record => record.Type == "replacement-recovery" && record.Get("path") == recovery);
        Assert.Contains(journal, record => record.Type == "done" && record.Get("outcome") == "PartiallyApplied");
    }

    [Fact]
    public async Task Reviewed_windows_move_never_falls_back_to_copy_and_delete_across_volumes()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed move route.");
        string from = Folder("divided-source"), to = Folder("divided-target");
        string source = FileIn(from, "bytes.bin", "source bytes");
        string target = Path.Combine(to, "bytes.bin");
        var files = new DividedVolumeView(from);
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.File);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        string journals = Folder("divided-journals");
        var jobs = new JobManager(files, providers, journals);
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Move,
            Sources = [selected],
            Destination = Location.FileSystem(to),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, files)! },
            ExpectedDestinationPath = DestinationPathReview.Capture(to, files, () => { }),
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished()) await Task.Delay(20, limit.Token);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal("source bytes", File.ReadAllText(source));
        Assert.False(File.Exists(target));
        Assert.Contains(job.Issues, issue => issue.Message.ToString().Contains("same-volume rename", StringComparison.Ordinal));
        var journal = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        Assert.DoesNotContain(journal, record => record.Type == "intent" && record.Get("op") == "delete-source");
    }

    [Fact]
    public void Reviewed_file_and_folder_move_by_identity_between_held_directories()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound move.");
        string from = Folder("move-from"), to = Folder("move-to");
        string file = FileIn(from, "bytes.bin", "reviewed");
        string fileIdentity = Identity(file);
        Assert.Equal(new BoundMove(true, false), Move(file, Path.Combine(to, "bytes.bin"), fileIdentity, Identity(from), Identity(to)));
        Assert.False(File.Exists(file));
        Assert.Equal("reviewed", File.ReadAllText(Path.Combine(to, "bytes.bin")));
        Assert.Equal(fileIdentity, Identity(Path.Combine(to, "bytes.bin")));

        string folder = Folder("move-from", "tree");
        FileIn(folder, "child.txt", "child");
        string folderIdentity = Identity(folder);
        Assert.Equal(new BoundMove(true, false), Move(folder, Path.Combine(to, "tree"), folderIdentity, Identity(from), Identity(to)));
        Assert.False(Directory.Exists(folder));
        Assert.Equal("child", File.ReadAllText(Path.Combine(to, "tree", "child.txt")));
        Assert.Equal(folderIdentity, Identity(Path.Combine(to, "tree")));
    }

    [Fact]
    public void Reviewed_same_folder_move_changes_only_the_name_casing()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound move.");
        string folder = Folder("case-rename");
        string source = FileIn(folder, "lower.txt", "kept bytes");
        string identity = Identity(source);
        Assert.True(Move(source, Path.Combine(folder, "LOWER.txt"), identity, Identity(folder), Identity(folder)).Moved);
        Assert.Equal(["LOWER.txt"], Directory.GetFiles(folder).Select(Path.GetFileName));
        Assert.Equal("kept bytes", File.ReadAllText(Path.Combine(folder, "LOWER.txt")));
        Assert.Equal(identity, Identity(Path.Combine(folder, "LOWER.txt")));
    }

    [Fact]
    public void Reviewed_move_keeps_a_substitute_source_and_an_occupied_target()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound move.");
        string from = Folder("source"), to = Folder("target");
        string file = FileIn(from, "item.txt", "reviewed");
        string identity = Identity(file), fromId = Identity(from), toId = Identity(to);
        File.Move(file, file + ".original");
        FileIn(from, "item.txt", "substitute");
        var changed = Move(file, Path.Combine(to, "item.txt"), identity, fromId, toId);
        Assert.False(changed.Moved);
        Assert.True(changed.Changed);
        Assert.Equal("substitute", File.ReadAllText(file));
        Assert.Equal("reviewed", File.ReadAllText(file + ".original"));

        string occupied = FileIn(to, "occupied.txt", "old");
        string substituteIdentity = Identity(file);
        var collision = Move(file, occupied, substituteIdentity, fromId, toId);
        Assert.False(collision.Moved);
        Assert.Equal("substitute", File.ReadAllText(file));
        Assert.Equal("old", File.ReadAllText(occupied));
    }

    [Fact]
    public void Reviewed_move_keeps_both_sides_when_a_reviewed_parent_changes()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound move.");
        string from = Folder("parent-from"), to = Folder("parent-to");
        string file = FileIn(from, "item.txt", "reviewed");
        string identity = Identity(file), fromId = Identity(from), toId = Identity(to);
        Directory.Move(to, to + ".original");
        Directory.CreateDirectory(to);
        var changedTarget = Move(file, Path.Combine(to, "item.txt"), identity, fromId, toId);
        Assert.False(changedTarget.Moved);
        Assert.True(changedTarget.Changed);
        Assert.Equal("reviewed", File.ReadAllText(file));
        Assert.False(File.Exists(Path.Combine(to, "item.txt")));

        Directory.Move(from, from + ".original");
        Directory.CreateDirectory(from);
        string replacement = FileIn(from, "item.txt", "substitute");
        var changedSource = Move(replacement, Path.Combine(to + ".original", "item.txt"), identity, fromId, toId);
        Assert.False(changedSource.Moved);
        Assert.True(changedSource.Changed);
        Assert.Equal("substitute", File.ReadAllText(replacement));
        Assert.Equal("reviewed", File.ReadAllText(Path.Combine(from + ".original", "item.txt")));
    }

    [Fact]
    public void Reviewed_move_holds_parent_names_and_never_replaces_a_late_target()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound move.");
        string from = Folder("late-from"), to = Folder("late-to");
        string source = FileIn(from, "item.txt", "source");
        string target = Path.Combine(to, "item.txt");
        WindowsFileOperations.BeforeIdentifiedMove.Value = _ =>
        {
            Assert.ThrowsAny<Exception>(() => Directory.Move(to, to + ".swapped"));
            File.WriteAllText(target, "late target");
        };
        try
        {
            var result = Move(source, target, Identity(source), Identity(from), Identity(to));
            Assert.False(result.Moved);
            Assert.Equal("source", File.ReadAllText(source));
            Assert.Equal("late target", File.ReadAllText(target));
            Assert.False(Directory.Exists(to + ".swapped"));
        }
        finally { WindowsFileOperations.BeforeIdentifiedMove.Value = null; }
    }

    [Fact]
    public void Canceling_a_reviewed_windows_move_before_rename_keeps_the_source()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound move.");
        string from = Folder("cancel-from"), to = Folder("cancel-to");
        string source = FileIn(from, "item.txt", "kept");
        string target = Path.Combine(to, "item.txt");
        using var stop = new CancellationTokenSource();
        WindowsFileOperations.BeforeIdentifiedMove.Value = _ => stop.Cancel();
        try
        {
            Assert.Throws<OperationCanceledException>(() => _ops.MoveIdentifiedReviewed(source, target,
                Identity(source), Identity(from), Identity(to), stop.Token));
            Assert.Equal("kept", File.ReadAllText(source));
            Assert.False(File.Exists(target));
        }
        finally { WindowsFileOperations.BeforeIdentifiedMove.Value = null; }
    }

    private string Junction(string link, string target)
    {
        _ops.CreateLink(link, target, LinkKind.Junction, isDirectory: true);
        Assert.True(ReparseLinks.IsLink(link));
        return link;
    }

    private string Folder(params string[] parts) => Directory.CreateDirectory(Path.Combine([_root, .. parts])).FullName;

    private string FileIn(string folder, string name, string text = "data")
    {
        string path = Path.Combine(folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void A_file_is_deleted_while_its_name_holds_the_reviewed_file()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound removal.");
        string file = FileIn(_root, "reviewed.txt");
        var result = _ops.DeleteIdentifiedFile(file, Identity(file), CancellationToken.None);
        Assert.Equal(new BoundDeletion(true, false), result);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void A_read_only_file_is_deleted_after_the_job_confirmed_it()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound removal.");
        string file = FileIn(_root, "read-only.txt");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        Assert.True(_ops.DeleteIdentifiedFile(file, Identity(file), CancellationToken.None)!.Deleted);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void A_substitute_file_is_kept()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound removal.");
        string file = FileIn(_root, "reviewed.txt", "reviewed");
        string identity = Identity(file);
        File.Move(file, file + ".moved");
        File.WriteAllText(file, "substitute");
        var result = _ops.DeleteIdentifiedFile(file, identity, CancellationToken.None)!;
        Assert.False(result.Deleted);
        Assert.True(result.Changed);
        Assert.Equal("Another object now has this name.", result.Reason);
        Assert.Equal("substitute", File.ReadAllText(file));
        Assert.Equal("reviewed", File.ReadAllText(file + ".moved"));
    }

    [Fact]
    public void A_folder_that_took_a_reviewed_file_name_is_kept()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound removal.");
        string file = FileIn(_root, "name");
        string identity = Identity(file);
        File.Delete(file);
        Directory.CreateDirectory(file);
        FileIn(file, "inside.txt");
        var result = _ops.DeleteIdentifiedFile(file, identity, CancellationToken.None)!;
        Assert.Equal((false, true, "This name now holds a folder."), (result.Deleted, result.Changed, result.Reason?.ToString()));
        Assert.True(File.Exists(Path.Combine(file, "inside.txt")));
    }

    [Fact]
    public void A_reviewed_junction_is_removed_as_a_link_and_its_target_stays()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound removal.");
        string target = Folder("target");
        string kept = FileIn(target, "kept.txt");
        string link = Junction(Path.Combine(_root, "link"), target);
        Assert.True(_ops.DeleteIdentifiedFile(link, Identity(link), CancellationToken.None)!.Deleted);
        Assert.False(Directory.Exists(link));
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public void A_folder_is_deleted_and_a_junction_inside_it_is_never_entered()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound removal.");
        string outside = Folder("outside");
        string kept = FileIn(outside, "kept.txt");
        string victim = Folder("victim", "sub");
        victim = Path.GetDirectoryName(victim)!;
        FileIn(victim, "a.txt");
        FileIn(Path.Combine(victim, "sub"), "b.txt");
        Junction(Path.Combine(victim, "sub", "door"), outside);
        var result = _ops.DeleteIdentifiedTree(victim, Identity(victim), () => { }, null, CancellationToken.None)!;
        Assert.Equal(0, result.Failed);
        Assert.Equal(5, result.Done); // a.txt, b.txt, the junction, sub and the folder itself
        Assert.False(Directory.Exists(victim));
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public void A_substitute_folder_is_kept_whole()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound removal.");
        string victim = Folder("victim");
        FileIn(victim, "reviewed.txt");
        string identity = Identity(victim);
        Directory.Move(victim, victim + "-reviewed");
        Directory.CreateDirectory(victim);
        string substituteFile = FileIn(victim, "substitute.txt");
        var result = _ops.DeleteIdentifiedTree(victim, identity, () => { }, null, CancellationToken.None)!;
        Assert.Equal(0, result.Done);
        Assert.Equal(1, result.Failed);
        Assert.True(File.Exists(substituteFile));
        Assert.True(File.Exists(Path.Combine(victim + "-reviewed", "reviewed.txt")));
    }

    [Fact]
    public void A_junction_that_took_a_reviewed_folder_name_is_not_followed()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound removal.");
        string outside = Folder("outside");
        string kept = FileIn(outside, "kept.txt");
        string victim = Folder("victim");
        string identity = Identity(victim);
        Directory.Delete(victim);
        Junction(victim, outside);
        var result = _ops.DeleteIdentifiedTree(victim, identity, () => { }, null, CancellationToken.None)!;
        Assert.Equal(0, result.Done);
        Assert.Equal(1, result.Failed);
        Assert.True(File.Exists(kept));
        Assert.True(ReparseLinks.IsLink(victim));
    }

    [Fact]
    public void A_folder_reached_through_a_junction_is_refused_before_any_change()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound removal.");
        string real = Folder("real", "victim");
        string kept = FileIn(real, "kept.txt");
        string door = Junction(Path.Combine(_root, "door"), Path.GetDirectoryName(real)!);
        string through = Path.Combine(door, "victim");
        Assert.NotNull(ReviewedRemovalRoute.Refusal(through));
        Assert.Null(ReviewedRemovalRoute.Refusal(real));
        var result = _ops.DeleteIdentifiedTree(through, Identity(real), () => { }, null, CancellationToken.None)!;
        Assert.Equal(0, result.Done);
        Assert.True(result.Failed > 0);
        Assert.True(File.Exists(kept));
        string file = FileIn(real, "file.txt");
        Assert.False(_ops.DeleteIdentifiedFile(Path.Combine(through, "file.txt"), Identity(file), CancellationToken.None)!.Deleted);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Read_only_files_the_caller_keeps_stay_with_their_folders()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound removal.");
        string victim = Folder("victim", "sub");
        victim = Path.GetDirectoryName(victim)!;
        FileIn(victim, "plain.txt");
        string locked = FileIn(Path.Combine(victim, "sub"), "locked.txt");
        File.SetAttributes(locked, FileAttributes.ReadOnly);
        var asked = new List<string>();
        var result = _ops.DeleteIdentifiedTree(victim, Identity(victim), () => { }, path => { asked.Add(path); return false; },
            CancellationToken.None)!;
        Assert.Equal(1, result.ReadOnlyKept);
        Assert.Equal([locked], asked);
        Assert.True(File.Exists(locked));
        Assert.False(File.Exists(Path.Combine(victim, "plain.txt")));
    }

    [Fact]
    public void A_network_location_cannot_bind_a_removal()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound removal.");
        Assert.Null(_ops.DeleteIdentifiedFile(@"\\server\share\file.txt", "0000000000000001:1", CancellationToken.None));
        Assert.Null(_ops.DeleteIdentifiedTree(@"\\server\share\folder", "0000000000000001:1", () => { }, null, CancellationToken.None));
        Assert.Null(_ops.RecycleIdentified([(@"\\server\share\file.txt", "0000000000000001:1")], null, CancellationToken.None));
        Assert.NotNull(ReviewedRemovalRoute.Refusal(@"\\server\share\file.txt"));
    }

    [Fact]
    public void A_substitute_is_refused_before_the_Recycle_Bin_is_used()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows handle-bound removal.");
        string file = FileIn(_root, "reviewed.txt", "reviewed");
        string identity = Identity(file);
        File.Move(file, file + ".moved");
        File.WriteAllText(file, "substitute");
        var result = Assert.Single(_ops.RecycleIdentified([(file, identity)], null, CancellationToken.None)!);
        Assert.Equal(RecycleOutcome.Aborted, result.Outcome);
        Assert.Equal("Another object now has this name; nothing was moved.", result.Error);
        Assert.Equal("substitute", File.ReadAllText(file));
    }

    [Fact]
    public void The_reviewed_item_goes_to_the_Recycle_Bin_and_restores()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows() || !WindowsFileOperations.RecycleBinExists(_root),
            "The test folder's volume has no Recycle Bin.");
        string folder = Folder($"filecat-identified-recycle-{Guid.NewGuid():N}");
        FileIn(folder, "inner.txt", "inner");
        string identity = Identity(folder);
        try
        {
            var result = Assert.Single(_ops.RecycleIdentified([(folder, identity)], null, CancellationToken.None)!);
            Assert.Equal(RecycleOutcome.Recycled, result.Outcome);
            Assert.False(Directory.Exists(folder));
            Assert.Equal(identity, _ops.GetFileIdentity(result.RecycledId!));
            Assert.True(_ops.TryRestoreRecycled(result.RecycledId!, folder, out var error), error);
            Assert.Equal("inner", File.ReadAllText(Path.Combine(folder, "inner.txt")));
        }
        finally
        {
            WindowsFileOperationsTests.PurgeFromRecycleBin(folder);
        }
    }

    [Fact]
    public void An_object_that_took_the_name_during_the_move_is_put_back()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows() || !WindowsFileOperations.RecycleBinExists(_root),
            "The test folder's volume has no Recycle Bin.");
        string file = FileIn(_root, $"filecat-identified-swap-{Guid.NewGuid():N}.txt", "reviewed");
        string identity = Identity(file);
        WindowsFileOperations.BeforeIdentifiedRecycle.Value = path =>
        {
            File.Move(path, path + ".reviewed");
            File.WriteAllText(path, "substitute");
        };
        try
        {
            var result = Assert.Single(_ops.RecycleIdentified([(file, identity)], null, CancellationToken.None)!);
            Assert.Equal(RecycleOutcome.Aborted, result.Outcome);
            Assert.Equal("Another object took this name during the move; it was put back and nothing was recycled.", result.Error);
            Assert.Equal("substitute", File.ReadAllText(file));
            Assert.Equal("reviewed", File.ReadAllText(file + ".reviewed"));
        }
        finally
        {
            WindowsFileOperations.BeforeIdentifiedRecycle.Value = null;
            WindowsFileOperationsTests.PurgeFromRecycleBin(file);
        }
    }
}
