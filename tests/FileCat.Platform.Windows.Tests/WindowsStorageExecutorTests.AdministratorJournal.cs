using System.Security.AccessControl;
using System.Security.Principal;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Platform.Windows.Tests;

public sealed partial class WindowsStorageExecutorTests
{
    /// <summary>
    /// A FileCat started as administrator creates its journal folder owned by Administrators. The normal FileCat then
    /// refused every storage job before its first call ("The storage evidence directory is not an invoking-user
    /// namespace.", 2026-12-08). Only an elevated process can make such a folder, so it comes prepared:
    /// FILECAT_TEST_ADMIN_OWNED_JOURNAL names an empty folder an elevated process created, and this normal-user test
    /// keeps its storage history there, as FileCat keeps it in that journal folder.
    /// </summary>
    [Fact]
    public void Removing_compression_keeps_its_history_in_a_journal_folder_an_administrator_FileCat_created()
    {
        string journals = Environment.GetEnvironmentVariable("FILECAT_TEST_ADMIN_OWNED_JOURNAL") ?? string.Empty;
        Assert.SkipWhen(journals.Length == 0, "Requires an empty folder an elevated process created (FILECAT_TEST_ADMIN_OWNED_JOURNAL).");
        bool qualifyNativeArm64 = WindowsStorageAbiTests.QualifyNativeArm64Jobs;
        RequireNormal(qualifyNativeArm64);
        var folder = new DirectoryInfo(journals);
        Assert.Equal(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            folder.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)));
        Assert.Empty(folder.EnumerateFileSystemInfos());
        string temp = Directory.CreateTempSubdirectory("filecat-storage-admin-journal-").FullName;
        try
        {
            string tree = Directory.CreateDirectory(Path.Join(temp, "worktrees")).FullName;
            string nested = Directory.CreateDirectory(Path.Join(tree, "nested")).FullName;
            string first = Path.Join(tree, "first.txt"), second = Path.Join(nested, "second.txt");
            File.WriteAllText(first, new string('a', 64 * 1024)); File.WriteAllText(second, new string('b', 64 * 1024));
            var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(), folder.FullName, ArchiveJobBackends.Empty,
                new WindowsStorageTransforms(qualifyNativeArm64: qualifyNativeArm64),
                qualifyNativeArm64 ? WindowsStorageReviewEvidence.CreateArm64QualificationJournal : WindowsStorageReviewEvidence.CreateJournal,
                qualifyNativeArm64 ? WindowsStorageReviewEvidence.Arm64QualificationBackend : WindowsStorageReviewEvidence.Backend);
            var target = ItemRef.ForFileSystemPath(tree, EntryKind.Directory);

            var compressed = RunAction(manager, StorageAction.Compress, StorageScope.ExistingDescendants, target);
            Assert.Empty(compressed.Issues);
            Assert.Equal(JobState.Completed, compressed.State);
            Assert.True(Compressed(tree) && Compressed(nested) && Compressed(first) && Compressed(second));

            var removed = RunAction(manager, StorageAction.RemoveCompression, StorageScope.ExistingDescendants, target);
            Assert.Empty(removed.Issues);
            Assert.Equal(JobState.Completed, removed.State);
            var result = Assert.IsType<StorageResultSnapshot>(removed.StorageResult);
            Assert.False(result.ExecutionRefused);
            Assert.Equal(new StorageOutcomeCounts(Changed: 4), result.Counts);
            Assert.False(Compressed(tree) || Compressed(nested) || Compressed(first) || Compressed(second));
            Assert.Equal(new string('a', 64 * 1024), File.ReadAllText(first));

            // Both journals are in the Administrators-owned folder, which still has that owner, and read back as history.
            foreach (var job in new[] { compressed, removed })
            {
                string leaf = StorageJournalPolicy.FileName(job.CreatedUtc, job.Id);
                Assert.True(File.Exists(Path.Join(folder.FullName, leaf)));
                var status = manager.ReadStorageReview(leaf, Stop);
                Assert.True(status.Current.History.Ended); Assert.False(status.ReviewPending);
            }
            Assert.Equal(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                folder.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)));
            var account = manager.AccountStorageHistory(Stop);
            Assert.True(account.Complete, account.Problem);
            Assert.Equal(2, account.Journals);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
            // Leave the prepared folder empty, for its owner to remove.
            foreach (var entry in folder.EnumerateFileSystemInfos())
                if (entry is DirectoryInfo directory) directory.Delete(recursive: true); else entry.Delete();
        }
    }
}
