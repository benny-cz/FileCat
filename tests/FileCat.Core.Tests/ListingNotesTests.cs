using System.Formats.Tar;
using System.Text.Json;
using FileCat.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

public sealed class ListingNotesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void A_reader_s_notes_are_kept_apart_from_warnings_and_leave_the_listing_complete()
    {
        foreach (bool warning in new[] { false, true })
        {
            using var index = ArchiveIndex.Build(new Reader(warning), 32, Ct);
            Assert.Equal(["context", "advice"], index.Notes.Shown());
            Assert.Equal(warning ? ["damage"] : Array.Empty<string>(), index.Warnings.Shown());
            Assert.Equal(!warning, index.CompleteListing);
        }
    }

    [Fact]
    public void Notes_are_read_after_the_listing_was_enumerated()
    {
        var reader = new Reader(false);
        Assert.Empty(reader.Notes);
        using var index = ArchiveIndex.Build(reader, 32, Ct);
        Assert.Equal(["context", "advice"], index.Notes.Shown());
    }

    [Fact]
    public void A_reader_without_notes_lists_exactly_as_before()
    {
        using var directory = new TempDir();
        string tar = directory.File("links.tar");
        using (var output = File.Create(tar))
        using (var writer = new TarWriter(output))
        {
            writer.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "a.txt") { DataStream = new MemoryStream([42]) });
            writer.WriteEntry(new UstarTarEntry(TarEntryType.SymbolicLink, "link.txt") { LinkName = "a.txt" });
        }
        foreach (string path in new[] { CabFixtures.Committed("Rar5.rar"), CabFixtures.Committed("7Zip.LZMA2.7z"), tar })
        {
            using var index = ArchiveIndex.Build(ArchiveFormats.Open(path, ArchiveFormats.ByName(path)!.Value, Path.GetFileName(path)),
                new FileInfo(path).Length, Ct);
            Assert.Empty(index.Notes);
            foreach (var tag in index.Children.Values.SelectMany(nodes => nodes).Select(node => node.Tag).OfType<ArchiveMemberTag>())
                Assert.Equal(tag.LinkTarget is null ? "" : "→ " + tag.LinkTarget, tag.DetailsText);
        }
    }

    [Fact]
    public void EnumerateAsync_reports_notes_for_the_root_only_and_after_the_warnings()
    {
        using var fixture = new CabProviderFixture(NotesCabinet(cut: true));
        var root = fixture.List(fixture.Root);
        Assert.Equal([(false, CabTexts.FileTableWarning(LocalizedText.Rendered("an entry lies outside the file"))), (true, CabTexts.LegacyNames)], root.Reports);
        Assert.Empty(fixture.List(fixture.Root.WithPath("d")).Notes);
    }

    [Fact]
    public async Task A_sink_without_ReportNote_receives_nothing_for_a_note()
    {
        using var fixture = new CabProviderFixture(NotesCabinet());
        var sink = new PlainSink();
        await fixture.Archives.EnumerateAsync(fixture.Root, sink, Ct);
        Assert.Empty(sink.Messages);
    }

    [Fact]
    public async Task The_panel_s_listing_keeps_notes_and_clears_them_like_issues()
    {
        using var fixture = new CabProviderFixture(NotesCabinet());
        using var ui = new TestDispatcher();
        using var io = new DeviceIoScheduler();
        var listing = await ui.InvokeAsync(() => new ListingModel(fixture.Providers, io, ui));
        try
        {
            await ui.InvokeAsync(() => listing.Load(fixture.Root));
            await ui.WaitUntilAsync(() => listing.State == ListingState.Complete);
            Assert.Equal([CabTexts.LegacyNames], await ui.InvokeAsync(() => listing.Notes.ToArray()));
            Assert.Empty(await ui.InvokeAsync(() => listing.Issues.ToArray()));
            await ui.InvokeAsync(() => listing.Load(fixture.Root.WithPath("d")));
            await ui.WaitUntilAsync(() => listing.State == ListingState.Complete);
            Assert.Empty(await ui.InvokeAsync(() => listing.Notes.ToArray()));
        }
        finally { await ui.InvokeAsync(listing.Dispose); }
    }

    [Fact]
    public void Member_details_show_in_the_Details_text_and_a_link_target_comes_first()
    {
        var leaf = new ArchiveMemberTag("a", 0, 0, -1, false, 0, null, MemberKind.File, null) { MemberDetails = LocalizedText.Rendered("CAB details") };
        Assert.Equal("CAB details", leaf.DetailsText);
        Assert.Equal("→ a", (leaf with { LinkTarget = "a" }).DetailsText);
        Assert.Equal("→ a", (leaf with { LinkTarget = "a", MemberDetails = null }).DetailsText);
    }

    [Fact]
    public void MemberDetails_is_left_out_of_JSON_when_null()
    {
        var tag = new ArchiveMemberTag("a", 0, 0, -1, false, 0, null, MemberKind.File, null);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(tag));
        Assert.False(json.RootElement.TryGetProperty("MemberDetails", out _));
    }

    internal static byte[] NotesCabinet(bool cut = false)
    {
        var cabinet = new CabTestBuilder().AddFolder(0, Block.Stored([5])).AddFile(
            new CabTestBuilder.Entry([(byte)'d', (byte)'\\', 0xe9], 0, 0, 1, 0));
        return (cut ? cabinet.Field("cFiles", 2) : cabinet).Build();
    }

    private sealed class PlainSink : IEnumerationSink
    {
        internal List<string> Messages { get; } = [];
        public void AddBatch(ReadOnlySpan<EntryData> entries) { }
        public void ReportIssue(LocalizedText message) => Messages.Add(message);
    }

    private sealed class Reader(bool warning) : IMemberReader, IListingNotes
    {
        public LocalizedText Format => LocalizedText.Rendered("Test");
        public bool SharesCursor => false;
        public IReadOnlyList<LocalizedText> Notes { get; set; } = [];
        public Stream Open(int index, CancellationToken ct) => new MemoryStream([42]);
        public IEnumerable<MemberInfo> List(Action<LocalizedText> warn, CancellationToken ct)
        {
            yield return new(0, "a", MemberKind.File, 1, 1, null, false);
            if (warning) warn(LocalizedText.Rendered("damage"));
            Notes = [LocalizedText.Rendered("context"), LocalizedText.Rendered("advice")];
        }
        public void Dispose() { }
    }
}
