using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Archives;
using FileCat.Archives.Cab;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Localization;
using FileCat.Core.Search;
using FileCat.Tests;
using Block = FileCat.Tests.CabTestBuilder.Block;

namespace FileCat.Core.Tests;

public sealed partial class CabSetTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_first_reachable_cabinet_lists_every_file_of_the_set_once()
    {
        using var pins = CabFixtures.Pins();
        var sets = pins.RootElement.GetProperty("cabinets").EnumerateArray()
            .Where(row => row.GetProperty("name").GetString()!.StartsWith("FileCat.CabSet.", StringComparison.Ordinal))
            .GroupBy(row => row.GetProperty("recipe").GetString(), StringComparer.Ordinal);
        foreach (var set in sets)
        {
            var parts = set.OrderBy(row => row.GetProperty("name").GetString(), StringComparer.Ordinal).ToArray();
            var names = parts.Select(row => row.GetProperty("name").GetString()!).ToArray();
            var expected = new List<(string Name, string Sha)>();
            for (int i = 0; i < names.Length; i++)
            {
                var original = CabTestParser.Parse(File.ReadAllBytes(CabFixtures.Committed(names[i])));
                var files = parts[i].GetProperty("files").EnumerateArray().ToArray();
                for (int j = 0; j < original.Entries.Length; j++)
                {
                    if (original.Entries[j].FromPrevious) continue;
                    expected.Add((original.Entries[j].TextName.Replace('\\', '/'), files[j].GetProperty("sha256").GetString()!));
                }
            }
            var filesOnDisk = names.Select(CabFixtures.Committed).ToArray();
            using var reader = CabReader.Open(filesOnDisk[0], verifyOpened: null, Ct, allowCabSiblings: true);
            var warnings = new List<string>();
            var listing = reader.List(warning => warnings.Add(warning), Ct).ToArray();
            Assert.Empty(warnings);
            Assert.Equal(CabTexts.CompleteSet(names.Length), Assert.Single(reader.Notes));
            Assert.Equal(CabTexts.SetFormat(names.Length), reader.Format);
            Assert.Equal(filesOnDisk.Sum(path => new FileInfo(path).Length), reader.ArchiveLength);
            Assert.Equal(filesOnDisk, reader.Rediscover());
            Assert.Equal(expected.Select(row => row.Name), listing.Select(row => row.Path));
            Assert.All(listing, row => Assert.Equal(-1, row.CompressedSize));
            for (int i = 0; i < listing.Length; i++)
            {
                using var content = reader.Open(i, Ct);
                Assert.Equal(expected[i].Sha, Convert.ToHexStringLower(SHA256.HashData(content)));
            }
        }
    }

    [Fact]
    public void Any_other_cabinet_of_a_set_lists_nothing_and_names_the_first()
    {
        string first = "FileCat.CabSet.Mszip.1.cab";
        for (int i = 2; i <= 4; i++)
        {
            string path = CabFixtures.Committed($"FileCat.CabSet.Mszip.{i}.cab");
            using var reader = CabReader.Open(path, verifyOpened: null, Ct, allowCabSiblings: true);
            Assert.Empty(reader.List(_ => Assert.Fail("Unexpected warning."), Ct));
            Assert.Equal(CabTexts.LaterCabinet(first), Assert.Single(reader.Notes));
            Assert.Equal(new FileInfo(path).Length, reader.ArchiveLength);
            Assert.Contains(path, reader.Rediscover());
        }
    }

    [Fact]
    public void A_missing_later_cabinet_gives_warning_CAB_N_02_and_fails_only_the_files_that_need_it()
    {
        var parts = SplitSet();
        var files = new MemorySet(("part1.cab", parts[0]), ("part3.cab", parts[2]));
        using var reader = Open(files, "part1.cab");
        var warnings = new List<string>();
        Assert.Equal(["prefix", "joined"], reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
        Assert.Equal(CabTexts.IncompleteSet(LocalizedText.Rendered("“part2.cab” was not found"), 1), Assert.Single(warnings));
        Assert.Empty(reader.Notes);
        Assert.Equal(32768, Read(reader, 0).Length);
        Assert.Equal(CabTexts.SetError, Assert.Throws<InvalidDataException>(() => Read(reader, 1)).Message);
        Assert.Single(files.Opens);
        _ = reader.Rediscover();
        files.Add("part2.cab", parts[1]);
        Assert.Throws<IOException>(() => reader.Rediscover());
        using var reopened = Open(files, "part1.cab");
        Assert.Equal(CabMszipCodecTests.VectorBytes(), Read(reopened, 1));
    }

    [Fact]
    public void A_set_stops_at_its_entry_and_table_budgets()
    {
        const string reason = "the set has more entries than FileCat lists";
        // C-CAB-SET-FOLDERS: sixteen cabinets of 65,535 CAB folder entries fit 1,048,576; the 17th would pass it.
        Check(kept: 16, _ => EmptyFolders(), listed: 0);
        // The index limit: fifteen cabinets of 65,535 file entries fit 1,000,000; the 16th would pass it.
        Check(kept: 15, index => EmptyFiles(index, nameBytes: 8), listed: 15 * 65_535);
        // C-CAB-SET-TABLES: seven cabinets of 65,535 files with 255-byte names fit 128 MiB; the 8th would pass it.
        Check(kept: 7, index => EmptyFiles(index, nameBytes: 255), listed: 7 * 65_535);

        void Check(int kept, Func<int, CabTestBuilder> cabinet, int listed)
        {
            // The cabinet after the one that would pass the budget must never be opened.
            var parts = Enumerable.Range(0, kept + 2)
                .Select(index => new CabTestBuilder.SetPart($"c{index:D2}.cab", cabinet(index))).ToArray();
            var built = CabTestBuilder.BuildSet(7, parts);
            var files = new MemorySet(parts.Select((part, index) => (part.Name, built[index])).ToArray());
            using var reader = Open(files, parts[0].Name);
            var warnings = new List<string>();
            Assert.Equal(listed, reader.List(warning => warnings.Add(warning), Ct).Count());
            Assert.Equal(CabTexts.IncompleteSet(LocalizedText.Rendered(reason), kept), Assert.Single(warnings));
            Assert.Single(files.Opens, open => open.Name == parts[kept].Name);
            Assert.DoesNotContain(files.Opens, open => open.Name == parts[kept + 1].Name);
        }
    }

    [Fact]
    public void A_cabinet_past_the_entry_budget_is_opened_once_however_many_walks_name_it()
    {
        // Fifteen earlier cabinets lead back from the opened one, and each names the same over-budget cabinet
        // as its next part: every confirmation walk reaches it, but only the first may open it.
        var cabinets = new List<(string Name, byte[] Bytes)>();
        for (ushort index = 0; index < 15; index++)
            cabinets.Add(($"c{index:D2}.cab", EmptyFolders().Set(9, index, index == 0 ? null : $"c{index - 1:D2}.cab",
                $"Disk{index}", "x.cab", "DiskX").Build()));
        cabinets.Add(("s.cab", EmptyFolders().Set(9, 15, "c14.cab", "Disk15", null, "Disk16").Build()));
        cabinets.Add(("x.cab", EmptyFolders().Set(9, 1, "c00.cab", "Disk0", null, "Disk2").Build()));
        var files = new MemorySet(cabinets.ToArray());
        using var reader = Open(files, "s.cab");
        Assert.Empty(reader.List(_ => { }, Ct));
        Assert.Single(files.Opens, open => open.Name == "x.cab");
    }

    [Fact]
    public void A_first_reachable_cabinet_without_continuation_entries_reads_its_first_CAB_folder()
    {
        byte[] first = "first part"u8.ToArray(), second = "second part"u8.ToArray();
        var parts = CabTestBuilder.BuildSet(11,
            new("one.cab", new CabTestBuilder().AddFolder(0, Block.Stored(first)).AddFile("a.txt", 0, 0, (uint)first.Length)),
            new("two.cab", new CabTestBuilder().AddFolder(0, Block.Stored(second)).AddFile("b.txt", 0, 0, (uint)second.Length)));
        // The earlier cabinet is missing, and no entry of the second one continues a CAB folder from it.
        using var reader = Open(new MemorySet(("two.cab", parts[1])), "two.cab");
        var warnings = new List<string>();
        Assert.Equal(["b.txt"], reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
        Assert.Equal(CabTexts.IncompleteSet(LocalizedText.Rendered("“one.cab” was not found"), 1), Assert.Single(warnings));
        Assert.Equal("CAB (1 cabinet)", reader.Format);
        Assert.Equal(second, Read(reader, 0));

        // A continuation entry still makes its CAB folder start in the missing cabinet.
        var split = SplitSet();
        using var continued = Open(new MemorySet(("part3.cab", split[2])), "part3.cab");
        Assert.Equal(["joined"], continued.List(_ => { }, Ct).Select(member => member.Path));
        Assert.Equal(CabTexts.SetError, Assert.Throws<InvalidDataException>(() => Read(continued, 0)).Message);
    }

    private static CabTestBuilder EmptyFolders()
    {
        var builder = new CabTestBuilder();
        for (int i = 0; i < ushort.MaxValue; i++) builder.AddFolder(0);
        return builder;
    }

    private static CabTestBuilder EmptyFiles(int cabinet, int nameBytes)
    {
        var builder = new CabTestBuilder().AddFolder(0);
        for (int i = 0; i < CabFormat.MaxFiles; i++)
        {
            string unique = FormattableString.Invariant($"{cabinet:D2}{i:D5}");
            builder.AddFile(new string('n', nameBytes - unique.Length) + unique, 0, 0, 0);
        }
        return builder;
    }

    [Fact]
    public void A_cabinet_claiming_the_start_of_a_set_has_to_have_index_zero()
    {
        var parts = SplitSet();
        BinaryPrimitives.WriteUInt16LittleEndian(parts[0].AsSpan(34), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(parts[1].AsSpan(34), 2);
        var files = new MemorySet(("part1.cab", parts[0]), ("part2.cab", parts[1]));
        using var reader = Open(files, "part1.cab");
        var warnings = new List<string>();
        Assert.Equal(new[] { "prefix", "joined" }, reader.List(warning => warnings.Add(warning), Ct).Select(member => member.Path));
        Assert.Equal(CabTexts.IncompleteSet(LocalizedText.Rendered("“part1.cab” is not the cabinet the set expects"), 1), Assert.Single(warnings));
        Assert.Equal(("part1.cab", true), Assert.Single(files.Opens));
        Assert.Equal(32768, Read(reader, 0).Length);
        Assert.Equal(CabTexts.SetError, Assert.Throws<InvalidDataException>(() => Read(reader, 1)).Message);
    }

    [Fact]
    public void A_logical_block_can_have_fragments_in_three_cabinets()
    {
        var parts = SplitSet();
        var files = new MemorySet(("part1.cab", parts[0]), ("part2.cab", parts[1]), ("part3.cab", parts[2]));
        using var reader = Open(files, "part1.cab");
        Assert.Equal(2, reader.List(_ => Assert.Fail("Unexpected warning."), Ct).Count());
        Assert.Equal(CabMszipCodecTests.VectorBytes(), Read(reader, 1));
        Assert.Equal(32768, Read(reader, 0).Length);
        Assert.Equal(1, files.Listings);
        Assert.Equal([("part1.cab", true), ("part2.cab", false), ("part3.cab", false)], files.Opens);
    }

    [Fact]
    public void A_bad_checksum_in_one_fragment_names_the_logical_block()
    {
        var parts = SplitSet();
        int at = CabTestParser.Parse(parts[1]).Folders[0].Blocks[0].Start;
        parts[1][at + 8] ^= 1;
        var files = new MemorySet(("part1.cab", parts[0]), ("part2.cab", parts[1]), ("part3.cab", parts[2]));
        using var reader = Open(files, "part1.cab");
        Assert.Equal(32768, Read(reader, 0).Length);
        Assert.Equal(CabTexts.DataError(2, 1), Assert.Throws<InvalidDataException>(() => Read(reader, 1)).Message);
    }

    [Fact]
    public void Entries_that_continue_into_a_missing_part_are_unavailable_before_any_read()
    {
        // The last cabinet found (the second of three is missing): its continuation entry is set-unavailable from the
        // start, although the CAB folder's missing end is known only after the cabinet's CAB folders are mapped. Open
        // fails with CAB-E-SET before any data is read, the entry's end does not raise what the reader needs of the CAB
        // folder, and Test counts the file as not checked under CAB-T-07.
        var parts = SplitSet();
        var files = new MemorySet(("part1.cab", parts[0]), ("part3.cab", parts[2]));
        using (var reader = Open(files, "part1.cab"))
        {
            Assert.Equal(2, reader.List(_ => { }, Ct).Count());
            var layout = reader.Layout;
            Assert.False(layout.Members[0].SetUnavailable);
            Assert.True(layout.Members[1].SetUnavailable);
            Assert.Equal(32768, layout.Members[1].Folder!.Needed);
            Assert.Equal(CabTexts.SetError, Assert.Throws<InvalidDataException>(() => reader.Open(1, Ct)).Message);
        }
        var report = CabTester.Run(Path.Combine("fake", "part1.cab"), files, null, Ct);
        Assert.Equal((2, 1, 0, 0, 1), (report.Files, report.Checked, report.DecodedOnly, report.Damaged, report.NotChecked));
        Assert.DoesNotContain(report.Lines, line => line.Text.ToString().Contains("belongs to no file", StringComparison.Ordinal));

        // A physically complete set whose second cabinet continues another file: the boundary breaks only when the
        // second cabinet is read, after the first cabinet's entries. Its continuation entry is unavailable from the
        // start too; Test reports it as damaged, and the CAB folder's missing end is that file's failure, not data
        // that belongs to no file.
        var broken = SplitSet(secondEntry: "other");
        var whole = new MemorySet(("part1.cab", broken[0]), ("part2.cab", broken[1]), ("part3.cab", broken[2]));
        using (var reader = Open(whole, "part1.cab"))
        {
            Assert.Equal(2, reader.List(_ => Assert.Fail("The physical set is intact."), Ct).Count());
            Assert.True(reader.Layout.Members[1].SetUnavailable);
            Assert.Equal(32768, reader.Layout.Members[1].Folder!.Needed);
            Assert.Equal(CabTexts.SetError, Assert.Throws<InvalidDataException>(() => reader.Open(1, Ct)).Message);
        }
        report = CabTester.Run(Path.Combine("fake", "part1.cab"), whole, null, Ct);
        Assert.Equal((2, 1, 0, 1, 0), (report.Files, report.Checked, report.DecodedOnly, report.Damaged, report.NotChecked));
        Assert.False(report.ArchiveError);
        Assert.DoesNotContain(report.Lines, line => line.Text.ToString().Contains("belongs to no file", StringComparison.Ordinal));
    }

    [Fact]
    public void Files_that_end_in_a_found_cabinet_read_although_their_CAB_folder_s_end_is_missing()
    {
        // One stored CAB folder across three cabinets (RF-01): x.txt continues from the first cabinet and ends in the
        // second; y.txt starts in the second and ends in the third. Without the third cabinet, or with a third whose
        // boundary does not match, only y.txt needs the missing part (plan §3.2, FORMAT A.8 "Continuity").
        byte[] data = Enumerable.Range(0, 52).Select(value => (byte)(value * 7 + 1)).ToArray();
        foreach (bool missing in new[] { true, false })
        {
            var parts = SpanSet(data, thirdEntry: missing ? "y.txt" : "other");
            var files = missing
                ? new MemorySet(("part1.cab", parts[0]), ("part2.cab", parts[1]))
                : new MemorySet(("part1.cab", parts[0]), ("part2.cab", parts[1]), ("part3.cab", parts[2]));
            using (var reader = Open(files, "part1.cab"))
            {
                Assert.Equal(["a.txt", "x.txt", "b.txt", "y.txt"], reader.List(_ => { }, Ct).Select(member => member.Path));
                Assert.Equal([false, false, false, true], reader.Layout.Members.Select(member => member.SetUnavailable));
                Assert.Equal(data[10..30], Read(reader, 1));
                Assert.Equal(data[30..38], Read(reader, 2));
                Assert.Equal(CabTexts.SetError, Assert.Throws<InvalidDataException>(() => reader.Open(3, Ct)).Message);
            }
            var report = CabTester.Run(Path.Combine("fake", "part1.cab"), files, null, Ct);
            Assert.Equal(missing ? (4, 3, 0, 0, 1) : (4, 3, 0, 1, 0),
                (report.Files, report.Checked, report.DecodedOnly, report.Damaged, report.NotChecked));
        }

        // The intact set reads every file.
        var whole = SpanSet(data);
        using (var reader = Open(new MemorySet(("part1.cab", whole[0]), ("part2.cab", whole[1]), ("part3.cab", whole[2])), "part1.cab"))
        {
            Assert.DoesNotContain(reader.Layout.Members, member => member.SetUnavailable);
            Assert.Equal(data[38..50], Read(reader, 3));
        }

        // A file that passes through a middle cabinet (0xFFFF) and ends in the third reads although the fourth, which
        // the last file needs, is missing.
        var chain = CabTestBuilder.BuildSet(43,
            new("part1.cab", new CabTestBuilder().AddFolder(0, Block.Stored(data[0..16]))
                .AddFile("p.txt", 0, 0, 8).AddFile("x.txt", CabFormat.ToNext, 8, 32)),
            new("part2.cab", new CabTestBuilder().AddFolder(0, Block.Stored(data[16..28]))
                .AddFile("x.txt", CabFormat.Continued, 8, 32)),
            new("part3.cab", new CabTestBuilder().AddFolder(0, Block.Stored(data[28..46]))
                .AddFile("x.txt", CabFormat.FromPrevious, 8, 32).AddFile("z.txt", CabFormat.ToNext, 40, 12)),
            new("part4.cab", new CabTestBuilder().AddFolder(0, Block.Stored(data[46..52]))
                .AddFile("z.txt", CabFormat.FromPrevious, 40, 12)));
        using (var reader = Open(new MemorySet(("part1.cab", chain[0]), ("part2.cab", chain[1]), ("part3.cab", chain[2])), "part1.cab"))
        {
            Assert.Equal(["p.txt", "x.txt", "z.txt"], reader.List(_ => { }, Ct).Select(member => member.Path));
            Assert.Equal([false, false, true], reader.Layout.Members.Select(member => member.SetUnavailable));
            Assert.Equal(data[8..40], Read(reader, 1));
            Assert.Equal(CabTexts.SetError, Assert.Throws<InvalidDataException>(() => reader.Open(2, Ct)).Message);
        }
    }

    [Fact]
    public void Entries_that_cross_one_boundary_pair_in_order_with_the_next_cabinet_s()
    {
        // CABS V-03: a.txt and x.txt both cross the end of part1 in one split block. part2 ends a.txt (0xFFFD) and passes
        // x.txt on (0xFFFF) to part3. The k-th entry that leaves a cabinet is the k-th that enters the next (FORMAT A.8
        // rule 5): without part3 only x.txt needs the missing part, and a.txt reads.
        byte[] data = Enumerable.Range(0, 50).Select(value => (byte)(value * 11 + 3)).ToArray();
        Block[] first = Block.Split(Block.Stored(data[12..32]), 5);
        Block[] last = Block.Split(Block.Stored(data[40..50]), 4);
        var parts = CabTestBuilder.BuildSet(45,
            new("part1.cab", new CabTestBuilder().AddFolder(0, Block.Stored(data[0..12]), first[0])
                .AddFile("a.txt", CabFormat.ToNext, 0, 20).AddFile("x.txt", CabFormat.ToNext, 20, 30)),
            new("part2.cab", new CabTestBuilder().AddFolder(0, first[1], Block.Stored(data[32..40]), last[0])
                .AddFile("a.txt", CabFormat.FromPrevious, 0, 20).AddFile("x.txt", CabFormat.Continued, 20, 30)),
            new("part3.cab", new CabTestBuilder().AddFolder(0, last[1])
                .AddFile("x.txt", CabFormat.FromPrevious, 20, 30)));
        foreach (bool missing in new[] { true, false })
        {
            var files = missing
                ? new MemorySet(("part1.cab", parts[0]), ("part2.cab", parts[1]))
                : new MemorySet(("part1.cab", parts[0]), ("part2.cab", parts[1]), ("part3.cab", parts[2]));
            using (var reader = Open(files, "part1.cab"))
            {
                Assert.Equal(["a.txt", "x.txt"], reader.List(_ => { }, Ct).Select(member => member.Path));
                Assert.Equal([false, missing], reader.Layout.Members.Select(member => member.SetUnavailable));
                Assert.Equal(data[0..20], Read(reader, 0));
                if (missing) Assert.Equal(CabTexts.SetError, Assert.Throws<InvalidDataException>(() => reader.Open(1, Ct)).Message);
                else Assert.Equal(data[20..50], Read(reader, 1));
            }
            var report = CabTester.Run(Path.Combine("fake", "part1.cab"), files, null, Ct);
            Assert.Equal(missing ? (2, 1, 0, 0, 1) : (2, 2, 0, 0, 0),
                (report.Files, report.Checked, report.DecodedOnly, report.Damaged, report.NotChecked));
        }
    }

    [Fact]
    public void Inconsistent_continuation_entries_break_only_the_folder_at_the_boundary()
    {
        var parts = SplitSet(secondEntry: "other");
        var files = new MemorySet(("part1.cab", parts[0]), ("part2.cab", parts[1]), ("part3.cab", parts[2]));
        using var reader = Open(files, "part1.cab");
        Assert.Equal(2, reader.List(_ => Assert.Fail("The physical set is intact."), Ct).Count());
        Assert.Equal(32768, Read(reader, 0).Length);
        Assert.Equal(CabTexts.SetError, Assert.Throws<InvalidDataException>(() => Read(reader, 1)).Message);
    }

    [Fact]
    public void An_exact_name_wins_and_ambiguous_folded_names_are_refused()
    {
        var parts = SplitSet();
        foreach (bool exact in new[] { false, true })
        {
            var files = new MemorySet(("part1.cab", parts[0]), ("PART2.CAB", parts[1]),
                (exact ? "part2.cab" : "Part2.Cab", parts[1]), ("part3.cab", parts[2]));
            using var reader = Open(files, "part1.cab");
            var warnings = new List<string>();
            Assert.Equal(2, reader.List(warning => warnings.Add(warning), Ct).Count());
            if (exact)
            {
                Assert.Empty(warnings);
                Assert.Contains(("part2.cab", false), files.Opens);
                Assert.DoesNotContain(("PART2.CAB", false), files.Opens);
            }
            else
            {
                Assert.Contains("more than one file matches “part2.cab”", Assert.Single(warnings));
                Assert.Single(files.Opens);
            }
        }
    }

    [Fact]
    public void A_link_or_changed_sibling_is_refused_and_a_stable_refusal_does_not_redo_the_listing()
    {
        var parts = SplitSet();
        var files = new MemorySet(("part1.cab", parts[0]), ("part2.cab", parts[1]));
        files.Add("part2.cab", parts[1], regular: false);
        using var reader = Open(files, "part1.cab");
        var warnings = new List<string>();
        Assert.Equal(2, reader.List(warning => warnings.Add(warning), Ct).Count());
        Assert.Contains("could not be opened as a regular file", Assert.Single(warnings));
        Assert.Single(reader.Rediscover());
        Assert.Single(files.Opens);
        files.Add("part2.cab", parts[1]);
        Assert.Throws<IOException>(() => reader.Rediscover());
    }

    [Fact]
    public void The_directory_name_and_character_budgets_refuse_all_implicit_lookups()
    {
        var parts = SplitSet();
        foreach (var names in new[] { Enumerable.Repeat("any", 65537).ToArray(), Enumerable.Range(0, 4096)
                     .Select(i => i.ToString("D4") + new string('x', 2045)).ToArray() })
        {
            var files = new MemorySet(("part1.cab", parts[0]), ("part2.cab", parts[1])) { Names = names };
            using var reader = Open(files, "part1.cab");
            var warnings = new List<string>();
            Assert.Equal(2, reader.List(warning => warnings.Add(warning), Ct).Count());
            Assert.Contains(CabSetResolver.DirectoryUnavailable, Assert.Single(warnings));
            Assert.Single(files.Opens);
        }
    }

    [Fact]
    public void An_unqualified_path_reads_the_selected_cabinet_without_opening_its_siblings()
    {
        string path = CabFixtures.Committed("FileCat.CabSet.Mszip.1.cab");
        using var reader = CabReader.Open(path, verifyOpened: null, Ct);
        var warnings = new List<string>();
        Assert.NotEmpty(reader.List(warning => warnings.Add(warning), Ct).ToArray());
        Assert.Contains(CabSetResolver.DirectoryUnavailable, Assert.Single(warnings));
        Assert.Equal(path, Assert.Single(reader.VolumePaths));
    }

    [Fact]
    public void Find_over_a_directory_with_a_whole_set_reports_each_file_once()
    {
        string path = CabFixtures.Committed("FileCat.CabSet.Mszip.1.cab");
        using var holder = new CabProviderFixture(File.ReadAllBytes(path), Path.GetFileName(path));
        for (int i = 2; i <= 4; i++)
        {
            string leaf = $"FileCat.CabSet.Mszip.{i}.cab";
            File.Copy(CabFixtures.Committed(leaf), holder.FileAt(leaf));
        }
        var find = new ProviderArchiveMembers(holder.Providers);
        var results = Directory.EnumerateFiles(holder.Folder, "*.cab")
            .SelectMany(file => find.List(file, _ => Assert.Fail("Unexpected warning."), Ct)).ToArray();
        Assert.Equal(Enumerable.Range(0, 10).Select(i => $"f{i:D2}.txt"), results.Select(row => row.Name).Order());
        Assert.All(results, row => Assert.Equal(holder.Path, row.Parent.Container!.Path));
    }

    [Fact]
    public void Rediscovery_of_a_live_set_refuses_a_changed_parent()
    {
        using var temp = new TemporaryLinkFixture();
        string original = temp.Dir("original");
        string replacement = temp.Dir("replacement");
        string active = temp.FolderLink(Path.Combine(temp.Root, "selected"), original);
        var parts = SplitSet();
        for (int i = 0; i < parts.Length; i++)
        {
            File.WriteAllBytes(Path.Combine(original, $"part{i + 1}.cab"), parts[i]);
            File.WriteAllBytes(Path.Combine(replacement, $"part{i + 1}.cab"), parts[i]);
        }
        using var reader = CabReader.Open(Path.Combine(active, "part1.cab"), verifyOpened: null, Ct, allowCabSiblings: true);
        Assert.Equal(3, reader.Rediscover().Count);
        Directory.Delete(active);
        temp.FolderLink(active, replacement);
        Assert.Throws<IOException>(() => reader.Rediscover());
        Assert.Equal(CabMszipCodecTests.VectorBytes(), Read(reader, 1));
    }

    private static CabReader Open(MemorySet files, string name) => CabReader.Open(Path.Combine("fake", name), files, Ct);

    private static byte[] Read(CabReader reader, int index)
    {
        using var source = reader.Open(index, Ct);
        using var result = new MemoryStream();
        source.CopyTo(result);
        return result.ToArray();
    }

    /// <summary>One stored CAB folder over three cabinets with whole blocks in each: a.txt and the start of x.txt in the
    /// first; the end of x.txt, b.txt and the start of y.txt in the second; the end of y.txt in the third, whose
    /// continuation entry is named <paramref name="thirdEntry"/>.</summary>
    private static byte[][] SpanSet(byte[] data, string thirdEntry = "y.txt") => CabTestBuilder.BuildSet(44,
        new("part1.cab", new CabTestBuilder().AddFolder(0, Block.Stored(data[0..25]))
            .AddFile("a.txt", 0, 0, 10).AddFile("x.txt", CabFormat.ToNext, 10, 20)),
        new("part2.cab", new CabTestBuilder().AddFolder(0, Block.Stored(data[25..44]))
            .AddFile("x.txt", CabFormat.FromPrevious, 10, 20).AddFile("b.txt", 0, 30, 8).AddFile("y.txt", CabFormat.ToNext, 38, 12)),
        new("part3.cab", new CabTestBuilder().AddFolder(0, Block.Stored(data[44..50]))
            .AddFile(thirdEntry, CabFormat.FromPrevious, 38, 12)));

    internal static byte[][] SplitSet(string secondEntry = "joined")
    {
        Block[] fragments = Block.Split(Block.Raw(CabMszipCodecTests.VectorPayload(), 45), 3, 5);
        return CabTestBuilder.BuildSet(42,
            new("part1.cab", new CabTestBuilder().AddFolder(1, Block.Mszip(new byte[32768]), fragments[0])
                .AddFile("prefix", 0, 0, 32768).AddFile("joined", CabFormat.ToNext, 32768, 45)),
            new("part2.cab", new CabTestBuilder().AddFolder(1, fragments[1])
                .AddFile(secondEntry, CabFormat.Continued, 32768, 45)),
            new("part3.cab", new CabTestBuilder().AddFolder(1, fragments[2])
                .AddFile("joined", CabFormat.FromPrevious, 32768, 45)));
    }

    /// <summary>
    /// One case-sensitive directory in memory (the <c>CabMemoryFiles</c> of TESTS.md §4.3 for sets): it records every
    /// request, can fail an open or the directory listing, and lets a test act just before an open.
    /// </summary>
    internal sealed class MemorySet : ICabFileAccess
    {
        private readonly Dictionary<string, (byte[] Bytes, bool Regular, string Version)> contents = new(StringComparer.Ordinal);
        private int version;
        internal int Listings { get; private set; }
        internal string[]? Names { get; init; }
        internal List<(string Name, bool Follow)> Opens { get; } = [];
        /// <summary>The paths given to <see cref="OpenRead"/>, as given.</summary>
        internal List<(string Path, bool Follow)> Requests { get; } = [];
        /// <summary>The directories given to <see cref="ListNames"/>.</summary>
        internal List<string> Directories { get; } = [];
        /// <summary>The leaves given to <see cref="ObserveLeaf"/>.</summary>
        internal List<string> Observed { get; } = [];
        /// <summary>Every stream handed out; a closed one can no longer be read.</summary>
        internal List<Stream> Streams { get; } = [];
        /// <summary>Leaves whose open throws, although the directory lists them as regular files.</summary>
        internal Dictionary<string, Exception> Failures { get; } = new(StringComparer.Ordinal);
        /// <summary>What <see cref="ListNames"/> throws, if anything.</summary>
        internal Exception? ListFailure { get; set; }
        /// <summary>Called with the leaf and the link flag before each open.</summary>
        internal Action<string, bool>? BeforeOpen { get; set; }
        /// <summary>Called with the directory before its names are given.</summary>
        internal Action<string>? BeforeList { get; set; }
        internal MemorySet(params (string Name, byte[] Bytes)[] parts)
        {
            foreach (var (name, bytes) in parts) Add(name, bytes);
        }
        internal void Add(string name, byte[] bytes, bool regular = true) => contents[name] = (bytes, regular, (++version).ToString());
        public Stream OpenRead(string path, bool followFinalLink)
        {
            string name = Path.GetFileName(path);
            Opens.Add((name, followFinalLink));
            Requests.Add((path, followFinalLink));
            BeforeOpen?.Invoke(name, followFinalLink);
            if (Failures.TryGetValue(name, out var failure)) throw failure;
            if (!contents.TryGetValue(name, out var leaf) || !leaf.Regular) throw new IOException("No regular cabinet.");
            var stream = new MemoryStream(leaf.Bytes, writable: false);
            Streams.Add(stream);
            return stream;
        }
        public IReadOnlyList<string> ListNames(string directory)
        {
            Listings++;
            Directories.Add(directory);
            BeforeList?.Invoke(directory);
            if (ListFailure is not null) throw ListFailure;
            return Names ?? contents.Keys.ToArray();
        }
        public CabLeafState ObserveLeaf(string leaf)
        {
            Observed.Add(leaf);
            return contents.TryGetValue(leaf, out var value)
                ? new(leaf, value.Regular, leaf, value.Bytes.Length, value.Version)
                : new(null, false, null, 0, null);
        }
    }
}
