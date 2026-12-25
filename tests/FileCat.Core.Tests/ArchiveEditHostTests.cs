using System.Formats.Tar;
using FileCat.Archives;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Tests;
using Child = FileCat.Core.Tests.ArchiveAssessmentClientTests.Child;

namespace FileCat.Core.Tests;

public sealed class ArchiveEditHostTests
{
    [Fact]
    public async Task Private_tar_edit_keeps_original_until_reviewed_native_commit_and_verified_readback()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The native Unix archive edit fixture requires Linux."); return; }
        using var temp = new TempDir();
        string root = temp.Path;
        File.SetUnixFileMode(root, (UnixFileMode)0x1c0);
        string archive = Path.Join(root, "notes.tar");
        using (var output = File.Create(archive))
        using (var tar = new TarWriter(output, TarEntryFormat.Ustar))
        using (var original = new MemoryStream("original member"u8.ToArray()))
            tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "notes.txt") { DataStream = original });
        byte[] before = File.ReadAllBytes(archive);

        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        string spool = Path.Join(root, "spool");
        var zip = new ZipProvider(spool);
        providers.Register(zip);
        var archives = new ArchiveProvider(spool, providers);
        providers.Register(archives);
        var backend = UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
            (nonce, _) => Child.Start(nonce, "archive-assess-v2"),
            (nonce, _) => Child.Start(nonce, "archive-transform-v2"),
            (nonce, _) => Child.Start(nonce, "archive-verify-v2"));
        string journals = Path.Join(root, "journals");
        var jobs = new JobManager(new PortableFileOperations(), providers, journals, new([backend]));
        ArchiveMutationHost.BindProviders(jobs, zip, archives);
        var store = EditSessionStore.OpenProductionUnix(Path.Join(root, "legacy-edits"),
            Path.Join(root, "native-edits"), new UnixFileOperations());
        var host = new ArchiveEditHost(jobs, store, zip, archives);
        var location = ArchiveProvider.ForFile(archive);
        var sink = new EntrySink();
        var ct = TestContext.Current.CancellationToken;
        await archives.EnumerateAsync(location, sink, ct);
        var item = archives.GetItemRef(location, Assert.Single(sink.Items));
        Assert.NotNull(item.ArchiveRevision);

        using (var selection = await host.ReviewSelectionAsync(item, null, ct))
        {
            Assert.Null(host.Find(selection));
            var edit = host.Create(selection, "notes.txt", ct);
            Assert.True(edit.IsNativeArchive);
            Assert.Equal("original member", File.ReadAllText(edit.WorkingPath));
            Assert.Equal(before, File.ReadAllBytes(archive));
            File.WriteAllText(edit.WorkingPath, "edited member");

            using var reviewed = await host.ReviewRetainedAsync(edit, null, ct);
            Assert.Equal(CommitCheck.Ready, host.Check(edit, reviewed));
            string scratch = Path.Join(root, "scratch");
            Directory.CreateDirectory(scratch);
            using var copy = store.PrepareCommit(edit, scratch, ct, ct.ThrowIfCancellationRequested);
            var plan = host.Plan(edit, reviewed, copy, acceptRebase: false);
            Assert.Equal(before, File.ReadAllBytes(archive));
            var job = host.Submit(plan, reviewed, _ => { }, LocalizedText.Rendered("Commit notes.txt"));
            await ArchiveNativeJobCases.Completed(job);
            var acknowledged = await host.AcknowledgeAsync(job, edit, copy, null, ct);
            Assert.Equal(copy.Sha256, acknowledged.BaseSha256);
            Assert.NotEqual(before, File.ReadAllBytes(archive));
            using var stream = File.OpenRead(archive);
            using var reader = new TarReader(stream);
            using var member = reader.GetNextEntry()?.DataStream;
            Assert.NotNull(member);
            using var text = new StreamReader(member);
            Assert.Equal("edited member", text.ReadToEnd());
            Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(Directory.GetFiles(journals, "job-*.fcj"))));
        }
    }

    private sealed class EntrySink : IEnumerationSink
    {
        internal readonly List<EntryData> Items = [];
        public void AddBatch(ReadOnlySpan<EntryData> batch) { foreach (var item in batch) Items.Add(item); }
        public void ReportIssue(LocalizedText message) => Assert.Fail(message);
    }
}
