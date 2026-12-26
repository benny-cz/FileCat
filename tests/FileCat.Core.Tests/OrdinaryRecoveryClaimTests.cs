using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class OrdinaryRecoveryClaimTests
{
    [Fact]
    public void One_cleanup_owner_holds_the_journal_and_account_until_durable_disposition()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var old = Record(root);
        string coordination = AppPaths.Resolve(dataRoot: root.Path).SettingsDirectory;
        using var firstOwner = new AccountMutationCoordinator(coordination);
        using var secondOwner = new AccountMutationCoordinator(coordination);
        var first = Manager(old, firstOwner);
        var second = Manager(old, secondOwner);
        using (var claim = first.BeginRecovery(old))
        {
            claim.Verify();
            Assert.Throws<IOException>(() => second.BeginRecovery(old));
            Assert.Null(JournalRecovery.TryClaimCleanup(old));
            Assert.False(JournalRecovery.TryClose(old, LocalizedText.Rendered("would hide the claimant")));
            Assert.True(claim.TryClose(LocalizedText.Rendered("Reviewed cleanup finished")));
            Assert.Throws<IOException>(claim.Verify);
        }
        Assert.False(JournalRecovery.IsInterrupted(old));
        Assert.Empty(JournalRecovery.Scan(Path.GetDirectoryName(old.JournalPath)!));
        Assert.Empty(Directory.GetFiles(Location.Deserialize(old.Destination)!.Path));
        using var later = Assert.IsType<AccountMutationCoordinator.Lease>(secondOwner.TryAcquire());
    }

    [Fact]
    public void Released_review_claim_keeps_the_old_journal_open_for_fresh_review()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var old = Record(root);
        var manager = Manager(old, null);
        using (manager.BeginRecovery(old))
            Assert.Empty(JournalRecovery.Scan(Path.GetDirectoryName(old.JournalPath)!));
        Assert.True(JournalRecovery.IsInterrupted(old));
        using var next = manager.BeginRecovery(old);
        next.Verify();
    }

    [Fact]
    public void Replacing_a_held_unix_journal_name_invalidates_cleanup_authority()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows pins the journal name with non-delete sharing.");
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var old = Record(root);
        var manager = Manager(old, null);
        using var claim = manager.BeginRecovery(old);
        File.Move(old.JournalPath, old.JournalPath + ".retired");
        Assert.Throws<IOException>(claim.Verify);
        Assert.Throws<IOException>(() => claim.TryClose(LocalizedText.Rendered("stale")));
    }

    private static JobManager Manager(InterruptedJob old, AccountMutationCoordinator? owner)
    {
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        return new JobManager(new PortableFileOperations(), providers, Path.GetDirectoryName(old.JournalPath)!,
            ArchiveJobBackends.Empty, new NoStorageTransforms(), mutationCoordinator: owner);
    }

    private static InterruptedJob Record(TempDir root)
    {
        string source = root.File("source/source.txt", "input");
        string destination = root.Dir("destination");
        string journalDirectory = root.Dir("journal");
        var request = new JobRequest { Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
            Destination = Location.FileSystem(destination) };
        var job = new Job(request, LocalizedText.Rendered("Interrupted cleanup"), "test", [], []);
        using (JobJournal.Create(journalDirectory, job)) { }
        return Assert.Single(JournalRecovery.Scan(journalDirectory));
    }
}
