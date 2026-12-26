using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

public sealed class MixedReviewedStreamSourceTests
{
    [Fact]
    public async Task Queued_mixed_sources_refuse_a_same_bytes_local_substitution_before_any_output()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Reviewed mixed sources require Linux native identities."); return; }
        using var fixture = new Fixture();
        var (manager, request, local, archive) = await fixture.Review(QueueMode.Queue);
        manager.MaxConcurrent = 0;
        var job = manager.Submit(request);
        string kept = Path.Join(fixture.Root.Path, "kept.bin");
        File.Move(local, kept);
        File.WriteAllText(local, "LOCAL");
        File.SetLastWriteTimeUtc(local, request.ExpectedSources![request.Sources[0]].Info.ModifiedUtc);
        manager.MaxConcurrent = 1;
        manager.Schedule();
        await Wait(job);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("LOCAL", File.ReadAllText(kept));
        Assert.Equal("LOCAL", File.ReadAllText(local));
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        Assert.Equal(archive, File.ReadAllBytes(fixture.Archive));
        Assert.Contains("\"state\":\"Failed\"", File.ReadAllText(Assert.Single(Directory.GetFiles(fixture.Journal))));
    }

    [Fact]
    public async Task Mixed_file_sources_read_exact_bytes_and_keep_their_own_origin_marks()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Reviewed mixed sources require Linux native identities."); return; }
        using var fixture = new Fixture();
        var (manager, request, local, archive) = await fixture.Review(verify: VerifyMode.ReadBack);
        var job = manager.Submit(request);
        await Wait(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("LOCAL", File.ReadAllText(Path.Join(fixture.Destination, "local.bin")));
        Assert.Equal("ARCHIVE", File.ReadAllText(Path.Join(fixture.Destination, "archived.bin")));
        Assert.Equal(fixture.Files.ReadOriginMark(local),
            fixture.Files.ReadOriginMark(Path.Join(fixture.Destination, "local.bin")));
        Assert.Equal(fixture.Files.ReadOriginMark(fixture.Archive),
            fixture.Files.ReadOriginMark(Path.Join(fixture.Destination, "archived.bin")));
        Assert.Equal(archive, File.ReadAllBytes(fixture.Archive));
        string journal = File.ReadAllText(Assert.Single(Directory.GetFiles(fixture.Journal)));
        Assert.Contains("\"state\":\"Completed\"", journal);
        Assert.Equal(2, journal.Split("\"t\":\"copy-anonymous\"").Length - 1);
        Assert.DoesNotContain("\"t\":\"stagedir\"", journal);
        Assert.Equal(2, Directory.GetFileSystemEntries(fixture.Destination).Length);
    }

    [Fact]
    public async Task Skip_conflict_keeps_existing_local_name_and_copies_the_archive_peer()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Reviewed mixed sources require Linux native identities."); return; }
        using var fixture = new Fixture();
        var (manager, request, local, archive) = await fixture.Review(conflicts: ConflictPolicy.Skip);
        File.WriteAllText(Path.Join(fixture.Destination, "local.bin"), "OLD");
        var job = manager.Submit(request);
        await Wait(job);

        Assert.Equal(JobState.CompletedWithIssues, job.State);
        Assert.Equal("OLD", File.ReadAllText(Path.Join(fixture.Destination, "local.bin")));
        Assert.Equal("ARCHIVE", File.ReadAllText(Path.Join(fixture.Destination, "archived.bin")));
        Assert.Equal("LOCAL", File.ReadAllText(local));
        Assert.Equal(archive, File.ReadAllBytes(fixture.Archive));
        Assert.Contains("\"state\":\"CompletedWithIssues\"",
            File.ReadAllText(Assert.Single(Directory.GetFiles(fixture.Journal))));
    }

    [Fact]
    public async Task Replace_conflict_publishes_the_held_copy_and_retains_the_exact_old_file()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Reviewed mixed sources require Linux native identities."); return; }
        using var fixture = new Fixture();
        var (manager, request, local, archive) = await fixture.Review(conflicts: ConflictPolicy.Replace);
        string target = Path.Join(fixture.Destination, "local.bin");
        File.WriteAllText(target, "OLD");
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            // Guarded replacement is qualified for Linux x64 on ext4 only (CG-1): ARM64 refuses it.
            Assert.False(LinuxCopyArtifact.CanGuardedReplace(request.ExpectedDestinationPath!, target, null));
            Assert.Skip("Guarded replacement is qualified for Linux x64 on ext4 only.");
        }
        Assert.True(LinuxCopyArtifact.CanGuardedReplace(request.ExpectedDestinationPath!, target, null));
        var job = manager.Submit(request);
        await Wait(job);

        Assert.True(job.State is JobState.Completed or JobState.CompletedWithIssues);
        Assert.Equal("LOCAL", File.ReadAllText(target));
        Assert.Equal("ARCHIVE", File.ReadAllText(Path.Join(fixture.Destination, "archived.bin")));
        Assert.Equal("LOCAL", File.ReadAllText(local));
        Assert.Equal(archive, File.ReadAllBytes(fixture.Archive));
        string retained = Assert.Single(Directory.GetFiles(fixture.TrashFiles));
        Assert.Equal("OLD", File.ReadAllText(retained));
        Assert.Empty(Directory.GetFiles(fixture.Destination, ".filecat-replaced-*.bak"));
        string journal = File.ReadAllText(Assert.Single(Directory.GetFiles(fixture.Journal)));
        Assert.Contains("\"t\":\"replacement-recovery\"", journal);
        Assert.Contains("\"t\":\"copy-anonymous\"", journal);
    }

    [Fact]
    public async Task Destination_substitution_during_held_staging_publishes_to_neither_folder()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Reviewed mixed sources require Linux native identities."); return; }
        using var fixture = new Fixture();
        var (manager, request, local, archive) = await fixture.Review(localSize: 128 * 1024, rateLimit: 32 * 1024);
        var job = manager.Submit(request);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            string[] journals = Directory.GetFiles(fixture.Journal);
            if (journals.Length == 1 && File.ReadAllText(journals[0]).Contains("\"t\":\"copy-anonymous\"")) break;
            await Task.Delay(10, timeout.Token);
        }
        string displaced = Path.Join(fixture.Root.Path, "displaced-destination");
        Directory.Move(fixture.Destination, displaced);
        Directory.CreateDirectory(fixture.Destination);
        await Wait(job);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(Directory.GetFileSystemEntries(displaced));
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        Assert.Equal(128 * 1024, new FileInfo(local).Length);
        Assert.Equal(archive, File.ReadAllBytes(fixture.Archive));
        string journal = File.ReadAllText(Assert.Single(Directory.GetFiles(fixture.Journal)));
        Assert.Contains("\"state\":\"Failed\"", journal);
        Assert.DoesNotContain("\"outcome\":\"Committed\"", journal);
    }

    [Fact]
    public async Task Cancel_during_held_staging_discards_the_unnamed_copy()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Reviewed mixed sources require Linux native identities."); return; }
        using var fixture = new Fixture();
        var (manager, request, local, archive) = await fixture.Review(localSize: 128 * 1024, rateLimit: 32 * 1024);
        var job = manager.Submit(request);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            string[] journals = Directory.GetFiles(fixture.Journal);
            if (journals.Length == 1 && File.ReadAllText(journals[0]).Contains("\"t\":\"copy-anonymous\"")) break;
            await Task.Delay(10, timeout.Token);
        }
        job.Cancel();
        await Wait(job);

        Assert.Equal(JobState.Canceled, job.State);
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        Assert.Equal(128 * 1024, new FileInfo(local).Length);
        Assert.Equal(archive, File.ReadAllBytes(fixture.Archive));
        Assert.Contains("\"state\":\"Canceled\"", File.ReadAllText(Assert.Single(Directory.GetFiles(fixture.Journal))));
    }

    private static async Task Wait(Job job)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!job.State.IsFinished()) await Task.Delay(10, timeout.Token);
    }

    private sealed class Fixture : IDisposable
    {
        internal readonly TempDir Root = new("/tmp");
        internal readonly UnixFileOperations Files;
        private ZipProvider? _zipProvider;
        internal string Destination => Path.Join(Root.Path, "destination");
        internal string Journal => Path.Join(Root.Path, "journal");
        internal string Archive => Path.Join(Root.Path, "bundle.zip");
        internal string TrashFiles => Path.Join(Root.Path, "Trash", "files");

        internal Fixture()
        {
            Files = new UnixFileOperations
            {
                TrashFor = _ => new UnixTrash.Location(Path.Join(Root.Path, "Trash"), TrashFiles,
                    Path.Join(Root.Path, "Trash", "info"), null),
            };
        }

        internal async Task<(JobManager Manager, JobRequest Request, string Local, byte[] ArchiveBytes)> Review(
            QueueMode mode = QueueMode.Start, int localSize = 0, long rateLimit = 0,
            ConflictPolicy conflicts = ConflictPolicy.Ask, VerifyMode verify = VerifyMode.Native)
        {
            string local = Root.File("local.bin", localSize == 0 ? "LOCAL" : new string('L', localSize));
            using (var zip = ZipFile.Open(Archive, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(zip.CreateEntry("archived.bin").Open(), new UTF8Encoding(false)))
                writer.Write("ARCHIVE");
            byte[] archiveBytes = File.ReadAllBytes(Archive);
            Root.Dir("destination");
            Root.Dir("journal");
            Assert.True(Files.WriteOriginMark(local,
                "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://local.example/test\r\n"));
            Assert.True(Files.WriteOriginMark(Archive,
                "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://archive.example/test\r\n"));
            var providers = new ProviderRegistry();
            providers.Register(new LocalFileSystemProvider());
            var zipProvider = _zipProvider = new ZipProvider(Root.Dir("scratch"));
            providers.Register(zipProvider);
            var zipRoot = zipProvider.GetContainerLocation(Archive)!;
            var entries = new List<EntryData>();
            await zipProvider.EnumerateAsync(zipRoot, new Sink(entries), CancellationToken.None);
            var archived = zipProvider.GetItemRef(zipRoot, Assert.Single(entries));
            var onDisk = ItemRef.ForFileSystemPath(local, EntryKind.File);
            var sourceReview = Assert.IsType<SourcePathReview>(SourcePathReview.Capture(local, Files));
            var destinationReview = Assert.IsType<DestinationPathReview>(DestinationPathReview.Capture(Destination, Files,
                () => { }));
            var manager = new JobManager(Files, providers, Journal);
            var request = new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = [onDisk, archived],
                Destination = Location.FileSystem(Destination),
                ExpectedSources = new Dictionary<ItemRef, SourcePathReview> { [onDisk] = sourceReview },
                ExpectedDestinationPath = destinationReview,
                RequireSourceListingRevision = true,
                Mode = mode,
                Options = new TransferOptions { RateLimit = rateLimit, Conflicts = conflicts, Verify = verify },
            };
            return (manager, request, local, archiveBytes);
        }

        public void Dispose()
        {
            _zipProvider?.Release(Archive);
            Root.Dispose();
        }

        private sealed class Sink(List<EntryData> entries) : IEnumerationSink
        {
            public void AddBatch(ReadOnlySpan<EntryData> batch)
            {
                foreach (var entry in batch) entries.Add(entry);
            }
            public void ReportIssue(LocalizedText message) => throw new IOException(message);
        }
    }
}
