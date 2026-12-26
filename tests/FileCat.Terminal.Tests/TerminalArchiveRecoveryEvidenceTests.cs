using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.Terminal.Tests;

public sealed class TerminalArchiveRecoveryEvidenceTests
{
    [Fact]
    public void Interrupted_archive_review_keeps_every_file_until_explicit_approval()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private archive recovery fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-recovery-evidence");
        var (archive, stage, old, partial) = CreateInterruptedArchive(fixture);

        fixture.Key("F12"); fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("RECORDED PHASE  Rebuilding", StringComparison.Ordinal)),
            fixture.Frame(80, 40));
        string screen = fixture.Frame(80, 40);
        string joined = string.Concat(screen.Split('\n').Select(line => line.Trim()));
        Assert.Contains("ARCHIVE · public name", screen, StringComparison.Ordinal);
        Assert.Contains("STAGE · private name", screen, StringComparison.Ordinal);
        Assert.Contains(archive, joined, StringComparison.Ordinal);
        Assert.Contains(stage, joined, StringComparison.Ordinal);
        Assert.Contains("Recorded names are evidence only", screen, StringComparison.Ordinal);
        Assert.Contains("C Review exact archive cleanup", screen, StringComparison.Ordinal);

        fixture.Key("C");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Exact archive recovery", StringComparison.Ordinal)),
            fixture.Frame(80, 40));
        screen = fixture.Frame(80, 40);
        Assert.Contains("PUBLIC ARCHIVE · KEEP", screen, StringComparison.Ordinal);
        Assert.Contains("REMOVE", screen, StringComparison.Ordinal);
        Assert.Equal(old, File.ReadAllBytes(archive));
        Assert.Equal(partial, File.ReadAllBytes(stage));
        Assert.DoesNotContain(JobJournal.ReadAll(Assert.Single(fixture.Journals())), record => record.Type == "end");

        fixture.Key("Escape");
        Assert.Contains("no cleanup was approved", fixture.Frame(80, 40), StringComparison.Ordinal);
        Assert.Equal(old, File.ReadAllBytes(archive));
        Assert.Equal(partial, File.ReadAllBytes(stage));
        Assert.True(JournalRecovery.ReadArchiveTransactions(Assert.Single(fixture.Journals())).RequiresReview);
    }

    [Fact]
    public void Approved_terminal_archive_discard_removes_only_reviewed_private_stage_and_closes_journal()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private archive recovery fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-recovery-approve");
        var (archive, stage, old, _) = CreateInterruptedArchive(fixture);
        fixture.Key("F12"); fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("RECORDED PHASE  Rebuilding", StringComparison.Ordinal)));
        fixture.Key("C");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Exact archive recovery", StringComparison.Ordinal)),
            fixture.Frame(80, 40));
        Assert.Equal(old, File.ReadAllBytes(archive));
        Assert.True(File.Exists(stage));
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Exact native archive cleanup finished", StringComparison.Ordinal)),
            fixture.Frame(80, 40));
        Assert.Equal(old, File.ReadAllBytes(archive));
        Assert.False(File.Exists(stage));
        Assert.False(Directory.Exists(Path.GetDirectoryName(stage)));
        string journal = Assert.Single(fixture.Journals());
        Assert.False(JournalRecovery.ReadArchiveTransactions(journal).RequiresReview);
        Assert.Contains(JobJournal.ReadAll(journal), record => record.Type == "end");
        Assert.Empty(JournalRecovery.Scan(fixture.Paths!.Journals, prune: false));
    }

    // Unix modes only: both callers skip before this unless they run on Linux.
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static (string Archive, string Stage, byte[] Old, byte[] Partial) CreateInterruptedArchive(TerminalSessionFixture fixture)
    {
        string archive = Path.Join(fixture.Destination, "notes.tar");
        string privateFolder = Path.Join(fixture.Destination, ".filecat-archive-stage-fixture");
        File.SetUnixFileMode(fixture.Destination, (UnixFileMode)0x1c0);
        Directory.CreateDirectory(privateFolder);
        File.SetUnixFileMode(privateFolder, (UnixFileMode)0x1c0);
        string stage = Path.Join(privateFolder, "partial.tar");
        byte[] old = "OLD ARCHIVE"u8.ToArray(), partial = "PARTIAL STAGE"u8.ToArray();
        File.WriteAllBytes(archive, old);
        File.WriteAllBytes(stage, partial);
        File.SetUnixFileMode(stage, (UnixFileMode)0x180);
        var oldStat = Assert.IsType<UnixStat>(UnixFiles.Stat(archive));
        var stageStat = Assert.IsType<UnixStat>(UnixFiles.Stat(stage));
        var parentStat = Assert.IsType<UnixStat>(UnixFiles.Stat(privateFolder));
        var oldVersion = new ArchiveObjectVersion(oldStat.Identity.ToString(), old.Length,
            Convert.ToHexString(SHA256.HashData(old)));
        fixture.Start();
        var request = new JobRequest
        {
            Kind = JobKind.ArchiveUpdate,
            Archive = new ArchivePlan(archive, null, [], Profile: new(ArchiveWriteFormat.Tar)),
        };
        using (var journal = JobJournal.Create(fixture.Paths!.Journals,
                   new Job(request, LocalizedText.Rendered("Interrupted native TAR update"), "device", [], [])))
        {
            var reserved = new ArchiveTransactionFacts(Guid.NewGuid(), 1,
                new(ArchiveWriteFormat.Tar), ArchiveTransactionPhase.Reserved, archive,
                parentStat.Identity.ToString(), oldVersion, stage, null);
            journal.ArchiveTransaction(reserved);
            var bound = reserved.BindCreatedStage(stageStat.Identity.ToString());
            journal.ArchiveTransaction(bound);
            journal.ArchiveTransaction(bound.AdvancePreparation(ArchiveTransactionPhase.Rebuilding));
        }
        return (archive, stage, old, partial);
    }
}
