using System.Text;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class ContinuationReservationTests
{
    [Fact]
    public void Held_terminal_continuation_claim_binds_predecessor_and_manifest_before_child_handoff()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot) return;
        using var root = new TempDir();
        var old = RecordMany(root);
        string journals = Path.GetDirectoryName(old.JournalPath)!;
        string manifest = Assert.IsType<string>(old.ManifestPath);
        File.SetUnixFileMode(journals, UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.UserExecute);
        File.SetUnixFileMode(old.JournalPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.SetUnixFileMode(manifest, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        using var held = LinuxHeldJournalDirectory.Open(journals);
        string coordination = root.Dir("coordination");
        File.SetUnixFileMode(coordination, UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.UserExecute);
        using var owner = new AccountMutationCoordinator(coordination);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var manager = JobManager.WithMutationOwner(new UnixFileOperations(), providers, journals, owner, held);
        manager.MaxConcurrent = 0;
        var request = new JobRequest { Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(old.Sources[1], EntryKind.File)],
            Destination = Location.Deserialize(old.Destination) };
        using (var admission = manager.BeginContinuation(old, request)) admission.Verify();

        string outside = manifest + ".outside";
        string moved = manifest + ".original";
        File.Copy(manifest, outside);
        byte[] outsideBytes = File.ReadAllBytes(outside);
        File.Move(manifest, moved);
        try
        {
            File.CreateSymbolicLink(manifest, outside);
            Assert.Throws<IOException>(() => manager.BeginContinuation(old, request));
            Assert.Equal(outsideBytes, File.ReadAllBytes(outside));
            Assert.DoesNotContain(JobJournal.ReadAll(old.JournalPath), record =>
                record.Type == "continuation-reservation");
        }
        finally
        {
            File.Delete(manifest);
            File.Move(moved, manifest);
        }

        using var accepted = manager.BeginContinuation(old, request);
        var child = manager.SubmitContinuation(accepted);
        Assert.Equal(accepted.ChildId, child.Id);
        var parentRecords = JobJournal.ReadAll(old.JournalPath);
        Assert.Contains(parentRecords, record => record.Type == "continuation-reservation");
        Assert.Contains(parentRecords, record => record.Type == "continuation-disposition" &&
            record.Get("child") == child.Id.ToString("N"));
        Assert.Contains(parentRecords, record => record.Type == "end");
        Assert.Empty(Directory.GetFiles(Location.Deserialize(old.Destination)!.Path));
        child.Cancel();
        manager.Schedule();
        Assert.True(SpinWait.SpinUntil(() => child.State.IsFinished() && !manager.HasActiveWork,
            TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public void Assigned_child_has_durable_lineage_before_worker_mutates_and_predecessor_cannot_restart()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var old = Record(root);
        string destination = Location.Deserialize(old.Destination)!.Path;
        var request = new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(Assert.Single(old.Sources), EntryKind.File)],
            Destination = Location.FileSystem(destination),
        };
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var manager = new JobManager(new PortableFileOperations(), providers, Path.GetDirectoryName(old.JournalPath)!)
            { MaxConcurrent = 0 };
        using var admission = manager.BeginContinuation(old, request);
        admission.Verify();
        Assert.Empty(JournalRecovery.Scan(Path.GetDirectoryName(old.JournalPath)!)); // predecessor is exclusively claimed
        Assert.Null(JournalRecovery.TryReserveContinuation(old));
        Assert.Empty(Directory.GetFiles(destination));

        var child = manager.SubmitContinuation(admission);
        Assert.Equal(admission.ChildId, child.Id);
        Assert.Empty(Directory.GetFiles(destination));
        Assert.False(JournalRecovery.IsInterrupted(old));
        var parentRecords = JobJournal.ReadAll(old.JournalPath);
        Assert.Contains(parentRecords, r => r.Type == "continuation-reservation" && r.Get("child") == child.Id.ToString("N"));
        var disposition = Assert.Single(parentRecords, r => r.Type == "continuation-disposition");
        Assert.Equal(child.Id.ToString("N"), disposition.Get("child"));
        string childPath = Path.Join(Path.GetDirectoryName(old.JournalPath)!, disposition.Get("childJournal")!);
        var childBegin = Assert.Single(JobJournal.ReadAll(childPath), r => r.Type == "begin");
        Assert.Equal(old.JournalId, childBegin.Get("continuationOf"));
        Assert.Equal(child.Id.ToString("N"), childBegin.Get("id"));
        Assert.Empty(JournalRecovery.Scan(Path.GetDirectoryName(old.JournalPath)!)); // child is still owned and queued

        manager.MaxConcurrent = 1;
        manager.Schedule();
        Assert.True(SpinWait.SpinUntil(() => child.State.IsFinished() && !manager.HasActiveWork,
            TimeSpan.FromSeconds(15)));
        Assert.Equal("content", File.ReadAllText(Path.Join(destination, Path.GetFileName(old.Sources[0]))));
        Assert.Empty(JournalRecovery.Scan(Path.GetDirectoryName(old.JournalPath)!));
    }

    [Fact]
    public void Abandoned_reservation_keeps_the_predecessor_blocked_without_a_child()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var old = Record(root);
        using (Assert.IsType<JournalRecovery.ContinuationClaim>(JournalRecovery.TryReserveContinuation(old))) { }
        var pending = Assert.Single(JournalRecovery.Scan(Path.GetDirectoryName(old.JournalPath)!));
        Assert.True(pending.ContinuationReserved);
        Assert.False(pending.CanContinueTransfer);
        Assert.False(JournalRecovery.TryClose(pending, LocalizedText.Rendered("retry")));
        Assert.Empty(Directory.GetFiles(Location.Deserialize(old.Destination)!.Path));
    }

    [Fact]
    public void Stopping_review_before_child_admission_releases_an_unreserved_claim_for_fresh_review()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var old = Record(root);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var manager = new JobManager(new PortableFileOperations(), providers, Path.GetDirectoryName(old.JournalPath)!);
        var request = new JobRequest { Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(Assert.Single(old.Sources), EntryKind.File)],
            Destination = Location.Deserialize(old.Destination) };
        using (manager.BeginContinuation(old, request))
            Assert.Empty(JournalRecovery.Scan(Path.GetDirectoryName(old.JournalPath)!));
        var retryable = Assert.Single(JournalRecovery.Scan(Path.GetDirectoryName(old.JournalPath)!));
        Assert.False(retryable.ContinuationReserved);
        Assert.True(retryable.CanContinueTransfer);
        using (manager.BeginContinuation(retryable, request)) { }
        Assert.Empty(Directory.GetFiles(Location.Deserialize(old.Destination)!.Path));
    }

    [Fact]
    public void Failed_admission_retains_both_journals_for_lineage_review_without_running_the_child()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var old = Record(root);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var manager = new JobManager(new PortableFileOperations(), providers, Path.GetDirectoryName(old.JournalPath)!)
            { MaxConcurrent = 0 };
        var request = new JobRequest { Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(Assert.Single(old.Sources), EntryKind.File)],
            Destination = Location.Deserialize(old.Destination) };
        manager.JobAdded += _ => throw new IOException("Admission observer stopped before disposition");
        using var admission = manager.BeginContinuation(old, request);
        Assert.Throws<IOException>(() => manager.SubmitContinuation(admission));
        Assert.Empty(manager.Jobs);
        var pending = JournalRecovery.Scan(Path.GetDirectoryName(old.JournalPath)!);
        Assert.Equal(2, pending.Count);
        var parent = Assert.Single(pending, j => j.JournalId == old.JournalId);
        var child = Assert.Single(pending, j => j.JournalId == admission.ChildId.ToString("N"));
        Assert.True(parent.ContinuationReserved);
        Assert.Equal(parent.JournalId, child.ContinuationParentId);
        Assert.True(child.JournalDamaged);
        Assert.False(child.CanContinueTransfer);
        Assert.False(JournalRecovery.TryClose(parent, LocalizedText.Rendered("abandoned")));
        Assert.Empty(Directory.GetFiles(Location.Deserialize(old.Destination)!.Path));
    }

    [Fact]
    public void Child_after_durable_disposition_can_be_recovered_without_reopening_its_predecessor()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var old = Record(root);
        var request = new JobRequest { Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(Assert.Single(old.Sources), EntryKind.File)],
            Destination = Location.Deserialize(old.Destination) };
        var job = new Job(request, LocalizedText.Rendered("Child copy"), "test", [], [])
        {
            ContinuationParentId = old.JournalId,
            ContinuationParentJournal = Path.GetFileName(old.JournalPath),
        };
        using (var claim = Assert.IsType<JournalRecovery.ContinuationClaim>(JournalRecovery.TryReserveContinuation(old, job.Id)))
        using (var childJournal = JobJournal.Create(Path.GetDirectoryName(old.JournalPath)!, job))
            claim.Complete(childJournal);

        var child = Assert.Single(JournalRecovery.Scan(Path.GetDirectoryName(old.JournalPath)!));
        Assert.Equal(job.Id.ToString("N"), child.JournalId);
        Assert.Equal(old.JournalId, child.ContinuationParentId);
        Assert.False(child.JournalDamaged);
        Assert.True(child.CanContinueTransfer);
        Assert.False(JournalRecovery.IsInterrupted(old));
        Assert.Empty(Directory.GetFiles(Location.Deserialize(old.Destination)!.Path));
    }

    [Fact]
    public void Account_owner_moves_from_reviewed_cleanup_to_queued_child_and_retires_after_cancel()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var old = Record(root);
        string coordination = AppPaths.Resolve(dataRoot: root.Path).SettingsDirectory;
        using var owner = new AccountMutationCoordinator(coordination);
        using var peer = new AccountMutationCoordinator(coordination);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var manager = new JobManager(new PortableFileOperations(), providers, Path.GetDirectoryName(old.JournalPath)!,
            ArchiveJobBackends.Empty, new NoStorageTransforms(), mutationCoordinator: owner) { MaxConcurrent = 0 };
        var request = new JobRequest { Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(Assert.Single(old.Sources), EntryKind.File)],
            Destination = Location.Deserialize(old.Destination) };
        using var admission = manager.BeginContinuation(old, request);
        Assert.Null(peer.TryAcquire());
        var child = manager.SubmitContinuation(admission);
        Assert.Equal(JobState.Queued, child.State);
        Assert.Null(peer.TryAcquire());
        child.Cancel();
        manager.Schedule();
        Assert.True(SpinWait.SpinUntil(() => child.State.IsFinished() && !manager.HasActiveWork,
            TimeSpan.FromSeconds(15)));
        using var released = Assert.IsType<AccountMutationCoordinator.Lease>(peer.TryAcquire());
        Assert.Empty(Directory.GetFiles(Location.Deserialize(old.Destination)!.Path));
    }

    [Fact]
    public void Large_scope_refuses_a_manifest_that_disagrees_with_its_durable_header()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var old = RecordMany(root);
        string manifest = Assert.IsType<string>(old.ManifestPath);
        var lines = File.ReadAllLines(manifest);
        Assert.Equal(65, lines.Length);
        lines[0] = root.File("source/substitute.txt", "not selected");
        File.WriteAllLines(manifest, lines);
        var request = new JobRequest { Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(old.Sources[1], EntryKind.File)],
            Destination = Location.Deserialize(old.Destination) };
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var manager = new JobManager(new PortableFileOperations(), providers, Path.GetDirectoryName(old.JournalPath)!);
        Assert.Throws<IOException>(() => manager.BeginContinuation(old, request));
        var stillOpen = Assert.Single(JournalRecovery.Scan(Path.GetDirectoryName(old.JournalPath)!));
        Assert.False(stillOpen.ContinuationReserved);
        Assert.Empty(Directory.GetFiles(Location.Deserialize(old.Destination)!.Path));
    }

    [Fact]
    public void Replacing_a_held_unix_manifest_invalidates_the_continuation_claim()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows pins the source-manifest name with non-delete sharing.");
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var old = RecordMany(root);
        var request = new JobRequest { Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(old.Sources[1], EntryKind.File)],
            Destination = Location.Deserialize(old.Destination) };
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var manager = new JobManager(new PortableFileOperations(), providers, Path.GetDirectoryName(old.JournalPath)!);
        string manifest = Assert.IsType<string>(old.ManifestPath);
        var original = File.ReadAllLines(manifest);
        using var admission = manager.BeginContinuation(old, request);
        File.Move(manifest, manifest + ".retired");
        File.WriteAllLines(manifest, original);
        Assert.Throws<IOException>(admission.Verify);
        Assert.Throws<IOException>(() => manager.SubmitContinuation(admission));
        Assert.Empty(Directory.GetFiles(Location.Deserialize(old.Destination)!.Path));
    }

    [Fact]
    public void A_durable_reservation_survives_claim_release_and_refuses_a_second_child_or_generic_closure()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var old = Record(root);
        Assert.True(old.CanContinueTransfer);
        Guid child;
        using (var claim = Assert.IsType<JournalRecovery.ContinuationClaim>(JournalRecovery.TryReserveContinuation(old)))
        {
            child = claim.ChildId;
            Assert.NotEqual(Guid.Empty, child);
            Assert.Equal(old.JournalId, claim.ParentId);
            claim.Verify();
            Assert.Null(JournalRecovery.TryReserveContinuation(old));
        }

        var pending = Assert.Single(JournalRecovery.Scan(Path.GetDirectoryName(old.JournalPath)!));
        Assert.True(pending.ContinuationReserved);
        Assert.Equal(child.ToString("N"), pending.ContinuationChildId);
        Assert.False(pending.JournalDamaged);
        Assert.False(pending.CanContinueTransfer);
        Assert.Contains("continuation", pending.TransferIntentProblem!, StringComparison.OrdinalIgnoreCase);
        byte[] before = File.ReadAllBytes(old.JournalPath);
        Assert.False(JournalRecovery.TryClose(old, LocalizedText.Rendered("would hide the assigned child")));
        Assert.Null(JournalRecovery.TryReserveContinuation(pending));
        Assert.Equal(before, File.ReadAllBytes(old.JournalPath));
    }

    [Fact]
    public void A_replaced_journal_cannot_accept_a_reservation_from_an_older_scan()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var old = Record(root);
        var other = Record(root);
        File.Move(old.JournalPath, old.JournalPath + ".retired");
        File.Move(other.JournalPath, old.JournalPath);
        byte[] before = File.ReadAllBytes(old.JournalPath);
        Assert.Null(JournalRecovery.TryReserveContinuation(old));
        Assert.Equal(before, File.ReadAllBytes(old.JournalPath));
    }

    [Fact]
    public void Torn_tail_cannot_become_a_second_continuation()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var old = Record(root);
        File.AppendAllText(old.JournalPath, "a torn reservation", Encoding.UTF8);
        var damaged = Assert.Single(JournalRecovery.Scan(Path.GetDirectoryName(old.JournalPath)!));
        Assert.True(damaged.JournalDamaged);
        Assert.False(damaged.CanContinueTransfer);
        Assert.Null(JournalRecovery.TryReserveContinuation(old));
    }

    private static InterruptedJob Record(TempDir root)
    {
        string source = root.File("source/" + Guid.NewGuid().ToString("N") + ".txt", "content");
        string destination = root.Dir("destination");
        string journalDirectory = root.Dir("journal");
        var request = new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
            Destination = Location.FileSystem(destination),
        };
        var job = new Job(request, LocalizedText.Rendered("Copy fixture"), "fixture", [], []);
        using (JobJournal.Create(journalDirectory, job)) { }
        return JournalRecovery.Scan(journalDirectory).Single(candidate => candidate.JournalId == job.Id.ToString("N"));
    }

    private static InterruptedJob RecordMany(TempDir root)
    {
        string destination = root.Dir("destination");
        string journalDirectory = root.Dir("journal");
        var sources = Enumerable.Range(0, 65)
            .Select(index => ItemRef.ForFileSystemPath(root.File($"source/item-{index:D3}.txt", "content"), EntryKind.File))
            .ToArray();
        var request = new JobRequest { Kind = JobKind.Copy, Sources = sources,
            Destination = Location.FileSystem(destination) };
        var job = new Job(request, LocalizedText.Rendered("Large copy fixture"), "fixture", [], []);
        using (JobJournal.Create(journalDirectory, job)) { }
        return JournalRecovery.Scan(journalDirectory).Single(candidate => candidate.JournalId == job.Id.ToString("N"));
    }
}
