using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Archives.Cab;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

[Collection(ArchiveWorkerIntegrationCollection.Name)]
public sealed partial class CabRewriteEngineTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    // CAB records local DOS times from each input's offset. An explicit offset (CET, where the expected digests were made)
    // keeps the bytes the same in every time zone: a UTC machine (the Linux ARM64 runner at first, GitHub's runners) wrote
    // other times, and so other digests.
    private static ArchiveTransformInput Input(int id, byte[] bytes) =>
        new(id, bytes.Length, Hash(bytes), (ArchiveTimestamp)new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero),
            localOffsetMinutes: 60);

    private static (ArchiveCabTransformPlan Plan, byte[] Bytes, CabWriteCatalog Catalog) Run(
        byte[]? original, ArchiveWriteProfile profile, IReadOnlyList<ArchiveTransformEdit> edits,
        IReadOnlyList<ArchiveTransformAddition> additions,
        params (ArchiveTransformInput Grant, byte[] Bytes)[] supplied)
    {
        string? revision = original is null ? null : Hash(original);
        CabWriteCatalog? source = original is null ? null :
            StrictCabCatalog.Read(new MemoryStream(original, false), revision!, Ct);
        ArchiveAssessment? assessment = source is null ? null : new(
            StrictCabCatalog.Manifest(profile, source, Ct), revision!, original!.Length, revision!)
            { FolderWitnesses = source.Witnesses };
        var inputs = supplied.Select(item => item.Grant).ToArray();
        var plan = ArchiveCabTransformPlan.Create(profile, assessment, inputs, edits, additions, Ct);
        var data = supplied.ToDictionary(item => item.Grant.Id, item => item.Bytes);
        using var sourceStream = original is null ? null : new MemoryStream(original, false);
        using var stage = new MemoryStream();
        var returned = CabRewriteEngine.Rebuild(sourceStream, revision, profile, stage, edits, additions,
            inputs, id => new MemoryStream(data[id], false), Ct);
        byte[] bytes = stage.ToArray();
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct);
        Assert.Equal(plan.Expected.Digest, returned.Digest);
        Assert.Equal(plan.Expected.Digest, StrictCabCatalog.Manifest(profile, catalog, Ct).Digest);
        using var reader = CabReader.Open("written.cab", new CabMemoryFiles(bytes), Ct);
        Assert.Equal(plan.Expected.Members.Select(member => member.Name),
            reader.List(_ => Assert.Fail("Unexpected CAB warning."), Ct).Select(member => member.Path));
        for (int i = 0; i < plan.Expected.Members.Count; i++)
        {
            using var member = reader.Open(i, Ct);
            Assert.Equal(plan.Expected.Members[i].Sha256,
                Convert.ToHexString(SHA256.HashData(member)));
        }
        return (plan, bytes, catalog);
    }

    [Fact]
    public void Each_operation_of_plan_3_3_gives_the_planned_cabinet()
    {
        byte[] original = CabFixtures.B1().Build();
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        string revision = Hash(original);
        var source = StrictCabCatalog.Read(new MemoryStream(original, false), revision, Ct);
        var members = StrictCabCatalog.Manifest(profile, source, Ct).Members;
        ArchiveTransformEdit Change(ArchiveChangeKind kind, string name, string? renamed = null,
            int? inputId = null)
        {
            var member = Assert.Single(members, item => item.Name == name);
            return new(kind, new(revision, member.Name, member.Type, member.Occurrence),
                newName: renamed, inputId: inputId);
        }
        byte[] first = "first"u8.ToArray(), second = "second"u8.ToArray();
        Run(null, ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), [],
            [new("z.txt", ArchiveMemberType.File, 2), new("a.txt", ArchiveMemberType.File, 1)],
            (Input(1, first), first), (Input(2, second), second));
        Run(original, profile, [],
            [new("z.txt", ArchiveMemberType.File, 2), new("a.txt", ArchiveMemberType.File, 1)],
            (Input(1, first), first), (Input(2, second), second));
        Run(original, profile, [],
            [new("z.txt", ArchiveMemberType.File, 2), new("a.txt", ArchiveMemberType.File, 1)],
            (Input(1, []), []), (Input(2, []), []));
        Run(original, profile, [Change(ArchiveChangeKind.Replace, "m/one.txt", inputId: 1)], [],
            (Input(1, first), first));
        Run(original, profile, [Change(ArchiveChangeKind.Delete, "m/one.txt")], []);
        Run(original, profile,
            [Change(ArchiveChangeKind.Delete, "m/one.txt"),
                Change(ArchiveChangeKind.Delete, "m/two.txt"),
                Change(ArchiveChangeKind.Delete, "m/three.txt")], []);
        Run(original, profile, [Change(ArchiveChangeKind.Rename, "s/one.txt", "s/renamed.txt")], []);
        Run(original, profile,
            [Change(ArchiveChangeKind.Rename, "m/one.txt", "n/one.txt"),
                Change(ArchiveChangeKind.Rename, "m/two.txt", "n/two.txt"),
                Change(ArchiveChangeKind.Rename, "m/three.txt", "n/three.txt")], []);
        Run(original, profile, [Change(ArchiveChangeKind.Replace, "l/two.bin", inputId: 1)], [],
            (Input(1, second), second)); // An edit commit has no captured DOS attributes.
        byte[] single = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored(first))
            .AddFile("last", 0, 0, (uint)first.Length).Build();
        string singleRevision = Hash(single);
        Run(single, profile,
            [new(ArchiveChangeKind.Delete,
                new(singleRevision, "last", ArchiveMemberType.File, 0))], []);
        Run(new CabTestBuilder().Build(), profile, [],
            [new("new", ArchiveMemberType.File, 1)], (Input(1, first), first));
    }

    [Fact]
    public void New_files_form_one_CAB_folder_in_the_order_of_their_encoded_names()
    {
        byte[] alpha = "A"u8.ToArray(), zeta = "Z"u8.ToArray(), accented = "E"u8.ToArray();
        ArchiveTransformAddition[] additions =
        [
            new("zeta.txt", ArchiveMemberType.File, 2),
            new("é.txt", ArchiveMemberType.File, 3),
            new("Alpha.txt", ArchiveMemberType.File, 1),
        ];
        (ArchiveTransformInput, byte[])[] inputs =
        [(Input(1, alpha), alpha), (Input(2, zeta), zeta), (Input(3, accented), accented)];
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        foreach ((byte[] source, int oldFolders, ushort method) in new[]
        {
            (CabFixtures.B1().Build(), 3, (ushort)0),
            (new CabTestBuilder().Build(), 0, (ushort)0x1503),
        })
        {
            var written = Run(source, profile, [], additions, inputs);
            var parsed = CabTestParser.Parse(written.Bytes);
            Assert.Equal(oldFolders + 1, parsed.Folders.Length);
            Assert.Equal(method, parsed.Folders[^1].Method);
            Assert.Equal(["Alpha.txt", "zeta.txt", "é.txt"],
                parsed.Entries.Where(entry => entry.Folder == oldFolders).Select(entry => entry.TextName));
            Assert.Equal(3, written.Plan.Additions.Count);
            Assert.Single(written.Plan.EncodedFolders);
        }
    }

    [Fact]
    public void Zero_length_files_without_a_CAB_folder_are_attached_to_the_last_output_CAB_folder()
    {
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        byte[] withEmpties = CabFixtures.Empties().Build();
        var shortened = Run(withEmpties, profile,
            [new(ArchiveChangeKind.Delete,
                new(Hash(withEmpties), "e/data.txt", ArchiveMemberType.File, 0))], []);
        var shortenedCab = CabTestParser.Parse(shortened.Bytes);
        Assert.Equal(3, shortenedCab.Folders.Length);
        Assert.Equal(3, shortened.Plan.RequiredWitnesses.Count);
        Assert.Equal(["e/zero1.txt", "e/zero2.txt"], shortenedCab.Entries[^2..].Select(entry => entry.TextName));
        Assert.All(shortenedCab.Entries[^2..], entry =>
        {
            Assert.Equal((ushort)2, entry.Folder);
            Assert.Equal(40005u, entry.Offset);
            Assert.Equal(0u, entry.Length);
        });

        byte[] original = CabFixtures.B1().Build();
        var added = Run(original, profile, [],
            [new("z-empty", ArchiveMemberType.File, 2), new("a-empty", ArchiveMemberType.File, 1)],
            (Input(1, []), []), (Input(2, []), []));
        var addedCab = CabTestParser.Parse(added.Bytes);
        Assert.Equal(3, addedCab.Folders.Length);
        Assert.Equal(3, added.Plan.RequiredWitnesses.Count);
        Assert.Equal(["a-empty", "z-empty"], addedCab.Entries[^2..].Select(entry => entry.TextName));
        Assert.All(addedCab.Entries[^2..], entry =>
        {
            Assert.Equal((ushort)2, entry.Folder);
            Assert.Equal(40005u, entry.Offset);
        });

        byte[] dataAndEmpty = CabFixtures.DataAndEmpty().Build();
        var onlyEmpty = Run(dataAndEmpty, profile,
            [new(ArchiveChangeKind.Delete,
                new(Hash(dataAndEmpty), "d.txt", ArchiveMemberType.File, 0))], []);
        var emptyCab = CabTestParser.Parse(onlyEmpty.Bytes);
        Assert.Single(emptyCab.Folders);
        Assert.Empty(emptyCab.Folders[0].Blocks);
        Assert.Equal((ushort)0, emptyCab.Folders[0].Method);
        Assert.Equal((ushort)0, Assert.Single(emptyCab.Entries).Folder);
        Assert.Equal(0u, emptyCab.Entries[0].Offset);
    }

    [Fact]
    public void Zero_length_files_of_an_emptied_CAB_folder_join_a_re_encoded_last_CAB_folder()
    {
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        static ArchiveTransformEdit Delete(byte[] cabinet, string name) =>
            new(ArchiveChangeKind.Delete, new(Hash(cabinet), name, ArchiveMemberType.File, 0));

        // The emptied CAB folder follows the touched folder that becomes the last output folder.
        byte[] trailing = CabFixtures.Empties().Build();
        var after = Run(trailing, profile, [Delete(trailing, "e/data.txt"), Delete(trailing, "s/one.txt")], []);
        var afterCab = CabTestParser.Parse(after.Bytes);
        Assert.Equal(3, afterCab.Folders.Length);
        Assert.Equal(2, after.Plan.RequiredWitnesses.Count);
        Assert.Equal([@"s\two.txt", "e/zero1.txt", "e/zero2.txt"], afterCab.Entries[^3..].Select(entry => entry.TextName));
        Assert.All(afterCab.Entries[^2..], entry =>
        {
            Assert.Equal((ushort)2, entry.Folder);
            Assert.Equal(40000u, entry.Offset);
            Assert.Equal(0u, entry.Length);
        });

        // The emptied CAB folder precedes the touched folder that becomes the only output folder.
        byte[] leading = new CabTestBuilder()
            .AddFolder(0, CabTestBuilder.Block.Stored("0123456789"u8.ToArray()))
            .AddFolder(0, CabTestBuilder.Block.Stored("bbbbcccc"u8.ToArray()))
            .AddFile("a.txt", 0, 0, 10).AddFile("z.txt", 0, 10, 0)
            .AddFile("b.txt", 1, 0, 4).AddFile("c.txt", 1, 4, 4).Build();
        var single = Run(leading, profile, [Delete(leading, "a.txt"), Delete(leading, "b.txt")], []);
        var singleCab = CabTestParser.Parse(single.Bytes);
        Assert.Single(singleCab.Folders);
        Assert.Empty(single.Plan.RequiredWitnesses);
        Assert.Equal(["c.txt", "z.txt"], singleCab.Entries.Select(entry => entry.TextName));
        Assert.Equal((0u, 4u), (singleCab.Entries[0].Offset, singleCab.Entries[0].Length));
        Assert.Equal((4u, 0u), (singleCab.Entries[1].Offset, singleCab.Entries[1].Length));
    }

    [Fact]
    public void Untouched_files_keep_name_bytes_flag_attributes_date_and_time()
    {
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        byte[] addition = "new data"u8.ToArray();
        foreach (byte[] original in new[]
        {
            File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Names1252.cab")),
            new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([1]))
                .AddFile(new CabTestBuilder.Entry("invalid-date.txt"u8.ToArray(), 0, 0, 1,
                    Attributes: 0x27, Date: 0, Time: 0xFFFF)).Build(),
        })
        {
            var written = Run(original, profile, [], [new("new.txt", ArchiveMemberType.File, 1)],
                (Input(1, addition), addition));
            var before = CabTestParser.Parse(original);
            var after = CabTestParser.Parse(written.Bytes);
            Assert.Equal(before.Entries.Length + 1, after.Entries.Length);
            Assert.Equal(before.Folders.Length + 1, after.Folders.Length);
            for (int i = 0; i < before.Entries.Length; i++)
            {
                int length = 16 + before.Entries[i].Name.Length + 1;
                Assert.Equal(original.AsSpan(before.Entries[i].Start, length).ToArray(),
                    written.Bytes.AsSpan(after.Entries[i].Start, length).ToArray());
            }
            Assert.Equal(before.Folders[0].Blocks.Select(block => block.Payload),
                after.Folders[0].Blocks.Select(block => block.Payload));
        }
    }

    [Fact]
    public void A_renamed_file_gets_the_name_of_TryRename_and_keeps_everything_else()
    {
        byte[] original = new CabTestBuilder().AddFolder(0,
                CabTestBuilder.Block.Stored([1, 2, 3, 4]))
            .AddFile(new CabTestBuilder.Entry(Convert.FromHexString("636166E95C612E747874"), 0, 0, 1,
                Attributes: 0x21, Date: 0x1111, Time: 0x2222))
            .AddFile(new CabTestBuilder.Entry(Convert.FromHexString("636166E95C9E2E747874"), 0, 1, 1,
                Attributes: 0x22, Date: 0x3333, Time: 0x4444))
            .AddFile(new CabTestBuilder.Entry(Convert.FromHexString("7574665CC3A92E747874"), 0, 2, 1,
                Attributes: 0xA4, Date: 0x5555, Time: 0x6666))
            .AddFile(new CabTestBuilder.Entry("p/q.txt"u8.ToArray(), 0, 3, 1,
                Attributes: 0x27, Date: 0x7777, Time: 0x8888)).Build();
        string revision = Hash(original);
        var changed = Run(original, ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
            [new(ArchiveChangeKind.Rename, new(revision, "café/a.txt", ArchiveMemberType.File, 0),
                newName: "bar/a.txt"),
             new(ArchiveChangeKind.Rename, new(revision, "café/ž.txt", ArchiveMemberType.File, 0),
                newName: "bar/ž.txt"),
             new(ArchiveChangeKind.Rename, new(revision, "p/q.txt", ArchiveMemberType.File, 0),
                newName: "p/日本.txt")], []);
        var before = CabTestParser.Parse(original);
        var after = CabTestParser.Parse(changed.Bytes);
        Assert.Equal(Convert.FromHexString("6261725C612E747874"), after.Entries[0].Name);
        Assert.Equal(Convert.FromHexString("6261725C9E2E747874"), after.Entries[1].Name);
        Assert.Equal(before.Entries[2].Name, after.Entries[2].Name);
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes("p/日本.txt"), after.Entries[3].Name);
        for (int i = 0; i < before.Entries.Length; i++)
        {
            Assert.Equal(before.Entries[i].Date, after.Entries[i].Date);
            Assert.Equal(before.Entries[i].Time, after.Entries[i].Time);
            ushort expectedAttributes = i == 3 ? (ushort)(before.Entries[i].Attributes | 0x80) : before.Entries[i].Attributes;
            Assert.Equal(expectedAttributes, after.Entries[i].Attributes);
        }
        Assert.Single(changed.Plan.RequiredWitnesses);
        Assert.Empty(changed.Plan.EncodedFolders);
        Assert.Equal(before.Folders[0].Blocks[0].Payload, after.Folders[0].Blocks[0].Payload);
    }

    [Fact]
    public void A_touched_CAB_folder_keeps_method_and_window_and_is_decoded_once()
    {
        byte[] original = CabFixtures.B1().Build();
        string revision = Hash(original);
        byte[] replacement = "replacement in LZX"u8.ToArray();
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        using var source = new CountedSource(original);
        using var stage = new MemoryStream();
        var manifest = CabRewriteEngine.Rebuild(source, revision, profile, stage,
            [new(ArchiveChangeKind.Replace,
                new(revision, "l/two.bin", ArchiveMemberType.File, 0), inputId: 1)], [],
            [Input(1, replacement)], _ => new MemoryStream(replacement, false), Ct);
        byte[] output = stage.ToArray();
        var oldCab = CabTestParser.Parse(original);
        var newCab = CabTestParser.Parse(output);
        Assert.Equal((ushort)0x1003, oldCab.Folders[1].Method);
        Assert.Equal(oldCab.Folders[1].Method, newCab.Folders[1].Method);
        Assert.Equal(oldCab.Folders.Length, newCab.Folders.Length);
        Assert.InRange(source.MaximumOverlappingReads(), 1, 4);

        byte[] plain = [.. CabFixtureInputs.Lines(70000, 104), .. replacement];
        var payloads = new List<byte[]>();
        using (var expected = new MemoryStream(plain, writable: false))
            new CabLzxEncoder().Encode(16, CabLzxLevel.Best, expected, expected.Length,
                (data, _) => payloads.Add(data.ToArray()), Ct);
        Assert.Equal(payloads.Count, newCab.Folders[1].Blocks.Length);
        for (int i = 0; i < payloads.Count; i++)
            Assert.Equal(payloads[i], newCab.Folders[1].Blocks[i].Payload);
        var catalog = StrictCabCatalog.Read(new MemoryStream(output, false), Hash(output), Ct);
        Assert.Equal(manifest.Digest, StrictCabCatalog.Manifest(profile, catalog, Ct).Digest);
    }

    [Fact]
    public void One_encoder_serves_every_LZX_CAB_folder_of_a_call()
    {
        byte[] original = new CabTestBuilder()
            .AddFolder(0x1003, CabTestBuilder.Block.LzxRaw([1, 2, 3, 4], true))
            .AddFolder(0x1203, CabTestBuilder.Block.LzxRaw([5, 6, 7, 8], true))
            .AddFile("first.txt", 0, 0, 4)
            .AddFile("second.txt", 1, 0, 4).Build();
        string revision = Hash(original);
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        byte[] first = "first replacement"u8.ToArray();
        byte[] second = "second replacement"u8.ToArray();
        var firstEdit = new ArchiveTransformEdit(ArchiveChangeKind.Replace,
            new(revision, "first.txt", ArchiveMemberType.File, 0), inputId: 1);
        var secondEdit = new ArchiveTransformEdit(ArchiveChangeKind.Replace,
            new(revision, "second.txt", ArchiveMemberType.File, 0), inputId: 2);

        long Write(bool touchSecond)
        {
            ArchiveTransformEdit[] edits = touchSecond ? [firstEdit, secondEdit] : [firstEdit];
            ArchiveTransformInput[] inputs = touchSecond ? [Input(1, first), Input(2, second)] : [Input(1, first)];
            using var source = new MemoryStream(original, false);
            using var stage = new MemoryStream();
            long before = GC.GetAllocatedBytesForCurrentThread();
            var manifest = CabRewriteEngine.Rebuild(source, revision, profile, stage, edits, [], inputs,
                id => new MemoryStream(id == 1 ? first : second, false), Ct);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            byte[] written = stage.ToArray();
            var catalog = StrictCabCatalog.Read(new MemoryStream(written, false), Hash(written), Ct);
            Assert.Equal(manifest.Digest, StrictCabCatalog.Manifest(profile, catalog, Ct).Digest);
            Assert.Equal(2, catalog.Header.Folders.Count);
            return allocated;
        }

        long one = Write(touchSecond: false);
        long two = Write(touchSecond: true);
        TestContext.Current.TestOutputHelper?.WriteLine($"One touched LZX folder allocated {one:N0} bytes; two allocated {two:N0} bytes.");
        // The full encoder retains under 80 MiB (CabLzxEncoderTests). Another
        // constructor would add far more than the small per-folder allowance.
        Assert.InRange(two, 1, checked(one + 16L * 1024 * 1024));
    }

    [Fact]
    public void Stored_and_MSZIP_rebuilds_do_not_allocate_an_LZX_workspace()
    {
        byte[] content = "small stored and mszip input"u8.ToArray();
        foreach (var profile in new[]
        {
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored),
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: 2),
        })
        {
            using var stage = new MemoryStream();
            long before = GC.GetAllocatedBytesForCurrentThread();
            var manifest = CabRewriteEngine.Rebuild(null, null, profile, stage, [],
                [new("file.txt", ArchiveMemberType.File, 1)], [Input(1, content)],
                _ => new MemoryStream(content, false), Ct);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            byte[] written = stage.ToArray();
            var catalog = StrictCabCatalog.Read(new MemoryStream(written, false), Hash(written), Ct);
            Assert.Equal(manifest.Digest, StrictCabCatalog.Manifest(profile, catalog, Ct).Digest);
            Assert.InRange(allocated, 1, 16L * 1024 * 1024);
        }
    }

    [Fact]
    public void Raw_CAB_folders_are_byte_identical_and_their_witnesses_match()
    {
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        void Check(byte[] original, ArchiveTransformEdit[] edits,
            params (ArchiveTransformInput Grant, byte[] Bytes)[] inputs)
        {
            var (plan, bytes, result) = Run(original, profile, edits, [], inputs);
            var before = CabTestParser.Parse(original);
            var after = CabTestParser.Parse(bytes);
            foreach (var (output, witness) in plan.RequiredWitnesses)
            {
                int sourceIndex = plan.Folders[output].SourceFolder;
                var oldFolder = before.Folders[sourceIndex];
                var newFolder = after.Folders[output];
                Assert.Equal(oldFolder.Method, newFolder.Method);
                Assert.Equal(oldFolder.Reserve, newFolder.Reserve);
                Assert.Equal(oldFolder.Blocks.Length, newFolder.Blocks.Length);
                for (int i = 0; i < oldFolder.Blocks.Length; i++)
                {
                    var oldBlock = oldFolder.Blocks[i];
                    var newBlock = newFolder.Blocks[i];
                    Assert.Equal(original.AsSpan(oldBlock.Start, oldBlock.TotalBytes).ToArray(),
                        bytes.AsSpan(newBlock.Start, newBlock.TotalBytes).ToArray());
                }
                Assert.Equal(witness, result.Witnesses[output].Sha256);
            }
        }
        byte[] mixed = CabFixtures.B1().Build();
        string revision = Hash(mixed);
        var replacement = "different"u8.ToArray();
        Check(mixed, [new(ArchiveChangeKind.Replace,
            new(revision, "m/one.txt", ArchiveMemberType.File, 0), inputId: 1)],
            (Input(1, replacement), replacement));
        Check(mixed, [new(ArchiveChangeKind.Rename,
            new(revision, "m/one.txt", ArchiveMemberType.File, 0), newName: "m/renamed.txt")]);

        byte[] reserved = File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Reserve.cab"));
        Check(reserved, [new(ArchiveChangeKind.Rename,
            new(Hash(reserved), "one.txt", ArchiveMemberType.File, 0), newName: "other.txt")]);
    }

    [Fact]
    public void With_no_file_left_the_raw_CAB_folders_stay_and_without_them_the_header_alone()
    {
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        byte[] onlyEmpty = File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.OnlyEmpty.cab"));
        var one = Run(onlyEmpty, profile,
            [new(ArchiveChangeKind.Delete,
                new(Hash(onlyEmpty), "empty.txt", ArchiveMemberType.File, 0))], []);
        Assert.Equal(44, one.Bytes.Length);
        Assert.Single(one.Plan.RequiredWitnesses);
        Assert.Empty(one.Plan.Expected.Members);
        Assert.Single(CabTestParser.Parse(one.Bytes).Folders);

        byte[] mixed = CabFixtures.B1().Build();
        string revision = Hash(mixed);
        var source = StrictCabCatalog.Read(new MemoryStream(mixed, false), revision, Ct);
        var all = StrictCabCatalog.Manifest(profile, source, Ct).Members.Select(member =>
            new ArchiveTransformEdit(ArchiveChangeKind.Delete,
                new(revision, member.Name, member.Type, member.Occurrence))).ToArray();
        var none = Run(mixed, profile, all, []);
        Assert.Equal(36, none.Bytes.Length);
        Assert.Empty(none.Plan.Folders);

        byte[] reserve = Enumerable.Range(0, 40).Select(i => (byte)(i * 7)).ToArray();
        byte[] reserved = CabFixtures.B0().Reserve(40, 0, 0, reserve).Build();
        string reservedRevision = Hash(reserved);
        var retained = Run(reserved, profile,
            [new(ArchiveChangeKind.Delete,
                new(reservedRevision, "a.txt", ArchiveMemberType.File, 0)),
                new(ArchiveChangeKind.Delete,
                    new(reservedRevision, "b.txt", ArchiveMemberType.File, 0))], []);
        Assert.Equal(80, retained.Bytes.Length);
        var header = CabTestParser.Parse(retained.Bytes).Header;
        Assert.Equal((ushort)4, header.Flags);
        Assert.Equal(reserve, header.HeaderReserve);
        Assert.Equal((ushort)0, header.FolderCount);
        Assert.Equal((ushort)0, header.FileCount);
    }

    [Fact]
    public void A_header_reserve_setID_and_iCabinet_are_kept_and_a_signed_source_becomes_unsigned()
    {
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        byte[] reserve = Enumerable.Range(0, 40).Select(i => (byte)(i * 5)).ToArray();
        byte[] original = CabFixtures.B0().Reserve(40, 0, 0, reserve)
            .Field("setID", 0x1234).Field("iCabinet", 7).Build();
        byte[] newFile = "new contents"u8.ToArray();
        var updated = Run(original, profile,
            [new(ArchiveChangeKind.Replace,
                new(Hash(original), "a.txt", ArchiveMemberType.File, 0), inputId: 1)], [],
            (Input(1, newFile), newFile));
        var retained = CabTestParser.Parse(updated.Bytes).Header;
        Assert.Equal((ushort)4, retained.Flags);
        Assert.Equal(reserve, retained.HeaderReserve);
        Assert.Equal((ushort)0x1234, retained.SetId);
        Assert.Equal((ushort)7, retained.Index);

        byte[] signed = CabFixtures.Signed();
        var unsigned = Run(signed, profile,
            [new(ArchiveChangeKind.Rename,
                new(Hash(signed), "a.txt", ArchiveMemberType.File, 0), newName: "renamed.txt")], []);
        var parsed = CabTestParser.Parse(unsigned.Bytes).Header;
        Assert.True(unsigned.Plan.RemovesSignature);
        Assert.Equal((ushort)0, parsed.Flags);
        Assert.Empty(parsed.HeaderReserve);
        Assert.Equal(unsigned.Bytes.Length, parsed.CabinetLength);
    }

    [Fact]
    public void A_CAB_folder_without_checksums_is_encoded_with_them_and_raw_folders_keep_none()
    {
        byte[] original = CabFixtures.B1().Build();
        foreach (var folder in CabTestParser.Parse(original).Folders)
            foreach (var block in folder.Blocks)
                BinaryPrimitives.WriteUInt32LittleEndian(original.AsSpan(block.Start), 0);
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var changed = Run(original, profile,
            [new(ArchiveChangeKind.Delete,
                new(Hash(original), "m/one.txt", ArchiveMemberType.File, 0))], []);
        var output = CabTestParser.Parse(changed.Bytes);
        Assert.True(changed.Plan.Facts.ReencodesBlocksWithoutChecksum);
        Assert.All(output.Folders[0].Blocks, block => Assert.NotEqual(0u, block.Checksum));
        Assert.Equal(0, changed.Catalog.Witnesses[0].BlocksWithoutChecksum);
        Assert.Equal(0, changed.Catalog.Witnesses[0].IncorrectZeroChecksums);
        for (int folder = 1; folder < output.Folders.Length; folder++)
        {
            Assert.All(output.Folders[folder].Blocks, block => Assert.Equal(0u, block.Checksum));
            Assert.Equal(output.Folders[folder].Blocks.Length,
                changed.Catalog.Witnesses[folder].BlocksWithoutChecksum);
        }
    }

    [Fact]
    public void A_replaced_file_follows_the_attribute_table_of_FORMAT_A_6()
    {
        byte[] old = "old"u8.ToArray();
        byte[] original = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored(old))
            .AddFile(new CabTestBuilder.Entry([0x63, 0x61, 0x66, 0xE9, 0x2E, 0x74, 0x78, 0x74],
                0, 0, 3, 0x61, Date: 0x0021, Time: 0x0001)).Build();
        byte[] replacement = "replacement"u8.ToArray();
        string revision = Hash(original);
        var key = new ArchiveMemberKey(revision, "café.txt", ArchiveMemberType.File, 0);
        var captured = new ArchiveTransformInput(1, replacement.Length, Hash(replacement),
            new DateTimeOffset(2026, 1, 15, 12, 34, 56, TimeSpan.Zero),
            localOffsetMinutes: 60, dosAttributes: 0x02);
        var withAttributes = Run(original, ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
            [new(ArchiveChangeKind.Replace, key, inputId: 1)], [], (captured, replacement));
        var first = Assert.Single(CabTestParser.Parse(withAttributes.Bytes).Entries);
        Assert.Equal((ushort)0x42, first.Attributes);
        Assert.Equal(Convert.FromHexString("636166E92E747874"), first.Name);
        Assert.Equal(withAttributes.Plan.Entries[0].Date, first.Date);
        Assert.Equal(withAttributes.Plan.Entries[0].Time, first.Time);

        byte[] secondSource = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored(old))
            .AddFile("old.txt", 0, 0, 3, 0x43).Build();
        var withoutAttributes = Run(secondSource,
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
            [new(ArchiveChangeKind.Replace,
                new(Hash(secondSource), "old.txt", ArchiveMemberType.File, 0), inputId: 1)], [],
            (Input(1, replacement), replacement));
        Assert.Equal((ushort)0x63,
            Assert.Single(CabTestParser.Parse(withoutAttributes.Bytes).Entries).Attributes);
    }

    [Fact]
    public void A_source_that_is_not_the_assessed_one_is_SourceChanged_before_catalog_reads()
    {
        byte[] original = CabFixtures.B1().Build();
        using var counted = new CountedSource(original);
        using var stage = new MemoryStream();
        var error = Assert.Throws<ArchiveWriteException>(() => CabRewriteEngine.Rebuild(counted,
            Hash([1]), ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
            stage, [], [], [], _ => throw new InvalidOperationException(), Ct));
        Assert.Equal(ArchiveWriteReason.SourceChanged, error.Reason);
        Assert.Equal(original.Length, counted.ReadBytes);
        Assert.Equal(0, stage.Length);
    }

    [Fact]
    public void Touching_every_CAB_folder_reads_each_from_its_own_files()
    {
        // CABW W-07: each source CAB folder's file range comes from one prefix sum. Five stored CAB folders of 1, 3, 2, 4 and
        // 2 files; deleting the first file of every folder decodes each folder again from its own range.
        var builder = new CabTestBuilder();
        int[] sizes = [1, 3, 2, 4, 2];
        var expected = new List<(string Name, byte[] Bytes)>();
        for (ushort folder = 0; folder < sizes.Length; folder++)
        {
            byte[] data = CabFixtureInputs.Lines(100 * sizes[folder], (ulong)folder + 1);
            builder.AddFolder(0, CabTestBuilder.Block.Stored(data));
            for (int file = 0; file < sizes[folder]; file++)
            {
                string name = $"f{folder}-{file}.txt";
                builder.AddFile(name, folder, (uint)(100 * file), 100);
                expected.Add((name, data[(100 * file)..(100 * file + 100)]));
            }
        }
        byte[] original = builder.Build();
        string revision = Hash(original);
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var deleted = Enumerable.Range(0, sizes.Length).Select(folder => $"f{folder}-0.txt").ToArray();
        using var stage = new MemoryStream();
        CabRewriteEngine.Rebuild(new MemoryStream(original, writable: false), revision, profile, stage,
            deleted.Select(name => new ArchiveTransformEdit(ArchiveChangeKind.Delete, new(revision, name, ArchiveMemberType.File, 0))).ToArray(),
            [], [], _ => throw new InvalidOperationException(), Ct);
        byte[] rebuilt = stage.ToArray();
        var catalog = StrictCabCatalog.Read(new MemoryStream(rebuilt, writable: false), Hash(rebuilt), Ct);
        var kept = expected.Where(file => !deleted.Contains(file.Name)).ToArray();
        Assert.Equal(kept.Select(file => file.Name), catalog.Files.Select(file => file.Name));
        Assert.Equal(kept.Select(file => Hash(file.Bytes)), catalog.Files.Select(file => file.Sha256));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Ninety_six_MiB_of_zeros_packed_with_LZX_pass_FileCat_s_own_expansion_check(int level)
    {
        // CABW-Q1: FileCat's LZX output of zeros at window 15 holds about 1,000.55 output bytes per payload byte, at the
        // decoder's expansion limit of 1,000 that applies after 64 MiB (MemberLimits.RatioAfter, an integer division).
        // A cabinet FileCat packs from 96 MiB of zeros must read back through its own strict catalog at both levels;
        // an encoder change that compresses zeros further would make Pack fail its own verification.
        byte[] zeros = new byte[96 << 20];
        var input = new ArchiveTransformInput(1, zeros.Length, Hash(zeros), new ArchiveTimestamp(1700000000, 0));
        using var stage = new MemoryStream();
        CabRewriteEngine.Rebuild(null, null, ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 15, level), stage, [],
            [new ArchiveTransformAddition("zeros.bin", ArchiveMemberType.File, 1)], [input],
            _ => new MemoryStream(zeros, writable: false), Ct);
        byte[] cabinet = stage.ToArray();
        var catalog = StrictCabCatalog.Read(new MemoryStream(cabinet, writable: false), Hash(cabinet), Ct);
        Assert.Equal(zeros.Length, Assert.Single(catalog.Files).Length);
        TestContext.Current.TestOutputHelper?.WriteLine(FormattableString.Invariant(
            $"Level {level}: {cabinet.Length:N0} bytes, {(double)zeros.Length / cabinet.Length:F2} bytes out per byte of cabinet."));
    }

    [Fact]
    public void A_source_that_changes_after_step_1_is_SourceChanged_where_it_is_read_again()
    {
        // Plan §5.7.3 step 4 (CABW-Q5): step 1 proved the source equal to the assessed revision. When it changes before
        // step 4 reads it again, by an early end where an untouched CAB folder is copied raw, or by damage in a CAB
        // folder that a change decodes, the result is SourceChanged, never a worker that fails with the read's error.
        byte[] original = CabFixtures.B1().Build();
        string revision = Hash(original);
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var first = CabTestParser.Parse(original).Folders[0].Blocks[0];

        // A rename keeps every CAB folder raw; the source ends inside the first data record once the tables are written.
        using (var source = new SwitchingSource(original))
        using (var stage = new FirstWriteStage(() => source.Truncate(first.Start + 4)))
        {
            var error = Assert.Throws<ArchiveWriteException>(() => CabRewriteEngine.Rebuild(source, revision, profile, stage,
                [new(ArchiveChangeKind.Rename, new(revision, "m/one.txt", ArchiveMemberType.File, 0), newName: "m/renamed.txt")],
                [], [], _ => throw new InvalidOperationException(), Ct));
            Assert.True(stage.Written);
            Assert.Equal(ArchiveWriteReason.SourceChanged, error.Reason);
        }

        // Deleting m/two.txt decodes CAB folder 1 (MSZIP) again; a payload byte of its first block has changed since,
        // so that block's checksum no longer matches.
        using (var source = new SwitchingSource(original))
        using (var stage = new FirstWriteStage(() => source.Flip(first.Start + 8)))
        {
            var error = Assert.Throws<ArchiveWriteException>(() => CabRewriteEngine.Rebuild(source, revision, profile, stage,
                [new(ArchiveChangeKind.Delete, new(revision, "m/two.txt", ArchiveMemberType.File, 0))],
                [], [], _ => throw new InvalidOperationException(), Ct));
            Assert.True(stage.Written);
            Assert.Equal(ArchiveWriteReason.SourceChanged, error.Reason);
        }
    }

    /// <summary>A read-only source whose bytes can change, or that can end early, between two reads.</summary>
    private sealed class SwitchingSource(byte[] original) : Stream
    {
        private readonly byte[] bytes = (byte[])original.Clone();
        private long length = original.Length, position;
        internal void Truncate(long newLength) => length = newLength;
        internal void Flip(int at) => bytes[at] ^= 1;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => position; set => position = value; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = (int)Math.Clamp(length - position, 0, count);
            bytes.AsSpan((int)position, read).CopyTo(buffer.AsSpan(offset));
            position += read;
            return read;
        }
        public override long Seek(long offset, SeekOrigin origin) => position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => position + offset,
            _ => length + offset,
        };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A stage that runs an action before its first write: the tables of step 3 come just before step 4.</summary>
    private sealed class FirstWriteStage(Action beforeFirstWrite) : MemoryStream
    {
        internal bool Written { get; private set; }
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!Written) { Written = true; beforeFirstWrite(); }
            base.Write(buffer, offset, count);
        }
        public override void WriteByte(byte value)
        {
            if (!Written) { Written = true; beforeFirstWrite(); }
            base.WriteByte(value);
        }
    }

    [Fact]
    public void A_raw_copy_that_differs_from_its_witness_is_SourceChanged()
    {
        byte[] original = CabFixtures.B1().Build();
        string revision = Hash(original);
        using var baseline = new CountedSource((byte[])original.Clone());
        Assert.Equal(revision, ArchiveAssessmentWorker.PhysicalDigest(baseline, Ct));
        _ = StrictCabCatalog.Read(baseline, revision, Ct);
        int beforeRawCopy = baseline.Reads.Count;
        byte[] changed = (byte[])original.Clone();
        int payloadAt = CabTestParser.Parse(changed).Folders[0].Blocks[0].Start + 8;
        using var source = new CountedSource(changed);
        bool switched = false;
        source.BeforeTopLevelRead = () =>
        {
            if (!switched && source.Reads.Count == beforeRawCopy)
            { changed[payloadAt] ^= 1; switched = true; }
        };
        using var stage = new MemoryStream();
        var error = Assert.Throws<ArchiveWriteException>(() => CabRewriteEngine.Rebuild(source,
            revision, ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3), stage,
            [new(ArchiveChangeKind.Rename,
                new(revision, "m/one.txt", ArchiveMemberType.File, 0), newName: "m/renamed.txt")],
            [], [], _ => throw new InvalidOperationException(), Ct));
        Assert.True(switched);
        Assert.Equal(ArchiveWriteReason.SourceChanged, error.Reason);
    }

    [Fact]
    public void Cancellation_is_seen_between_stored_blocks_and_leaves_the_stage_for_its_caller()
    {
        byte[] payload = CabFixtureInputs.Lines(200000);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var stage = new MemoryStream();
        Assert.ThrowsAny<OperationCanceledException>(() => CabRewriteEngine.Rebuild(null, null,
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), stage, [],
            [new("large.bin", ArchiveMemberType.File, 1)], [Input(1, payload)],
            _ => new CancelAfterFirstRead(payload, stop), stop.Token));
        Assert.True(stage.CanWrite);
        Assert.True(stage.Length > 36);
    }

    [Fact]
    public void Cancellation_is_seen_between_LZX_blocks_and_leaves_the_stage_for_its_caller()
    {
        byte[] payload = CabFixtureInputs.Lines(4 * CabFormat.FrameBytes);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var stage = new CancelOnCabBlockWriteStream(stop);
        Assert.ThrowsAny<OperationCanceledException>(() => CabRewriteEngine.Rebuild(null, null,
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2), stage, [],
            [new("large.bin", ArchiveMemberType.File, 1)], [Input(1, payload)],
            _ => new MemoryStream(payload, false), stop.Token));
        Assert.True(stop.IsCancellationRequested);
        Assert.True(stage.CanWrite);
        Assert.True(stage.Length > 70); // The caller owns the partial CAB stage.
    }

    [Fact]
    public void LZX_cabinets_of_every_window_and_level_pass_the_strict_catalog()
    {
        byte[] content = CabFixtureInputs.Lines(32769);
        byte[] tail = "tail"u8.ToArray();
        for (int window = 15; window <= 21; window++)
        for (int level = 2; level <= 3; level++)
        {
            var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, window, level);
            var written = Run(null, profile, [],
                [new("a.bin", ArchiveMemberType.File, 1),
                    new("z.bin", ArchiveMemberType.File, 2)],
                (Input(1, content), content), (Input(2, tail), tail));
            Assert.Equal((ushort)(3 | (window << 8)),
                Assert.Single(CabTestParser.Parse(written.Bytes).Folders).Method);
            Assert.Equal(0, Assert.Single(written.Catalog.Witnesses).IncorrectZeroChecksums);
        }
    }

    [Fact]
    public void The_source_is_read_in_at_most_four_passes_and_each_input_once_per_alias()
    {
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        byte[] original = CabFixtures.B1().Build();
        byte[] replacement = "replacement"u8.ToArray();
        byte[] addition = "added"u8.ToArray();
        using var source = new CountedSource(original);
        var opened = new List<CountedSource>();
        using var stage = new MemoryStream();
        var manifest = CabRewriteEngine.Rebuild(source, Hash(original), profile, stage,
            [new(ArchiveChangeKind.Replace,
                new(Hash(original), "m/one.txt", ArchiveMemberType.File, 0), inputId: 1)],
            [new("u.txt", ArchiveMemberType.File, 2),
                new("v.txt", ArchiveMemberType.File, 2)],
            [Input(1, replacement), Input(2, addition)], id =>
            {
                var stream = new CountedSource(id == 1 ? replacement : addition);
                opened.Add(stream);
                return stream;
            }, Ct);
        Assert.Equal([replacement.Length, addition.Length, addition.Length],
            opened.Select(stream => (int)stream.ReadBytes));
        Assert.Equal(0, source.Reads[0].At);
        Assert.InRange(source.Reads[0].Requested, 1, original.Length);
        Assert.True(source.MaximumOverlappingReads() <= 4);
        Assert.True(source.RequestedBytes <= 4L * original.Length);
        byte[] bytes = stage.ToArray();
        Assert.Equal(manifest.Digest, StrictCabCatalog.Manifest(profile,
            StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct), Ct).Digest);

        byte[] many = CabFixtures.Folders1024().Build();
        using var manySource = new CountedSource(many);
        using var manyStage = new MemoryStream();
        CabRewriteEngine.Rebuild(manySource, Hash(many), profile, manyStage,
            [new(ArchiveChangeKind.Rename,
                new(Hash(many), "f0001", ArchiveMemberType.File, 0), newName: "renamed")],
            [], [], _ => throw new InvalidOperationException(), Ct);
        Assert.True(manySource.MaximumOverlappingReads() <= 4);
        Assert.True(manySource.RequestedBytes <= 4L * many.Length);
    }

    [Fact]
    public void Stored_and_LZX_results_are_identical_on_every_platform()
    {
        byte[] content = CabFixtureInputs.Lines(100000);
        byte[] tail = "deterministic tail"u8.ToArray();
        var stored = Run(null, ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), [],
            [new("z.txt", ArchiveMemberType.File, 2),
                new("a.bin", ArchiveMemberType.File, 1)],
            (Input(1, content), content), (Input(2, tail), tail));
        byte[] original = CabFixtures.B1().Build();
        var lzx = Run(original, ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3),
            [new(ArchiveChangeKind.Replace,
                new(Hash(original), "l/two.bin", ArchiveMemberType.File, 0), inputId: 1)], [],
            (Input(1, content), content));
        Assert.Equal("903560C59174A085CE169E1A24F0E9C750D2034D27C01AC6DF5884C27B7A37D9",
            Hash(stored.Bytes));
        Assert.Equal("76CB73F0DA16C600E217AC796D519F6637800AC7B2F6C8427F2967D1B1E9B900",
            Hash(lzx.Bytes));
    }

    private sealed class CountedSource(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        internal long ReadBytes { get; private set; }
        internal long RequestedBytes { get; private set; }
        internal List<(int At, int Requested)> Reads { get; } = [];
        internal Action? BeforeTopLevelRead { get; set; }
        private int depth;
        private void Record(long at, int requested, int read)
        {
            int bounded = checked((int)Math.Min(requested, Length - at));
            Reads.Add((checked((int)at), bounded));
            RequestedBytes += bounded;
            ReadBytes += read;
        }
        internal int MaximumOverlappingReads()
        {
            var edges = new int[checked((int)Length + 1)];
            foreach (var (at, requested) in Reads)
            {
                edges[at]++;
                edges[at + requested]--;
            }
            int current = 0, maximum = 0;
            foreach (int edge in edges) maximum = Math.Max(maximum, current += edge);
            return maximum;
        }
        public override int Read(Span<byte> buffer)
        {
            if (depth == 0) BeforeTopLevelRead?.Invoke();
            long at = Position;
            depth++;
            int read;
            try { read = base.Read(buffer); }
            finally { depth--; }
            if (depth == 0) Record(at, buffer.Length, read);
            return read;
        }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (depth == 0) BeforeTopLevelRead?.Invoke();
            long at = Position;
            depth++;
            int read;
            try { read = base.Read(buffer, offset, count); }
            finally { depth--; }
            if (depth == 0) Record(at, count, read);
            return read;
        }
    }

    private sealed class CancelAfterFirstRead(byte[] bytes, CancellationTokenSource stop)
        : MemoryStream(bytes, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = base.Read(buffer, offset, count);
            if (read > 0) stop.Cancel();
            return read;
        }
    }

    private sealed class CancelOnCabBlockWriteStream(CancellationTokenSource stop) : MemoryStream
    {
        private bool canceled;
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            base.Write(buffer);
            // The table is shorter than 70 bytes for the single-file fixture.
            // The first eight-byte CFDATA header is the first such write after it.
            if (!canceled && buffer.Length == CabFormat.DataHeaderBytes && Position > 64)
            {
                canceled = true;
                stop.Cancel();
            }
        }
    }

    [Theory]
    [InlineData(ArchiveCabMethod.Stored)]
    [InlineData(ArchiveCabMethod.Mszip)]
    public void Creation_streams_inputs_into_a_strict_cabinet(ArchiveCabMethod method)
    {
        byte[] a = CabFixtureInputs.Lines(40000), b = "second"u8.ToArray();
        var profile = ArchiveWriteProfile.ForCab(method, level: method == ArchiveCabMethod.Mszip ? 2 : 0);
        var inputs = new[] { Input(1, a), Input(2, b) };
        var additions = new[] { new ArchiveTransformAddition("b.txt", ArchiveMemberType.File, 2),
            new ArchiveTransformAddition("a.txt", ArchiveMemberType.File, 1) };
        using var stage = new MemoryStream();
        var manifest = CabRewriteEngine.Rebuild(null, null, profile, stage, [], additions, inputs,
            id => new MemoryStream(id == 1 ? a : b, writable: false), Ct);
        byte[] result = stage.ToArray();
        var catalog = StrictCabCatalog.Read(new MemoryStream(result, false), Hash(result), Ct);
        Assert.Equal(manifest.Digest, StrictCabCatalog.Manifest(profile, catalog, Ct).Digest);
        Assert.Equal(["a.txt", "b.txt"], catalog.Files.Select(file => file.Name));
        Assert.Equal([Hash(a), Hash(b)], catalog.Files.Select(file => file.Sha256));
    }

    [Fact]
    public void Updating_a_mixed_cabinet_reencodes_one_folder_and_copies_two_raw()
    {
        byte[] original = CabFixtures.B1().Build();
        string revision = Hash(original);
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var source = StrictCabCatalog.Read(new MemoryStream(original, false), revision, Ct);
        var old = StrictCabCatalog.Manifest(profile, source, Ct).Members[0];
        byte[] replacement = "changed content"u8.ToArray();
        var edits = new[] { new ArchiveTransformEdit(ArchiveChangeKind.Replace,
            new(revision, old.Name, old.Type, old.Occurrence), inputId: 1) };
        using var stage = new MemoryStream();
        var manifest = CabRewriteEngine.Rebuild(new MemoryStream(original, false), revision, profile, stage, edits, [],
            [Input(1, replacement)], _ => new MemoryStream(replacement, false), Ct);
        byte[] result = stage.ToArray();
        var actual = StrictCabCatalog.Read(new MemoryStream(result, false), Hash(result), Ct);
        Assert.Equal(manifest.Digest, StrictCabCatalog.Manifest(profile, actual, Ct).Digest);
        Assert.NotEqual(source.Witnesses[0].Sha256, actual.Witnesses[0].Sha256);
        Assert.Equal(source.Witnesses[1].Sha256, actual.Witnesses[1].Sha256);
        Assert.Equal(source.Witnesses[2].Sha256, actual.Witnesses[2].Sha256);
        Assert.Equal(Hash(replacement), actual.Files[0].Sha256);
    }

    [Fact]
    public void LZX_creation_and_touched_folder_use_bounded_decodable_blocks()
    {
        byte[] payload = CabFixtureInputs.Lines(4 * 32768 + 5);
        var creation = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 16, 3);
        using var first = new MemoryStream();
        var created = CabRewriteEngine.Rebuild(null, null, creation, first, [],
            [new("content", ArchiveMemberType.File, 1)], [Input(1, payload)],
            _ => new MemoryStream(payload, false), Ct);
        byte[] createdBytes = first.ToArray();
        var firstCatalog = StrictCabCatalog.Read(new MemoryStream(createdBytes, false), Hash(createdBytes), Ct);
        Assert.Equal(created.Digest, StrictCabCatalog.Manifest(creation, firstCatalog, Ct).Digest);
        Assert.Equal(5, firstCatalog.Header.Folders[0].CCFData);

        byte[] original = CabFixtures.B1().Build();
        string revision = Hash(original);
        var preserve = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var catalog = StrictCabCatalog.Read(new MemoryStream(original, false), revision, Ct);
        var old = StrictCabCatalog.Manifest(preserve, catalog, Ct).Members[3];
        byte[] replacement = "new LZX content"u8.ToArray();
        using var stage = new MemoryStream();
        var manifest = CabRewriteEngine.Rebuild(new MemoryStream(original, false), revision, preserve, stage,
            [new(ArchiveChangeKind.Replace, new(revision, old.Name, old.Type, old.Occurrence), inputId: 1)], [],
            [Input(1, replacement)], _ => new MemoryStream(replacement, false), Ct);
        byte[] output = stage.ToArray();
        var rewritten = StrictCabCatalog.Read(new MemoryStream(output, false), Hash(output), Ct);
        Assert.Equal(manifest.Digest, StrictCabCatalog.Manifest(preserve, rewritten, Ct).Digest);
        Assert.Equal(catalog.Witnesses[0].Sha256, rewritten.Witnesses[0].Sha256);
        Assert.NotEqual(catalog.Witnesses[1].Sha256, rewritten.Witnesses[1].Sha256);
        Assert.Equal(catalog.Witnesses[2].Sha256, rewritten.Witnesses[2].Sha256);
    }

    [Fact]
    public void Changed_input_is_refused_after_planning()
    {
        byte[] expected = "expected"u8.ToArray();
        using var stage = new MemoryStream();
        var error = Assert.Throws<ArchiveWriteException>(() => CabRewriteEngine.Rebuild(null, null,
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), stage, [],
            [new("file", ArchiveMemberType.File, 1)], [Input(1, expected)],
            _ => new MemoryStream("different"u8.ToArray(), false), Ct));
        Assert.Equal(ArchiveWriteReason.SourceChanged, error.Reason);
    }

    [Fact]
    public async Task Confined_worker_rederives_the_plan_and_matches_the_parent_receipt()
    {
        byte[] original = CabFixtures.B1().Build();
        string revision = Hash(original);
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var catalog = StrictCabCatalog.Read(new MemoryStream(original, false), revision, Ct);
        var assessed = new ArchiveAssessment(StrictCabCatalog.Manifest(profile, catalog, Ct), revision, original.Length, revision)
        { FolderWitnesses = catalog.Witnesses };
        var old = assessed.Manifest.Members[0];
        byte[] replacement = "worker replacement"u8.ToArray();
        var plan = ArchiveCabTransformPlan.Create(profile, assessed, [Input(81, replacement)],
            [new(ArchiveChangeKind.Replace, new(revision, old.Name, old.Type, old.Occurrence), inputId: 81)], [], Ct);
        var invocation = ArchiveTransformWire.Prepare(plan, Ct);
        using var stage = new MemoryStream();
        var receipt = await new ArchiveTransformClient((nonce, _) =>
            ArchiveAssessmentClientTests.Child.Start(nonce, "archive-transform")).RebuildAsync(invocation, stage,
            () => new MemoryStream(original, false), id =>
            {
                Assert.Equal(81, id);
                return new MemoryStream(replacement, false);
            }, Ct);
        Assert.Equal(plan.Expected.Digest, receipt.ManifestDigest);
        Assert.Equal(stage.Length, receipt.Length);
        byte[] bytes = stage.ToArray();
        Assert.Equal(plan.Expected.Digest, StrictCabCatalog.Manifest(profile,
            StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct), Ct).Digest);
    }

    [Fact]
    public async Task Fresh_verifier_accepts_a_created_encoded_folder_with_parent_proof()
    {
        byte[] payload = CabFixtureInputs.Lines(40000);
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: 2);
        var plan = ArchiveCabTransformPlan.Create(profile, null, [Input(7, payload)], [],
            [new("file.bin", ArchiveMemberType.File, 7)], Ct);
        var invocation = ArchiveTransformWire.Prepare(plan, Ct);
        using var stage = new MemoryStream();
        await new ArchiveTransformClient((nonce, _) => ArchiveAssessmentClientTests.Child.Start(nonce, "archive-transform"))
            .RebuildAsync(invocation, stage, () => throw new InvalidOperationException(),
                _ => new MemoryStream(payload, false), Ct);
        byte[] bytes = stage.ToArray();
        var verified = await new ArchiveVerificationClient((nonce, _) =>
            ArchiveAssessmentClientTests.Child.Start(nonce, "archive-verify")).VerifyAsync(
            new("stage", bytes.Length, Hash(bytes)), plan.Expected, () => new MemoryStream(bytes, false), Ct,
            requiredWitnesses: plan.RequiredWitnesses, encodedFolders: plan.EncodedFolders,
            cabProof: ArchiveCabVerificationProof.ForTransform(null, []));
        Assert.Equal(plan.Expected.Digest, verified.ManifestDigest);
    }
}
