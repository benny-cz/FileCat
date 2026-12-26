using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>
/// TESTS.md §5.3: the planner rules of plan §4.6 and the planner steps of plan §5.5.2, one method per row under the
/// row's name. Sources are the fixtures of §3 and the planner sources P:… of <see cref="CabFixtures"/>, each assessed in
/// the test process (<see cref="Source"/>), or <see cref="CabPlanFixtures.Forged"/> where a cabinet is too large to
/// build. Inputs are declared with a length and a hash; no data is read while planning.
/// </summary>
public sealed partial class ArchiveCabTransformPlanTests
{
    private static readonly ArchiveWriteProfile Stored = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored);

    private static ArchiveAssessment Committed(string name) => Source(File.ReadAllBytes(CabFixtures.Committed(name)));

    /// <summary>A declared input: a length and a hash, modified 2020-01-01 00:00:00 UTC on a clock at UTC.</summary>
    private static ArchiveTransformInput Declared(int id, long length) =>
        new(id, length, length == 0 ? Hash([]) : Hash(BitConverter.GetBytes(length)), new ArchiveTimestamp(1577836800, 0),
            localOffsetMinutes: 0);

    private static ArchiveTransformAddition Add(string name, int inputId) => new(name, ArchiveMemberType.File, inputId);

    private static ArchiveCabTransformPlan Plan(ArchiveAssessment? source, ArchiveTransformInput[] inputs,
        ArchiveTransformEdit[] edits, ArchiveTransformAddition[] additions, ArchiveWriteProfile? profile = null) =>
        ArchiveCabTransformPlan.Create(profile ?? Preserve, source, inputs, edits, additions, Ct);

    /// <summary>Each output CAB folder: R (raw) or E (encoded) and its source CAB folder, or N for one without a source.</summary>
    private static string Shape(ArchiveCabTransformPlan plan) => string.Join(" ", plan.Folders.Select(folder =>
        folder.SourceFolder < 0 ? (folder.Raw ? "?" : "N") : (folder.Raw ? "R" : "E") + folder.SourceFolder));

    private static string[] Names(ArchiveCabTransformPlan plan, int folder) =>
        plan.Folders[folder].Files.Select(file => plan.Expected.Members[file.OutputMember].Name).ToArray();

    private static uint[] Offsets(ArchiveCabTransformPlan plan, int folder) =>
        plan.Folders[folder].Files.Select(file => plan.Entries[file.OutputMember].UoffFolderStart).ToArray();

    private static int IndexOf(ArchiveCabTransformPlan plan, string name)
    {
        int index = plan.Expected.Members.Select(member => member.Name).ToList().IndexOf(name);
        Assert.True(index >= 0, "The plan holds no member " + name + ".");
        return index;
    }

    private static CabOutputEntry Entry(ArchiveCabTransformPlan plan, string name) => plan.Entries[IndexOf(plan, name)];

    /// <summary>The CAB folder records of a manifest's features (plan §5.6): typeCompress, cCFData, size, files.</summary>
    private static (ushort TypeCompress, ushort Blocks, uint Size, ushort Files)[] FeatureFolders(ArchiveWriteManifest manifest)
    {
        byte[] features = manifest.Features.ToArray();
        int count = BinaryPrimitives.ReadUInt16LittleEndian(features.AsSpan(44));
        Assert.Equal(46 + 10 * count, features.Length);
        var folders = new (ushort, ushort, uint, ushort)[count];
        for (int i = 0; i < count; i++)
        {
            var row = features.AsSpan(46 + 10 * i, 10);
            folders[i] = (BinaryPrimitives.ReadUInt16LittleEndian(row), BinaryPrimitives.ReadUInt16LittleEndian(row[2..]),
                BinaryPrimitives.ReadUInt32LittleEndian(row[4..]), BinaryPrimitives.ReadUInt16LittleEndian(row[8..]));
        }
        return folders;
    }

    private static string[] Records(ArchiveWriteManifest manifest) => FeatureFolders(manifest)
        .Select(folder => FormattableString.Invariant($"{folder.TypeCompress:X4} {folder.Blocks} {folder.Size} {folder.Files}"))
        .ToArray();

    [Fact]
    public void Unchanged_CAB_folders_are_raw_touched_ones_encoded_with_their_typeCompress_and_emptied_ones_dropped()
    {
        var source = Source(CabFixtures.B1().Build());
        var plan = Plan(source, [], [Delete(source, "m/two.txt"), Delete(source, "l/one.bin"), Delete(source, "l/two.bin")], []);

        Assert.Equal(2, plan.Folders.Count);
        var touched = plan.Folders[0];
        Assert.False(touched.Raw);
        Assert.Equal((ushort)0x0001, touched.TypeCompress);
        Assert.Equal(0, touched.SourceFolder);
        Assert.Equal(70000, touched.UncompressedBytes);
        Assert.Equal(["m/one.txt", "m/three.txt"], Names(plan, 0));
        var unchanged = plan.Folders[1];
        Assert.True(unchanged.Raw);
        Assert.Equal((ushort)0x0000, unchanged.TypeCompress);
        Assert.Equal(2, unchanged.SourceFolder);
        Assert.Equal(["s/one.txt", "s/two.txt"], Names(plan, 1));
        Assert.Equal([(ushort)0x0001, (ushort)0x0000], plan.FolderEntries.Select(entry => entry.TypeCompress));
        Assert.Equal([0], plan.EncodedFolders);
        Assert.Equal([(1, source.FolderWitnesses![2].Sha256)], plan.RequiredWitnesses);
    }

    [Fact]
    public void A_replacement_takes_the_replaced_file_s_position()
    {
        var source = Source(CabFixtures.B1().Build());
        var plan = Plan(source, [Declared(1, 1000)], [Replace(source, "m/two.txt", 1)], []);

        Assert.Equal("E0 R1 R2", Shape(plan));
        Assert.Equal(["m/one.txt", "m/two.txt", "m/three.txt"], Names(plan, 0));
        Assert.Equal([0u, 50000u, 51000u], Offsets(plan, 0));
        Assert.Equal(71000, plan.Folders[0].UncompressedBytes);
        // The replaced entry takes its bytes from the input; the two others from their source members 0 and 2.
        Assert.Equal([(0, 0), (-1, 1), (2, 0)], plan.Folders[0].Files.Select(file => (file.SourceMember, file.InputId)));
    }

    [Fact]
    public void An_unchanged_CAB_folder_without_data_stays_raw_with_its_files()
    {
        var source = Committed("FileCat.Cab.EmptyFolder.cab");
        var plan = Plan(source, [], [Rename(source, "text.txt", "renamed.txt")], []);

        Assert.Equal("R0 R1 R2", Shape(plan));
        Assert.Equal(["only-empty/e1.txt", "only-empty/e2.txt"], Names(plan, 1));
        Assert.Equal([0u, 0u], Offsets(plan, 1));
        Assert.Equal(0, plan.Folders[1].UncompressedBytes);
        Assert.Equal(0, plan.FolderEntries[1].PlannedBlocks);
        Assert.Equal(source.FolderWitnesses!.Select((witness, index) => (index, witness.Sha256)), plan.RequiredWitnesses);
        Assert.Empty(plan.EncodedFolders);
    }

    [Fact]
    public void New_files_sorted_by_encoded_name_bytes_form_one_CAB_folder_after_the_others()
    {
        var source = Source(CabFixtures.B1().Build());
        (string Name, long Length)[] added = [("zeta.txt", 10), ("Alpha.txt", 20), ("é.txt", 30), ("a/b.txt", 40), ("a.txt", 50), ("m.txt", 0)];
        var plan = Plan(source, added.Select((file, i) => Declared(i + 1, file.Length)).ToArray(), [],
            added.Select((file, i) => Add(file.Name, i + 1)).ToArray());

        Assert.Equal("R0 R1 R2 N", Shape(plan));
        // Encoded names 41 6C…, 61 2E…, 61 5C 62…, 6D…, 7A…, C3 A9… in ordinal byte order.
        Assert.Equal(["Alpha.txt", "a.txt", "a/b.txt", "m.txt", "zeta.txt", "é.txt"], Names(plan, 3));
        Assert.Equal("615C622E747874", Convert.ToHexString(Entry(plan, "a/b.txt").NameBytes.Span));
        // The empty m.txt stands at the running offset, after Alpha.txt, a.txt and a/b.txt.
        Assert.Equal([0u, 20u, 70u, 110u, 110u, 120u], Offsets(plan, 3));
        Assert.Equal(150, plan.Folders[3].UncompressedBytes);
        Assert.Equal([3], plan.EncodedFolders);
        Assert.Single(plan.Folders, folder => folder.SourceFolder < 0);

        // No plan holds a second new CAB folder: new files that pass 0x7FFF8000 bytes together are refused (§5.5).
        // {size} is all data the result would hold: B1's 180,020 bytes and the inputs' 2,147,450,881, 2.0 GB.
        Refuses("CAB-OP-04", ArchiveWriteReason.InvalidRequest, Text("CAB-OP-04", ("size", "2.0 GB")), () =>
            Plan(source, [Declared(1, 0x40000000), Declared(2, 0x3FFF8001)], [], [Add("n1.bin", 1), Add("n2.bin", 2)]));
    }

    [Fact]
    public void The_new_CAB_folder_takes_the_method_of_the_last_source_CAB_folder_with_blocks_that_FileCat_writes()
    {
        void Check(ArchiveAssessment source, ushort expected, params ArchiveTransformEdit[] edits)
        {
            var plan = Plan(source, [Declared(1, 1)], edits, [Add("added.bin", 1)]);
            var created = plan.Folders[^1];
            Assert.Equal(-1, created.SourceFolder);
            Assert.Equal(expected, created.TypeCompress);
            Assert.Equal(expected, plan.FolderEntries[^1].TypeCompress);
            Assert.Equal(expected, plan.Facts.NewFolderType);
        }
        var b1 = Source(CabFixtures.B1().Build());
        Check(b1, 0x0000);
        Check(b1, 0x0000, Delete(b1, "s/one.txt"), Delete(b1, "s/two.txt"));
        var empties = Source(CabFixtures.Empties().Build());
        Check(empties, 0x0001);
        Check(empties, 0x0001, Delete(empties, "e/data.txt"));
        Check(Committed("FileCat.Cab.Lzx16.cab"), 0x1003);
        Check(Committed("FileCat.Cab.EmptyFolder.cab"), 0x0001);
        Check(Source(CabFixtures.LastEmpty().Build()), 0x1203);
        Check(Committed("FileCat.Cab.OnlyEmpty.cab"), 0x1503);
        Check(Source(new CabTestBuilder().Build()), 0x1503);
    }

    [Fact]
    public void Pack_takes_typeCompress_from_the_profile()
    {
        var cases = new List<(ArchiveWriteProfile Profile, ushort TypeCompress)> { (Stored, 0x0000) };
        for (int level = 1; level <= 3; level++) cases.Add((ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, 0, level), 0x0001));
        ushort[] lzx = [0x0F03, 0x1003, 0x1103, 0x1203, 0x1303, 0x1403, 0x1503];
        for (int window = 15; window <= 21; window++)
            foreach (int level in new[] { 2, 3 })
                cases.Add((ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, window, level), lzx[window - 15]));

        foreach (var (profile, typeCompress) in cases)
        {
            var plan = Plan(null, [Declared(1, 3), Declared(2, 2), Declared(3, 1)], [],
                [Add("zeta.txt", 1), Add("Alpha.txt", 2), Add("a/b.txt", 3)], profile);
            var folder = Assert.Single(plan.Folders);
            Assert.Equal(typeCompress, folder.TypeCompress);
            Assert.Equal(typeCompress, Assert.Single(plan.FolderEntries).TypeCompress);
            Assert.Equal(typeCompress, plan.Facts.NewFolderType);
            Assert.False(folder.Raw);
            Assert.Equal(-1, folder.SourceFolder);
            Assert.Equal(["Alpha.txt", "a/b.txt", "zeta.txt"], Names(plan, 0));
            Assert.Equal([0u, 2u, 3u], Offsets(plan, 0));
        }
    }

    [Fact]
    public void Output_CAB_folders_are_numbered_from_0_in_rule_order()
    {
        var source = Source(CabFixtures.B1().Build());
        var plan = Plan(source, [Declared(1, 1000)],
            [Delete(source, "m/two.txt"), Delete(source, "l/one.bin"), Delete(source, "l/two.bin")], [Add("n.bin", 1)]);

        // Rule 5: the surviving source CAB folders 0 and 2 in source order, then the new one, numbered from 0.
        Assert.Equal("E0 R2 N", Shape(plan));
        Assert.Equal(3, plan.FolderEntries.Count);
        Assert.Equal(["m/one.txt", "m/three.txt", "s/one.txt", "s/two.txt", "n.bin"],
            plan.Expected.Members.Select(member => member.Name));
        Assert.Equal([0, 0, 1, 1, 2], plan.Entries.Select(entry => (int)entry.IFolder));
        for (int folder = 0; folder < plan.Folders.Count; folder++)
            Assert.All(plan.Folders[folder].Files, file => Assert.Equal(folder, plan.Entries[file.OutputMember].IFolder));
        Assert.Equal(["0001 3 70000 2", "0000 2 40005 2", "0000 1 1000 1"], Records(plan.Expected));
        Assert.Equal([0, 2], plan.EncodedFolders);
        Assert.Equal([(1, source.FolderWitnesses![2].Sha256)], plan.RequiredWitnesses);
    }

    [Fact]
    public void Entries_follow_their_CAB_folders_with_running_offsets_and_unchanged_files_keep_every_field()
    {
        static void RunningOffsets(ArchiveCabTransformPlan plan)
        {
            Assert.Equal(plan.Entries.Select(entry => entry.IFolder).Order(), plan.Entries.Select(entry => entry.IFolder));
            foreach (var group in plan.Entries.GroupBy(entry => entry.IFolder))
            {
                long offset = 0;
                foreach (var entry in group)
                {
                    Assert.Equal(offset, entry.UoffFolderStart);
                    offset += entry.CbFile;
                }
                Assert.Equal(plan.Folders[group.Key].UncompressedBytes, offset);
            }
        }
        static void KeepsEveryField(ArchiveAssessment source, ArchiveCabTransformPlan plan, params string[] names)
        {
            foreach (string name in names)
            {
                var before = Assert.Single(source.Manifest.Members, member => member.Name == name);
                int index = IndexOf(plan, name);
                var after = plan.Expected.Members[index];
                Assert.Equal(before.Metadata.ToArray(), after.Metadata.ToArray());
                Assert.Equal((before.Length, before.Sha256), (after.Length, after.Sha256));
                var old = ArchiveCabMetadata.Decode(before.Metadata, before.Name);
                var entry = plan.Entries[index];
                Assert.Equal(old.NameBytes, entry.NameBytes.ToArray());
                Assert.Equal((old.Attribs, old.Date, old.Time), (entry.Attribs, entry.Date, entry.Time));
            }
        }

        // M:Names1252: two unflagged names with high bytes in one MSZIP CAB folder.
        var names = Committed("FileCat.Cab.Names1252.cab");
        var added = Plan(names, [Declared(1, 7)], [], [Add("new.txt", 1)]);
        RunningOffsets(added);
        Assert.Equal([0, 0, 1], added.Entries.Select(entry => (int)entry.IFolder));
        Assert.Equal([0u, 45u, 0u], added.Entries.Select(entry => entry.UoffFolderStart));
        KeepsEveryField(names, added, "café.txt", "žena.txt");
        Assert.Equal(["636166E92E747874", "9E656E612E747874"],
            added.Entries.Take(2).Select(entry => Convert.ToHexString(entry.NameBytes.Span)));
        var renamed = Plan(names, [], [Rename(names, "žena.txt", "zena.txt")], []);
        RunningOffsets(renamed);
        KeepsEveryField(names, renamed, "café.txt");

        // P:attributes: a replacement of another length moves the offsets after it; the other four entries keep every
        // field, the invalid date 0 and time 0xFFFF of old-none.txt included.
        var attributes = Source(CabFixtures.PlanAttributes().Build());
        var replaced = Plan(attributes, [Declared(1, 12)], [Replace(attributes, "old-exec.txt", 1)], []);
        RunningOffsets(replaced);
        Assert.Equal([0u, 5u, 10u, 22u, 27u], replaced.Entries.Select(entry => entry.UoffFolderStart));
        KeepsEveryField(attributes, replaced, "old-ro.txt", "old-all.txt", "old-c6.txt", "old-none.txt");
        Assert.Equal(((ushort)0, (ushort)0xFFFF), (Entry(replaced, "old-none.txt").Date, Entry(replaced, "old-none.txt").Time));
        var b1 = Source(CabFixtures.B1().Build());
        var mixed = Plan(b1, [Declared(1, 1000), Declared(2, 7)], [Replace(b1, "m/two.txt", 1), Delete(b1, "l/two.bin")],
            [Add("n.bin", 2)]);
        RunningOffsets(mixed);
        KeepsEveryField(b1, mixed, "m/one.txt", "m/three.txt", "l/one.bin", "s/one.txt", "s/two.txt");
    }

    [Fact]
    public void A_renamed_file_gets_the_name_of_TryRename_and_keeps_everything_else()
    {
        var source = Source(CabFixtures.PlanNames().Build());
        Assert.Equal(["café/a.txt", "café/ž.txt", "thé/a.txt", "é.txt", "a.txt", "dir/a.txt", "plain.txt", "té.txt"],
            source.Manifest.Members.Select(member => member.Name));

        // The rows "to ž.txt" and "to é.txt" name a file that P:names already holds (café/ž.txt, é.txt). A rename onto a
        // name another file keeps is refused by the namespace rule (Namespace_rules_are_the_existing_ones), so these two
        // requests also move that file to an ASCII name, which TryRename stores unflagged and does not count.
        foreach (var (from, to) in new[] { ("café/a.txt", "café/ž.txt"), ("a.txt", "é.txt") })
            Assert.Equal(ArchiveWriteReason.InvalidRequest, Assert.Throws<ArchiveWriteException>(() =>
                Plan(source, [], [Rename(source, from, to)], [])).Reason);

        var rows = new (string Row, (string From, string To, string Hex, bool Utf8)[] Renames, int Reencoded)[]
        {
            ("file to b.txt", [("café/a.txt", "café/b.txt", "636166E95C622E747874", false)], 0),
            ("file to ž.txt", [("café/a.txt", "café/ž.txt", "636166C3A95CC5BE2E747874", true),
                ("café/ž.txt", "café/z.txt", "636166E95C7A2E747874", false)], 1),
            ("flagged file to b.txt", [("thé/a.txt", "thé/b.txt", "7468C3A95C622E747874", true)], 0),
            ("to e.txt", [("é.txt", "e.txt", "652E747874", false)], 0),
            ("to é.txt", [("a.txt", "é.txt", "C3A92E747874", true), ("é.txt", "e2.txt", "65322E747874", false)], 0),
            ("dir/a.txt to b.txt", [("dir/a.txt", "dir/b.txt", "6469722F622E747874", false)], 0),
            ("directory café to bar", [("café/a.txt", "bar/a.txt", "6261725C612E747874", false),
                ("café/ž.txt", "bar/ž.txt", "6261725C9E2E747874", false)], 0),
            ("raw path x/té.txt", [("té.txt", "x/té.txt", "785C74C3A92E747874", true)], 1),
            ("raw path x/plain.txt", [("plain.txt", "x/plain.txt", "785C706C61696E2E747874", false)], 0),
        };
        foreach (var row in rows)
        {
            var plan = Plan(source, [], row.Renames.Select(rename => Rename(source, rename.From, rename.To)).ToArray(), []);
            Assert.True(row.Reencoded == plan.Facts.ReencodedNames, row.Row + ": ReencodedNames " + plan.Facts.ReencodedNames);
            Assert.Equal("R0", Shape(plan));
            Assert.Equal([(0, source.FolderWitnesses![0].Sha256)], plan.RequiredWitnesses);
            Assert.Empty(plan.EncodedFolders);
            for (int i = 0; i < source.Manifest.Members.Count; i++)
            {
                var old = source.Manifest.Members[i];
                var member = plan.Expected.Members[i];
                var entry = plan.Entries[i];
                Assert.Equal((old.Length, old.Sha256), (member.Length, member.Sha256));
                Assert.Equal((uint)(5 * i), entry.UoffFolderStart);
                string oldName = old.Name;
                var renames = row.Renames.Where(rename => rename.From == oldName).ToArray();
                if (renames.Length == 0)
                {
                    Assert.Equal(old.Name, member.Name);
                    Assert.Equal(old.Metadata.ToArray(), member.Metadata.ToArray());
                    continue;
                }
                var expected = Assert.Single(renames);
                var oldMetadata = ArchiveCabMetadata.Decode(old.Metadata, old.Name);
                Assert.Equal(expected.To, member.Name);
                Assert.True(expected.Hex == Convert.ToHexString(entry.NameBytes.Span),
                    row.Row + ": " + expected.To + " is stored as " + Convert.ToHexString(entry.NameBytes.Span));
                Assert.Equal(expected.Utf8, (entry.Attribs & CabFormat.Utf8Name) != 0);
                Assert.Equal(oldMetadata.Attribs & ~CabFormat.Utf8Name, entry.Attribs & ~CabFormat.Utf8Name);
                Assert.Equal((oldMetadata.Date, oldMetadata.Time), (entry.Date, entry.Time));
            }
        }
    }

    [Fact]
    public void Zero_length_files_without_a_CAB_folder_are_attached_to_the_last_output_CAB_folder()
    {
        var empties = Source(CabFixtures.Empties().Build());
        var b1 = Source(CabFixtures.B1().Build());
        var onlyEmpty = Committed("FileCat.Cab.OnlyEmpty.cab");
        IEnumerable<(int, string)> Witnesses(ArchiveAssessment source, int count) =>
            source.FolderWitnesses!.Take(count).Select((witness, index) => (index, witness.Sha256));

        // B:empties, delete e/data.txt.
        var dropped = Plan(empties, [], [Delete(empties, "e/data.txt")], []);
        Assert.Equal("R0 R1 R2", Shape(dropped));
        Assert.Equal(["s/one.txt", "s/two.txt", "e/zero1.txt", "e/zero2.txt"], Names(dropped, 2));
        Assert.Equal([0u, 5u, 40005u, 40005u], Offsets(dropped, 2));
        Assert.Equal(Witnesses(empties, 3), dropped.RequiredWitnesses);

        // B:empties, delete e/data.txt, s/one.txt and s/two.txt.
        var withoutStored = Plan(empties, [],
            [Delete(empties, "e/data.txt"), Delete(empties, "s/one.txt"), Delete(empties, "s/two.txt")], []);
        Assert.Equal("R0 R1", Shape(withoutStored));
        Assert.Equal(["l/one.bin", "l/two.bin", "e/zero1.txt", "e/zero2.txt"], Names(withoutStored, 1));
        Assert.Equal([0u, 70000u, 70005u, 70005u], Offsets(withoutStored, 1));
        Assert.Equal(Witnesses(empties, 2), withoutStored.RequiredWitnesses);

        // B:empties, replace e/data.txt by empty content: the files left over follow in source order.
        var replacedEmpty = Plan(empties, [Declared(1, 0)], [Replace(empties, "e/data.txt", 1)], []);
        Assert.Equal("R0 R1 R2", Shape(replacedEmpty));
        Assert.Equal(["s/one.txt", "s/two.txt", "e/data.txt", "e/zero1.txt", "e/zero2.txt"], Names(replacedEmpty, 2));
        Assert.Equal([0u, 5u, 40005u, 40005u, 40005u], Offsets(replacedEmpty, 2));

        // B1, add the empty files n/z.txt and n/a.txt.
        var justEmpty = Plan(b1, [Declared(1, 0), Declared(2, 0)], [], [Add("n/z.txt", 1), Add("n/a.txt", 2)]);
        Assert.Equal("R0 R1 R2", Shape(justEmpty));
        Assert.Equal(Witnesses(b1, 3), justEmpty.RequiredWitnesses);
        Assert.Equal(["s/one.txt", "s/two.txt", "n/a.txt", "n/z.txt"], Names(justEmpty, 2));
        Assert.Equal([0u, 5u, 40005u, 40005u], Offsets(justEmpty, 2));
        Assert.Equal(-1, justEmpty.Facts.NewFolderBytes);

        // B:empties, delete e/data.txt and add the empty q.txt: the left-over files first, then the new one.
        var addedEmpty = Plan(empties, [Declared(1, 0)], [Delete(empties, "e/data.txt")], [Add("q.txt", 1)]);
        Assert.Equal("R0 R1 R2", Shape(addedEmpty));
        Assert.Equal(["s/one.txt", "s/two.txt", "e/zero1.txt", "e/zero2.txt", "q.txt"], Names(addedEmpty, 2));
        Assert.Equal([0u, 5u, 40005u, 40005u, 40005u], Offsets(addedEmpty, 2));

        // B:empties, delete e/data.txt and add n.bin of 10 bytes: the new CAB folder is the last one.
        var addedData = Plan(empties, [Declared(1, 10)], [Delete(empties, "e/data.txt")], [Add("n.bin", 1)]);
        Assert.Equal("R0 R1 R2 N", Shape(addedData));
        Assert.Equal((ushort)0x0001, addedData.Folders[3].TypeCompress);
        Assert.Equal(["n.bin", "e/zero1.txt", "e/zero2.txt"], Names(addedData, 3));
        Assert.Equal([0u, 10u, 10u], Offsets(addedData, 3));

        // M:OnlyEmpty, add the empty z.txt.
        var kept = Plan(onlyEmpty, [Declared(1, 0)], [], [Add("z.txt", 1)]);
        Assert.Equal("R0", Shape(kept));
        Assert.Equal(0, kept.Folders[0].UncompressedBytes);
        Assert.Equal(0, kept.FolderEntries[0].PlannedBlocks);
        Assert.Equal(["empty.txt", "z.txt"], Names(kept, 0));
        Assert.Equal([0u, 0u], Offsets(kept, 0));
    }

    [Fact]
    public void With_no_CAB_folder_left_one_CAB_folder_without_data_is_created()
    {
        static void OneFolderWithoutData(ArchiveCabTransformPlan plan, params string[] names)
        {
            var folder = Assert.Single(plan.Folders);
            Assert.False(folder.Raw);
            Assert.Equal(-1, folder.SourceFolder);
            Assert.Equal((ushort)0, folder.TypeCompress);
            Assert.Equal(0, folder.UncompressedBytes);
            var entry = Assert.Single(plan.FolderEntries);
            Assert.Equal((ushort)0, entry.TypeCompress);
            Assert.Equal(0, entry.PlannedBlocks);
            Assert.Equal(names, Names(plan, 0));
            Assert.All(plan.Entries, file => Assert.Equal(0u, file.UoffFolderStart));
            Assert.Equal(["0000 0 0 " + names.Length], Records(plan.Expected));
            Assert.Empty(plan.RequiredWitnesses);
            Assert.Equal(-1, plan.Facts.NewFolderBytes);
        }

        var dataAndEmpty = Source(CabFixtures.DataAndEmpty().Build());
        OneFolderWithoutData(Plan(dataAndEmpty, [], [Delete(dataAndEmpty, "d.txt")], []), "z.txt");

        var empties = Source(CabFixtures.Empties().Build());
        string[] data = ["m/one.txt", "m/two.txt", "m/three.txt", "l/one.bin", "l/two.bin", "s/one.txt", "s/two.txt", "e/data.txt"];
        Assert.Equal(data, empties.Manifest.Members.Where(member => member.Length > 0).Select(member => member.Name));
        OneFolderWithoutData(Plan(empties, [], data.Select(name => Delete(empties, name)).ToArray(), []),
            "e/zero1.txt", "e/zero2.txt");

        OneFolderWithoutData(Plan(null, [Declared(1, 0), Declared(2, 0)], [], [Add("zz.txt", 1), Add("aa.txt", 2)],
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2)), "aa.txt", "zz.txt");

        var empty36 = Source(new CabTestBuilder().Build());
        OneFolderWithoutData(Plan(empty36, [Declared(1, 0)], [], [Add("e.txt", 1)]), "e.txt");
    }

    [Fact]
    public void With_no_file_left_the_raw_CAB_folders_stay_and_without_them_the_header_alone()
    {
        var b1 = Source(CabFixtures.B1().Build());
        var none = Plan(b1, [], b1.Manifest.Members.Select(member => Delete(b1, member.Name)).ToArray(), []);
        Assert.Empty(none.Folders);
        Assert.Empty(none.FolderEntries);
        Assert.Empty(none.Entries);
        Assert.Empty(none.Expected.Members);
        Assert.Empty(none.RequiredWitnesses);
        Assert.Empty(none.EncodedFolders);
        Assert.Empty(Records(none.Expected));
        Assert.Equal(3, none.Facts.RemovedFolders);
        Assert.Equal(1024, ArchiveCabTransformPlan.OutputBound(none));

        // The same on P:reserve-header: the header keeps its flag, its sizes and the digest of its 40 reserve bytes.
        var reserved = Source(CabFixtures.PlanReserveHeader().Build());
        var header = Plan(reserved, [], [Delete(reserved, "a.txt"), Delete(reserved, "b.txt")], []);
        Assert.Empty(header.Folders);
        Assert.Empty(header.Entries);
        Assert.Equal(new CabOutputHeader(0x0004, 0, 0, 40, 0, 0, Hash(CabFixtures.PlanHeaderReserve)), header.Header);
        Assert.Equal(1024, ArchiveCabTransformPlan.OutputBound(header));

        // M:OnlyEmpty without its one empty file: its CAB folder without data stays raw.
        var onlyEmpty = Committed("FileCat.Cab.OnlyEmpty.cab");
        var rawOnly = Plan(onlyEmpty, [], [Delete(onlyEmpty, "empty.txt")], []);
        Assert.Equal("R0", Shape(rawOnly));
        Assert.Empty(rawOnly.Entries);
        Assert.Empty(rawOnly.Expected.Members);
        Assert.Equal(0, rawOnly.FolderEntries[0].PlannedBlocks);
        Assert.Equal([(0, onlyEmpty.FolderWitnesses![0].Sha256)], rawOnly.RequiredWitnesses);
    }

    [Fact]
    public void The_header_keeps_set_fields_and_reserves_and_a_signed_source_loses_signature_and_reserve()
    {
        string none = Hash([]);
        var set = Source(CabFixtures.PlanSetFields().Build());
        foreach (var plan in new[] { Plan(set, [], [], []), Plan(set, [], [Delete(set, "b.txt")], []) })
        {
            Assert.Equal(new CabOutputHeader(0, 0x1234, 7, 0, 0, 0, none), plan.Header);
            Assert.Equal(0x1234, BinaryPrimitives.ReadUInt16LittleEndian(plan.Expected.Features[4..]));
            Assert.Equal(7, BinaryPrimitives.ReadUInt16LittleEndian(plan.Expected.Features[6..]));
        }

        // P:reserve-header: the planner keeps the flag, the sizes and the declared digest of the reserve bytes; the
        // writer copies the bytes themselves (WP-W6).
        var reserved = Source(CabFixtures.PlanReserveHeader().Build());
        string digest = Hash(CabFixtures.PlanHeaderReserve);
        foreach (var plan in new[] { Plan(reserved, [], [], []), Plan(reserved, [Declared(1, 3)], [Replace(reserved, "b.txt", 1)], []) })
        {
            Assert.Equal(new CabOutputHeader(0x0004, 0, 0, 40, 0, 0, digest), plan.Header);
            Assert.Equal(digest, Convert.ToHexString(plan.Expected.Features.Slice(12, 32)));
            Assert.False(plan.RemovesSignature);
        }

        // The flag 0x0004 with three zero sizes is kept as it is.
        var zeroSizes = Source(CabFixtures.B0().Reserve(0, 0, 0).Build());
        foreach (var plan in new[] { Plan(zeroSizes, [], [], []), Plan(zeroSizes, [], [Delete(zeroSizes, "b.txt")], []) })
            Assert.Equal(new CabOutputHeader(0x0004, 0, 0, 0, 0, 0, none), plan.Header);

        // S:structural loses the signature and its reserve.
        var signed = Source(CabFixtures.Signed());
        Assert.Equal(1, signed.Manifest.Features[1]);
        foreach (var plan in new[]
        {
            Plan(signed, [], [], []), Plan(signed, [], [Rename(signed, "a.txt", "c.txt")], []),
            Plan(signed, [Declared(1, 3)], [Replace(signed, "b.txt", 1)], []),
        })
        {
            Assert.Equal(new CabOutputHeader(0, 0, 0, 0, 0, 0, none), plan.Header);
            Assert.Equal(0, plan.Expected.Features[1]);
            Assert.True(plan.RemovesSignature);
            Assert.True(plan.Facts.RemovesSignature);
        }

        // An unsigned source and a creation remove no signature.
        var b1 = Source(CabFixtures.B1().Build());
        foreach (var plan in new[] { Plan(b1, [], [], []), Plan(null, [Declared(1, 3)], [], [Add("a.txt", 1)], Stored) })
        {
            Assert.False(plan.RemovesSignature);
            Assert.False(plan.Facts.RemovesSignature);
            Assert.Equal(0, plan.Expected.Features[1]);
        }
    }

    [Fact]
    public void A_created_cabinet_has_flags_0_iCabinet_0_and_the_setID_of_its_content()
    {
        // The test's own function: the SHA-256 over the content digest's 32 raw bytes, bytes 0 and 1 little-endian.
        static ushort SetIdOf(string contentDigest) =>
            BinaryPrimitives.ReadUInt16LittleEndian(SHA256.HashData(Convert.FromHexString(contentDigest)));
        Assert.Equal((ushort)0x6866, SetIdOf(new string('0', 64)));

        foreach (var plan in new[]
        {
            Plan(null, [Declared(1, 5)], [], [Add("a.txt", 1)], Stored),
            Plan(null, [Declared(1, 5), Declared(2, 0)], [], [Add("b.txt", 1), Add("a.txt", 2)],
                ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, 0, 2)),
            Plan(null, [Declared(1, 70000)], [], [Add("dir/c.bin", 1)], ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 3)),
            Plan(null, [], [], [], Stored),
        })
        {
            Assert.Equal(new CabOutputHeader(0, SetIdOf(plan.Expected.ContentDigest), 0, 0, 0, 0, Hash([])), plan.Header);
            Assert.Equal(plan.Header.SetId, BinaryPrimitives.ReadUInt16LittleEndian(plan.Expected.Features[4..]));
            Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(plan.Expected.Features[2..]));
            Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(plan.Expected.Features[6..]));
        }
    }

    [Fact]
    public void The_profile_rules_hold()
    {
        var source = Source(CabFixtures.B1().Build());
        void Invalid(ArchiveWriteProfile profile, ArchiveAssessment? assessed) =>
            Assert.Equal(ArchiveWriteReason.InvalidRequest, Assert.Throws<ArchiveWriteException>(() =>
                ArchiveCabTransformPlan.Create(profile, assessed, [], [], [], Ct)).Reason);

        // A creation with Preserve.
        Invalid(Preserve, null);
        // A source with any other method, and a source assessed with another profile than the one requested.
        var others = new List<ArchiveWriteProfile> { Stored };
        for (int level = 1; level <= 3; level++) others.Add(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, 0, level));
        for (int window = 15; window <= 21; window++)
            foreach (int level in new[] { 2, 3 }) others.Add(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, window, level));
        foreach (var profile in others)
        {
            Invalid(profile, source);
            Invalid(Preserve, source with { Manifest = new(profile, source.Manifest.Members, source.Manifest.Features) });
            Invalid(profile, source with { Manifest = new(profile, source.Manifest.Members, source.Manifest.Features) });
        }
        // FolderWitnesses null, or of another count than the features' CAB folder count (3).
        Invalid(Preserve, source with { FolderWitnesses = null });
        Invalid(Preserve, source with { FolderWitnesses = [] });
        Invalid(Preserve, source with { FolderWitnesses = source.FolderWitnesses!.Take(2).ToArray() });
        Invalid(Preserve, source with { FolderWitnesses = [.. source.FolderWitnesses!, source.FolderWitnesses![0]] });
        // A profile of another format, with and without a source.
        var formats = Enum.GetValues<ArchiveWriteFormat>()
            .Where(format => format is not (ArchiveWriteFormat.Cab or ArchiveWriteFormat.Rar5))
            .Select(format => new ArchiveWriteProfile(format))
            .Append(ArchiveWriteProfile.ForSevenZip()).Append(ArchiveWriteProfile.ForRar5()).ToArray();
        Assert.Equal(11, formats.Length);
        foreach (var profile in formats)
        {
            Invalid(profile, source);
            Invalid(profile, null);
        }

        // The same rules admit what they should: Preserve with its source, every other method as a creation.
        Assert.Equal("R0 R1 R2", Shape(Plan(source, [], [], [])));
        foreach (var profile in others) Assert.Empty(Plan(null, [], [], [], profile).Folders);
    }

    [Fact]
    public void Namespace_rules_are_the_existing_ones()
    {
        var cab = Committed("FileCat.Cab.Names.cab");
        var zip = ZipWithTheNamesOf(cab);
        Assert.Equal(cab.Manifest.Members.Select(member => (member.Name, member.Occurrence)),
            zip.Manifest.Members.Select(member => (member.Name, member.Occurrence)));

        // One request, as it ends in the CAB planner and in ArchiveZipTransformPlan: "planned" or the refusal's reason.
        string Ends(Func<ArchiveAssessment, (ArchiveTransformInput[], ArchiveTransformEdit[], ArchiveTransformAddition[])> request,
            bool asCab)
        {
            var source = asCab ? cab : zip;
            var (inputs, edits, additions) = request(source);
            try
            {
                if (asCab) ArchiveCabTransformPlan.Create(Preserve, source, inputs, edits, additions, Ct);
                else ArchiveZipTransformPlan.Create(source.Manifest.Profile, source, inputs, edits, additions, Ct);
                return "planned";
            }
            catch (ArchiveWriteException error) { return error.Reason.ToString(); }
        }
        void Same(string expected, Func<ArchiveAssessment, (ArchiveTransformInput[], ArchiveTransformEdit[], ArchiveTransformAddition[])> request)
        {
            Assert.Equal(expected, Ends(request, asCab: true));
            Assert.Equal(expected, Ends(request, asCab: false));
        }

        // Refused: a stale revision, an unknown occurrence, an unused input.
        Same(nameof(ArchiveWriteReason.SourceChanged), source => ([],
            [new(ArchiveChangeKind.Delete, new ArchiveMemberKey(Hash([1]), "plain.txt", ArchiveMemberType.File, 0))], []));
        Same(nameof(ArchiveWriteReason.SourceChanged), source => ([],
            [new(ArchiveChangeKind.Delete, new ArchiveMemberKey(source.CatalogRevision, "dup.txt", ArchiveMemberType.File, 2))], []));
        Same(nameof(ArchiveWriteReason.InvalidRequest), source => ([Declared(1, 1)], [], []));
        // A new name that ValidateName refuses never reaches a planner: the request is refused where it is built.
        Assert.Equal(ArchiveWriteReason.InvalidRequest, Assert.Throws<ArchiveWriteException>(() =>
            Add("../outside.txt", 1)).Reason);
        Assert.Equal(ArchiveWriteReason.InvalidRequest, Assert.Throws<ArchiveWriteException>(() =>
            Rename(cab, "plain.txt", "CON.txt")).Reason);

        // Duplicates are addressed by occurrence: dup.txt 0 holds small.txt's 45 bytes, dup.txt 1 exact.bin's 32,768.
        var dup = cab.Manifest.Members.Where(member => member.Name == "dup.txt").ToArray();
        Assert.Equal([(0, 45L), (1, 32768L)], dup.Select(member => (member.Occurrence, member.Length)));
        var second = new ArchiveMemberKey(cab.CatalogRevision, "dup.txt", ArchiveMemberType.File, 1);
        var deleted = Plan(cab, [], [new(ArchiveChangeKind.Delete, second)], []);
        var left = Assert.Single(deleted.Expected.Members, member => member.Name == "dup.txt");
        Assert.Equal((0, 45L, dup[0].Sha256), (left.Occurrence, left.Length, left.Sha256));
        var first = new ArchiveMemberKey(cab.CatalogRevision, "dup.txt", ArchiveMemberType.File, 0);
        var renamed = Plan(cab, [], [new(ArchiveChangeKind.Rename, first, newName: "dup-first.txt")], []);
        Assert.Equal((45L, dup[0].Sha256), (renamed.Expected.Members[IndexOf(renamed, "dup-first.txt")].Length,
            renamed.Expected.Members[IndexOf(renamed, "dup-first.txt")].Sha256));
        Assert.Equal((32768L, dup[1].Sha256), (Assert.Single(renamed.Expected.Members, member => member.Name == "dup.txt").Length,
            Assert.Single(renamed.Expected.Members, member => member.Name == "dup.txt").Sha256));
        Assert.Equal("R0", Shape(renamed));
        Same("planned", source => ([], [new(ArchiveChangeKind.Delete,
            new ArchiveMemberKey(source.CatalogRevision, "dup.txt", ArchiveMemberType.File, 1))], []));

        // A rename onto an existing name, a file under a file, and two names that differ only in case end as in ZIP.
        Same(nameof(ArchiveWriteReason.InvalidRequest), source => ([], [Rename(source, "plain.txt", "café.txt")], []));
        Same(nameof(ArchiveWriteReason.InvalidRequest), source => ([Declared(1, 1)], [], [Add("plain.txt/child.txt", 1)]));
        Same(nameof(ArchiveWriteReason.InvalidRequest), source => ([], [Rename(source, "plain.txt", "props/P-ra.txt/x.txt")], []));
        string caseOnly = Ends(source => ([Declared(1, 1)], [], [Add("upper and lower.txt", 1)]), asCab: false);
        Same(caseOnly, source => ([Declared(1, 1)], [], [Add("upper and lower.txt", 1)]));
        Same(caseOnly, source => ([], [Rename(source, "plain.txt", "PLAIN.txt")], []));
    }

    private static ArchiveAssessment ZipWithTheNamesOf(ArchiveAssessment cab)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var member in cab.Manifest.Members)
            {
                using var data = archive.CreateEntry(member.Name, CompressionLevel.NoCompression).Open();
                data.Write(new byte[member.Length]);
            }
        byte[] bytes = stream.ToArray();
        var profile = new ArchiveWriteProfile(ArchiveWriteFormat.Zip);
        var catalog = StrictZipCatalog.Read(new MemoryStream(bytes, writable: false), Ct);
        return new(StrictZipCatalog.Manifest(profile, catalog, Ct), catalog.Revision, bytes.Length, catalog.Revision);
    }

    [Fact]
    public void The_expected_manifest_and_witness_list_are_complete_before_any_work()
    {
        var source = Source(CabFixtures.B1().Build());
        var plan = Plan(source, [Declared(1, 1000), Declared(2, 100000)],
            [Replace(source, "m/two.txt", 1), Delete(source, "l/two.bin")], [Add("n.bin", 2)]);

        Assert.Equal("E0 E1 R2 N", Shape(plan));
        Assert.Equal(["0001 3 71000 3", "1003 3 70000 1", "0000 2 40005 2", "0000 4 100000 1"], Records(plan.Expected));
        var records = FeatureFolders(plan.Expected);
        // cCFData of an encoded CAB folder is ceil(size / 32,768), and the writer plans that many blocks.
        foreach (int index in plan.EncodedFolders)
        {
            Assert.Equal((records[index].Size + 32767) / 32768, records[index].Blocks);
            Assert.Equal(records[index].Blocks, plan.FolderEntries[index].PlannedBlocks);
        }
        // A raw CAB folder's record is its source record.
        Assert.Equal(FeatureFolders(source.Manifest)[2], records[2]);
        // RequiredWitnesses names exactly the raw CAB folders, by output index, with the source's witness hashes;
        // EncodedFolders names exactly the others.
        Assert.Equal([(2, source.FolderWitnesses![2].Sha256)], plan.RequiredWitnesses);
        Assert.Equal([0, 1, 3], plan.EncodedFolders);
        Assert.Equal(Enumerable.Range(0, plan.Folders.Count),
            plan.EncodedFolders.Concat(plan.RequiredWitnesses.Select(item => item.Output)).Order());
        // The member order and the features' file counts place every member in its CAB folder.
        Assert.Equal(["m/one.txt", "m/two.txt", "m/three.txt", "l/one.bin", "s/one.txt", "s/two.txt", "n.bin"],
            plan.Expected.Members.Select(member => member.Name));
        int next = 0;
        for (int folder = 0; folder < records.Length; folder++)
        {
            long size = 0;
            for (int file = 0; file < records[folder].Files; file++, next++)
            {
                Assert.Equal(folder, plan.Entries[next].IFolder);
                size += plan.Expected.Members[next].Length;
            }
            Assert.Equal(records[folder].Size, size);
        }
        Assert.Equal(plan.Expected.Members.Count, next);
        Assert.Equal(Hash(BitConverter.GetBytes(1000L)), plan.Expected.Members[1].Sha256);
        Assert.Equal(Hash(BitConverter.GetBytes(100000L)), plan.Expected.Members[6].Sha256);
    }

    [Fact]
    public void Metadata_of_new_and_replaced_files_follows_the_attribute_and_time_table()
    {
        static ArchiveTransformInput Captured(int id, long length, int? dos, int mode = 0x1a4,
            DateTimeOffset? modified = null, int offsetMinutes = 0) =>
            new(id, length, length == 0 ? Hash([]) : Hash(BitConverter.GetBytes(id)),
                (ArchiveTimestamp)(modified ?? new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero)), mode, offsetMinutes, dos);
        var source = Source(CabFixtures.PlanAttributes().Build());
        ushort OldAttributes(string name)
        {
            var member = Assert.Single(source.Manifest.Members, item => item.Name == name);
            return ArchiveCabMetadata.Decode(member.Metadata, member.Name).Attribs;
        }

        // Added files: the input's four bits, and the name flag for a name in UTF-8; without attributes 0x20, whatever
        // the Unix mode.
        var added = new (string Name, int? Dos, int Mode, ushort Expected)[]
        {
            ("a23.txt", 0x23, 0x1a4, 0x23), ("a00.txt", 0x00, 0x1a4, 0x00), ("a27.txt", 0x27, 0x1a4, 0x27),
            ("é.txt", 0x21, 0x1a4, 0xA1), ("mode-0444.txt", null, 0x124, 0x20), ("mode-0644.txt", null, 0x1a4, 0x20),
        };
        var creation = Plan(null, added.Select((row, i) => Captured(i + 1, 3, row.Dos, row.Mode)).ToArray(), [],
            added.Select((row, i) => Add(row.Name, i + 1)).ToArray(), Stored);
        foreach (var row in added) Assert.Equal(row.Expected, Entry(creation, row.Name).Attribs);

        // Replaced files: the input's four bits with the old run bit and name flag; without attributes (an edit
        // commit) the old four bits with the archive bit set. A replaced file keeps its name bytes and its place.
        var replacements = new (string Name, int? Dos, ushort Old, ushort Expected)[][]
        {
            [("old-ro.txt", 0x20, 0x01, 0x20), ("old-all.txt", 0x00, 0xE7, 0xC0), ("old-exec.txt", 0x23, 0x40, 0x63),
                ("old-none.txt", 0x27, 0x00, 0x27)],
            [("old-ro.txt", null, 0x01, 0x21), ("old-all.txt", null, 0xE7, 0xE7), ("old-c6.txt", null, 0xC6, 0xE6),
                ("old-exec.txt", null, 0x40, 0x60), ("old-none.txt", null, 0x00, 0x20)],
        };
        foreach (var rows in replacements)
        {
            var plan = Plan(source, rows.Select((row, i) => Captured(i + 1, 7, row.Dos)).ToArray(),
                rows.Select((row, i) => Replace(source, row.Name, i + 1)).ToArray(), []);
            Assert.Equal(source.Manifest.Members.Select(member => member.Name), plan.Expected.Members.Select(member => member.Name));
            foreach (var row in rows)
            {
                Assert.Equal(row.Old, OldAttributes(row.Name));
                var entry = Entry(plan, row.Name);
                Assert.Equal(row.Expected, entry.Attribs);
                var old = Assert.Single(source.Manifest.Members, item => item.Name == row.Name);
                Assert.Equal(ArchiveCabMetadata.Decode(old.Metadata, old.Name).NameBytes, entry.NameBytes.ToArray());
            }
        }

        // A renamed file: the name flag follows TryRename, the other bits are unchanged; an unchanged file keeps its value.
        var renamed = Plan(source, [], [Rename(source, "old-all.txt", "new-all.txt")], []);
        Assert.Equal((ushort)0x67, Entry(renamed, "new-all.txt").Attribs);
        foreach (string name in new[] { "old-ro.txt", "old-exec.txt", "old-c6.txt", "old-none.txt" })
            Assert.Equal(OldAttributes(name), Entry(renamed, name).Attribs);

        // Time table: DosDateTime of the instant plus the input's offset; a clamp is counted, rounding to two seconds is not.
        var times = new (DateTimeOffset Instant, int Offset, ushort Date, ushort Time, bool Counted)[]
        {
            (new(2026, 1, 15, 12, 34, 57, TimeSpan.Zero), 60, 0x5C2F, 0x6C5C, false),
            (new(2026, 1, 15, 12, 34, 57, TimeSpan.Zero), -300, 0x5C2F, 0x3C5C, false),
            (new(1979, 12, 31, 23, 59, 59, TimeSpan.Zero), 0, 0x0021, 0x0000, true),
            (new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero), 0, 0x0021, 0x0000, false),
            (new(1979, 12, 31, 23, 30, 0, TimeSpan.Zero), 60, 0x0021, 0x03C0, false),
            (new(2107, 12, 31, 23, 59, 59, TimeSpan.Zero), 0, 0xFF9F, 0xBF7D, false),
            (new(2108, 1, 1, 0, 0, 0, TimeSpan.Zero), 0, 0xFF9F, 0xBF7D, true),
        };
        ArchiveTransformInput Timed(int id, int row) => Captured(id, 5, 0x20, modified: times[row].Instant, offsetMinutes: times[row].Offset);
        for (int row = 0; row < times.Length; row++)
        {
            var single = Plan(null, [Timed(1, row)], [], [Add("t.txt", 1)], Stored);
            Assert.Equal((times[row].Date, times[row].Time), (single.Entries[0].Date, single.Entries[0].Time));
            Assert.Equal(times[row].Counted ? 1 : 0, single.Facts.AdjustedTimes);
        }
        var everyRow = Plan(null, Enumerable.Range(0, times.Length).Select(row => Timed(row + 1, row)).ToArray(), [],
            Enumerable.Range(0, times.Length).Select(row => Add($"t{row}.txt", row + 1)).ToArray(), Stored);
        for (int row = 0; row < times.Length; row++)
            Assert.Equal((times[row].Date, times[row].Time), (Entry(everyRow, $"t{row}.txt").Date, Entry(everyRow, $"t{row}.txt").Time));
        Assert.Equal(2, everyRow.Facts.AdjustedTimes);

        // Replaced files follow the same table and are counted with the added ones; old-none.txt, renamed, keeps its
        // invalid date 0 and time 0xFFFF and is not counted.
        var change = Plan(source, [Timed(1, 2), Timed(2, 3), Timed(3, 0), Timed(4, 1), Timed(5, 4), Timed(6, 5), Timed(7, 6)],
            [Replace(source, "old-ro.txt", 1), Replace(source, "old-c6.txt", 2), Rename(source, "old-none.txt", "renamed-none.txt")],
            [Add("t0.txt", 3), Add("t1.txt", 4), Add("t4.txt", 5), Add("t5.txt", 6), Add("t6.txt", 7)]);
        Assert.Equal(2, change.Facts.AdjustedTimes);
        Assert.Equal(((ushort)0x0021, (ushort)0x0000), (Entry(change, "old-ro.txt").Date, Entry(change, "old-ro.txt").Time));
        Assert.Equal(((ushort)0x0021, (ushort)0x0000), (Entry(change, "old-c6.txt").Date, Entry(change, "old-c6.txt").Time));
        Assert.Equal(((ushort)0, (ushort)0xFFFF), (Entry(change, "renamed-none.txt").Date, Entry(change, "renamed-none.txt").Time));
        // A renamed or unchanged file with an invalid date is never counted.
        Assert.Equal(0, renamed.Facts.AdjustedTimes);
        Assert.Equal(0, Plan(source, [], [Rename(source, "old-none.txt", "renamed-none.txt")], []).Facts.AdjustedTimes);
        Assert.Equal(0, Plan(source, [], [], []).Facts.AdjustedTimes);
    }

    [Fact]
    public void Directories_with_files_are_implicit_and_empty_ones_are_omitted()
    {
        static ArchiveDirectoryObservation ObservedFolder(int id) => new("directory-" + id, "parent", "folder-" + id,
            Hash("directory metadata"u8.ToArray()), ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier),
            new(1700000000, 0), 0x1ed);
        using var captured = new ArchiveCapturedInputs();
        foreach (int id in new[] { 2, 3, 4, 5 })
        {
            int selected = id;
            captured.CaptureDirectory(id, _ => ObservedFolder(selected), Ct);
        }
        captured.Seal(Ct);
        ArchiveTransformAddition[] additions =
        [
            captured.DirectoryAddition("full", 2), Add("full/a.txt", 1),
            captured.DirectoryAddition("e1", 3), captured.DirectoryAddition("e2", 4), captured.DirectoryAddition("e2/inner", 5),
        ];
        var created = ArchiveCabTransformPlan.CreateCaptured(Stored, null, [Declared(1, 1)], [], additions, captured.Cost, Ct, captured);
        Assert.Equal(["full/a.txt"], created.Expected.Members.Select(member => member.Name));
        Assert.All(created.Expected.Members, member => Assert.Equal(ArchiveMemberType.File, member.Type));
        Assert.Equal(additions, created.Additions);
        Assert.Equal([3, 4, 5], created.OmittedDirectoryIds.Order());
        Assert.Equal(3, created.Facts.OmittedDirectories);
        Assert.Equal(["e1", "e2", "e2/inner"], created.Facts.OmittedDirectorySamples);
        // Every capture is used: a plan without one of the directory additions is refused.
        Assert.Equal(ArchiveWriteReason.InvalidRequest, Assert.Throws<ArchiveWriteException>(() =>
            ArchiveCabTransformPlan.CreateCaptured(Stored, null, [Declared(1, 1)], [], additions.Where((_, i) => i != 2).ToArray(),
                captured.Cost, Ct, captured)).Reason);

        var b1 = Source(CabFixtures.B1().Build());
        var directory = new ArchiveTransformAddition("s", ArchiveMemberType.Directory);
        var kept = Plan(b1, [], [], [directory]);
        Assert.Equal(0, kept.Facts.OmittedDirectories);
        Assert.Empty(kept.Facts.OmittedDirectorySamples);
        var emptied = Plan(b1, [], [Delete(b1, "s/one.txt"), Delete(b1, "s/two.txt")], [directory]);
        Assert.Equal(1, emptied.Facts.OmittedDirectories);
        Assert.Equal(["s"], emptied.Facts.OmittedDirectorySamples);
        var named = Plan(b1, [Declared(1, 1)], [], [new("n", ArchiveMemberType.Directory), Add("n/x.txt", 1)]);
        Assert.Equal(0, named.Facts.OmittedDirectories);
        foreach (var plan in new[] { kept, emptied, named })
            Assert.All(plan.Expected.Members, member => Assert.Equal(ArchiveMemberType.File, member.Type));

        var many = Enumerable.Range(0, 130).Reverse()
            .Select(i => new ArchiveTransformAddition(FormattableString.Invariant($"e{i:D3}"), ArchiveMemberType.Directory)).ToArray();
        var omitted = Plan(null, [], [], many, Stored);
        Assert.Equal(130, omitted.Facts.OmittedDirectories);
        Assert.Equal(many.Select(item => item.Name).Order(StringComparer.Ordinal).Take(128), omitted.Facts.OmittedDirectorySamples);
        Assert.Empty(omitted.Expected.Members);
    }

    [Fact]
    public void OutputBound_follows_its_formula()
    {
        // A creation of one input named a with 100,000 bytes: 62 bytes of header and tables and four blocks.
        foreach (var (profile, bound, block) in new[]
        {
            (Stored, 131166L, 8 + 32768),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, 0, 2), 131194L, 8 + 32775),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2), 147550L, 8 + 36864),
        })
        {
            var plan = Plan(null, [Declared(1, 100000)], [], [Add("a", 1)], profile);
            Assert.Equal(bound, ArchiveCabTransformPlan.OutputBound(plan));
            Assert.Equal(36 + 8 + 16 + 2 + 4L * block, bound);
            Assert.Equal(4L * block, plan.Folders[0].DataBytesBound);
        }

        // The DataBytesBound of a raw CAB folder is its witness's RunBytes: B1 renamed to a name of the same length
        // has the bound of B1's own length.
        byte[] b1Bytes = CabFixtures.B1().Build();
        var b1 = Source(b1Bytes);
        var renamed = Plan(b1, [], [Rename(b1, "s/one.txt", "s/uno.txt")], []);
        Assert.Equal(b1.FolderWitnesses!.Select(witness => witness.RunBytes), renamed.Folders.Select(folder => folder.DataBytesBound));
        Assert.Equal(b1Bytes.Length, ArchiveCabTransformPlan.OutputBound(renamed));
        // A Forged source whose one witness declares 12,345 run bytes: its header and tables plus 12,345.
        var forged = CabPlanFixtures.Forged(20000, new CabPlanFixtures.Folder(0x0001, 100000, 12345, 0,
            new CabPlanFixtures.File("data.bin", 100000)));
        var forgedRenamed = Plan(forged, [], [Rename(forged, "data.bin", "renamed.bin")], []);
        Assert.Equal(12345, forgedRenamed.Folders[0].DataBytesBound);
        Assert.Equal(36 + 8 + 16 + "renamed.bin".Length + 1 + 12345L, ArchiveCabTransformPlan.OutputBound(forgedRenamed));

        // Reserve fields add 4 + cbCFHeader, and cbCFFolder per CAB folder (cbCFData is inside the run lengths).
        byte[] headerBytes = CabFixtures.PlanReserveHeader().Build();
        var header = Source(headerBytes);
        var headerRenamed = Plan(header, [], [Rename(header, "a.txt", "c.txt")], []);
        Assert.Equal(36 + 4 + 40 + 8 + 2 * (16 + 6) + header.FolderWitnesses![0].RunBytes, ArchiveCabTransformPlan.OutputBound(headerRenamed));
        Assert.Equal(headerBytes.Length, ArchiveCabTransformPlan.OutputBound(headerRenamed));
        byte[] reserveBytes = File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Reserve.cab"));
        var reserve = Source(reserveBytes);
        var reserveRenamed = Plan(reserve, [], [Rename(reserve, "one.txt", "uno.txt")], []);
        Assert.Equal(36 + 4 + 40 + 2 * (8 + 3) + (16 + 9) + (16 + 8) + 2 * (16 + 6) + reserve.FolderWitnesses!.Sum(witness => witness.RunBytes),
            ArchiveCabTransformPlan.OutputBound(reserveRenamed));
        Assert.Equal(reserveBytes.Length, ArchiveCabTransformPlan.OutputBound(reserveRenamed));

        // A result under 1,024 bytes gives 1,024 (C-CAB-STAGE-MIN).
        Assert.Equal(1024, ArchiveCabTransformPlan.OutputBound(Plan(null, [], [], [], Stored)));
        Assert.Equal(1024, ArchiveCabTransformPlan.OutputBound(Plan(null, [Declared(1, 0)], [], [Add("empty.txt", 1)], Stored)));
    }

    [Fact]
    public void ExtraCpu_counts_only_LZX_encoding()
    {
        const long threeMiB = 3L << 20;
        static void Check(ArchiveCabTransformPlan plan, double seconds, long lzxBytes)
        {
            Assert.Equal(seconds, plan.ExtraCpu.TotalSeconds);
            Assert.Equal(plan.ExtraCpu, plan.Facts.ExtraCpu);
            Assert.Equal(lzxBytes, plan.Facts.LzxEncodedBytes);
        }
        ArchiveCabTransformPlan Created(ArchiveWriteProfile profile) => Plan(null, [Declared(1, threeMiB)], [], [Add("new", 1)], profile);
        Check(Created(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 3)), 12, threeMiB);
        Check(Created(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 15, 2)), 3, threeMiB);
        Check(Created(Stored), 0, 0);
        for (int level = 1; level <= 3; level++) Check(Created(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, 0, level)), 0, 0);

        // A change that re-encodes an LZX CAB folder of 3 MiB, or that adds 3 MiB to M:Lzx16 (C-LZX-CPU-BEST).
        ArchiveAssessment OneFolder(ushort method) => CabPlanFixtures.Forged(100000, new CabPlanFixtures.Folder(method,
            (uint)threeMiB, 10000, 0, new CabPlanFixtures.File("big", threeMiB - 5), new CabPlanFixtures.File("small", 5)));
        var lzxSource = OneFolder(0x1503);
        Check(Plan(lzxSource, [Declared(1, 5)], [Replace(lzxSource, "small", 1)], []), 12, threeMiB);
        var lzx16 = Committed("FileCat.Cab.Lzx16.cab");
        Check(Plan(lzx16, [Declared(1, threeMiB)], [], [Add("added.bin", 1)]), 12, threeMiB);
        // A change that re-encodes an MSZIP CAB folder, and a rename: zero.
        var mszipSource = OneFolder(0x0001);
        Check(Plan(mszipSource, [Declared(1, 5)], [Replace(mszipSource, "small", 1)], []), 0, 0);
        Check(Plan(lzx16, [], [Rename(lzx16, "text.txt", "renamed.txt")], []), 0, 0);
    }

    [Fact]
    public void A_job_that_encodes_no_LZX_data_is_never_refused_for_processor_time()
    {
        const long big = 2097152000;
        var source = CabPlanFixtures.Forged(2097664068, new CabPlanFixtures.Folder(0, (uint)big, 2097664000, 0,
            new CabPlanFixtures.File("big.bin", big)));
        Assert.Equal(64000, FeatureFolders(source.Manifest)[0].Blocks);
        var input = Declared(1, big);
        var plan = Plan(source, [input], [Replace(source, "big.bin", 1)], []);

        double sum = 30 + 2d * (source.SourceLength + input.Length) / (1 << 20) + 0.005 * plan.Expected.Members.Count;
        Assert.True(sum > 8000, "The processor sum is " + sum.ToString(CultureInfo.InvariantCulture) + " seconds.");
        Assert.Equal(TimeSpan.Zero, plan.ExtraCpu);
        Assert.Equal(0, plan.Facts.LzxEncodedBytes);
        Assert.Equal("E0", Shape(plan));
    }

    [Fact]
    public void Facts_count_what_the_review_states()
    {
        var source = Source(CabFixtures.B1().Build());
        var plan = Plan(source, [Declared(1, 1000)],
            [Delete(source, "m/two.txt"), Delete(source, "l/one.bin"), Delete(source, "l/two.bin"), Rename(source, "s/one.txt", "s/uno.txt")],
            [Add("n.bin", 1)]);
        var facts = plan.Facts;
        Assert.Equal((1, 1, 70000L, 1), (facts.RawFolders, facts.ReencodedFolders, facts.ReencodedBytes, facts.RemovedFolders));
        Assert.Equal((1000L, (ushort)0x0000, 0L), (facts.NewFolderBytes, facts.NewFolderType, facts.LzxEncodedBytes));
        Assert.Equal(TimeSpan.Zero, facts.ExtraCpu);
        Assert.Equal((8, 0, false), (facts.Blocks, facts.BlocksWithoutChecksum, facts.ReencodesBlocksWithoutChecksum));
        Assert.Equal((0, 0, 0, false), (facts.OmittedDirectories, facts.AdjustedTimes, facts.ReencodedNames, facts.RemovesSignature));
        Assert.Empty(facts.OmittedDirectorySamples);
        // The directory l is gone, but the planner leaves the vanished directories to the review (§5.6).
        Assert.Equal(0, facts.VanishedDirectories);
        Assert.Empty(facts.VanishedDirectorySamples);

        var zero = Source(CabFixtures.ZeroChecksums(secondOnly: true));
        var deleted = Plan(zero, [], [Delete(zero, "b.txt")], []);
        Assert.Equal((true, 1, 2), (deleted.Facts.ReencodesBlocksWithoutChecksum, deleted.Facts.BlocksWithoutChecksum, deleted.Facts.Blocks));
        var renamed = Plan(zero, [], [Rename(zero, "b.txt", "c.txt")], []);
        Assert.Equal((false, 1, 2), (renamed.Facts.ReencodesBlocksWithoutChecksum, renamed.Facts.BlocksWithoutChecksum, renamed.Facts.Blocks));
        // Without an addition NewFolderBytes is -1.
        Assert.Equal(-1, deleted.Facts.NewFolderBytes);
        Assert.Equal(-1, renamed.Facts.NewFolderBytes);
    }

    [Fact]
    public void VanishedDirectories_reports_the_source_directories_without_a_file_that_the_request_did_not_name()
    {
        string[] source = ["a/b/x.txt", "a/y.txt", "c/z.txt", "d/e/f/g.txt"];
        void Check(int count, string[] samples, string[] output, string[] named)
        {
            var result = ArchiveCabTransformPlan.VanishedDirectories(source, output, named, 128);
            Assert.Equal(count, result.Count);
            Assert.Equal(samples, result.Samples);
        }
        Check(1, ["a/b"], ["a/y.txt", "c/z.txt", "d/e/f/g.txt"], []);
        Check(3, ["d", "d/e", "d/e/f"], ["a/b/x.txt", "a/y.txt", "c/z.txt"], []);
        Check(0, [], ["a/b/x.txt", "a/y.txt", "d/e/f/g.txt"], ["c"]);
        Check(0, [], ["a/b/x.txt", "a/y.txt", "c/z.txt"], ["d"]);
        Check(1, ["c"], ["a/b/x.txt", "a/y.txt", "a/z.txt", "d/e/f/g.txt"], []);
        Check(0, [], ["a/b/x.txt", "a/y.txt", "c2/z.txt", "d/e/f/g.txt"], ["c"]);
        Check(0, [], source, []);
        Check(1, ["a/b"], ["a/bc.txt", "a/y.txt", "c/z.txt", "d/e/f/g.txt"], []);

        string[] many = Enumerable.Range(0, 200).Reverse().Select(i => FormattableString.Invariant($"d{i:D3}/file")).ToArray();
        var capped = ArchiveCabTransformPlan.VanishedDirectories(many, [], [], 128);
        Assert.Equal(200, capped.Count);
        Assert.Equal(many.Select(name => name[..4]).Order(StringComparer.Ordinal).Take(128), capped.Samples);
    }

    [Fact]
    public void Planning_is_a_pure_function_of_its_inputs()
    {
        var source = Source(CabFixtures.B1().Build());
        ArchiveTransformInput[] inputs = [Declared(1, 1000), Declared(2, 12)];
        ArchiveTransformEdit[] edits = [Replace(source, "m/two.txt", 1), Delete(source, "l/two.bin"), Rename(source, "s/one.txt", "s/uno.txt")];
        ArchiveTransformAddition[] additions = [Add("n.bin", 2)];
        var first = ArchiveCabTransformPlan.Create(Preserve, source, inputs, edits, additions, Ct);
        var second = ArchiveCabTransformPlan.Create(Preserve, source, inputs, edits, additions, Ct);
        var captured = ArchiveCabTransformPlan.CreateCaptured(Preserve, source, inputs, edits, additions, default, Ct);

        static object Folders(ArchiveCabTransformPlan plan) => string.Join("|", plan.Folders.Select(folder =>
            FormattableString.Invariant($"{folder.TypeCompress} {folder.SourceFolder} {folder.Raw} {folder.UncompressedBytes} {folder.DataBytesBound} ") +
            string.Join(",", folder.Files.Select(file => FormattableString.Invariant($"{file.OutputMember}/{file.SourceMember}/{file.InputId}")))));
        static object Entries(ArchiveCabTransformPlan plan) => string.Join("|", plan.Entries.Select(entry =>
            FormattableString.Invariant($"{entry.CbFile} {entry.UoffFolderStart} {entry.IFolder} {entry.Date} {entry.Time} {entry.Attribs} ") +
            Convert.ToHexString(entry.NameBytes.Span)));
        foreach (var other in new[] { second, captured })
        {
            Assert.Equal(Folders(first), Folders(other));
            Assert.Equal(first.Header, other.Header);
            Assert.Equal(first.FolderEntries, other.FolderEntries);
            Assert.Equal(Entries(first), Entries(other));
            Assert.Equal(first.Expected.Digest, other.Expected.Digest);
            Assert.Equal(first.Expected.Features.ToArray(), other.Expected.Features.ToArray());
            Assert.Equal(first.RequiredWitnesses, other.RequiredWitnesses);
            Assert.Equal(first.EncodedFolders, other.EncodedFolders);
            Assert.Equal(ArchiveCabTransformPlan.OutputBound(first), ArchiveCabTransformPlan.OutputBound(other));
        }
    }
}
