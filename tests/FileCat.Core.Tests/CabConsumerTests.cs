using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using FileCat.Archives;
using FileCat.Archives.Cab;
using FileCat.Archives.Writing;
using FileCat.Core.Analysis;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Compare;
using FileCat.Core.Content;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Operations;
using FileCat.Core.Resources;
using FileCat.Core.Search;
using FileCat.Core.Selection;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

public sealed class CabConsumerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static byte[] Fixture(string kind) => File.ReadAllBytes(CabFixtures.Committed($"FileCat.Cab.{kind}.cab"));

    [Fact]
    public void The_panel_lists_directories_implied_by_names_with_sizes_times_and_details()
    {
        using var holder = new CabProviderFixture(Fixture("Mszip"));
        var roots = holder.List(holder.Root).Entries;
        var deep = Assert.Single(roots, row => row.Name == "deep");
        Assert.True(deep.IsContainer);
        Assert.Equal(0, deep.Modified);
        Assert.Null(deep.Tag);
        var folder = holder.Root.WithPath("deep/d1/d2/d3");
        var leaf = Assert.Single(holder.List(folder).Entries);
        Assert.Equal("keep.txt", leaf.Name);
        Assert.True(leaf.Size > 0 && leaf.Modified > 0);
        Assert.Equal("MSZIP · CAB folder 2 of 2 · archive", Assert.IsType<ArchiveMemberTag>(leaf.Tag).DetailsText);
        var local = Assert.Single(holder.List(Location.FileSystem(holder.Folder)).Entries, row => row.Name == "x.cab");
        Assert.True(local.Has(EntryFlags.Container));
        using var attributes = new CabProviderFixture(Fixture("Names"));
        var nonAttr = Assert.Single(attributes.List(attributes.Root.WithPath("props")).Entries, row => row.Name == "P-none.txt");
        Assert.Matches(@"^MSZIP · CAB folder [0-9]+ of [0-9]+$", Assert.IsType<ArchiveMemberTag>(nonAttr.Tag).DetailsText);
    }

    [Fact]
    public void A_member_opens_as_content_and_reads_at_any_offset()
    {
        using var holder = new CabProviderFixture(Fixture("Lzx18"));
        byte[] expected = CabFixtureInputs.All()[0].Bytes;
        using var content = holder.Archives.OpenContent(new ItemRef(holder.Root, "text.txt", EntryKind.File));
        var bytes = new byte[64];
        foreach (int at in new[] { 0, expected.Length / 2, expected.Length - 1, 1, expected.Length })
        {
            int actual = content!.Read(at, bytes);
            int count = Math.Min(64, expected.Length - at);
            Assert.Equal(count, actual);
            Assert.True(expected.AsSpan(at, count).SequenceEqual(bytes.AsSpan(0, actual)));
        }
    }

    [Fact]
    public async Task Copying_members_out_gives_bytes_and_times_and_applies_no_attribute()
    {
        using var holder = new CabProviderFixture(Fixture("Names"));
        var props = holder.Root.WithPath("props");
        string dest = await Extract(holder, props);
        foreach (var row in holder.List(props).Entries)
        {
            string path = Path.Combine(dest, row.Name);
            Assert.Equal(holder.Read(props, row.Name), File.ReadAllBytes(path));
            Assert.Equal(row.ModifiedUtc, File.GetLastWriteTimeUtc(path));
            Assert.Equal((FileAttributes)0,
                File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly));
        }
    }

    [Fact]
    public void An_unqualified_cabinet_route_explains_why_changes_are_unavailable()
    {
        using var holder = new CabProviderFixture(Fixture("Mszip"));
        LocationCapabilities[] absent = [LocationCapabilities.Delete, LocationCapabilities.TransferTarget, LocationCapabilities.Rename,
            LocationCapabilities.CreateDirectory, LocationCapabilities.ExternalEdit];
        foreach (var flag in absent)
        {
            Assert.Equal(LocationCapabilities.None, holder.Archives.GetCapabilities(holder.Root) & flag);
            string text = holder.Archives.ExplainUnavailable(holder.Root, flag);
            if (flag == LocationCapabilities.CreateDirectory) Assert.Equal(CabTexts.NoEmptyFolder, text);
            else Assert.StartsWith("Writing this archive format is not available here yet:", text);
        }
    }

    [Fact]
    public void A_qualified_plain_cabinet_offers_member_changes_but_no_empty_folder()
    {
        using var holder = new CabProviderFixture(Fixture("Mszip"));
        holder.Archives.MutationAvailability = _ => ArchiveJobAvailability.Ready;
        holder.List(holder.Root);
        var capabilities = holder.Archives.GetCapabilities(holder.Root);
        Assert.True(capabilities.HasFlag(LocationCapabilities.TransferTarget));
        Assert.True(capabilities.HasFlag(LocationCapabilities.Delete));
        Assert.True(capabilities.HasFlag(LocationCapabilities.Rename));
        Assert.True(capabilities.HasFlag(LocationCapabilities.ExternalEdit));
        Assert.False(capabilities.HasFlag(LocationCapabilities.CreateDirectory));
        Assert.Equal(CabTexts.NoEmptyFolder,
            holder.Archives.ExplainUnavailable(holder.Root, LocationCapabilities.CreateDirectory).ToString());
    }

    [Fact]
    public void A_listed_header_refusal_withholds_mutations_and_uses_the_CAB_reason()
    {
        using var holder = new CabProviderFixture(CabFixtures.B0().Field("flags", 8).Build());
        holder.Archives.MutationAvailability = _ => ArchiveJobAvailability.Ready;
        holder.List(holder.Root);
        var capabilities = holder.Archives.GetCapabilities(holder.Root);
        foreach (var flag in new[] { LocationCapabilities.TransferTarget, LocationCapabilities.Delete,
            LocationCapabilities.Rename, LocationCapabilities.ExternalEdit, LocationCapabilities.CreateDirectory })
            Assert.False(capabilities.HasFlag(flag));
        string reason = CabUiText.Refusal("CAB-RO-03");
        Assert.Equal(reason, holder.Archives.ExplainUnavailable(holder.Root, LocationCapabilities.TransferTarget).ToString());
        Assert.Equal(reason, holder.Archives.ExplainUnavailable(holder.Root, LocationCapabilities.Delete).ToString());
        Assert.Equal(CabTexts.NoEmptyFolder,
            holder.Archives.ExplainUnavailable(holder.Root, LocationCapabilities.CreateDirectory).ToString());
    }

    [Fact]
    public void A_signed_cabinet_shows_the_change_warning_only_with_a_qualified_route()
    {
        using var holder = new CabProviderFixture(CabFixtures.Signed());
        Assert.False(holder.Archives.CarriesSignature(holder.Root)); // A hint requires a current listed reader.
        Assert.Contains(CabTexts.SignedNote, holder.List(holder.Root).Notes);
        Assert.True(holder.Archives.CarriesSignature(holder.Root));
        holder.Archives.MutationAvailability = _ => ArchiveJobAvailability.Ready;
        var notes = holder.List(holder.Root).Notes;
        Assert.Contains(CabTexts.SignedWritableNote, notes);
        Assert.DoesNotContain(CabTexts.SignedNote, notes);
    }

    [Fact]
    public void Find_inside_archives_finds_member_names_of_a_cabinet()
    {
        using var holder = new CabProviderFixture(Fixture("Mszip"));
        var members = new ProviderArchiveMembers(holder.Providers);
        Assert.True(members.IsArchive("x.CAB"));
        var files = members.List(holder.Path, _ => Assert.Fail("Unexpected warning."), Ct).Where(m => !m.IsContainer && m.Parent.Path == "bin");
        Assert.Equal(["code.bin", "random.bin"], files.Select(m => m.Name).Order());
        using var empty = new CabProviderFixture(new CabTestBuilder().Build());
        Assert.Empty(new ProviderArchiveMembers(empty.Providers).List(empty.Path, _ => Assert.Fail("Unexpected warning."), Ct));
        using var nested = new CabProviderFixture(new CabTestBuilder().AddFolder(0, Block.Stored([8]))
            .AddFile("inner.cab", 0, 0, 1).Build());
        Assert.Equal("inner.cab", Assert.Single(new ProviderArchiveMembers(nested.Providers).List(nested.Path, Ct)).Name);
    }

    [Fact]
    public void Narrowing_a_result_set_keeps_matching_members_of_a_cabinet()
    {
        using var holder = new CabProviderFixture(Fixture("Mszip"));
        var members = new ProviderArchiveMembers(holder.Providers);
        static string MemberPath(ItemRef item) => item.Parent.Path.Length == 0 ? item.Name : item.Parent.Path + "/" + item.Name;

        // The result set to narrow: every file of the folder, the nine files inside the cabinet among them.
        var all = new ResultSet("all", "all", "every file");
        new SearchSession(new SearchQuery { Roots = [holder.Folder], Names = Mask.Parse("*"), IncludeDirectories = false,
            Archives = members, ResultArchives = members }, all).Run(Ct);
        var found = all.Snapshot();
        Assert.Equal(["bin/code.bin", "bin/random.bin", "deep/d1/d2/d3/keep.txt", "empty.txt", "exact.bin", "odd.bin", "small.txt",
            "sparse.bin", "text.txt"], found.Where(result => result.Item.Parent.Container?.Path == holder.Path)
            .Select(result => MemberPath(result.Item)).Order(StringComparer.Ordinal));

        // Searching within those results keeps the members whose names match, with their original relative folders.
        var narrowed = new ResultSet("narrowed", "narrowed", "*.bin within every file");
        var session = new SearchSession(new SearchQuery { Roots = [], Names = Mask.Parse("*.bin"), IncludeDirectories = false,
            ResultArchives = members, WithinResults = found }, narrowed);
        session.Run(Ct);
        Assert.True(session.Finished);
        Assert.True(narrowed.IsComplete);
        Assert.Empty(narrowed.Issues);
        var kept = narrowed.Snapshot();
        Assert.Equal(["bin/code.bin", "bin/random.bin", "exact.bin", "odd.bin", "sparse.bin"],
            kept.Select(result => MemberPath(result.Item)).Order(StringComparer.Ordinal));
        Assert.All(kept, result =>
        {
            Assert.Equal(holder.Path, result.Item.Parent.Container?.Path);
            Assert.Equal(Assert.Single(found, original => original.Item.Equals(result.Item)).Relative, result.Relative);
        });

        // Only results are narrowed: a matching member that was not among them stays out.
        var some = new ResultSet("some", "some", "*.bin within two results");
        new SearchSession(new SearchQuery { Roots = [], Names = Mask.Parse("*.bin"), IncludeDirectories = false, ResultArchives = members,
            WithinResults = found.Where(result => result.Item.Name is "code.bin" or "text.txt").ToList() }, some).Run(Ct);
        Assert.Equal("bin/code.bin", MemberPath(Assert.Single(some.Snapshot()).Item));
        Assert.True(some.IsComplete);
    }

    [Fact]
    public void Find_reports_the_names_of_a_damaged_cabinet_without_an_issue()
    {
        foreach (byte[] bytes in new[] { CabFixtures.BadChecksum2(), CabFixtures.ZeroChecksums(),
                     CabFixtures.B0().Field("typeCompress[0]", 4).Build() })
        {
            using var holder = new CabProviderFixture(bytes);
            var names = new ProviderArchiveMembers(holder.Providers).List(holder.Path, _ => Assert.Fail("Unexpected warning."), Ct);
            Assert.Equal(["a.txt", "b.txt"], names.Select(m => m.Name).Order());
        }
    }

    [Fact]
    public void Find_reports_both_entries_of_a_duplicate_name()
    {
        using var holder = new CabProviderFixture(Fixture("Names"));
        var rows = new ProviderArchiveMembers(holder.Providers).List(holder.Path, Ct).Where(m => m.Name == "dup.txt").ToArray();
        Assert.Equal(new[] { 0, 1 }, rows.Select(row => row.Ordinal));
    }

    [Fact]
    public void Find_reports_the_listed_names_of_a_cut_file_table_with_its_warning()
    {
        using var holder = new CabProviderFixture(CabFixtures.TableCut());
        var issues = new List<string>();
        var rows = new ProviderArchiveMembers(holder.Providers).List(holder.Path, text => issues.Add(text.ToString()), Ct).Select(m => m.Name);
        Assert.Equal(["a.txt", "b.txt"], rows.Order());
        Assert.Equal(CabTexts.FileTableWarning(LocalizedText.Rendered("an entry lies outside the file")), Assert.Single(issues));
    }

    [Fact]
    public void Find_does_not_search_a_file_that_does_not_open_as_a_cabinet()
    {
        using var holder = new CabProviderFixture(new byte[64]);
        var members = new ProviderArchiveMembers(holder.Providers);
        Assert.Equal(CabTexts.NotCabinet(LocalizedText.Rendered("it does not start with the cabinet signature")),
            Assert.Throws<InvalidDataException>(() => members.List(holder.Path, Ct).ToArray()).Message);
    }

    [Fact]
    public void A_location_with_the_session_Cab_survives_JSON_and_reopens()
    {
        using var holder = new CabProviderFixture(Fixture("Mszip"), name: "opaque.bin");
        string json = JsonSerializer.Serialize(holder.Root.WithPath("bin"));
        Assert.Contains("\"v\":\"Cab\"", json);
        var reopened = JsonSerializer.Deserialize<Location>(json)!;
        Assert.Equal("Cab", reopened.Session);
        Assert.Equal(["code.bin", "random.bin"], holder.List(reopened).Entries.Select(e => e.Name).Order());
    }

    [Fact]
    public void Analysis_counts_cab_files_in_the_archive_family() =>
        Assert.Equal("archive", AnalysisClassification.Family("Downloads.CAB"));

    [Fact]
    public void Hidden_and_system_attributes_neither_hide_nor_flag_rows()
    {
        using var holder = new CabProviderFixture(Fixture("Names"));
        var entries = holder.List(holder.Root.WithPath("props")).Entries;
        Assert.Equal(5, entries.Count);
        foreach (var entry in entries)
        {
            Assert.False(entry.Has(EntryFlags.Hidden));
            Assert.Equal(0u, entry.Attributes);
        }
    }

    [Fact]
    public void Notes_do_not_reach_Find()
    {
        using var holder = new CabProviderFixture(ListingNotesTests.NotesCabinet());
        var entries = new ProviderArchiveMembers(holder.Providers).List(holder.Path, _ => Assert.Fail("Notes are not issues."), Ct);
        Assert.Contains(entries, entry => entry.Name == "é");
    }

    [Fact]
    public async Task Copying_a_directory_out_of_a_cabinet_with_notes_completes_without_an_issue()
    {
        using var holder = new CabProviderFixture(ListingNotesTests.NotesCabinet());
        string dest = await Extract(holder, holder.Root);
        Assert.Equal(new byte[] { 5 }, File.ReadAllBytes(Path.Combine(dest, "d", "é")));
    }

    [Fact]
    public async Task The_file_list_of_a_cabinet_exports_names_sizes_and_times()
    {
        using var holder = new CabProviderFixture(Fixture("Mszip"));
        string text = await FileListExport.GenerateAsync(holder.Providers, holder.Root, null,
            new FileListRule("Fixture", "{Size}\t{Modified}\t{RelativePath}", Recursive: true), Ct);
        Assert.Contains("bin/random.bin", text);
        Assert.Contains("200000\t", text);
        Assert.Contains(" UTC\t", text);
    }

    [Fact]
    public async Task Notes_do_not_reach_the_file_list_export()
    {
        using var holder = new CabProviderFixture(ListingNotesTests.NotesCabinet());
        string result = await FileListExport.GenerateAsync(holder.Providers, holder.Root, null,
            new FileListRule("With note", "{RelativePath}", Recursive: true), Ct);
        Assert.Contains("d/é", result);
        Assert.DoesNotContain(CabTexts.LegacyNames, result);
    }

    [Fact]
    public async Task A_cabinet_s_tree_compares_equal_to_its_extracted_copy()
    {
        using var holder = new CabProviderFixture(Fixture("Mszip"));
        await CompareExtracted(holder);
    }

    [Fact]
    public async Task Notes_do_not_reach_the_tree_comparison()
    {
        using var holder = new CabProviderFixture(ListingNotesTests.NotesCabinet());
        await CompareExtracted(holder);
    }

    [Fact]
    public void A_cabinet_inside_a_ZIP_and_inside_a_7z_opens_through_the_spool()
    {
        Assert.SkipUnless(!FileCat.Core.State.ProcessAuthority.IsElevatedOrRoot, "Private nested spooling requires ordinary authority.");
        byte[] cab = CabFixtures.B0().Build();
        using var holder = new CabProviderFixture(cab);
        string zipPath = holder.FileAt("outer.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        using (var target = zip.CreateEntry("inner.cab").Open())
            target.Write(cab);
        var root = ZipProvider.ForFile(zipPath);
        var child = holder.Zip.GetChildLocation(root, Assert.Single(holder.List(root).Entries))!;
        Assert.Equal(["a.txt", "b.txt"], holder.List(child).Entries.Select(e => e.Name).Order());
        Assert.Equal("bravo"u8.ToArray(), holder.Read(child, "b.txt"));
        Assert.Equal("Archives inside other archives are read-only. Copy (extract) members with F5 to work with them in a folder.",
            holder.Archives.ExplainUnavailable(child, LocationCapabilities.TransferTarget).ToString());
        Assert.Equal(CabTexts.NoEmptyFolder, holder.Archives.ExplainUnavailable(child, LocationCapabilities.CreateDirectory).ToString());
        string z7Path = holder.FileAt("outer.7z");
        var input = new ArchiveTransformInput(1, cab.Length, Convert.ToHexString(SHA256.HashData(cab)), new ArchiveTimestamp(1700000000, 0));
        using (var output = File.Create(z7Path))
            SevenZipRewriteEngine.Rebuild(null, null, ArchiveWriteProfile.ForSevenZip(), output, [],
                [new("inner.cab", ArchiveMemberType.File, 1)], [input], _ => new MemoryStream(cab, writable: false), Ct);
        var seven = ArchiveProvider.ForFile(z7Path);
        var nestedSeven = holder.Archives.GetChildLocation(seven, Assert.Single(holder.List(seven).Entries))!;
        Assert.Equal(["a.txt", "b.txt"], holder.List(nestedSeven).Entries.Select(e => e.Name).Order());
        Assert.Equal("bravo"u8.ToArray(), holder.Read(nestedSeven, "b.txt"));
        Assert.Equal(CabTexts.NoEmptyFolder, holder.Archives.ExplainUnavailable(nestedSeven, LocationCapabilities.CreateDirectory).ToString());
    }

    [Fact]
    public void A_ZIP_and_a_cabinet_inside_a_cabinet_open_through_the_spool()
    {
        Assert.SkipUnless(!FileCat.Core.State.ProcessAuthority.IsElevatedOrRoot, "Private nested spooling requires ordinary authority.");
        byte[] inner = CabFixtures.B0().Build();
        using var zipBytes = new MemoryStream();
        using (var zip = new ZipArchive(zipBytes, ZipArchiveMode.Create, leaveOpen: true))
        using (var leaf = zip.CreateEntry("message.txt").Open())
            leaf.Write("inside"u8);
        byte[] compressed = zipBytes.ToArray();
        byte[] outer = new CabTestBuilder()
            .AddFolder(0, inner.Chunk(32768).Select(Block.Stored).ToArray())
            .AddFolder(0, compressed.Chunk(32768).Select(Block.Stored).ToArray())
            .AddFile("nested.cab", 0, 0, (uint)inner.Length).AddFile("nested.zip", 1, 0, (uint)compressed.Length).Build();
        using var holder = new CabProviderFixture(outer);
        var rows = holder.List(holder.Root).Entries;
        var nestedCab = holder.Archives.GetChildLocation(holder.Root, Assert.Single(rows, row => row.Name == "nested.cab"))!;
        var nestedZip = holder.Archives.GetChildLocation(holder.Root, Assert.Single(rows, row => row.Name == "nested.zip"))!;
        Assert.Equal("bravo"u8.ToArray(), holder.Read(nestedCab, "b.txt"));
        Assert.Equal("inside"u8.ToArray(), holder.Read(nestedZip, "message.txt"));
    }

    [Fact]
    public void An_elevated_FileCat_refuses_a_nested_cabinet_with_the_existing_text()
    {
        using var holder = new CabProviderFixture(CabFixtures.B0().Build());
        using var scope = ProcessAuthorityScopes.ElevatedOrRoot(true);
        string zipPath = holder.FileAt("outer.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        using (var target = zip.CreateEntry("inner.cab").Open())
            target.Write(CabFixtures.B0().Build());
        var root = ZipProvider.ForFile(zipPath);
        var child = holder.Zip.GetChildLocation(root, Assert.Single(holder.List(root).Entries))!;
        Assert.Contains("because they require a user-local spool.", Assert.Throws<IOException>(() => holder.List(child)).Message);
    }

    [Fact]
    public async Task Extracting_from_a_marked_cabinet_marks_every_file()
    {
        using var holder = new CabProviderFixture(CabFixtures.B0().Build());
        var marks = new Marks();
        const string mark = "[ZoneTransfer]\nZoneId=3";
        marks.Values[holder.Path] = mark;
        string dest = await Extract(holder, holder.Root, marks);
        Assert.Equal(mark, marks.Values[Path.Combine(dest, "a.txt")]);
        Assert.Equal(mark, marks.Values[Path.Combine(dest, "b.txt")]);
    }

    [Fact]
    public void Members_are_staged_for_dragging_with_time_and_download_mark()
    {
        Assert.SkipUnless(!FileCat.Core.State.ProcessAuthority.IsElevatedOrRoot, "Private drag staging requires ordinary authority.");
        using var holder = new CabProviderFixture(Fixture("Mszip"));
        var row = Assert.Single(holder.List(holder.Root).Entries, entry => entry.Name == "text.txt");
        var item = holder.Archives.GetItemRef(holder.Root, row);
        var marks = new Marks();
        const string mark = "[ZoneTransfer]\nZoneId=3";
        marks.Values[holder.Path] = mark;
        var (paths, refusal) = DragStaging.Stage([item], holder.Providers, marks, holder.Folder, Ct);
        Assert.Null(refusal);
        Assert.NotNull(paths);
        try
        {
            string path = Assert.Single(paths);
            Assert.Equal(holder.Read(holder.Root, "text.txt"), File.ReadAllBytes(path));
            Assert.Equal(row.ModifiedUtc, File.GetLastWriteTimeUtc(path));
            Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
            Assert.Equal(mark, marks.Values[path]);
        }
        finally { DragStaging.Discard(paths, holder.Folder); }
    }

    [Fact]
    public async Task Cancel_or_close_interrupts_a_small_late_member_in_the_real_provider()
    {
        foreach (bool large in new[] { false, true })
        {
            byte[] bytes = CabReaderTests.LargeFolder(over: large);
            using var holder = new CabProviderFixture(bytes);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            using var content = Assert.IsType<ProgressiveContent>(ArchiveReadOperation.OpenContent(holder.Archives,
                new ItemRef(holder.Root, "last.bin", EntryKind.File), new ArchiveReadOperation(cancel.Token), null, out var provenance));
            content.ForwardOnly();
            Assert.NotNull(provenance);
            cancel.Cancel();
            Assert.Throws<OperationCanceledException>(() => content.Read(0, new byte[1]));
            Assert.Single(holder.Read(holder.Root, "last.bin"));

            var files = new CabMemoryFiles(bytes);
            var reader = CabReader.Open("fixture.cab", files, Ct);
            using var index = ArchiveIndex.Build(reader, bytes.Length, Ct);
            var tag = index.FindFile("", "last.bin", 0)!.Tag!;
            using var blocked = Assert.IsType<ProgressiveContent>(index.Extract(tag, holder.Folder));
            blocked.ForwardOnly();
            long first = CabTestSource.Header(bytes, Ct).Folders[0].CoffCabStart;
            using var entered = new ManualResetEventSlim();
            using var resume = new ManualResetEventSlim();
            files.BeforeRead = offset =>
            {
                if (offset != first) return;
                entered.Set();
                if (!resume.Wait(TimeSpan.FromSeconds(10), Ct)) throw new TimeoutException("The block was never released.");
            };
            var reading = Task.Run(() => Record.Exception(() => blocked.Read(0, new byte[1])), Ct);
            Task? closing = null;
            try
            {
                Assert.True(entered.Wait(TimeSpan.FromSeconds(10), Ct));
                closing = Task.Run(blocked.Dispose, Ct);
                Assert.True(SpinWait.SpinUntil(() => blocked.IsDisposed, TimeSpan.FromSeconds(10)));
            }
            finally { resume.Set(); }
            Assert.IsType<ObjectDisposedException>(await reading.WaitAsync(TimeSpan.FromSeconds(10), Ct));
            await closing!.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Equal(2, files.Reads.Count(read => read.Offset >= first));
        }
    }

    [Fact]
    public void A_read_operation_bounds_reverse_and_alternating_folder_access()
    {
        using var holder = new CabProviderFixture(CabReaderTests.LargeFolder(over: true));
        var operation = new ArchiveReadOperation(Ct);
        IOException? refusal = null;
        for (int i = 0; i < 14 && refusal is null; i++)
        {
            try
            {
                Assert.Single(holder.Read(holder.Root, "last.bin", operation: operation));
                Assert.Single(holder.Read(holder.Root, "first.bin", operation: operation));
            }
            catch (IOException error) { refusal = error; }
        }
        Assert.Equal(CabTexts.ReplayError, Assert.IsType<IOException>(refusal).Message);
        var fresh = new ArchiveReadOperation(Ct);
        Assert.Single(holder.Read(holder.Root, "first.bin", operation: fresh));
        Assert.Single(holder.Read(holder.Root, "last.bin", operation: fresh));

        var small = new ArchiveReadOperation(Ct, maxCabFolderKeys: 2);
        small.ChargeCabRecord("one", 0, 0, 10, 0, 20);
        small.ChargeCabRecord("one", 1, 0, 10, 0, 20);
        small.ChargeCabRecord("one", 1, 0, 10, 0, 20);
        Assert.Equal(CabTexts.ReplayError, Assert.Throws<IOException>(() =>
            small.ChargeCabRecord("two", 0, 0, 10, 0, 20)).Message);
    }

    [Fact]
    public void Without_a_file_identity_the_read_operation_still_bounds_reverse_access()
    {
        // FAT32 and exFAT give no file identity or change token, so a listing is reused only by the reads of one read
        // operation, and reads outside it open new readers. The replay account is then keyed by each cabinet's path,
        // length and last-write time (CABR-Q1), and the alternating reads are refused as where the volume gives
        // identities.
        using var holder = new CabProviderFixture(CabReaderTests.LargeFolder(over: true));
        holder.Archives.GetSourceIdentity = _ => null;
        holder.Archives.GetOpenedSourceIdentity = _ => null;
        var operation = new ArchiveReadOperation(Ct);
        IOException? refusal = null;
        for (int i = 0; i < 14 && refusal is null; i++)
        {
            try
            {
                Assert.Single(holder.Read(holder.Root, "last.bin", operation: operation));
                Assert.Single(holder.Read(holder.Root, "first.bin", operation: operation));
            }
            catch (IOException error) { refusal = error; }
        }
        Assert.Equal(CabTexts.ReplayError, Assert.IsType<IOException>(refusal).Message);
    }

    [Fact]
    public void A_cabinet_that_vanishes_before_its_replay_key_is_taken_releases_its_reader()
    {
        // RF-03: without a file identity the replay key stats each cabinet by path (CABR-Q1). A cabinet deleted after it
        // was opened, which Linux allows while it is open, makes that stat fail; the reader is released at once, not by
        // its finalizer, so no descriptor of the deleted file stays open.
        if (!OperatingSystem.IsLinux()) { Assert.Skip("Linux: an open file can be deleted and its descriptors listed."); return; }
        using var holder = new CabProviderFixture(CabFixtures.B1().Build());
        holder.Archives.GetSourceIdentity = _ => null;
        holder.Archives.GetOpenedSourceIdentity = _ => { File.Delete(holder.Path); return null; };
        CabProviderFixture.Sink? sink = null;
        Exception? failure = Record.Exception(() => sink = holder.List(holder.Root));
        Assert.True(failure is IOException || sink is { Issues.Count: > 0 }, "The vanished cabinet is reported.");
        Assert.False(File.Exists(holder.Path));
        int open = 0;
        foreach (string descriptor in Directory.EnumerateFileSystemEntries("/proc/self/fd"))
        {
            try
            {
                if (new FileInfo(descriptor).LinkTarget is { } target && target.StartsWith(holder.Path, StringComparison.Ordinal)) open++;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        Assert.Equal(0, open);
    }

    [Fact]
    public void Without_a_file_identity_one_operation_reads_many_files_in_reverse_from_one_listing()
    {
        // Corpus R's R-19 cache-reverse where the volume gives no file identity: the reads of one operation reuse the
        // listing and reader the first built, so its decode cache serves the reverse order within the replay slack. Each
        // read built a listing of its own before, decoding from the CAB folder's start, and the shared replay account
        // (CABR-Q1) refused the reads long before the thousandth.
        byte[] plain = CabFixtureInputs.Lines(100000);
        using var holder = new CabProviderFixture(CabFixtures.CacheReverse());
        holder.Archives.GetSourceIdentity = _ => null;
        holder.Archives.GetOpenedSourceIdentity = _ => null;
        var operation = new ArchiveReadOperation(Ct);
        for (int i = 0; i < 1000; i++)
            Assert.Equal(plain.AsSpan((999 - i) * 100, 100).ToArray(), holder.Read(holder.Root, $"f{i:D4}.bin", operation: operation));
        Assert.Equal(1, holder.Archives.ListingsBuilt);
        Assert.Equal(1, holder.Archives.RetainedIndexes);

        // A later operation builds its own listing, and so does a read outside any operation: without an identity a
        // listing is never reused across operations.
        Assert.Equal(plain.AsSpan(99900, 100).ToArray(), holder.Read(holder.Root, "f0000.bin", operation: new ArchiveReadOperation(Ct)));
        Assert.Equal(plain.AsSpan(0, 100).ToArray(), holder.ReadWithoutOperation(holder.Root, "f0999.bin"));
        Assert.Equal(3, holder.Archives.ListingsBuilt);

        // Without change tokens too, as on FAT32 and exFAT (the FAT sandbox measured none): the listing is built and
        // reused within the operation (GN-6).
        using (var fat = new CabProviderFixture(CabFixtures.CacheReverse()))
        {
            fat.Archives.GetSourceIdentity = _ => null;
            fat.Archives.GetOpenedSourceIdentity = _ => null;
            fat.Archives.GetChangeToken = _ => null;
            var onFat = new ArchiveReadOperation(Ct);
            for (int i = 0; i < 1000; i++)
                Assert.Equal(plain.AsSpan((999 - i) * 100, 100).ToArray(), fat.Read(fat.Root, $"f{i:D4}.bin", operation: onFat));
            Assert.Equal(1, fat.Archives.ListingsBuilt);
            Assert.Equal(plain.AsSpan(0, 100).ToArray(), fat.Read(fat.Root, "f0999.bin"));
            Assert.Equal(2, fat.Archives.ListingsBuilt);
        }

        // Within an operation, a source whose length changed gets a new listing.
        var later = new ArchiveReadOperation(Ct);
        holder.Read(holder.Root, "f0000.bin", operation: later);
        using (var stream = new FileStream(holder.Path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            stream.Write([0]);
        Assert.Equal(plain.AsSpan(0, 100).ToArray(), holder.Read(holder.Root, "f0999.bin", operation: later));
        Assert.Equal(5, holder.Archives.ListingsBuilt);
    }

    [Fact]
    public async Task Without_a_file_identity_a_copy_job_keeps_its_listing_between_its_folder_listings()
    {
        // V2-02 of the guard verification record: a copy job lists each folder between its reads, and each listing
        // released the job's listing, so that without file identities every folder's first read decoded the 8 MiB CAB
        // folder again and the replay slack ran out after about ten folders (CAB-E-REPLAY). A read in another operation
        // between the job's reads released it the same way.
        byte[] plain = CabFixtureInputs.Lines(8 << 20);
        var builder = new CabTestBuilder().AddFolder(0, plain.Chunk(32768).Select(CabTestBuilder.Block.Stored).ToArray());
        int part = plain.Length / 12;
        for (int folder = 0; folder < 12; folder++)
            builder.AddFile($@"d{folder:D2}\f.bin", 0, (uint)(folder * part), (uint)part);
        using var holder = new CabProviderFixture(builder.Build());
        holder.Archives.GetSourceIdentity = _ => null;
        holder.Archives.GetOpenedSourceIdentity = _ => null;
        string dest = await Extract(holder, holder.Root);
        for (int folder = 0; folder < 12; folder++)
            Assert.Equal(plain.AsSpan(folder * part, part).ToArray(), File.ReadAllBytes(Path.Combine(dest, $"d{folder:D2}", "f.bin")));

        // A lasting operation's reads (a job's) with a read of another operation and a folder listing between them: one
        // listing each.
        var operation = new ArchiveReadOperation(Ct) { Lasting = true };
        int built = holder.Archives.ListingsBuilt;
        for (int folder = 0; folder < 12; folder++)
        {
            var location = holder.Root.WithPath($"d{folder:D2}");
            Assert.Equal(plain.AsSpan(folder * part, part).ToArray(), holder.Read(location, "f.bin", operation: operation));
            holder.List(location);
            holder.Read(location, "f.bin", operation: new ArchiveReadOperation(Ct));
        }
        Assert.Equal(built + 1 + 12 + 12, holder.Archives.ListingsBuilt);
    }

    /// <summary>A cabinet of three folders, d0 to d2, each with one 4 KiB file f.bin, read without file identities and
    /// change tokens, as on FAT32 and exFAT.</summary>
    private static CabProviderFixture ThreeFolders()
    {
        var builder = new CabTestBuilder().AddFolder(0, Block.Stored(CabFixtureInputs.Lines(3 * 4096)));
        for (int folder = 0; folder < 3; folder++) builder.AddFile($@"d{folder}\f.bin", 0, (uint)(folder * 4096), 4096);
        var holder = new CabProviderFixture(builder.Build());
        holder.Archives.GetSourceIdentity = _ => null;
        holder.Archives.GetOpenedSourceIdentity = _ => null;
        holder.Archives.GetChangeToken = _ => null;
        return holder;
    }

    [Fact]
    public async Task Without_a_file_identity_the_copy_job_and_the_tree_comparison_keep_their_listing_while_they_read_and_end_it()
    {
        // F-6 of the follow-up to the focused verification: the copy job and the tree comparison read in lasting
        // operations that end when they finish. Each keeps its listing across the archive's listings made while it reads,
        // and the next listing after it finished releases it.
        using var holder = ThreeFolders();

        // The copy job lists the folders it copies and reads their files; once it ended, a one-read operation's listing
        // leaves only its own.
        string dest = await Extract(holder, holder.Root);
        holder.Read(holder.Root.WithPath("d0"), "f.bin", operation: new ArchiveReadOperation(Ct));
        Assert.Equal(1, holder.Archives.RetainedIndexes);

        // The comparison walks depth first: it lists the archive's root, then each folder before reading its file. Its
        // three reads share one listing although a folder listing comes between them.
        int built = holder.Archives.ListingsBuilt;
        var result = await TreeCompare.CompareAsync(holder.Providers, holder.Root, Location.FileSystem(dest),
            CompareCriteria.Size | CompareCriteria.Content, TimeSpan.FromSeconds(2), Ct);
        Assert.Equal(3, result.Entries.Count(entry => entry.Kind == TreeDiffKind.Same && entry.RelativePath.EndsWith("f.bin", StringComparison.Ordinal)));
        Assert.Equal(built + 4 + 1, holder.Archives.ListingsBuilt);
        holder.Read(holder.Root.WithPath("d1"), "f.bin", operation: new ArchiveReadOperation(Ct));
        Assert.Equal(1, holder.Archives.RetainedIndexes);
    }

    [Fact]
    public void Without_a_file_identity_drag_staging_keeps_its_listing_while_it_reads_and_ends_it()
    {
        // F-6 of the follow-up to the focused verification, for drag staging: a listing of the archive made between its
        // first and second read (from the identity check that each read makes before it looks for a listing) leaves the
        // staging's listing, and the next listing after staging releases it.
        Assert.SkipUnless(!FileCat.Core.State.ProcessAuthority.IsElevatedOrRoot, "Private drag staging requires ordinary authority.");
        using var holder = ThreeFolders();
        var items = new[] { "d0", "d1", "d2" }.Select(folder =>
        {
            var location = holder.Root.WithPath(folder);
            return holder.Archives.GetItemRef(location, holder.List(location).Entries.Single());
        }).ToArray();
        int built = holder.Archives.ListingsBuilt;
        bool listed = false;
        holder.Archives.GetSourceIdentity = _ =>
        {
            if (!listed && holder.Archives.ListingsBuilt > built)
            {
                listed = true;
                holder.List(holder.Root);
            }
            return null;
        };
        var (paths, refusal) = DragStaging.Stage(items, holder.Providers, holder.Files, holder.FileAt("drag"), Ct);
        holder.Archives.GetSourceIdentity = _ => null;
        Assert.Null(refusal);
        Assert.Equal(3, paths!.Count);
        Assert.True(listed);
        Assert.Equal(built + 1 + 1, holder.Archives.ListingsBuilt);
        holder.Read(holder.Root.WithPath("d2"), "f.bin", operation: new ArchiveReadOperation(Ct));
        Assert.Equal(1, holder.Archives.RetainedIndexes);
    }

    [Fact]
    public void Without_a_file_identity_only_a_lasting_operation_that_has_not_ended_keeps_its_listing()
    {
        // R-03 of the focused verification: the listings of one-read operations (each preview reads in an operation of its
        // own) were all kept, each with its decoded CAB folder and open handles, although no later read could use them.
        // Now the next listing of the archive releases them, and a lasting operation's listing once the operation ended.
        using var holder = new CabProviderFixture(CabFixtures.CacheReverse());
        holder.Archives.GetSourceIdentity = _ => null;
        holder.Archives.GetOpenedSourceIdentity = _ => null;
        holder.Archives.GetChangeToken = _ => null;
        for (int i = 0; i < 8; i++)
            holder.Read(holder.Root, $"f{i:D4}.bin", operation: new ArchiveReadOperation(Ct));
        Assert.Equal(1, holder.Archives.RetainedIndexes);

        var job = new ArchiveReadOperation(Ct) { Lasting = true };
        holder.Read(holder.Root, "f0000.bin", operation: job);
        holder.Read(holder.Root, "f0001.bin", operation: new ArchiveReadOperation(Ct));
        Assert.Equal(2, holder.Archives.RetainedIndexes);
        int built = holder.Archives.ListingsBuilt;
        holder.Read(holder.Root, "f0002.bin", operation: job);
        Assert.Equal(built, holder.Archives.ListingsBuilt);

        job.End();
        holder.Read(holder.Root, "f0003.bin", operation: new ArchiveReadOperation(Ct));
        Assert.Equal(1, holder.Archives.RetainedIndexes);
    }

    [Fact]
    public void Within_an_operation_a_cabinet_rewritten_in_place_with_its_length_and_time_gets_a_new_listing()
    {
        // V2-10 of the guard verification record: without file identities and change tokens, as on FAT32 and exFAT, one
        // operation's reads reuse its listing while the path keeps its length and last-write time, which a rewrite in place
        // can keep. VerifyHeld also compares the archive file's first and last bytes, so a rewrite that changes either end
        // gets a new listing, whose reads give the new cabinet's bytes; one that keeps both ends and the time is not seen.
        static byte[] Cabinet(byte fill) => new CabTestBuilder().AddFolder(0, Block.Stored(Enumerable.Repeat(fill, 20000).ToArray()))
            .AddFile("a.bin", 0, 0, 10000).AddFile("b.bin", 0, 10000, 10000).Build();
        static byte[] Filled(byte fill) => Enumerable.Repeat(fill, 10000).ToArray();
        byte[] first = Cabinet(1), second = Cabinet(2);
        Assert.Equal(first.Length, second.Length);
        using var holder = new CabProviderFixture(first);
        holder.Archives.GetSourceIdentity = _ => null;
        holder.Archives.GetOpenedSourceIdentity = _ => null;
        holder.Archives.GetChangeToken = _ => null;
        var operation = new ArchiveReadOperation(Ct);
        Assert.Equal(Filled(1), holder.Read(holder.Root, "a.bin", operation: operation));
        Assert.Equal(Filled(1), holder.Read(holder.Root, "b.bin", operation: operation));
        int built = holder.Archives.ListingsBuilt;
        DateTime written = File.GetLastWriteTimeUtc(holder.Path);
        using (var stream = new FileStream(holder.Path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            stream.Write(second);
        File.SetLastWriteTimeUtc(holder.Path, written);
        Assert.Equal(Filled(2), holder.Read(holder.Root, "a.bin", operation: operation));
        Assert.Equal(built + 1, holder.Archives.ListingsBuilt);

        // A file put at the path in place of the held one (the original renamed away), with the same length and time: the
        // operation's reads stay on the file its listing holds.
        built = holder.Archives.ListingsBuilt;
        written = File.GetLastWriteTimeUtc(holder.Path);
        File.Move(holder.Path, holder.Path + ".held");
        File.WriteAllBytes(holder.Path, first);
        File.SetLastWriteTimeUtc(holder.Path, written);
        Assert.Equal(Filled(2), holder.Read(holder.Root, "b.bin", operation: operation));
        Assert.Equal(built, holder.Archives.ListingsBuilt);
    }

    [Fact]
    public void A_volume_with_an_identity_and_no_change_token_is_compared_by_its_identity_before_its_rows_are_published()
    {
        // V2-09 of the guard verification record: a volume's change token and its file identity are compared with its path
        // independently. Where a file system gives identities but no change token (some redirectors), a cabinet whose path
        // names another file once its rows wait to be published (from a note's callback) is refused, as where it has a
        // token. The path's identity changes through the provider's seam: a real rename would also change the held file's
        // change time, which the CAB reader checks on its own.
        byte[] signed = new CabTestBuilder().AddFolder(0, Block.Stored([1, 2, 3])).AddFile("signed.txt", 0, 0, 3)
            .Sign(CabSignedFixture.Build).Build();
        using var holder = new CabProviderFixture(signed);
        bool replaced = false;
        holder.Archives.GetChangeToken = _ => null;
        holder.Archives.GetSourceIdentity = path => replaced ? "another file" : holder.Files.GetFileIdentity(path);
        var sink = new ReplacingSink(() => replaced = true);
        var error = Assert.Throws<IOException>(() =>
            holder.Providers.For(holder.Root).EnumerateAsync(holder.Root, sink, Ct).GetAwaiter().GetResult());
        Assert.True(sink.Replaced);
        Assert.Equal("An archive volume changed since its catalog was built.", error.Message);
        Assert.Empty(sink.Entries);
    }

    private sealed class ReplacingSink(Action replace) : IEnumerationSink
    {
        internal List<EntryData> Entries { get; } = [];
        internal bool Replaced { get; private set; }
        public void AddBatch(ReadOnlySpan<EntryData> entries)
        {
            foreach (var entry in entries) Entries.Add(entry);
        }
        public void ReportIssue(LocalizedText message) { }
        public void ReportNote(LocalizedText message)
        {
            if (Replaced) return;
            Replaced = true;
            replace();
        }
    }

    private static async Task CompareExtracted(CabProviderFixture holder)
    {
        string dest = await Extract(holder, holder.Root);
        var result = await TreeCompare.CompareAsync(holder.Providers, holder.Root, Location.FileSystem(dest),
            CompareCriteria.Size | CompareCriteria.Content, TimeSpan.Zero, Ct);
        Assert.True(result.Complete);
        Assert.All(result.Entries, entry => Assert.Equal(TreeDiffKind.Same, entry.Kind));
    }

    private static async Task<string> Extract(CabProviderFixture holder, Location location, IdentityAwareTestFiles? files = null)
    {
        var manager = new JobManager(files ?? holder.Files, holder.Providers, holder.FileAt("journal"));
        string dest = Directory.CreateDirectory(holder.FileAt("out")).FullName;
        var job = manager.Submit(new JobRequest
        {
            Kind = JobKind.Extract,
            Sources = holder.List(location).Entries.Select(row => holder.Archives.GetItemRef(location, row)).ToArray(),
            Destination = Location.FileSystem(dest),
        });
        while (!job.State.IsFinished()) await Task.Delay(10, Ct);
        Assert.Empty(job.Issues);
        Assert.Equal(JobState.Completed, job.State);
        return dest;
    }

    private sealed class Marks : IdentityAwareTestFiles
    {
        internal Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public override string? ReadOriginMark(string path) => Values.GetValueOrDefault(path);
        public override bool WriteOriginMark(string path, string mark) { Values[path] = mark; return true; }
        public override void Move(string source, string destination, bool replaceExisting, bool writeThrough = false)
        {
            base.Move(source, destination, replaceExisting, writeThrough);
            if (Values.Remove(source, out string? mark)) Values[destination] = mark;
        }
    }
}
