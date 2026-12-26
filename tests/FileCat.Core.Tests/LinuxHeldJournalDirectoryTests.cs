using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

public sealed class LinuxHeldJournalDirectoryTests
{
    [Fact]
    public void Held_creation_keeps_a_private_durable_name_and_removes_only_its_sidecar()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The journal fixture requires Linux ext4."); return; }
        using var fixture = new Fixture();
        using var held = LinuxHeldJournalDirectory.Open(fixture.Journals);
        const string leaf = "job-test.fcj";
        string identity;
        using (var file = held.CreateNew(leaf, 4096, out identity))
        {
            file.Write("begin\n"u8);
            file.Flush(flushToDisk: true);
            held.VerifyFile(leaf, file.SafeFileHandle, identity);
            Assert.Equal(0x180u, UnixFiles.Stat(file.SafeFileHandle)?.Mode);
        }
        Assert.Equal("begin\n", File.ReadAllText(Path.Join(fixture.Journals, leaf), Encoding.UTF8));
        string manifest;
        using (var sidecar = held.CreateNew(leaf + ".sources", 4096, out manifest))
        {
            sidecar.Write("source\n"u8);
            sidecar.Flush(flushToDisk: true);
        }
        Assert.True(held.DeleteIfExact(leaf + ".sources", manifest));
        Assert.False(File.Exists(Path.Join(fixture.Journals, leaf + ".sources")));
        held.Dispose();
        Assert.Equal("begin\n", File.ReadAllText(Path.Join(fixture.Journals, leaf), Encoding.UTF8));
    }

    [Fact]
    public void Swapped_parent_refuses_creation_and_existing_journal_verification()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The journal fixture requires Linux ext4."); return; }
        using var fixture = new Fixture();
        string moved = Path.Join(fixture.Root, "moved"), outside = Path.Join(fixture.Root, "outside");
        Directory.CreateDirectory(outside);
        using var held = LinuxHeldJournalDirectory.Open(fixture.Journals);
        const string leaf = "job-test.fcj";
        using var file = held.CreateNew(leaf, 4096, out string identity);
        Directory.Move(fixture.Journals, moved);
        Directory.CreateSymbolicLink(fixture.Journals, outside);
        try
        {
            Assert.ThrowsAny<IOException>(() => held.CreateNew("job-next.fcj", 4096, out _));
            Assert.ThrowsAny<IOException>(() => held.VerifyFile(leaf, file.SafeFileHandle, identity));
            Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
            Assert.Single(Directory.EnumerateFiles(moved));
        }
        finally { File.Delete(fixture.Journals); }
    }

    [Fact]
    public void Live_journal_refuses_a_replaced_leaf_before_another_intent()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The journal fixture requires Linux ext4."); return; }
        using var fixture = new Fixture();
        string source = Path.Join(fixture.Root, "source.bin"), destination = Path.Join(fixture.Root, "destination.bin");
        File.WriteAllBytes(source, "source"u8.ToArray());
        using var held = LinuxHeldJournalDirectory.Open(fixture.Journals);
        var request = new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
            Destination = Location.FileSystem(fixture.Root),
        };
        using var journal = JobJournal.Create(fixture.Journals,
            new Job(request, LocalizedText.Rendered("Bound copy"), "device", [source], [destination]), null, null, held);
        Assert.True(JournalRecovery.InUse(journal.Path));
        string moved = journal.Path + ".original";
        File.Move(journal.Path, moved);
        File.WriteAllBytes(journal.Path, "replacement"u8.ToArray());
        Assert.Throws<IOException>(() => journal.Intent("copy", source, destination));
        Assert.Equal("replacement"u8.ToArray(), File.ReadAllBytes(journal.Path));
        Assert.Contains("\"t\":\"begin\"", File.ReadAllText(moved), StringComparison.Ordinal);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void Interrupted_large_selection_remains_discoverable_after_holder_exits()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The journal fixture requires Linux ext4."); return; }
        using var fixture = new Fixture();
        string[] sources = Enumerable.Range(0, 65)
            .Select(i => Path.Join(fixture.Root, $"source-{i:D2}.bin")).ToArray();
        foreach (string source in sources) File.WriteAllBytes(source, "x"u8.ToArray());
        var request = new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = sources.Select(source => ItemRef.ForFileSystemPath(source, EntryKind.File)).ToArray(),
            Destination = Location.FileSystem(fixture.Root),
        };
        string journalPath;
        using (var held = LinuxHeldJournalDirectory.Open(fixture.Journals))
        {
            using var journal = JobJournal.Create(fixture.Journals,
                new Job(request, LocalizedText.Rendered("Bound large copy"), "device", sources, [fixture.Root]), null, null, held);
            journalPath = journal.Path;
            Assert.Empty(JournalRecovery.Scan(fixture.Journals));
            Assert.True(File.Exists(JobJournal.ManifestPathOf(journalPath)));
        }
        var interrupted = Assert.Single(JournalRecovery.Scan(fixture.Journals));
        Assert.Equal(journalPath, interrupted.JournalPath);
        Assert.Equal(65, interrupted.SourceCount);
        Assert.True(interrupted.SourcesKnown);
        Assert.Equal(sources, File.ReadAllLines(Assert.IsType<string>(interrupted.ManifestPath)));
    }

    private sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Path.Join("/tmp", "filecat-held-journal-" + Guid.NewGuid().ToString("N"));
        internal string Journals => Path.Join(Root, "journals");
        internal Fixture()
        {
            Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.CreateDirectory(Journals, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
