using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Platform.Windows.Tests;

public sealed class WindowsReviewedCopyCleanupTests
{
    [Fact]
    public void Claimed_cleanup_removes_only_the_incomplete_recorded_file()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows local NTFS cleanup.");
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        using var owner = new AccountMutationCoordinator(fixture.Coordination);
        using var peer = new AccountMutationCoordinator(fixture.Coordination);
        var manager = fixture.Manager(owner);
        using (var admission = manager.BeginDirectCopyCleanup(job))
        {
            Assert.Null(peer.TryAcquire());
            var review = Assert.IsType<DirectCopyCleanupReview>(admission.Review(Assert.Single(job.CopyArtifacts)));
            Assert.Equal(1, review.ObservedLength);
            var result = admission.Delete(review);
            Assert.True(result.Removed, result.Message);
        }
        using (var peerLease = peer.TryAcquire()) Assert.NotNull(peerLease);
        Assert.False(File.Exists(fixture.Artifact));
        Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(fixture.Source));
        var records = JobJournal.ReadAll(job.JournalPath);
        Assert.Contains(records, record => record.Type == "copy-cleanup-intent" &&
            record.Node["v"]!.GetValue<int>() == 3 && record.Get("path") == fixture.Artifact);
        Assert.Contains(records, record => record.Type == "copy-cleanup-result" &&
            record.Get("outcome") == "removed");
        var interrupted = Assert.Single(JournalRecovery.Scan(fixture.Journals, prune: false));
        Assert.False(interrupted.CopyReceiptsInvalid);
        Assert.Empty(interrupted.CopyCleanupPending);
    }

    [Fact]
    public void Changed_same_length_bytes_are_kept_after_the_cleanup_question()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows local NTFS cleanup.");
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        using var owner = new AccountMutationCoordinator(fixture.Coordination);
        var manager = fixture.Manager(owner);
        using (var admission = manager.BeginDirectCopyCleanup(job))
        {
            var review = Assert.IsType<DirectCopyCleanupReview>(admission.Review(Assert.Single(job.CopyArtifacts)));
            File.WriteAllBytes(fixture.Artifact, "X"u8.ToArray());
            var result = admission.Delete(review);
            Assert.False(result.Removed);
        }
        Assert.Equal("X"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
        Assert.DoesNotContain(JobJournal.ReadAll(job.JournalPath), record => record.Type == "copy-cleanup-intent");
    }

    [Fact]
    public void Changed_original_source_is_kept_with_the_incomplete_output()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows local NTFS cleanup.");
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        using var owner = new AccountMutationCoordinator(fixture.Coordination);
        var manager = fixture.Manager(owner);
        using (var admission = manager.BeginDirectCopyCleanup(job))
        {
            var review = Assert.IsType<DirectCopyCleanupReview>(admission.Review(Assert.Single(job.CopyArtifacts)));
            File.WriteAllBytes(fixture.Source, "X\0a"u8.ToArray());
            Assert.False(admission.Delete(review).Removed);
        }
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
        Assert.Equal("X\0a"u8.ToArray(), File.ReadAllBytes(fixture.Source));
        Assert.DoesNotContain(JobJournal.ReadAll(job.JournalPath), record => record.Type == "copy-cleanup-intent");
    }

    [Fact]
    public void Replacement_of_the_artifact_name_keeps_both_objects()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows local NTFS cleanup.");
        using var fixture = new Fixture();
        var job = fixture.Interrupted();
        using var owner = new AccountMutationCoordinator(fixture.Coordination);
        var manager = fixture.Manager(owner);
        string displaced = fixture.Artifact + ".original";
        using (var admission = manager.BeginDirectCopyCleanup(job))
        {
            var review = Assert.IsType<DirectCopyCleanupReview>(admission.Review(Assert.Single(job.CopyArtifacts)));
            File.Move(fixture.Artifact, displaced);
            File.WriteAllBytes(fixture.Artifact, "X"u8.ToArray());
            File.SetCreationTimeUtc(fixture.Artifact, File.GetCreationTimeUtc(displaced));
            var result = admission.Delete(review);
            Assert.False(result.Removed);
        }
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(displaced));
        Assert.Equal("X"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
        Assert.DoesNotContain(JobJournal.ReadAll(job.JournalPath), record => record.Type == "copy-cleanup-intent");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Durable_intent_before_native_disposition_can_be_reclaimed_and_finished(bool largeSelection)
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows local NTFS cleanup.");
        using var fixture = new Fixture();
        var job = fixture.Interrupted(largeSelection: largeSelection);
        using var owner = new AccountMutationCoordinator(fixture.Coordination);
        var manager = fixture.Manager(owner);
        using (var admission = manager.BeginDirectCopyCleanup(job))
        {
            var review = Assert.IsType<DirectCopyCleanupReview>(admission.Review(Assert.Single(job.CopyArtifacts)));
            WindowsFileOperations.BeforeReviewedCopyArtifactRetirement.Value =
                () => throw new IOException("Simulated stop after durable intent");
            try { Assert.False(admission.Delete(review).Removed); }
            finally { WindowsFileOperations.BeforeReviewedCopyArtifactRetirement.Value = null; }
        }
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
        var pendingJob = Assert.Single(JournalRecovery.Scan(fixture.Journals, prune: false));
        Assert.False(pendingJob.CopyReceiptsInvalid);
        Assert.Single(pendingJob.CopyCleanupPending);
        using (var admission = manager.BeginDirectCopyCleanup(pendingJob))
        {
            var pending = Assert.IsType<PendingDirectCopyCleanupReview>(admission.ReviewPending(
                Assert.Single(pendingJob.CopyArtifacts)));
            Assert.True(admission.Finish(pending).Removed);
        }
        Assert.False(File.Exists(fixture.Artifact));
        Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(fixture.Source));
        Assert.Empty(Assert.Single(JournalRecovery.Scan(fixture.Journals, prune: false)).CopyCleanupPending);
    }

    [Fact]
    public void Held_manifest_authorizes_cleanup_of_a_source_beyond_the_header_sample()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows local NTFS cleanup.");
        using var fixture = new Fixture();
        var job = fixture.Interrupted(largeSelection: true);
        Assert.Equal(65, job.SourceCount);
        Assert.DoesNotContain(fixture.Source, job.Sources);
        Assert.NotNull(job.ManifestPath);
        var receipt = Assert.Single(job.CopyArtifacts);
        Assert.Null(JournalRecovery.ReviewDirectCopyCleanup(job, receipt));
        using var owner = new AccountMutationCoordinator(fixture.Coordination);
        var manager = fixture.Manager(owner);
        using (var admission = manager.BeginDirectCopyCleanup(job))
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
    public void Missing_large_selection_manifest_refuses_cleanup_before_the_artifact_is_touched()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows local NTFS cleanup.");
        using var fixture = new Fixture();
        var job = fixture.Interrupted(largeSelection: true);
        File.Move(job.ManifestPath!, job.ManifestPath + ".removed");
        using var owner = new AccountMutationCoordinator(fixture.Coordination);
        var manager = fixture.Manager(owner);
        Assert.Throws<IOException>(() => manager.BeginDirectCopyCleanup(job));
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
        Assert.DoesNotContain(JobJournal.ReadAll(job.JournalPath), record => record.Type == "copy-cleanup-intent");
    }

    [Fact]
    public void Receipt_outside_the_recorded_destination_mapping_cannot_authorize_cleanup()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows local NTFS cleanup.");
        using var fixture = new Fixture();
        string unrelated = Path.Combine(Path.GetDirectoryName(fixture.Source)!, "unrelated.bin");
        File.WriteAllBytes(unrelated, "A"u8.ToArray());
        var job = fixture.Interrupted(unrelated);
        using var owner = new AccountMutationCoordinator(fixture.Coordination);
        var manager = fixture.Manager(owner);
        using (var admission = manager.BeginDirectCopyCleanup(job))
            Assert.Null(admission.Review(Assert.Single(job.CopyArtifacts)));
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(unrelated));
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
        Assert.DoesNotContain(JobJournal.ReadAll(job.JournalPath), record => record.Type == "copy-cleanup-intent");
    }

    [Fact]
    public void Partial_staged_output_is_removed_without_touching_the_target_name()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows local NTFS cleanup.");
        using var fixture = new Fixture();
        var job = fixture.Interrupted(staged: true);
        var receipt = Assert.Single(job.CopyArtifacts);
        using var owner = new AccountMutationCoordinator(fixture.Coordination);
        var manager = fixture.Manager(owner);
        using (var admission = manager.BeginDirectCopyCleanup(job))
        {
            var review = Assert.IsType<DirectCopyCleanupReview>(admission.Review(receipt));
            Assert.True(admission.Delete(review).Removed);
        }
        Assert.False(File.Exists(receipt.Artifact));
        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(fixture.Artifact));
        Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(fixture.Source));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("filecat-windows-copy-cleanup-").FullName;
        private readonly WindowsFileOperations _files = new();
        internal string Source { get; }
        internal string Artifact { get; }
        internal string Journals { get; }
        internal string Coordination { get; }

        internal Fixture()
        {
            Source = Path.Combine(_root, "source.bin");
            string destination = Path.Combine(_root, "destination");
            Artifact = Path.Combine(destination, "source.bin");
            Journals = Path.Combine(_root, "journals");
            Coordination = Path.Combine(_root, "coordination");
            Directory.CreateDirectory(destination);
            Directory.CreateDirectory(Coordination);
            File.WriteAllBytes(Source, "A\0a"u8.ToArray());
            File.WriteAllBytes(Artifact, "A"u8.ToArray());
        }

        internal InterruptedJob Interrupted(string? recordedArtifact = null, bool staged = false,
            bool largeSelection = false)
        {
            var sources = new List<ItemRef>();
            if (largeSelection)
            {
                for (int i = 0; i < JobJournal.HeaderSampleSize; i++)
                {
                    string path = Path.Combine(_root, $"other-{i:D2}.bin");
                    File.WriteAllBytes(path, "other"u8.ToArray());
                    sources.Add(ItemRef.ForFileSystemPath(path, EntryKind.File));
                }
            }
            sources.Add(ItemRef.ForFileSystemPath(Source, EntryKind.File));
            var request = new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = sources,
                Destination = Location.FileSystem(Path.GetDirectoryName(Artifact)!),
            };
            var running = new Job(request, LocalizedText.Rendered("Incomplete Windows copy"), "device", [Source], [Artifact]);
            if (staged)
            {
                recordedArtifact = Path.Combine(Path.GetDirectoryName(Artifact)!, $".fc-{running.ShortId}-1.tmp");
                File.WriteAllBytes(recordedArtifact, "A"u8.ToArray());
            }
            recordedArtifact ??= Artifact;
            string identity = _files.GetFileIdentity(recordedArtifact)!;
            string created = unchecked((ulong)File.GetCreationTimeUtc(recordedArtifact).ToFileTimeUtc()).ToString("X16");
            using (var journal = JobJournal.Create(Journals, running))
                journal.WindowsCopyArtifactCreated(Source, Artifact, recordedArtifact, identity, created, 3);
            return Assert.Single(JournalRecovery.Scan(Journals, prune: false));
        }

        internal JobManager Manager(AccountMutationCoordinator owner) =>
            JobManager.WithMutationOwner(_files, new ProviderRegistry(), Journals, owner);

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
