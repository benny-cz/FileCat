using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

namespace FileCat.Platform.Windows.Tests;

public sealed class WindowsReviewedCopySourceTests : IDisposable
{
    private readonly WindowsFileOperations _files = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "filecat-reviewed-copy-source",
        Guid.NewGuid().ToString("N"));

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    [Fact]
    public void CopyFile2_reads_the_exact_reviewed_source_and_its_streams()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows CopyFile2 source handles.");
        string source = Path.Combine(Folder("source"), "data.bin");
        string destination = Path.Combine(Folder("destination"), "data.bin");
        byte[] bytes = [0x41, 0x00, 0x61, 0xff];
        File.WriteAllBytes(source, bytes);
        bool streams = _files.GetVolumeInfo(source).SupportsNamedStreams;
        if (streams) File.WriteAllText(source + ":filecat-test-stream", "stream bytes");
        var review = SourcePathReview.Capture(source, _files)!;
        var targetReview = DestinationPathReview.Capture(Path.GetDirectoryName(destination)!, _files, () => { });
        _files.CopyFile(source, destination, new FileCopyOptions
            { ReviewedSource = review, ReviewedDestination = targetReview }, null, CancellationToken.None);
        Assert.Equal(bytes, File.ReadAllBytes(destination));
        if (streams) Assert.Equal("stream bytes", File.ReadAllText(destination + ":filecat-test-stream"));
        Assert.Equal(review.Identity, _files.GetFileIdentity(source));
    }

    [Fact]
    public void Empty_reviewed_source_still_has_a_confirmed_stream_handle()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows CopyFile2 source handles.");
        string source = Path.Combine(Folder("empty-source"), "empty.bin");
        string destination = Path.Combine(Folder("empty-destination"), "empty.bin");
        File.WriteAllBytes(source, []);
        var review = SourcePathReview.Capture(source, _files)!;
        _files.CopyFile(source, destination, new FileCopyOptions { ReviewedSource = review }, null, CancellationToken.None);
        Assert.Equal(0, new FileInfo(destination).Length);
        Assert.Equal(review.Identity, _files.GetFileIdentity(source));
    }

    [Fact]
    public void Changed_source_identity_is_refused_before_any_output_is_created()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows CopyFile2 source handles.");
        string source = Path.Combine(Folder("changed-source"), "data.bin");
        string destination = Path.Combine(Folder("changed-destination"), "data.bin");
        File.WriteAllText(source, "original");
        var review = SourcePathReview.Capture(source, _files)!;
        DateTime time = File.GetLastWriteTimeUtc(source);
        File.Move(source, source + ".original");
        File.WriteAllText(source, "otherone");
        File.SetLastWriteTimeUtc(source, time);
        Assert.ThrowsAny<IOException>(() => _files.CopyFile(source, destination,
            new FileCopyOptions { ReviewedSource = review }, null, CancellationToken.None));
        Assert.False(File.Exists(destination));
        Assert.Equal("original", File.ReadAllText(source + ".original"));
        Assert.Equal("otherone", File.ReadAllText(source));
    }

    [Fact]
    public void Reviewed_source_cannot_be_renamed_or_opened_for_writing_during_copy()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows CopyFile2 source handles.");
        string source = Path.Combine(Folder("held-source"), "data.bin");
        string destination = Path.Combine(Folder("held-destination"), "data.bin");
        byte[] bytes = Enumerable.Range(0, 64 * 1024).Select(i => (byte)i).ToArray();
        File.WriteAllBytes(source, bytes);
        var review = SourcePathReview.Capture(source, _files)!;
        bool observed = false;
        _files.CopyFile(source, destination, new FileCopyOptions { ReviewedSource = review }, (_, _) =>
        {
            observed = true;
            Assert.True(Record.Exception(() => File.Move(source, source + ".moved")) is IOException or UnauthorizedAccessException);
            Assert.True(Record.Exception(() => File.WriteAllText(source, "different")) is IOException or UnauthorizedAccessException);
            return CopyProgressAction.Continue;
        }, CancellationToken.None);
        Assert.True(observed);
        Assert.Equal(bytes, File.ReadAllBytes(destination));
        Assert.Equal(bytes, File.ReadAllBytes(source));
        Assert.Equal(review.Identity, _files.GetFileIdentity(source));
    }

    [Fact]
    public void Changed_source_parent_is_refused_before_any_output_is_created()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows CopyFile2 source handles.");
        string parent = Folder("changed-parent"), source = Path.Combine(parent, "data.bin");
        string destination = Path.Combine(Folder("parent-destination"), "data.bin");
        File.WriteAllText(source, "original");
        var review = SourcePathReview.Capture(source, _files)!;
        Directory.Move(parent, parent + ".original");
        Directory.CreateDirectory(parent);
        File.WriteAllText(source, "otherone");
        Assert.ThrowsAny<IOException>(() => _files.CopyFile(source, destination,
            new FileCopyOptions { ReviewedSource = review }, null, CancellationToken.None));
        Assert.False(File.Exists(destination));
        Assert.Equal("original", File.ReadAllText(Path.Combine(parent + ".original", "data.bin")));
    }

    [Fact]
    public void Changed_destination_root_is_refused_before_any_output_is_created()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed copy route.");
        string source = Path.Combine(Folder("destination-review-source"), "data.bin");
        string parent = Folder("destination-review-target");
        string destination = Path.Combine(parent, "data.bin");
        File.WriteAllText(source, "incoming");
        var sourceReview = SourcePathReview.Capture(source, _files)!;
        var targetReview = DestinationPathReview.Capture(parent, _files, () => { });
        Directory.Move(parent, parent + ".original");
        Directory.CreateDirectory(parent);
        Assert.ThrowsAny<IOException>(() => _files.CopyFile(source, destination,
            new FileCopyOptions { ReviewedSource = sourceReview, ReviewedDestination = targetReview },
            null, CancellationToken.None));
        Assert.False(File.Exists(destination));
        Assert.False(File.Exists(Path.Combine(parent + ".original", "data.bin")));
    }

    [Fact]
    public void Reviewed_destination_root_cannot_be_renamed_during_copy()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed copy route.");
        string source = Path.Combine(Folder("held-output-source"), "data.bin");
        string parent = Folder("held-output-target");
        string destination = Path.Combine(parent, "data.bin");
        byte[] bytes = Enumerable.Range(0, 64 * 1024).Select(i => (byte)i).ToArray();
        File.WriteAllBytes(source, bytes);
        var sourceReview = SourcePathReview.Capture(source, _files)!;
        var targetReview = DestinationPathReview.Capture(parent, _files, () => { });
        bool observed = false;
        _files.CopyFile(source, destination, new FileCopyOptions
            { ReviewedSource = sourceReview, ReviewedDestination = targetReview }, (_, _) =>
        {
            observed = true;
            Assert.True(Record.Exception(() => Directory.Move(parent, parent + ".moved")) is
                IOException or UnauthorizedAccessException);
            return CopyProgressAction.Continue;
        }, CancellationToken.None);
        Assert.True(observed);
        Assert.Equal(bytes, File.ReadAllBytes(destination));
        Assert.False(Directory.Exists(parent + ".moved"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task Small_reviewed_job_passes_source_evidence_to_the_native_copy(int length)
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed copy route.");
        string source = Path.Combine(Folder("job-source"), "small.bin");
        string destination = Folder("job-destination");
        string journals = Folder("job-journals");
        byte[] bytes = [0x04, 0x11, 0x78];
        bytes = bytes[..length];
        File.WriteAllBytes(source, bytes);
        File.SetCreationTimeUtc(source, new DateTime(2001, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        var files = new TrackingFiles();
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.File);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var jobs = new JobManager(files, providers, journals);
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [selected],
            Destination = Location.FileSystem(destination),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, files)! },
            ExpectedDestinationPath = DestinationPathReview.Capture(destination, files, () => { }),
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished() || jobs.HasActiveWork) await Task.Delay(20, limit.Token);
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(1, files.ReviewedCopies);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(destination, "small.bin")));
        var records = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        Assert.Contains(records, record => record.Type == "copy-artifact" &&
            record.Get("src") == source && record.Get("dst") == Path.Combine(destination, "small.bin") &&
            record.Get("identity") == files.GetFileIdentity(Path.Combine(destination, "small.bin")));
        Assert.Equal(CopyArtifactPresence.Matching,
            CopyArtifactObservation.Observe(Receipt(Assert.Single(records, r => r.Type == "copy-artifact"))));
        Assert.Equal("Completed", records[^1].Get("state"));
    }

    [Fact]
    public async Task Changed_reviewed_result_folder_is_refused_without_copying_into_either_folder()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed result folder route.");
        string source = Path.Combine(Folder("result-source"), "data.bin");
        string destination = Folder("result-destination");
        string nested = Directory.CreateDirectory(Path.Combine(destination, "one")).FullName;
        string journals = Folder("result-journals");
        File.WriteAllText(source, "incoming bytes");
        File.WriteAllText(Path.Combine(nested, "sentinel.bin"), "reviewed folder");
        var selected = new ItemRef(Location.FileSystem(Path.GetDirectoryName(source)!),
            Path.GetFileName(source), EntryKind.File) { RelativeFolder = "one" };
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var jobs = new JobManager(_files, providers, journals);
        var rootReview = DestinationPathReview.Capture(destination, _files, () => { });
        var childReview = DestinationPathReview.Capture(nested, _files, () => { });
        Directory.Move(nested, nested + ".reviewed");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, "sentinel.bin"), "replacement folder");

        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [selected], Destination = Location.FileSystem(destination),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, _files)! },
            ExpectedDestinationPath = rootReview,
            ExpectedDestinationChildren = new Dictionary<string, DestinationPathReview>
                { [nested] = childReview },
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished() || jobs.HasActiveWork) await Task.Delay(20, limit.Token);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal("incoming bytes", File.ReadAllText(source));
        Assert.Equal("reviewed folder", File.ReadAllText(Path.Combine(nested + ".reviewed", "sentinel.bin")));
        Assert.Equal("replacement folder", File.ReadAllText(Path.Combine(nested, "sentinel.bin")));
        Assert.False(File.Exists(Path.Combine(nested, "data.bin")));
        Assert.False(File.Exists(Path.Combine(nested + ".reviewed", "data.bin")));
        var records = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        Assert.DoesNotContain(records, record => record.Type == "copy-artifact");
        Assert.NotEqual("Completed", records[^1].Get("state"));
    }

    [Fact]
    public void Native_copy_destination_rejects_a_nested_parent_replaced_after_review()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed result folder route.");
        string destination = Folder("native-nested-destination");
        string nested = Directory.CreateDirectory(Path.Combine(destination, "one")).FullName;
        var rootReview = DestinationPathReview.Capture(destination, _files, () => { });
        var childReview = DestinationPathReview.Capture(nested, _files, () => { });
        Directory.Move(nested, nested + ".reviewed");
        Directory.CreateDirectory(nested);

        Assert.ThrowsAny<IOException>(() => ((IReviewedCopyDestinationProvider)_files)
            .PrepareReviewedCopyDestination(rootReview, Path.Combine(nested, "data.bin"),
                childReview.Identity, (_, _) => { }, () => { }, CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(nested, "data.bin")));
        Assert.False(File.Exists(Path.Combine(nested + ".reviewed", "data.bin")));
    }

    [Fact]
    public async Task Missing_reviewed_root_and_result_folders_get_native_receipts_before_copy()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed result folder route.");
        string source = Path.Combine(Folder("new-folders-source"), "data.bin");
        string destination = Path.Combine(Folder("new-folders-parent"), "planned", "deep");
        string target = Path.Combine(destination, "one", "two", "data.bin");
        string journals = Folder("new-folders-journals");
        File.WriteAllText(source, "incoming bytes");
        var selected = new ItemRef(Location.FileSystem(Path.GetDirectoryName(source)!),
            Path.GetFileName(source), EntryKind.File) { RelativeFolder = "one/two" };
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var jobs = new JobManager(_files, providers, journals);
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [selected], Destination = Location.FileSystem(destination),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, _files)! },
            ExpectedDestinationPath = DestinationPathReview.Capture(destination, _files, () => { }),
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished() || jobs.HasActiveWork) await Task.Delay(20, limit.Token);
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("incoming bytes", File.ReadAllText(source));
        Assert.Equal("incoming bytes", File.ReadAllText(target));
        var records = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        var created = records.Where(record => record.Type == "copy-directory")
            .Select(record => new CopyDirectoryReceipt(record.Get("path")!, record.Get("identity")!)).ToArray();
        Assert.Equal([Path.GetDirectoryName(destination)!, destination,
            Path.Combine(destination, "one"), Path.Combine(destination, "one", "two")],
            created.Select(receipt => receipt.Path));
        Assert.All(created, receipt => Assert.Equal(CopyDirectoryPresence.Matching,
            CopyDirectoryObservation.Observe(receipt)));
        Assert.Equal(created.Length, records.TakeWhile(record => record.Type != "copy-artifact")
            .Count(record => record.Type == "copy-directory"));
        Assert.Equal("Completed", records[^1].Get("state"));
    }

    [Fact]
    public async Task Reviewed_folder_tree_refuses_a_same_size_and_time_child_substitution_before_creation()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed directory tree.");
        string source = Directory.CreateDirectory(Path.Combine(Folder("tree-swap-source"), "folder")).FullName;
        string child = Path.Combine(source, "child.bin");
        string destination = Folder("tree-swap-target");
        string journals = Folder("tree-swap-journals");
        File.WriteAllBytes(child, [0x41, 0x00, 0x61]);
        var provider = new LocalFileSystemProvider();
        var tree = FileTreeReview.Capture(source, _files, provider, bindByIdentity: true)!;
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.Directory);
        var providers = new ProviderRegistry();
        providers.Register(provider);
        var jobs = new JobManager(_files, providers, journals) { MaxConcurrent = 0 };
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [selected], Destination = Location.FileSystem(destination),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, _files)! },
            ExpectedSourceTrees = new Dictionary<ItemRef, ReviewedSourceTree>
                { [selected] = new(tree, provider) },
            ExpectedDestinationPath = DestinationPathReview.Capture(destination, _files, () => { }),
        });
        Assert.Equal(JobState.Queued, job.State);
        DateTime modified = File.GetLastWriteTimeUtc(child);
        DateTime folderModified = Directory.GetLastWriteTimeUtc(source);
        File.Move(child, child + ".original");
        File.WriteAllBytes(child, [0x42, 0x00, 0x62]);
        File.SetLastWriteTimeUtc(child, modified);
        Directory.SetLastWriteTimeUtc(source, folderModified);
        jobs.MaxConcurrent = 1;
        jobs.Schedule();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished() || jobs.HasActiveWork) await Task.Delay(20, limit.Token);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(child + ".original"));
        Assert.Equal([0x42, 0x00, 0x62], File.ReadAllBytes(child));
        Assert.False(Directory.Exists(Path.Combine(destination, "folder")));
        var records = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        Assert.DoesNotContain(records, record => record.Type is "copy-directory" or "copy-artifact");
    }

    [Fact]
    public async Task Reviewed_folder_merge_refuses_a_replaced_destination_before_writing()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed directory merge.");
        string source = Directory.CreateDirectory(Path.Combine(Folder("merge-swap-source"), "folder")).FullName;
        File.WriteAllBytes(Path.Combine(source, "incoming.bin"), [0x41]);
        string destination = Folder("merge-swap-target");
        string target = Directory.CreateDirectory(Path.Combine(destination, "folder")).FullName;
        File.WriteAllBytes(Path.Combine(target, "sentinel.bin"), [0x11]);
        string journals = Folder("merge-swap-journals");
        var provider = new LocalFileSystemProvider();
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.Directory);
        var providers = new ProviderRegistry();
        providers.Register(provider);
        var jobs = new JobManager(_files, providers, journals) { MaxConcurrent = 0 };
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [selected], Destination = Location.FileSystem(destination),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, _files)! },
            ExpectedSourceTrees = new Dictionary<ItemRef, ReviewedSourceTree>
                { [selected] = new(FileTreeReview.Capture(source, _files, provider, bindByIdentity: true)!, provider) },
            ExpectedDestinationPath = DestinationPathReview.Capture(destination, _files, () => { }),
            ExpectedDestinationChildren = new Dictionary<string, DestinationPathReview>
                { [target] = DestinationPathReview.Capture(target, _files, () => { }) },
        });
        Assert.Equal(JobState.Queued, job.State);
        Directory.Move(target, target + ".reviewed");
        Directory.CreateDirectory(target);
        File.WriteAllBytes(Path.Combine(target, "sentinel.bin"), [0x22]);
        jobs.MaxConcurrent = 1;
        jobs.Schedule();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished() || jobs.HasActiveWork) await Task.Delay(20, limit.Token);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal([0x41], File.ReadAllBytes(Path.Combine(source, "incoming.bin")));
        Assert.Equal([0x11], File.ReadAllBytes(Path.Combine(target + ".reviewed", "sentinel.bin")));
        Assert.Equal([0x22], File.ReadAllBytes(Path.Combine(target, "sentinel.bin")));
        Assert.False(File.Exists(Path.Combine(target, "incoming.bin")));
        Assert.False(File.Exists(Path.Combine(target + ".reviewed", "incoming.bin")));
        var records = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        Assert.DoesNotContain(records, record => record.Type is "copy-directory" or "copy-artifact");
    }

    [Theory]
    [InlineData(ConflictPolicy.Skip)]
    [InlineData(ConflictPolicy.KeepBothRenameIncoming)]
    [InlineData(ConflictPolicy.Replace)]
    public async Task Reviewed_folder_merge_applies_a_conflict_decision_and_copies_its_free_peer(ConflictPolicy decision)
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed directory merge decisions.");
        string source = Directory.CreateDirectory(Path.Combine(Folder("merge-skip-source"), "folder")).FullName;
        File.WriteAllBytes(Path.Combine(source, "conflict.bin"), [0x41]);
        File.WriteAllBytes(Path.Combine(source, "free.bin"), [0x42]);
        string destination = Folder("merge-skip-target");
        string target = Directory.CreateDirectory(Path.Combine(destination, "folder")).FullName;
        File.WriteAllBytes(Path.Combine(target, "conflict.bin"), [0x11]);
        string oldIdentity = _files.GetFileIdentity(Path.Combine(target, "conflict.bin"))!;
        string journals = Folder("merge-skip-journals");
        var provider = new LocalFileSystemProvider();
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.Directory);
        var providers = new ProviderRegistry();
        providers.Register(provider);
        var jobs = new JobManager(_files, providers, journals);
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [selected], Destination = Location.FileSystem(destination),
            Options = new TransferOptions { Conflicts = decision },
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, _files)! },
            ExpectedSourceTrees = new Dictionary<ItemRef, ReviewedSourceTree>
                { [selected] = new(FileTreeReview.Capture(source, _files, provider, bindByIdentity: true)!, provider) },
            ExpectedDestinationPath = DestinationPathReview.Capture(destination, _files, () => { }),
            ExpectedDestinationChildren = new Dictionary<string, DestinationPathReview>
                { [target] = DestinationPathReview.Capture(target, _files, () => { }) },
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished() || jobs.HasActiveWork) await Task.Delay(20, limit.Token);
        Assert.Equal([0x41], File.ReadAllBytes(Path.Combine(source, "conflict.bin")));
        Assert.Equal([0x42], File.ReadAllBytes(Path.Combine(source, "free.bin")));
        Assert.Equal(decision == ConflictPolicy.Replace ? [0x41] : [0x11],
            File.ReadAllBytes(Path.Combine(target, "conflict.bin")));
        if (decision == ConflictPolicy.Replace)
            Assert.NotEqual(oldIdentity, _files.GetFileIdentity(Path.Combine(target, "conflict.bin")));
        else Assert.Equal(oldIdentity, _files.GetFileIdentity(Path.Combine(target, "conflict.bin")));
        Assert.Equal([0x42], File.ReadAllBytes(Path.Combine(target, "free.bin")));
        string[] conflicts = Directory.GetFiles(target, "conflict*");
        Assert.Equal(decision == ConflictPolicy.KeepBothRenameIncoming ? 2 : 1, conflicts.Length);
        if (decision == ConflictPolicy.KeepBothRenameIncoming)
            Assert.Equal([0x41], File.ReadAllBytes(Assert.Single(conflicts, path => path != Path.Combine(target, "conflict.bin"))));
        var records = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        Assert.DoesNotContain(records, record => record.Type == "copy-directory");
        Assert.Contains(records, record => record.Type == "copy-artifact" &&
            record.Get("dst") == Path.Combine(target, "free.bin"));
        Assert.Equal(decision == ConflictPolicy.Skip ? 1 : 2,
            records.Count(record => record.Type == "copy-artifact"));
        if (decision == ConflictPolicy.Skip)
        {
            var interrupted = Assert.Single(JournalRecovery.Scan(journals, prune: false));
            Assert.Equal(CopyArtifactPresence.Matching,
                CopyArtifactObservation.Observe(Assert.Single(interrupted.CopyArtifacts)));
        }
        else
        {
            Assert.Equal("Completed", records[^1].Get("state"));
            if (decision == ConflictPolicy.Replace)
                Assert.Contains(records, record => record.Type == "intent" && record.Get("op") == "replace");
        }
    }

    [Fact]
    public async Task Canceled_reviewed_folder_tree_retains_exact_directory_receipts_for_recovery()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed directory tree.");
        string source = Directory.CreateDirectory(Path.Combine(Folder("tree-cancel-source"), "folder")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(source, "nested")).FullName;
        string child = Path.Combine(nested, "large.bin");
        byte[] bytes = Enumerable.Range(0, 4 * 1024 * 1024).Select(i => (byte)i).ToArray();
        File.WriteAllBytes(child, bytes);
        string destination = Folder("tree-cancel-target");
        string journals = Folder("tree-cancel-journals");
        var files = new CancelingFiles();
        var provider = new LocalFileSystemProvider();
        var tree = FileTreeReview.Capture(source, files, provider, bindByIdentity: true)!;
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.Directory);
        var providers = new ProviderRegistry();
        providers.Register(provider);
        var jobs = new JobManager(files, providers, journals);
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [selected], Destination = Location.FileSystem(destination),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, files)! },
            ExpectedSourceTrees = new Dictionary<ItemRef, ReviewedSourceTree>
                { [selected] = new(tree, provider) },
            ExpectedDestinationPath = DestinationPathReview.Capture(destination, files, () => { }),
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished() || jobs.HasActiveWork) await Task.Delay(20, limit.Token);
        Assert.True(files.ProgressCanceled);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal(bytes, File.ReadAllBytes(child));
        Assert.False(File.Exists(Path.Combine(destination, "folder", "nested", "large.bin")));
        var interrupted = Assert.Single(JournalRecovery.Scan(journals, prune: false));
        var created = interrupted.CopyDirectories;
        Assert.Equal([Path.Combine(destination, "folder"), Path.Combine(destination, "folder", "nested")],
            created.Select(receipt => receipt.Path));
        Assert.All(created, receipt => Assert.Equal(CopyDirectoryPresence.Matching,
            CopyDirectoryObservation.Observe(receipt)));
    }

    [Fact]
    public void Reviewed_folder_leases_pin_names_and_apply_metadata_through_the_created_handle()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed directory handles.");
        string source = Directory.CreateDirectory(Path.Combine(Folder("held-tree-source"), "folder")).FullName;
        string destination = Folder("held-tree-destination");
        string copied = Path.Combine(destination, "folder");
        var sourceReview = SourcePathReview.Capture(source, _files)!;
        var destinationReview = DestinationPathReview.Capture(destination, _files, () => { });
        var native = (IReviewedCopyDestinationProvider)_files;
        using (native.HoldReviewedCopySourceDirectory(source, sourceReview, CancellationToken.None))
            Assert.True(Record.Exception(() => Directory.Move(source, source + ".moved")) is
                IOException or UnauthorizedAccessException);

        string identity = native.CreateReviewedCopyDirectory(destinationReview, copied,
            destinationReview.Identity!, _ => { }, () => { }, CancellationToken.None);
        DateTime modified = new(2022, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        using (var held = native.HoldReviewedCopyDirectory(destinationReview, copied, identity,
                   destinationReview.Identity!, CancellationToken.None))
        {
            Assert.True(held.IsNamedAt(copied));
            var childRename = Record.Exception(() => Directory.Move(copied, copied + ".moved"));
            Assert.True(childRename is IOException or UnauthorizedAccessException,
                childRename?.ToString() ?? "The held destination folder was renamed.");
            Assert.True(Record.Exception(() => Directory.Move(destination, destination + ".moved")) is
                IOException or UnauthorizedAccessException);
            held.ApplyMetadata(null, modified, FileAttributes.Directory | FileAttributes.Hidden);
            Assert.True(held.IsNamedAt(copied));
        }
        Assert.Equal(identity, _files.GetFileIdentity(copied));
        Assert.Equal(modified, Directory.GetLastWriteTimeUtc(copied));
        Assert.True(File.GetAttributes(copied).HasFlag(FileAttributes.Hidden));
    }

    [Fact]
    public async Task Canceled_nested_copy_retains_its_created_folder_for_recovery_review()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed result folder route.");
        string source = Path.Combine(Folder("cancel-nested-source"), "data.bin");
        string destination = Folder("cancel-nested-destination");
        string nested = Path.Combine(destination, "one");
        string journals = Folder("cancel-nested-journals");
        byte[] bytes = Enumerable.Range(0, 4 * 1024 * 1024).Select(i => (byte)i).ToArray();
        File.WriteAllBytes(source, bytes);
        var files = new CancelingFiles();
        var selected = new ItemRef(Location.FileSystem(Path.GetDirectoryName(source)!),
            Path.GetFileName(source), EntryKind.File) { RelativeFolder = "one" };
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var jobs = new JobManager(files, providers, journals);
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [selected], Destination = Location.FileSystem(destination),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, files)! },
            ExpectedDestinationPath = DestinationPathReview.Capture(destination, files, () => { }),
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished() || jobs.HasActiveWork) await Task.Delay(20, limit.Token);
        Assert.True(files.ProgressCanceled);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal(bytes, File.ReadAllBytes(source));
        Assert.True(Directory.Exists(nested));
        Assert.False(File.Exists(Path.Combine(nested, "data.bin")));
        var interrupted = Assert.Single(JournalRecovery.Scan(journals, prune: false));
        var directory = Assert.Single(interrupted.CopyDirectories);
        Assert.Equal(nested, directory.Path);
        Assert.Equal(CopyDirectoryPresence.Matching, CopyDirectoryObservation.Observe(directory));
        Directory.Move(nested, nested + ".retained");
        Directory.CreateDirectory(nested);
        Assert.Equal(CopyDirectoryPresence.Different, CopyDirectoryObservation.Observe(directory));
    }

    [Fact]
    public async Task Large_reviewed_job_publishes_only_the_held_staged_file()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed copy route.");
        string source = Path.Combine(Folder("stage-source"), "large.bin");
        string destination = Folder("stage-destination");
        string target = Path.Combine(destination, "large.bin");
        string journals = Folder("stage-journals");
        byte[] bytes = Enumerable.Range(0, 1024 * 1024 + 3).Select(i => (byte)(i * 13)).ToArray();
        File.WriteAllBytes(source, bytes);
        var files = new TrackingFiles();
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.File);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var jobs = new JobManager(files, providers, journals);
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [selected], Destination = Location.FileSystem(destination),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, files)! },
            ExpectedDestinationPath = DestinationPathReview.Capture(destination, files, () => { }),
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished() || jobs.HasActiveWork) await Task.Delay(20, limit.Token);
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(1, files.ReviewedCopies);
        Assert.Equal(bytes, File.ReadAllBytes(target));
        Assert.Equal(["large.bin"], Directory.GetFiles(destination).Select(Path.GetFileName));
        var records = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        Assert.Contains(records, record => record.Type == "copy-artifact" &&
            record.Get("path") != target && record.Get("identity") == files.GetFileIdentity(target));
        Assert.Equal(CopyArtifactPresence.Unavailable,
            CopyArtifactObservation.Observe(Receipt(Assert.Single(records, r => r.Type == "copy-artifact"))));
        Assert.Contains(records, record => record.Type == "done" && record.Get("outcome") == "Committed");
        Assert.Equal("Completed", records[^1].Get("state"));
    }

    [Fact]
    public async Task Replaced_copy_output_name_keeps_the_intruder_and_an_unresolved_journal()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed copy route.");
        string source = Path.Combine(Folder("swap-source"), "small.bin");
        string destination = Folder("swap-destination");
        string target = Path.Combine(destination, "small.bin");
        string journals = Folder("swap-journals");
        File.WriteAllText(source, "incoming bytes");
        var files = new SwappingFiles();
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.File);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var jobs = new JobManager(files, providers, journals);
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [selected], Destination = Location.FileSystem(destination),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, files)! },
            ExpectedDestinationPath = DestinationPathReview.Capture(destination, files, () => { }),
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished() || jobs.HasActiveWork) await Task.Delay(20, limit.Token);
        Assert.True(files.Swapped);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal("intruder", File.ReadAllText(target));
        Assert.Equal("incoming bytes", File.ReadAllText(target + ".moved"));
        Assert.Contains(job.Issues, issue => issue.Outcome == StepOutcome.Uncertain);
        var records = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        Assert.Contains(records, record => record.Type == "copy-artifact" &&
            record.Get("identity") == files.GetFileIdentity(target + ".moved"));
        Assert.Equal(CopyArtifactPresence.Different,
            CopyArtifactObservation.Observe(Receipt(Assert.Single(records, r => r.Type == "copy-artifact"))));
        Assert.DoesNotContain(records, record => record.Type == "end");
        var interrupted = Assert.Single(JournalRecovery.Scan(journals, prune: false));
        Assert.True(interrupted.IsReviewedLocalCopy);
        Assert.False(interrupted.CopyReceiptsInvalid);
        Assert.Equal(CopyArtifactPresence.Different,
            CopyArtifactObservation.Observe(Assert.Single(interrupted.CopyArtifacts)));
    }

    [Fact]
    public async Task Reviewed_copy_replaces_only_the_conflict_decision_target()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed copy route.");
        string source = Path.Combine(Folder("replace-source"), "data.bin");
        string destination = Folder("replace-destination");
        string target = Path.Combine(destination, "data.bin");
        string journals = Folder("replace-journals");
        File.WriteAllText(source, "incoming bytes");
        File.WriteAllText(target, "prior bytes");
        var files = new TrackingFiles();
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.File);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var jobs = new JobManager(files, providers, journals);
        jobs.DecisionRequested += pending => pending.Resolve(new Decision(DecisionAction.Replace));
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [selected], Destination = Location.FileSystem(destination),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, files)! },
            ExpectedDestinationPath = DestinationPathReview.Capture(destination, files, () => { }),
            Options = new TransferOptions { Conflicts = ConflictPolicy.Ask, Verify = VerifyMode.ReadBack },
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished() || jobs.HasActiveWork) await Task.Delay(20, limit.Token);
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("incoming bytes", File.ReadAllText(target));
        Assert.Equal("incoming bytes", File.ReadAllText(source));
        Assert.Equal(["data.bin"], Directory.GetFiles(destination).Select(Path.GetFileName));
        var records = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        Assert.Contains(records, record => record.Type == "copy-artifact" &&
            record.Get("identity") == files.GetFileIdentity(target));
        Assert.Contains(records, record => record.Type == "intent" && record.Get("op") == "replace");
        Assert.Contains(records, record => record.Type == "done" && record.Get("outcome") == "Committed");
        Assert.Equal("Completed", records[^1].Get("state"));
    }

    [Fact]
    public async Task Reviewed_copy_moves_the_exact_old_conflict_aside_before_publishing()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed copy route.");
        string source = Path.Combine(Folder("keep-old-source"), "data.bin");
        string destination = Folder("keep-old-destination");
        string target = Path.Combine(destination, "data.bin");
        string journals = Folder("keep-old-journals");
        File.WriteAllText(source, "incoming bytes");
        File.WriteAllText(target, "prior bytes");
        var files = new TrackingFiles();
        string priorIdentity = files.GetFileIdentity(target)!;
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.File);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var jobs = new JobManager(files, providers, journals);
        jobs.DecisionRequested += pending => pending.Resolve(new Decision(DecisionAction.KeepBothRenameExisting));
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [selected], Destination = Location.FileSystem(destination),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, files)! },
            ExpectedDestinationPath = DestinationPathReview.Capture(destination, files, () => { }),
            Options = new TransferOptions { Conflicts = ConflictPolicy.Ask },
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished() || jobs.HasActiveWork) await Task.Delay(20, limit.Token);
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("incoming bytes", File.ReadAllText(target));
        string retained = Assert.Single(Directory.GetFiles(destination), path => path != target);
        Assert.Equal("prior bytes", File.ReadAllText(retained));
        Assert.Equal(priorIdentity, files.GetFileIdentity(retained));
        Assert.Equal("incoming bytes", File.ReadAllText(source));
        var records = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        Assert.Contains(records, record => record.Type == "intent" && record.Get("op") == "rename-existing" &&
            record.Get("target") == retained);
        Assert.Contains(records, record => record.Type == "done" && record.Get("outcome") == "Committed");
        Assert.Equal("Completed", records[^1].Get("state"));
    }

    [Fact]
    public async Task Changed_old_conflict_is_kept_before_reviewed_copy_starts()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed copy route.");
        string source = Path.Combine(Folder("changed-old-source"), "data.bin");
        string destination = Folder("changed-old-destination");
        string target = Path.Combine(destination, "data.bin");
        string journals = Folder("changed-old-journals");
        File.WriteAllText(source, "incoming bytes");
        File.WriteAllText(target, "prior bytes");
        var files = new TrackingFiles();
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.File);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var jobs = new JobManager(files, providers, journals);
        jobs.DecisionRequested += pending =>
        {
            DateTime modified = File.GetLastWriteTimeUtc(target);
            File.WriteAllText(target, "other bytes");
            File.SetLastWriteTimeUtc(target, modified);
            pending.Resolve(new Decision(DecisionAction.KeepBothRenameExisting));
        };
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [selected], Destination = Location.FileSystem(destination),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, files)! },
            ExpectedDestinationPath = DestinationPathReview.Capture(destination, files, () => { }),
            Options = new TransferOptions { Conflicts = ConflictPolicy.Ask },
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished() || jobs.HasActiveWork) await Task.Delay(20, limit.Token);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal("other bytes", File.ReadAllText(target));
        Assert.Equal("incoming bytes", File.ReadAllText(source));
        Assert.Equal(["data.bin"], Directory.GetFiles(destination).Select(Path.GetFileName));
        var records = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        Assert.Contains(records, record => record.Type == "intent" && record.Get("op") == "rename-existing");
        Assert.Contains(records, record => record.Type == "done" && record.Get("outcome") == "CanceledBeforeChange");
        Assert.DoesNotContain(records, record => record.Type == "copy-artifact");
    }

    [Fact]
    public async Task Canceled_reviewed_copy_keeps_source_and_unresolved_creation_receipt()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed copy route.");
        string source = Path.Combine(Folder("cancel-source"), "data.bin");
        string destination = Folder("cancel-destination");
        string target = Path.Combine(destination, "data.bin");
        string journals = Folder("cancel-journals");
        byte[] bytes = Enumerable.Range(0, 4 * 1024 * 1024).Select(i => (byte)(i * 17)).ToArray();
        File.WriteAllBytes(source, bytes);
        var files = new CancelingFiles();
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.File);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var jobs = new JobManager(files, providers, journals);
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [selected], Destination = Location.FileSystem(destination),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, files)! },
            ExpectedDestinationPath = DestinationPathReview.Capture(destination, files, () => { }),
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished() || jobs.HasActiveWork) await Task.Delay(20, limit.Token);
        Assert.True(files.ProgressCanceled);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal(bytes, File.ReadAllBytes(source));
        Assert.False(File.Exists(target));
        var interrupted = Assert.Single(JournalRecovery.Scan(journals, prune: false));
        Assert.True(interrupted.IsReviewedLocalCopy);
        Assert.False(interrupted.CopyReceiptsInvalid);
        var receipt = Assert.Single(interrupted.CopyArtifacts);
        Assert.Equal(source, receipt.Source);
        Assert.Equal(target, receipt.Destination);
        Assert.Equal(bytes.Length, receipt.ExpectedLength);
        Assert.Equal(File.Exists(receipt.Artifact) ? CopyArtifactPresence.Matching : CopyArtifactPresence.Unavailable,
            CopyArtifactObservation.Observe(receipt));
    }

    [Fact]
    public async Task Output_named_before_creation_receipt_is_retained_without_a_retry_or_cleanup()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows reviewed copy route.");
        string source = Path.Combine(Folder("prestream-source"), "data.bin");
        string destination = Folder("prestream-destination");
        string target = Path.Combine(destination, "data.bin");
        string journals = Folder("prestream-journals");
        File.WriteAllText(source, "incoming bytes");
        var files = new PreStreamFailureFiles();
        var selected = ItemRef.ForFileSystemPath(source, EntryKind.File);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var jobs = new JobManager(files, providers, journals);
        var job = jobs.Submit(new JobRequest
        {
            Kind = JobKind.Copy, Sources = [selected], Destination = Location.FileSystem(destination),
            ExpectedSources = new Dictionary<ItemRef, SourcePathReview>
                { [selected] = SourcePathReview.Capture(source, files)! },
            ExpectedDestinationPath = DestinationPathReview.Capture(destination, files, () => { }),
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!job.State.IsFinished() || jobs.HasActiveWork) await Task.Delay(20, limit.Token);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal(1, files.Attempts);
        Assert.Equal("incoming bytes", File.ReadAllText(source));
        Assert.Equal("unidentified partial", File.ReadAllText(target));
        Assert.Contains(job.Issues, issue => issue.Outcome == StepOutcome.Uncertain);
        var records = JobJournal.ReadAll(Assert.Single(Directory.GetFiles(journals, "*.fcj")));
        Assert.DoesNotContain(records, record => record.Type is "copy-artifact" or "end");
        Assert.Single(JournalRecovery.Scan(journals, prune: false));
    }

    private sealed class TrackingFiles : WindowsFileOperations
    {
        internal int ReviewedCopies;

        public override void CopyFile(string source, string destination, FileCopyOptions options,
            CopyProgressCallback? progress, CancellationToken ct)
        {
            if (options.ReviewedSource is not null && options.ReviewedDestination is not null)
                Interlocked.Increment(ref ReviewedCopies);
            base.CopyFile(source, destination, options, progress, ct);
        }
    }

    private static CopyArtifactReceipt Receipt(JournalRecord record)
    {
        Assert.Equal(3, record.Node["v"]!.GetValue<int>());
        return new CopyArtifactReceipt(record.Get("src")!, record.Get("dst")!, record.Get("path")!,
            record.Get("identity")!, record.Get("birth"), record.Node["length"]!.GetValue<long>());
    }

    private sealed class SwappingFiles : WindowsFileOperations
    {
        internal bool Swapped;

        public override void CopyFile(string source, string destination, FileCopyOptions options,
            CopyProgressCallback? progress, CancellationToken ct)
        {
            base.CopyFile(source, destination, options, progress, ct);
            File.Move(destination, destination + ".moved");
            File.WriteAllText(destination, "intruder");
            Swapped = true;
        }
    }

    private sealed class CancelingFiles : WindowsFileOperations
    {
        internal bool ProgressCanceled;

        public override void CopyFile(string source, string destination, FileCopyOptions options,
            CopyProgressCallback? progress, CancellationToken ct)
            => base.CopyFile(source, destination, options, (_, _) =>
            {
                ProgressCanceled = true;
                return CopyProgressAction.Cancel;
            }, ct);
    }

    private sealed class PreStreamFailureFiles : WindowsFileOperations
    {
        internal int Attempts;

        public override void CopyFile(string source, string destination, FileCopyOptions options,
            CopyProgressCallback? progress, CancellationToken ct)
        {
            Interlocked.Increment(ref Attempts);
            File.WriteAllText(destination, "unidentified partial");
            throw new IOException("Native copy stopped before reporting an output stream.");
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
