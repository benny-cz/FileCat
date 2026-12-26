using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class DirectCopyCleanupTests
{
    // Reviewed cleanup of a direct copy is qualified for Linux x64 (ext4, and Btrfs through filecat-tui's held journal
    // directory); on Linux ARM64 the review refuses, which Direct_copy_cleanup_review_is_refused_outside_linux_x64 checks.
    private static bool LinuxX64Lane()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot) return false;
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            Assert.Skip("Reviewed direct-copy cleanup is qualified for Linux x64 only.");
        return true;
    }

    [Fact]
    public void Direct_copy_cleanup_review_is_refused_outside_linux_x64()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot ||
            RuntimeInformation.ProcessArchitecture == Architecture.X64) return;
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        Assert.Null(JournalRecovery.ReviewDirectCopyCleanup(job, Assert.Single(job.CopyArtifacts)));
    }

    [Fact]
    public void Held_terminal_cleanup_claim_refuses_a_substituted_journal_directory()
    {
        if (!LinuxX64Lane()) return;
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        string journals = JournalsOf(job);
        File.SetUnixFileMode(journals, UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.UserExecute);
        File.SetUnixFileMode(job.JournalPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        using var held = LinuxHeldJournalDirectory.Open(journals);
        using (var opened = held.OpenExisting(Path.GetFileName(job.JournalPath), out string identity))
            held.VerifyFile(Path.GetFileName(job.JournalPath), opened.SafeFileHandle, identity);
        var manager = new JobManager(new UnixFileOperations(), new ProviderRegistry(), journals);
        using (var reader = new FileStream(job.JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<IOException>(() => manager.BeginDirectCopyCleanup(job, held));
        using (var admission = manager.BeginDirectCopyCleanup(job, held))
            Assert.NotNull(admission.Review(Assert.Single(job.CopyArtifacts)));

        string displacedJournal = job.JournalPath + ".original";
        string outsideJournal = journals + "-outside.fcj";
        File.Copy(job.JournalPath, outsideJournal);
        byte[] outsideBytes = File.ReadAllBytes(outsideJournal);
        File.Move(job.JournalPath, displacedJournal);
        try
        {
            File.CreateSymbolicLink(job.JournalPath, outsideJournal);
            Assert.Throws<IOException>(() => manager.BeginDirectCopyCleanup(job, held));
            Assert.Equal(outsideBytes, File.ReadAllBytes(outsideJournal));
            Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
        }
        finally
        {
            File.Delete(job.JournalPath);
            File.Move(displacedJournal, job.JournalPath);
        }

        string moved = journals + "-moved";
        string outside = journals + "-outside";
        Directory.CreateDirectory(outside);
        Directory.Move(journals, moved);
        try
        {
            Directory.CreateSymbolicLink(journals, outside);
            Assert.Throws<IOException>(() => manager.BeginDirectCopyCleanup(job, held));
            Assert.Empty(Directory.GetFileSystemEntries(outside));
            Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
            Assert.DoesNotContain(JobJournal.ReadAll(Path.Join(moved, Path.GetFileName(job.JournalPath))),
                record => record.Type == "copy-cleanup-intent");
        }
        finally
        {
            if (Directory.Exists(journals)) Directory.Delete(journals);
            Directory.Move(moved, journals);
        }
    }

    [Fact]
    public void Held_terminal_cleanup_claim_commits_only_the_reviewed_artifact_removal()
    {
        if (!LinuxX64Lane()) return;
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        string journals = JournalsOf(job);
        File.SetUnixFileMode(journals, UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.UserExecute);
        File.SetUnixFileMode(job.JournalPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        using var held = LinuxHeldJournalDirectory.Open(journals);
        var manager = new JobManager(new UnixFileOperations(), new ProviderRegistry(), journals);
        using (var admission = manager.BeginDirectCopyCleanup(job, held))
        {
            var review = Assert.IsType<DirectCopyCleanupReview>(admission.Review(Assert.Single(job.CopyArtifacts)));
            var result = admission.Delete(review);
            Assert.True(result.Removed, result.Message);
        }
        Assert.False(File.Exists(fixture.Artifact));
        Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(fixture.Source));
        Assert.Contains(JobJournal.ReadAll(job.JournalPath), record =>
            record.Type == "copy-cleanup-result" && record.Get("outcome") == "removed");
    }

    [Fact]
    public void Receipt_outside_the_recorded_destination_cannot_authorize_linux_cleanup()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot) return;
        using var fixture = new Fixture();
        string unrelated = Path.Join(Path.GetDirectoryName(fixture.Source)!, "unrelated.bin");
        File.WriteAllBytes(unrelated, "A"u8.ToArray());
        var job = fixture.Interrupted(recordedArtifact: unrelated);
        var receipt = Assert.Single(job.CopyArtifacts);
        Assert.Null(JournalRecovery.ReviewDirectCopyCleanup(job, receipt));
        var manager = new JobManager(new UnixFileOperations(), new ProviderRegistry(), JournalsOf(job));
        string journals = JournalsOf(job);
        File.SetUnixFileMode(journals, UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.UserExecute);
        File.SetUnixFileMode(job.JournalPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        using var held = LinuxHeldJournalDirectory.Open(journals);
        using (var admission = manager.BeginDirectCopyCleanup(job, held))
            Assert.Null(admission.Review(receipt));
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(unrelated));
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
        Assert.DoesNotContain(JobJournal.ReadAll(job.JournalPath), record => record.Type == "copy-cleanup-intent");
    }

    [Fact]
    public void Receipt_from_an_unselected_linux_source_cannot_authorize_cleanup()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot) return;
        using var fixture = new Fixture();
        string unselected = Path.Join(Path.GetDirectoryName(fixture.Source)!, "unselected.bin");
        File.WriteAllBytes(unselected, "A\0a"u8.ToArray());
        var job = fixture.Interrupted(recordedSource: unselected);
        var receipt = Assert.Single(job.CopyArtifacts);
        Assert.Null(JournalRecovery.ReviewDirectCopyCleanup(job, receipt));
        var manager = new JobManager(new UnixFileOperations(), new ProviderRegistry(), JournalsOf(job));
        using (var admission = manager.BeginDirectCopyCleanup(job))
            Assert.Null(admission.Review(receipt));
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
        Assert.DoesNotContain(JobJournal.ReadAll(job.JournalPath), record => record.Type == "copy-cleanup-intent");
    }

    [Fact]
    public void Held_linux_manifest_authorizes_only_the_recorded_65th_source()
    {
        if (!LinuxX64Lane()) return;
        using var fixture = new Fixture();
        var job = fixture.Interrupted(largeSelection: true);
        Assert.Equal(65, job.SourceCount);
        Assert.DoesNotContain(fixture.Source, job.Sources);
        var receipt = Assert.Single(job.CopyArtifacts);
        Assert.Null(JournalRecovery.ReviewDirectCopyCleanup(job, receipt));
        string journals = JournalsOf(job);
        File.SetUnixFileMode(journals, UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.UserExecute);
        File.SetUnixFileMode(job.JournalPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.SetUnixFileMode(job.ManifestPath!, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        using var held = LinuxHeldJournalDirectory.Open(journals);
        var manager = new JobManager(new UnixFileOperations(), new ProviderRegistry(), journals);
        using (var admission = manager.BeginDirectCopyCleanup(job, held))
        {
            var review = Assert.IsType<DirectCopyCleanupReview>(admission.Review(receipt));
            Assert.True(admission.Delete(review).Removed);
        }
        Assert.False(File.Exists(fixture.Artifact));
        Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(fixture.Source));
        Assert.Contains(JobJournal.ReadAll(job.JournalPath), record =>
            record.Type == "copy-cleanup-result" && record.Get("outcome") == "removed");
    }

    [Fact]
    public void Reviewed_folder_child_receipt_stays_eligible_for_exact_linux_cleanup()
    {
        if (!LinuxX64Lane()) return;
        using var fixture = new Fixture(directorySource: true);
        var job = fixture.Interrupted(directorySelection: true);
        var manager = new JobManager(new UnixFileOperations(), new ProviderRegistry(), JournalsOf(job));
        using (var admission = manager.BeginDirectCopyCleanup(job))
        {
            var review = Assert.IsType<DirectCopyCleanupReview>(admission.Review(Assert.Single(job.CopyArtifacts)));
            Assert.True(admission.Delete(review).Removed);
        }
        Assert.False(File.Exists(fixture.Artifact));
        Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(fixture.Source));
    }

    [Fact]
    public void Missing_linux_source_manifest_keeps_the_incomplete_output()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot) return;
        using var fixture = new Fixture();
        var job = fixture.Interrupted(largeSelection: true);
        File.Move(job.ManifestPath!, job.ManifestPath + ".removed");
        var manager = new JobManager(new UnixFileOperations(), new ProviderRegistry(), JournalsOf(job));
        Assert.Throws<IOException>(() => manager.BeginDirectCopyCleanup(job));
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
        Assert.DoesNotContain(JobJournal.ReadAll(job.JournalPath), record => record.Type == "copy-cleanup-intent");
    }

    [Fact]
    public void Held_linux_manifest_finishes_a_pending_retirement_after_restart()
    {
        if (!LinuxX64Lane()) return;
        using var fixture = new Fixture();
        var job = fixture.Interrupted(largeSelection: true);
        var receipt = Assert.Single(job.CopyArtifacts);
        string privateFolder = Path.Join(fixture.Destination, ".filecat-cleanup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(privateFolder,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string retained = Path.Join(privateFolder, "artifact");
        var intent = new JsonObject
        {
            ["t"] = "copy-cleanup-intent", ["v"] = 1,
            ["path"] = receipt.Artifact, ["quarantine"] = retained,
            ["identity"] = receipt.Identity, ["birth"] = receipt.BirthStamp,
        };
        string json = intent.ToJsonString();
        File.AppendAllText(job.JournalPath,
            $"{Crc32.HashToUInt32(Encoding.UTF8.GetBytes(json)):x8} {json}\n");
        File.Move(fixture.Artifact, retained);

        var restarted = Assert.Single(JournalRecovery.Scan(JournalsOf(job), prune: false));
        Assert.False(restarted.CopyReceiptsInvalid);
        Assert.Single(restarted.CopyCleanupPending);
        string journals = JournalsOf(restarted);
        File.SetUnixFileMode(journals, UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.UserExecute);
        File.SetUnixFileMode(job.JournalPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.SetUnixFileMode(job.ManifestPath!, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        using var held = LinuxHeldJournalDirectory.Open(journals);
        var manager = new JobManager(new UnixFileOperations(), new ProviderRegistry(), journals);
        using (var admission = manager.BeginDirectCopyCleanup(restarted, held))
        {
            var review = Assert.IsType<PendingDirectCopyCleanupReview>(admission.ReviewPending(receipt));
            Assert.True(admission.Finish(review).Removed);
        }
        Assert.False(File.Exists(fixture.Artifact));
        Assert.False(Directory.Exists(privateFolder));
        Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(fixture.Source));
        Assert.Contains(JobJournal.ReadAll(job.JournalPath), record =>
            record.Type == "copy-cleanup-result" && record.Get("outcome") == "removed");
    }

    [Fact]
    public void Reviewed_cleanup_holds_account_and_exact_journal_until_answer_then_releases_on_cancel()
    {
        if (!LinuxX64Lane()) return;
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        string coordination = Path.Join(Path.GetDirectoryName(fixture.Source)!, "coordination");
        Directory.CreateDirectory(coordination, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var owner = new AccountMutationCoordinator(coordination);
        using var peer = new AccountMutationCoordinator(coordination);
        var manager = JobManager.WithMutationOwner(new UnixFileOperations(), new ProviderRegistry(),
            Path.GetDirectoryName(job.JournalPath)!, owner);
        var receipt = Assert.Single(job.CopyArtifacts);

        using (var admission = manager.BeginDirectCopyCleanup(job))
        {
            Assert.NotNull(admission.Review(receipt));
            Assert.Null(peer.TryAcquire());
            Assert.Throws<IOException>(() => manager.BeginDirectCopyCleanup(job));
            Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
        }

        using (var peerLease = peer.TryAcquire()) Assert.NotNull(peerLease);
        using (var admission = manager.BeginDirectCopyCleanup(job))
        {
            var review = Assert.IsType<DirectCopyCleanupReview>(admission.Review(receipt));
            var result = admission.Delete(review);
            Assert.True(result.Removed, result.Message);
            Assert.False(File.Exists(fixture.Artifact));
        }
        using (var peerLease = peer.TryAcquire()) Assert.NotNull(peerLease);
        Assert.DoesNotContain(JobJournal.ReadAll(job.JournalPath), record => record.Type == "end");
    }

    [Fact]
    public void Claimed_pending_cleanup_finishes_only_the_recorded_private_retirement()
    {
        if (!LinuxX64Lane()) return;
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        var receipt = Assert.Single(job.CopyArtifacts);
        var review = Assert.IsType<DirectCopyCleanupReview>(JournalRecovery.ReviewDirectCopyCleanup(job, receipt));
        var stopped = JournalRecovery.DeleteReviewedDirectCopy(job, review,
            afterRetireForTest: () => throw new IOException("Simulated stop after retirement"));
        string retained = Assert.IsType<string>(stopped.RetainedPath);
        var restarted = Assert.Single(JournalRecovery.Scan(JournalsOf(job), prune: false));
        var manager = new JobManager(new UnixFileOperations(), new ProviderRegistry(), JournalsOf(job));

        using (var admission = manager.BeginDirectCopyCleanup(restarted))
        {
            var pending = Assert.IsType<PendingDirectCopyCleanupReview>(admission.ReviewPending(receipt));
            var result = admission.Finish(pending);
            Assert.True(result.Removed, result.Message);
        }

        Assert.False(File.Exists(retained));
        Assert.False(File.Exists(fixture.Artifact));
        Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(fixture.Source));
        Assert.Empty(Assert.Single(JournalRecovery.Scan(JournalsOf(job), prune: false)).CopyCleanupPending);
    }

    [Fact]
    public void Approved_incomplete_direct_artifact_is_retired_and_removed()
    {
        if (!LinuxX64Lane()) return;
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        var receipt = Assert.Single(job.CopyArtifacts);
        var review = Assert.IsType<DirectCopyCleanupReview>(JournalRecovery.ReviewDirectCopyCleanup(job, receipt));
        Assert.Equal(1, review.ObservedLength);

        var result = JournalRecovery.DeleteReviewedDirectCopy(job, review);

        Assert.True(result.Removed, result.Message);
        Assert.False(File.Exists(fixture.Artifact));
        Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(fixture.Source));
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        var records = JobJournal.ReadAll(job.JournalPath);
        Assert.Contains(records, record => record.Type == "copy-cleanup-intent");
        Assert.Contains(records, record => record.Type == "copy-cleanup-result" && record.Get("outcome") == "removed");
        Assert.DoesNotContain(records, record => record.Type == "end");
    }

    [Fact]
    public void Substitution_after_cleanup_review_preserves_both_files()
    {
        if (!LinuxX64Lane()) return;
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        var review = Assert.IsType<DirectCopyCleanupReview>(JournalRecovery.ReviewDirectCopyCleanup(job,
            Assert.Single(job.CopyArtifacts)));
        string displaced = Path.Join(fixture.Destination, "displaced.bin");
        File.Move(fixture.Artifact, displaced);
        File.WriteAllBytes(fixture.Artifact, "A"u8.ToArray());

        var result = JournalRecovery.DeleteReviewedDirectCopy(job, review);

        Assert.False(result.Removed);
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(displaced));
        Assert.DoesNotContain(JobJournal.ReadAll(job.JournalPath), record => record.Type == "copy-cleanup-intent");
    }

    [Fact]
    public void Complete_direct_artifact_is_not_eligible_for_cleanup()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot) return;
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        File.WriteAllBytes(fixture.Artifact, "A\0a"u8.ToArray());

        Assert.Null(JournalRecovery.ReviewDirectCopyCleanup(job, Assert.Single(job.CopyArtifacts)));
        Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
    }

    [Fact]
    public void Held_journal_refuses_cleanup_without_touching_the_artifact()
    {
        if (!LinuxX64Lane()) return;
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        var review = Assert.IsType<DirectCopyCleanupReview>(JournalRecovery.ReviewDirectCopyCleanup(job,
            Assert.Single(job.CopyArtifacts)));
        using var otherReader = new FileStream(job.JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read);

        var result = JournalRecovery.DeleteReviewedDirectCopy(job, review);

        Assert.False(result.Removed);
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
        Assert.DoesNotContain(JobJournal.ReadAll(job.JournalPath), record => record.Type == "copy-cleanup-intent");
    }

    [Fact]
    public void Substitution_at_retirement_is_restored_without_deleting_it()
    {
        if (!LinuxX64Lane()) return;
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        var review = Assert.IsType<DirectCopyCleanupReview>(JournalRecovery.ReviewDirectCopyCleanup(job,
            Assert.Single(job.CopyArtifacts)));
        string displaced = Path.Join(fixture.Destination, "displaced.bin");

        var result = JournalRecovery.DeleteReviewedDirectCopy(job, review, beforeRetireForTest: () =>
        {
            File.Move(fixture.Artifact, displaced);
            File.WriteAllBytes(fixture.Artifact, "SENTINEL"u8.ToArray());
        });

        Assert.False(result.Removed);
        Assert.Equal("SENTINEL"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(displaced));
        Assert.Contains(JobJournal.ReadAll(job.JournalPath), record => record.Type == "copy-cleanup-intent");
        Assert.Contains(JobJournal.ReadAll(job.JournalPath), record =>
            record.Type == "copy-cleanup-result" && record.Get("outcome") == "restored");
        Assert.Empty(JournalRecovery.Scan(JournalsOf(job), prune: false).Single().CopyCleanupPending);
    }

    [Fact]
    public void Interrupted_retirement_discloses_the_exact_private_path_without_retrying_cleanup()
    {
        if (!LinuxX64Lane()) return;
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        var review = Assert.IsType<DirectCopyCleanupReview>(JournalRecovery.ReviewDirectCopyCleanup(job,
            Assert.Single(job.CopyArtifacts)));

        var result = JournalRecovery.DeleteReviewedDirectCopy(job, review,
            afterRetireForTest: () => throw new IOException("Simulated stop after retirement"));

        Assert.False(result.Removed);
        string retained = Assert.IsType<string>(result.RetainedPath);
        Assert.False(File.Exists(fixture.Artifact));
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(retained));
        var pending = Assert.Single(Assert.Single(JournalRecovery.Scan(JournalsOf(job), prune: false)).CopyCleanupPending);
        Assert.Equal(retained, pending.Quarantine);
        Assert.Null(JournalRecovery.ReviewDirectCopyCleanup(job, review.Receipt));

        var restarted = Assert.Single(JournalRecovery.Scan(JournalsOf(job), prune: false));
        var resumedReview = Assert.IsType<PendingDirectCopyCleanupReview>(
            JournalRecovery.ReviewPendingDirectCopyCleanup(restarted, Assert.Single(restarted.CopyArtifacts)));
        var finished = JournalRecovery.FinishPendingDirectCopyCleanup(restarted, resumedReview);
        Assert.True(finished.Removed, finished.Message);
        Assert.False(File.Exists(retained));
        Assert.Empty(Assert.Single(JournalRecovery.Scan(JournalsOf(job), prune: false)).CopyCleanupPending);
        Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(fixture.Source));
    }

    [Fact]
    public void Substituted_private_retirement_with_matching_bytes_is_retained()
    {
        if (!LinuxX64Lane()) return;
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        var review = Assert.IsType<DirectCopyCleanupReview>(JournalRecovery.ReviewDirectCopyCleanup(job,
            Assert.Single(job.CopyArtifacts)));
        var interrupted = JournalRecovery.DeleteReviewedDirectCopy(job, review,
            afterRetireForTest: () => throw new IOException("Simulated stop after retirement"));
        string retained = Assert.IsType<string>(interrupted.RetainedPath);
        var restarted = Assert.Single(JournalRecovery.Scan(JournalsOf(job), prune: false));
        var pendingReview = Assert.IsType<PendingDirectCopyCleanupReview>(
            JournalRecovery.ReviewPendingDirectCopyCleanup(restarted, Assert.Single(restarted.CopyArtifacts)));
        string displaced = Path.Join(fixture.Destination, "displaced.bin");
        File.Move(retained, displaced);
        File.WriteAllBytes(retained, "A"u8.ToArray());

        var result = JournalRecovery.FinishPendingDirectCopyCleanup(restarted, pendingReview);

        Assert.False(result.Removed);
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(retained));
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(displaced));
        Assert.Single(Assert.Single(JournalRecovery.Scan(JournalsOf(job), prune: false)).CopyCleanupPending);
    }

    [Fact]
    public void Reclaimed_original_destination_refuses_retained_cleanup()
    {
        if (!LinuxX64Lane()) return;
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        var review = Assert.IsType<DirectCopyCleanupReview>(JournalRecovery.ReviewDirectCopyCleanup(job,
            Assert.Single(job.CopyArtifacts)));
        var interrupted = JournalRecovery.DeleteReviewedDirectCopy(job, review,
            afterRetireForTest: () => throw new IOException("Simulated stop after retirement"));
        string retained = Assert.IsType<string>(interrupted.RetainedPath);
        File.WriteAllBytes(fixture.Artifact, "SENTINEL"u8.ToArray());
        var restarted = Assert.Single(JournalRecovery.Scan(JournalsOf(job), prune: false));

        Assert.Null(JournalRecovery.ReviewPendingDirectCopyCleanup(restarted, Assert.Single(restarted.CopyArtifacts)));
        Assert.Equal("SENTINEL"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(retained));
    }

    private static string JournalsOf(InterruptedJob job) => Path.GetDirectoryName(job.JournalPath)!;

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("filecat-direct-cleanup-").FullName;
        internal string Source { get; }
        internal string Destination { get; }
        internal string Artifact { get; }
        private string Journals { get; }

        internal Fixture(bool directorySource = false)
        {
            string sourceFolder = directorySource ? Path.Join(_root, "source-tree") : _root;
            Directory.CreateDirectory(sourceFolder);
            Source = Path.Join(sourceFolder, "source.bin");
            Destination = Path.Join(_root, "destination");
            Artifact = directorySource ? Path.Join(Destination, "source-tree", "source.bin") :
                Path.Join(Destination, "source.bin");
            Journals = Path.Join(_root, "journals");
            Directory.CreateDirectory(Path.GetDirectoryName(Artifact)!);
            File.WriteAllBytes(Source, "A\0a"u8.ToArray());
            File.WriteAllBytes(Artifact, "A"u8.ToArray());
        }

        internal InterruptedJob Interrupted(string? recordedArtifact = null, string? recordedSource = null,
            bool largeSelection = false, bool directorySelection = false)
        {
            string output = recordedArtifact ?? Artifact;
            string source = recordedSource ?? Source;
            using var opened = File.OpenHandle(output, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            string? birth = UnixFiles.LinuxBirthStamp(opened);
            if (birth is null) { Assert.Skip("This filesystem has no statx birth time."); throw new InvalidOperationException(); }
            string identity = Assert.IsType<UnixStat>(UnixFiles.Stat(opened)).Identity.ToString();
            var sources = new List<ItemRef>();
            if (largeSelection)
            {
                for (int i = 0; i < JobJournal.HeaderSampleSize; i++)
                {
                    string path = Path.Join(_root, $"other-{i:D2}.bin");
                    File.WriteAllBytes(path, "other"u8.ToArray());
                    sources.Add(ItemRef.ForFileSystemPath(path, EntryKind.File));
                }
            }
            sources.Add(directorySelection
                ? ItemRef.ForFileSystemPath(Path.GetDirectoryName(Source)!, EntryKind.Directory)
                : ItemRef.ForFileSystemPath(Source, EntryKind.File));
            var request = new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = sources,
                Destination = Location.FileSystem(Destination),
            };
            using (var journal = JobJournal.Create(Journals,
                new Job(request, LocalizedText.Rendered("Incomplete direct copy"), "device", [Source], [Artifact])))
                journal.CopyArtifactCreated(source, output, output, identity, birth, 3);
            return Assert.Single(JournalRecovery.Scan(Journals, prune: false));
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
