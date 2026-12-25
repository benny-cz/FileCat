using System.IO.Compression;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class LinuxBtrfsGuardedStateTests
{
    [Fact]
    public void Guarded_Btrfs_journal_listing_and_unnamed_evidence_keep_their_bindings()
    {
        string volume = FixtureRoot();
        string root = Path.Join(volume, "filecat-btrfs-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            LinuxGuardedPrivateDirectories.Ensure(root);
            string journals = Path.Join(root, "journal");
            LinuxGuardedPrivateDirectories.Ensure(journals);
            using (var held = LinuxHeldJournalDirectory.Open(journals))
            {
                using var journal = held.CreateNew("job-test.fcj", 4096, out string identity);
                journal.Write("begin\n"u8);
                journal.Flush(flushToDisk: true);
                held.VerifyFile("job-test.fcj", journal.SafeFileHandle, identity);
                Assert.Equal(0x180u, UnixFiles.Stat(journal.SafeFileHandle)?.Mode);
            }
            using (var listing = LinuxPinnedScratchDirectory.Create(root, "listing"))
            {
                using (var store = new EntryStore(listing.HeldPath, 1))
                {
                    store.Append(new EntryData("entry.bin", EntryKind.File, 4));
                    Assert.True(store.IsSpilled);
                    Assert.Equal("entry.bin", store[0].Name);
                }
                listing.VerifyNamed();
                listing.RemoveEmptyNamed();
            }
            using (var scratch = LinuxAnonymousScratch.Open(root))
            {
                Assert.True(UnixFiles.Stat(scratch) is { IsRegular: true, LinkCount: 0 });
                RandomAccess.Write(scratch, "held bytes"u8, 0);
                byte[] read = new byte[10];
                Assert.Equal(10, RandomAccess.Read(scratch, read, 0));
                Assert.Equal("held bytes"u8.ToArray(), read);
            }
            Assert.False(Directory.Exists(Path.Join(root, "listing")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Held_Btrfs_journal_refuses_a_swapped_parent()
    {
        string volume = FixtureRoot();
        string root = Path.Join(volume, "filecat-btrfs-swap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string journals = Path.Join(root, "journal"), moved = Path.Join(root, "moved"), outside = Path.Join(root, "outside");
        try
        {
            LinuxGuardedPrivateDirectories.Ensure(journals);
            Directory.CreateDirectory(outside);
            using var held = LinuxHeldJournalDirectory.Open(journals);
            using var journal = held.CreateNew("job-test.fcj", 4096, out string identity);
            Directory.Move(journals, moved);
            Directory.CreateSymbolicLink(journals, outside);
            Assert.Throws<IOException>(() => held.VerifyFile("job-test.fcj", journal.SafeFileHandle, identity));
            Assert.Throws<IOException>(() => held.CreateNew("job-next.fcj", 4096, out _));
            Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        }
        finally
        {
            if (new DirectoryInfo(journals).LinkTarget is not null) File.Delete(journals);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Held_Btrfs_jobs_copy_and_rename_with_durable_journals()
    {
        string volume = FixtureRoot();
        string root = Path.Join(volume, "filecat-btrfs-jobs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string coordination = Path.Join(root, "coordination");
            string journals = Path.Join(root, "journal");
            LinuxGuardedPrivateDirectories.Ensure(coordination);
            LinuxGuardedPrivateDirectories.Ensure(journals);
            string source = Path.Join(root, "source.txt"), target = Path.Join(root, "target");
            File.WriteAllText(source, "Btrfs copy bytes");
            Directory.CreateDirectory(target);
            using var owner = new AccountMutationCoordinator(coordination);
            using var held = LinuxHeldJournalDirectory.Open(journals);
            var providers = new ProviderRegistry();
            providers.Register(new LocalFileSystemProvider());
            var manager = JobManager.WithMutationOwner(new UnixFileOperations(), providers, journals, owner, held);
            var copy = manager.Submit(new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
                Destination = Location.FileSystem(target),
            });
            await WaitForJob(copy);
            Assert.Equal(JobState.Completed, copy.State);
            string copied = Path.Join(target, "source.txt"), renamed = Path.Join(target, "renamed.txt");
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(copied));
            var rename = manager.Submit(new JobRequest
            {
                Kind = JobKind.Rename,
                Sources = [ItemRef.ForFileSystemPath(copied, EntryKind.File)],
                NewName = renamed,
            });
            await WaitForJob(rename);
            Assert.Equal(JobState.Completed, rename.State);
            Assert.False(File.Exists(copied));
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(renamed));
            Assert.NotEmpty(Directory.EnumerateFiles(journals, "job-*.fcj"));
            Assert.Empty(JournalRecovery.Scan(journals));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Held_Btrfs_job_extracts_a_ZIP_member_with_durable_journals()
    {
        string volume = FixtureRoot();
        string root = Path.Join(volume, "filecat-btrfs-extract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        ZipProvider? zip = null;
        string archive = Path.Join(root, "source.zip");
        try
        {
            string coordination = Path.Join(root, "coordination");
            string journals = Path.Join(root, "journal");
            string destination = Path.Join(root, "destination");
            LinuxGuardedPrivateDirectories.Ensure(coordination);
            LinuxGuardedPrivateDirectories.Ensure(journals);
            Directory.CreateDirectory(destination);
            using (var file = ZipFile.Open(archive, ZipArchiveMode.Create))
            using (var payload = file.CreateEntry("inside.txt").Open()) payload.Write("Btrfs extracted bytes"u8);
            zip = new ZipProvider(Path.Join(root, "spool"));
            var providers = new ProviderRegistry();
            providers.Register(new LocalFileSystemProvider());
            providers.Register(zip);
            var location = ZipProvider.ForFile(archive);
            var sink = new CaptureSink();
            await zip.EnumerateAsync(location, sink, TestContext.Current.CancellationToken);
            var item = zip.GetItemRef(location, Assert.Single(sink.Entries));
            using var owner = new AccountMutationCoordinator(coordination);
            using var held = LinuxHeldJournalDirectory.Open(journals);
            var manager = JobManager.WithMutationOwner(new UnixFileOperations(), providers, journals, owner, held);
            var job = manager.Submit(new JobRequest
            {
                Kind = JobKind.Extract,
                Sources = [item],
                Destination = Location.FileSystem(destination),
            });
            await WaitForJob(job);
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal("Btrfs extracted bytes", File.ReadAllText(Path.Join(destination, "inside.txt")));
            Assert.Empty(JournalRecovery.Scan(journals));
        }
        finally
        {
            zip?.Release(archive);
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class CaptureSink : IEnumerationSink
    {
        internal List<EntryData> Entries { get; } = [];
        public void AddBatch(ReadOnlySpan<EntryData> entries) => Entries.AddRange(entries.ToArray());
        public void ReportIssue(LocalizedText message) { }
    }

    [Fact]
    public async Task Interrupted_Btrfs_transfer_can_be_claimed_after_restart()
    {
        string volume = FixtureRoot();
        string root = Path.Join(volume, "filecat-btrfs-continue-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string coordination = Path.Join(root, "coordination");
            string journals = Path.Join(root, "journal");
            string destination = Path.Join(root, "destination");
            LinuxGuardedPrivateDirectories.Ensure(coordination);
            LinuxGuardedPrivateDirectories.Ensure(journals);
            Directory.CreateDirectory(destination);
            string source = Path.Join(root, "source.txt");
            File.WriteAllText(source, "source survives interruption");
            var request = new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
                Destination = Location.FileSystem(destination),
            };
            var predecessor = new Job(request, LocalizedText.Rendered("Interrupted Btrfs copy"), "Btrfs", [], []);
            using (var held = LinuxHeldJournalDirectory.Open(journals))
            using (JobJournal.Create(journals, predecessor, null, null, held)) { }
            var old = Assert.Single(JournalRecovery.Scan(journals));
            Assert.Equal(predecessor.Id.ToString("N"), old.JournalId);
            using var owner = new AccountMutationCoordinator(coordination);
            using var restarted = LinuxHeldJournalDirectory.Open(journals);
            var providers = new ProviderRegistry();
            providers.Register(new LocalFileSystemProvider());
            var manager = JobManager.WithMutationOwner(new UnixFileOperations(), providers, journals, owner, restarted);
            using var admission = manager.BeginContinuation(old, request);
            admission.Verify();
            var child = manager.SubmitContinuation(admission);
            await WaitForJob(child);
            Assert.Equal(JobState.Completed, child.State);
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(Path.Join(destination, "source.txt")));
            Assert.Empty(JournalRecovery.Scan(journals));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Same_inode_in_a_snapshot_has_a_different_Btrfs_binding()
    {
        string source = Environment.GetEnvironmentVariable("FILECAT_QUALIFY_LINUX_BTRFS_SOURCE") ?? "";
        string snapshot = Environment.GetEnvironmentVariable("FILECAT_QUALIFY_LINUX_BTRFS_SNAPSHOT") ?? "";
        if (!OperatingSystem.IsLinux() || source.Length == 0 || snapshot.Length == 0)
            Assert.Skip("Requires prepared source and snapshot directories on native Btrfs.");
        var sourceStat = Assert.IsType<UnixStat>(UnixFiles.Stat(source));
        var snapshotStat = Assert.IsType<UnixStat>(UnixFiles.Stat(snapshot));
        Assert.Equal(sourceStat.Inode, snapshotStat.Inode);
        var sourceBinding = Assert.IsType<LinuxBtrfsBinding>(UnixFiles.BtrfsBinding(source));
        var snapshotBinding = Assert.IsType<LinuxBtrfsBinding>(UnixFiles.BtrfsBinding(snapshot));
        Assert.Equal(sourceBinding.MountId, snapshotBinding.MountId);
        Assert.NotEqual(sourceBinding.SubvolumeId, snapshotBinding.SubvolumeId);
        using var held = UnixArchiveNative.PinDirectory(source);
        Assert.True(LinuxGuardedStateVolume.Matches(source, held));
        Assert.False(LinuxGuardedStateVolume.Matches(snapshot, held));
    }

    [Fact]
    public void Archive_volume_refuses_an_equal_inode_in_a_writable_snapshot()
    {
        string source = Environment.GetEnvironmentVariable("FILECAT_QUALIFY_LINUX_BTRFS_SOURCE") ?? "";
        string snapshot = Environment.GetEnvironmentVariable("FILECAT_QUALIFY_LINUX_BTRFS_WRITABLE_SNAPSHOT") ?? "";
        if (!OperatingSystem.IsLinux() || source.Length == 0 || snapshot.Length == 0)
            Assert.Skip("Requires a prepared writable Btrfs snapshot with the same inode as its source.");
        using var held = UnixArchiveNative.PinDirectory(source);
        using var other = UnixArchiveNative.PinDirectory(snapshot);
        var sourceBinding = Assert.IsType<LinuxBtrfsBinding>(UnixFiles.BtrfsBinding(held));
        var otherBinding = Assert.IsType<LinuxBtrfsBinding>(UnixFiles.BtrfsBinding(other));
        Assert.Equal(sourceBinding.Inode, otherBinding.Inode);
        Assert.Equal(sourceBinding.MountId, otherBinding.MountId);
        Assert.NotEqual(sourceBinding.SubvolumeId, otherBinding.SubvolumeId);
        var volume = UnixArchiveVolume.Observe(held);
        Assert.Equal("btrfs", volume.FileSystem);
        Assert.True(volume.Matches(held));
        Assert.False(volume.Matches(other));
    }

    private static string FixtureRoot()
    {
        string? path = Environment.GetEnvironmentVariable("FILECAT_QUALIFY_LINUX_BTRFS_ROOT");
        if (!OperatingSystem.IsLinux() || string.IsNullOrWhiteSpace(path))
            Assert.Skip("Requires a disposable, writable native Btrfs fixture root.");
        return Path.GetFullPath(path!);
    }

    private static async Task WaitForJob(Job job)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!job.State.IsFinished())
        {
            Assert.True(DateTime.UtcNow < deadline, "The Btrfs job did not finish.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
