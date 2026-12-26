using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class LinuxCopyReplacementTests
{
    [Fact]
    public void Guarded_replace_is_unavailable_on_a_non_ext4_mount()
    {
        if (!OperatingSystem.IsLinux()) return;
        var files = new PortableFileOperations();
        var proc = DestinationPathReview.Capture("/proc", files, () => { });
        Assert.False(LinuxCopyArtifact.CanGuardedReplace(proc, "/proc/version", null));
    }

    [Fact]
    public void Guarded_replace_retains_the_reviewed_original_and_publishes_the_held_copy()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            // Guarded replacement is qualified for Linux x64 on ext4 only (CG-1): ARM64 refuses it.
            Assert.False(LinuxCopyArtifact.CanGuardedReplace(fixture.DestinationReview, fixture.Target, null));
            Assert.Skip("Guarded replacement is qualified for Linux x64 on ext4 only.");
        }
        Assert.True(LinuxCopyArtifact.CanGuardedReplace(fixture.DestinationReview, fixture.Target, null));
        using var journal = fixture.CreateJournal();
        using var copy = fixture.CreateIncoming(journal);
        int step = journal.Intent("replace", fixture.Source, fixture.Target);
        var result = copy.PublishReplace(fixture.Target, fixture.TargetReview, step, TestContext.Current.CancellationToken);
        Assert.True(result.Published);
        Assert.True(copy.IsNamedAt(fixture.Target));
        Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(fixture.Target));
        Assert.Equal("OLD"u8.ToArray(), File.ReadAllBytes(Assert.IsType<string>(result.RetainedPath)));
        Assert.Equal(fixture.Destination, Path.GetDirectoryName(result.RetainedPath));
        journal.Done(step, StepOutcome.Committed);
        copy.Confirm();
    }

    [Fact]
    public void Substitution_at_the_retirement_boundary_restores_the_sentinel_without_publishing()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        string displaced = Path.Join(fixture.Destination, "old-at-question.bin");
        DateTime time = File.GetLastWriteTimeUtc(fixture.Target);
        using (var journal = fixture.CreateJournal())
        using (var copy = fixture.CreateIncoming(journal))
        {
            int step = journal.Intent("replace", fixture.Source, fixture.Target);
            var result = copy.PublishReplace(fixture.Target, fixture.TargetReview, step,
                TestContext.Current.CancellationToken, () =>
                {
                    File.Move(fixture.Target, displaced);
                    File.WriteAllBytes(fixture.Target, "NEW"u8.ToArray());
                    File.SetLastWriteTimeUtc(fixture.Target, time);
                });
            Assert.False(result.Published);
            Assert.True(copy.ReplacementTouchedNamespace);
            Assert.Null(result.RetainedPath);
            Assert.Equal("NEW"u8.ToArray(), File.ReadAllBytes(fixture.Target));
            Assert.Equal("OLD"u8.ToArray(), File.ReadAllBytes(displaced));
            Assert.Equal(2, Directory.EnumerateFiles(fixture.Destination).Count());
            journal.Done(step, StepOutcome.Uncertain);
        }
        string path = Assert.Single(Directory.EnumerateFiles(fixture.Journals, "job-*.fcj"));
        Assert.False(ProcessAuthority.IsElevatedOrRoot);
        Assert.False(JournalRecovery.InUse(path));
        var records = JobJournal.ReadAll(path);
        Assert.Contains(records, record => record.Type == "begin");
        Assert.Contains(records, record => record.Type == "replacement-recovery");
        Assert.DoesNotContain(records, record => record.Type == "end");
        var scanned = JournalRecovery.Scan(fixture.Journals, prune: false);
        Assert.True(scanned.Count == 1, string.Join(" | ", records.Select(record => record.Node.ToJsonString())));
        var interrupted = Assert.Single(scanned);
        Assert.NotNull(Assert.Single(interrupted.OpenIntents).RecoveryPath);
    }

    [Fact]
    public void A_new_target_claim_after_retirement_keeps_the_sentinel_and_reviewed_original()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        string? retained;
        using (var journal = fixture.CreateJournal())
        using (var copy = fixture.CreateIncoming(journal))
        {
            int step = journal.Intent("replace", fixture.Source, fixture.Target);
            var result = copy.PublishReplace(fixture.Target, fixture.TargetReview, step,
                TestContext.Current.CancellationToken, afterRetireForTest: () =>
                    File.WriteAllBytes(fixture.Target, "SENTINEL"u8.ToArray()));
            Assert.False(result.Published);
            Assert.True(copy.ReplacementTouchedNamespace);
            retained = Assert.IsType<string>(result.RetainedPath);
            Assert.Equal("SENTINEL"u8.ToArray(), File.ReadAllBytes(fixture.Target));
            Assert.Equal("OLD"u8.ToArray(), File.ReadAllBytes(retained));
            journal.Done(step, StepOutcome.Uncertain);
        }
        var interrupted = Assert.Single(JournalRecovery.Scan(fixture.Journals, prune: false));
        Assert.Equal(retained, Assert.Single(interrupted.OpenIntents).RecoveryPath);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("filecat-replace-").FullName;

        internal Fixture()
        {
            Source = Path.Join(_root, "source.bin");
            Destination = Path.Join(_root, "destination");
            Journals = Path.Join(_root, "journals");
            Directory.CreateDirectory(Destination);
            File.WriteAllBytes(Source, "A\0a"u8.ToArray());
            Target = Path.Join(Destination, "source.bin");
            File.WriteAllBytes(Target, "OLD"u8.ToArray());
            var files = new PortableFileOperations();
            DestinationReview = DestinationPathReview.Capture(Destination, files, () => { });
            TargetReview = Assert.IsType<FileTreeReview>(FileTreeReview.Capture(Target, files,
                new LocalFileSystemProvider(), itemLimit: 1, allowLinks: true, bindByIdentity: true));
        }

        internal string Source { get; }
        internal string Destination { get; }
        internal string Target { get; }
        internal string Journals { get; }
        internal DestinationPathReview DestinationReview { get; }
        internal FileTreeReview TargetReview { get; }

        internal JobJournal CreateJournal()
        {
            var request = new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = [ItemRef.ForFileSystemPath(Source, EntryKind.File)],
                Destination = Location.FileSystem(Destination),
            };
            return JobJournal.Create(Journals, new Job(request, LocalizedText.Rendered("Guarded Linux replacement"), "device", [Source], [Target]));
        }

        internal LinuxCopyArtifact CreateIncoming(JobJournal journal)
        {
            var artifact = new LinuxCopyArtifact(journal, Source, Target,
                Path.Join(Destination, ".filecat-held-stage"), DestinationReview, anonymous: true);
            using (var created = artifact.Create())
            {
                RandomAccess.Write(created, "A\0a"u8, 0);
                RandomAccess.FlushToDisk(created);
                artifact.Record(created);
            }
            return artifact;
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
