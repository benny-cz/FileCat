using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed partial class UnixArchiveStorageTests
{
    [Fact]
    public async Task Shared_unix_review_keeps_private_files_until_approval_then_closes_exact_discard()
    {
        Native(); using var temp = new TempDir(); string root = Canonical(temp.Path);
        var ct = TestContext.Current.CancellationToken;
        File.SetUnixFileMode(root, (UnixFileMode)0x1c0);
        string source = Path.Combine(root, "source.txt"); File.WriteAllText(source, "source survives");
        File.SetUnixFileMode(source, (UnixFileMode)0x180);
        File.SetLastWriteTimeUtc(source, DateTime.UnixEpoch.AddSeconds(1700000000));
        await KillCreationProcess(root, "discard:after:T:Rebuilding", ct);
        string journals = Path.Combine(root, "journals");
        var job = Assert.Single(JournalRecovery.Scan(journals, keepFinished: 0, maxAge: TimeSpan.Zero));
        var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(), journals);
        Assert.Equal(ArchiveRetainedRecoveryKind.DiscardUnpublished, ArchiveRetainedRecoveryPolicy.Classify(job));

        using (var review = UnixArchiveRetainedRecoveryReview.Open(manager, job, ct))
        {
            Assert.Equal(ArchiveRetainedRecoveryKind.DiscardUnpublished, review.Kind);
            Assert.False(review.RemovesBackup);
            Assert.NotEmpty(review.Present);
            Assert.All(review.Present.Where(File.Exists), path => Assert.True(File.Exists(path)));
            Assert.False(File.Exists(review.ArchivePath));
            Assert.True(JournalRecovery.ReadArchiveTransactions(job.JournalPath).RequiresReview);
            Assert.DoesNotContain(JobJournal.ReadAll(job.JournalPath), record => record.Type == "end");

            review.Execute(ct);
            review.Finish();
        }

        Assert.Empty(JournalRecovery.Scan(journals, keepFinished: 0, maxAge: TimeSpan.Zero));
        Assert.False(File.Exists(Path.Combine(root, "created.tar")));
        Assert.Empty(Directory.GetDirectories(root, ArchiveExchangeUpdateFacts.PrivateDirectoryPrefix + "*"));
        Assert.Equal("source survives", File.ReadAllText(source));
    }

    [Fact]
    public async Task Shared_unix_review_retains_a_sealed_sidecar_changed_after_approval_screen()
    {
        Native(); using var temp = new TempDir(); string root = Canonical(temp.Path);
        var ct = TestContext.Current.CancellationToken;
        File.SetUnixFileMode(root, (UnixFileMode)0x1c0);
        string source = Path.Combine(root, "source.txt"); File.WriteAllText(source, "source survives");
        File.SetUnixFileMode(source, (UnixFileMode)0x180);
        File.SetLastWriteTimeUtc(source, DateTime.UnixEpoch.AddSeconds(1700000000));
        await KillCreationProcess(root, "discard:after:T:Rebuilding", ct);
        string journals = Path.Combine(root, "journals");
        var job = Assert.Single(JournalRecovery.Scan(journals, keepFinished: 0, maxAge: TimeSpan.Zero));
        var manager = new JobManager(new PortableFileOperations(), new ProviderRegistry(), journals);

        using (var review = UnixArchiveRetainedRecoveryReview.Open(manager, job, ct))
        {
            string privateFile = job.ArchiveTransactions.Transactions[0].Sidecars
                .Select(sidecar => sidecar.Path).First(path => review.Present.Contains(path) && File.Exists(path));
            File.AppendAllText(privateFile, "changed after native review");
            byte[] changed = File.ReadAllBytes(privateFile);
            Assert.ThrowsAny<Exception>(() => review.Execute(ct));
            Assert.Equal(changed, File.ReadAllBytes(privateFile));
            Assert.DoesNotContain(JobJournal.ReadAll(job.JournalPath), record => record.Type == "end");
        }

        Assert.True(JournalRecovery.ReadArchiveTransactions(job.JournalPath).RequiresReview);
        Assert.Equal("source survives", File.ReadAllText(source));
        Assert.False(File.Exists(Path.Combine(root, "created.tar")));
    }
}
