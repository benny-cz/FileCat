using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

// TESTS.md §5.5: every operation refusal asserts that the planner wrote no log line. The log destination is
// process-wide, so the class runs in the collection whose cases run on their own (no other class writes to the log
// meanwhile). Running alone also keeps the shared worker queue of the two assessment cases uncontended, which is what
// the archive worker integration collection is for.
[Collection(nameof(RootDiagnosticsCollection))]
public sealed partial class ArchiveCabTransformPlanTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static ArchiveTransformInput Input(int id, byte[] bytes) =>
        new(id, bytes.Length, Hash(bytes), new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private static ArchiveWriteProfile Preserve => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
    private static ArchiveAssessment Source(byte[] bytes)
    {
        string revision = Hash(bytes);
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), revision, Ct);
        return new(StrictCabCatalog.Manifest(Preserve, catalog, Ct), revision, bytes.Length, revision)
        { FolderWitnesses = catalog.Witnesses };
    }
    private static ArchiveMemberKey Key(ArchiveAssessment source, string name)
    {
        var member = Assert.Single(source.Manifest.Members, item => item.Name == name);
        return new(source.CatalogRevision, member.Name, member.Type, member.Occurrence);
    }
    private static ArchiveTransformEdit Delete(ArchiveAssessment source, string name) =>
        new(ArchiveChangeKind.Delete, Key(source, name));
    private static ArchiveTransformEdit Rename(ArchiveAssessment source, string name, string renamed) =>
        new(ArchiveChangeKind.Rename, Key(source, name), newName: renamed);
    private static ArchiveTransformEdit Replace(ArchiveAssessment source, string name, int inputId) =>
        new(ArchiveChangeKind.Replace, Key(source, name), inputId: inputId);

    [Fact]
    public void Creation_sorts_encoded_names_and_derives_set_id_from_content()
    {
        byte[] a = "alpha"u8.ToArray(), z = "zulu"u8.ToArray();
        var plan = ArchiveCabTransformPlan.Create(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), null,
            [Input(1, z), Input(2, a)], [],
            [new("z.txt", ArchiveMemberType.File, 1), new("a.txt", ArchiveMemberType.File, 2)], Ct);
        Assert.Equal(["a.txt", "z.txt"], plan.Expected.Members.Select(member => member.Name));
        Assert.Single(plan.Folders); Assert.False(plan.Folders[0].Raw);
        Assert.Equal(9, plan.Folders[0].UncompressedBytes);
        Assert.Equal([0], plan.EncodedFolders);
        Assert.Empty(plan.RequiredWitnesses);
        Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(SHA256.HashData(Convert.FromHexString(plan.Expected.ContentDigest))),
            plan.Header.SetId);
        Assert.Equal(0, plan.Header.ICabinet);
        Assert.True(ArchiveCabTransformPlan.OutputBound(plan) >= 1024);

        using var stage = new MemoryStream();
        var writer = new CabArchiveWriter(stage, plan.Header, plan.FolderEntries, plan.Entries, null, Ct);
        writer.WriteTables(); writer.BeginFolder(0);
        writer.WriteBlock([.. a, .. z], a.Length + z.Length);
        writer.EndFolder(); writer.Complete();
        byte[] bytes = stage.ToArray();
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, false), Hash(bytes), Ct);
        var actual = StrictCabCatalog.Manifest(plan.Expected.Profile, catalog, Ct);
        Assert.Equal(plan.Expected.Digest, actual.Digest);
    }

    [Fact]
    public void Empty_files_get_one_folder_without_data_and_no_files_get_no_folder()
    {
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored);
        var none = ArchiveCabTransformPlan.Create(profile, null, [], [], [], Ct);
        Assert.Empty(none.Folders); Assert.Empty(none.Entries);
        var empty = ArchiveCabTransformPlan.Create(profile, null, [Input(1, [])], [],
            [new("empty", ArchiveMemberType.File, 1)], Ct);
        Assert.Single(empty.Folders);
        Assert.Equal(0, empty.Folders[0].UncompressedBytes);
        Assert.Equal(0, empty.FolderEntries[0].PlannedBlocks);
        Assert.Equal(0u, empty.Entries[0].UoffFolderStart);
    }

    [Fact]
    public async Task An_untouched_source_is_raw_and_a_replacement_reencodes_only_its_folder()
    {
        byte[] bytes = CabFixtures.B1().Build();
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var source = await Assess(bytes, profile);
        var untouched = ArchiveCabTransformPlan.Create(profile, source, [], [], [], Ct);
        Assert.Equal(3, untouched.Folders.Count);
        Assert.All(untouched.Folders, folder => Assert.True(folder.Raw));
        Assert.Equal(3, untouched.RequiredWitnesses.Count);
        Assert.Empty(untouched.EncodedFolders);

        var old = source.Manifest.Members[0];
        var edit = new ArchiveTransformEdit(ArchiveChangeKind.Replace,
            new(source.CatalogRevision, old.Name, old.Type, old.Occurrence), inputId: 1);
        var changed = ArchiveCabTransformPlan.Create(profile, source, [Input(1, "new"u8.ToArray())], [edit], [], Ct);
        Assert.False(changed.Folders[0].Raw);
        Assert.True(changed.Folders[1].Raw); Assert.True(changed.Folders[2].Raw);
        Assert.Equal([0], changed.EncodedFolders);
        Assert.Equal(2, changed.RequiredWitnesses.Count);
        Assert.Equal(Hash("new"u8.ToArray()), changed.Expected.Members[0].Sha256);
        Assert.Equal(2, changed.Facts.RawFolders);
        Assert.Equal(1, changed.Facts.ReencodedFolders);
        Assert.True(changed.Facts.ReencodedBytes > 0);
    }

    [Fact]
    public async Task Reserved_data_refuses_a_reencoded_folder_before_output_work()
    {
        byte[] bytes = CabFixtures.B0().Reserve(40, 2, 5).Build();
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var source = await Assess(bytes, profile);
        var old = source.Manifest.Members[0];
        var edit = new ArchiveTransformEdit(ArchiveChangeKind.Replace,
            new(source.CatalogRevision, old.Name, old.Type, old.Occurrence), inputId: 1);
        var failure = Assert.Throws<ArchiveWriteException>(() => ArchiveCabTransformPlan.Create(profile, source,
            [Input(1, "new"u8.ToArray())], [edit], [], Ct));
        Assert.Equal(ArchiveWriteReason.UnsupportedFeature, failure.Reason);
        Assert.Equal("CAB-OP-06", failure.Data[CabTexts.RefusalIdKey]);
    }

    [Fact]
    public void CAB_folders_are_unchanged_emptied_or_touched_by_what_happens_to_their_data()
    {
        var source = Source(CabFixtures.B1().Build());
        var untouched = ArchiveCabTransformPlan.Create(Preserve, source, [], [], [], Ct);
        Assert.Equal([0, 1, 2], untouched.Folders.Select(folder => folder.SourceFolder));
        Assert.All(untouched.Folders, folder => Assert.True(folder.Raw));
        Assert.Equal(3, untouched.Facts.RawFolders);

        var deleted = ArchiveCabTransformPlan.Create(Preserve, source, [], [Delete(source, "m/two.txt")], [], Ct);
        Assert.False(deleted.Folders[0].Raw);
        Assert.Equal(2, deleted.Facts.RawFolders);
        Assert.Equal(1, deleted.Facts.ReencodedFolders);
        var empty = Input(1, []);
        var replacedEmpty = ArchiveCabTransformPlan.Create(Preserve, source, [empty],
            [Replace(source, "m/two.txt", 1)], [], Ct);
        Assert.False(replacedEmpty.Folders[0].Raw);
        Assert.Equal(1, replacedEmpty.Facts.ReencodedFolders);

        var removed = ArchiveCabTransformPlan.Create(Preserve, source, [],
            [Delete(source, "l/one.bin"), Delete(source, "l/two.bin")], [], Ct);
        Assert.Equal([0, 2], removed.Folders.Select(folder => folder.SourceFolder));
        Assert.Equal(1, removed.Facts.RemovedFolders);
        var renamed = ArchiveCabTransformPlan.Create(Preserve, source, [],
            [Rename(source, "s/one.txt", "s/uno.txt")], [], Ct);
        Assert.All(renamed.Folders, folder => Assert.True(folder.Raw));

        var empties = Source(CabFixtures.Empties().Build());
        Assert.All(ArchiveCabTransformPlan.Create(Preserve, empties, [],
            [Delete(empties, "e/zero1.txt")], [], Ct).Folders, folder => Assert.True(folder.Raw));
        Assert.All(ArchiveCabTransformPlan.Create(Preserve, empties, [empty],
            [Replace(empties, "e/zero1.txt", 1)], [], Ct).Folders, folder => Assert.True(folder.Raw));
        var one = Input(2, [1]);
        Assert.False(ArchiveCabTransformPlan.Create(Preserve, empties, [one],
            [Replace(empties, "e/zero1.txt", 2)], [], Ct).Folders[3].Raw);
        Assert.Equal(3, ArchiveCabTransformPlan.Create(Preserve, empties, [],
            [Delete(empties, "e/data.txt")], [], Ct).Folders.Count);
        Assert.False(ArchiveCabTransformPlan.Create(Preserve, empties, [one],
            [Delete(empties, "e/data.txt"), Replace(empties, "e/zero1.txt", 2)], [], Ct).Folders[3].Raw);

        var onlyEmpty = Source(File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.OnlyEmpty.cab")));
        var kept = ArchiveCabTransformPlan.Create(Preserve, onlyEmpty, [],
            [Delete(onlyEmpty, "empty.txt")], [], Ct);
        Assert.Single(kept.Folders);
        Assert.True(kept.Folders[0].Raw);
        Assert.Empty(kept.Expected.Members);

        // Every request of the row once more, with the class of each CAB folder as Folders shows it (R raw, E encoded,
        // absent when emptied, N the CAB folder rule 7 creates) and as Facts counts it (raw, re-encoded, removed).
        void Classes(ArchiveAssessment assessed, ArchiveTransformInput[] inputs, ArchiveTransformEdit[] edits,
            string shape, (int Raw, int Reencoded, int Removed) facts)
        {
            var plan = Plan(assessed, inputs, edits, []);
            Assert.Equal(shape, Shape(plan));
            Assert.Equal(facts, (plan.Facts.RawFolders, plan.Facts.ReencodedFolders, plan.Facts.RemovedFolders));
            Assert.Equal(plan.Folders.Select((folder, index) => (folder, index)).Where(item => !item.folder.Raw)
                .Select(item => item.index), plan.EncodedFolders);
        }
        Classes(source, [], [], "R0 R1 R2", (3, 0, 0));
        Classes(source, [], [Delete(source, "m/two.txt")], "E0 R1 R2", (2, 1, 0));
        Classes(source, [empty], [Replace(source, "m/two.txt", 1)], "E0 R1 R2", (2, 1, 0));
        Classes(source, [], [Delete(source, "l/one.bin"), Delete(source, "l/two.bin")], "R0 R2", (2, 0, 1));
        Classes(source, [], [Rename(source, "s/one.txt", "s/uno.txt")], "R0 R1 R2", (3, 0, 0));
        Classes(empties, [], [Delete(empties, "e/zero1.txt")], "R0 R1 R2 R3", (4, 0, 0));
        Classes(empties, [empty], [Replace(empties, "e/zero1.txt", 1)], "R0 R1 R2 R3", (4, 0, 0));
        Classes(empties, [one], [Replace(empties, "e/zero1.txt", 2)], "R0 R1 R2 E3", (3, 1, 0));
        Classes(empties, [], [Delete(empties, "e/data.txt")], "R0 R1 R2", (3, 0, 1));
        Classes(empties, [empty], [Replace(empties, "e/data.txt", 1)], "R0 R1 R2", (3, 0, 1));
        Classes(empties, [one], [Delete(empties, "e/data.txt"), Replace(empties, "e/zero1.txt", 2)], "R0 R1 R2 E3", (3, 1, 0));
        Classes(onlyEmpty, [], [Delete(onlyEmpty, "empty.txt")], "R0", (1, 0, 0));
    }

    [Fact]
    public void New_files_are_sorted_and_inherit_the_last_writable_source_method()
    {
        var source = Source(CabFixtures.B1().Build());
        var names = new[] { "zeta.txt", "Alpha.txt", "é.txt", "a/b.txt", "a.txt", "m.txt" };
        var inputs = names.Select((name, i) => Input(i + 1, i == 5 ? [] : [(byte)(i + 1)])).ToArray();
        var additions = names.Select((name, i) => new ArchiveTransformAddition(name, ArchiveMemberType.File, i + 1)).ToArray();
        var plan = ArchiveCabTransformPlan.Create(Preserve, source, inputs, [], additions, Ct);
        Assert.Equal(4, plan.Folders.Count);
        var last = plan.Folders[3];
        Assert.False(last.Raw);
        Assert.Equal(-1, last.SourceFolder);
        Assert.Equal((ushort)0, last.TypeCompress);
        Assert.Equal(["Alpha.txt", "a.txt", "a/b.txt", "m.txt", "zeta.txt", "é.txt"],
            last.Files.Select(file => plan.Expected.Members[file.OutputMember].Name));
        Assert.Equal([3], plan.EncodedFolders);
        Assert.Equal([0, 1, 2], plan.RequiredWitnesses.Select(item => item.Output));

        foreach (var (bytes, method) in new (byte[] Bytes, ushort Method)[]
        {
            (CabFixtures.B1().Build(), 0),
            (CabFixtures.Empties().Build(), 1),
            (File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Lzx16.cab")), 0x1003),
            (File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.EmptyFolder.cab")), 1),
            (CabFixtures.LastEmpty().Build(), 0x1203),
            (File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.OnlyEmpty.cab")), 0x1503),
            (new CabTestBuilder().Build(), 0x1503),
        })
        {
            var assessed = Source(bytes);
            var added = ArchiveCabTransformPlan.Create(Preserve, assessed, [Input(1, [1])], [],
                [new("added", ArchiveMemberType.File, 1)], Ct);
            Assert.Equal(method, added.Folders[^1].TypeCompress);
        }

        foreach (ArchiveCabMethod method in new[] { ArchiveCabMethod.Stored, ArchiveCabMethod.Mszip, ArchiveCabMethod.Lzx })
            foreach (int window in method == ArchiveCabMethod.Lzx ? Enumerable.Range(15, 7) : Enumerable.Repeat(0, 1))
                foreach (int level in method == ArchiveCabMethod.Stored ? new[] { 0 } :
                    method == ArchiveCabMethod.Mszip ? new[] { 1, 2, 3 } : new[] { 2, 3 })
                {
                    var profile = ArchiveWriteProfile.ForCab(method, window, level);
                    var created = ArchiveCabTransformPlan.Create(profile, null, [Input(1, [1])], [],
                        [new("file", ArchiveMemberType.File, 1)], Ct);
                    Assert.Equal((ushort)(method == ArchiveCabMethod.Lzx ? 3 | window << 8 : (int)method),
                        Assert.Single(created.Folders).TypeCompress);
                }
    }

    [Fact]
    public void Zero_length_files_attach_to_the_last_folder_or_a_new_empty_folder()
    {
        var empties = Source(CabFixtures.Empties().Build());
        var dropped = ArchiveCabTransformPlan.Create(Preserve, empties, [],
            [Delete(empties, "e/data.txt")], [], Ct);
        Assert.Equal([0, 1, 2], dropped.Folders.Select(folder => folder.SourceFolder));
        Assert.All(dropped.Folders, folder => Assert.True(folder.Raw));
        Assert.Equal(["e/zero1.txt", "e/zero2.txt"], dropped.Expected.Members.TakeLast(2).Select(member => member.Name));
        Assert.Equal([40005u, 40005u], dropped.Entries.TakeLast(2).Select(entry => entry.UoffFolderStart));

        var dataAndEmpty = Source(CabFixtures.DataAndEmpty().Build());
        var lastDataDeleted = ArchiveCabTransformPlan.Create(Preserve, dataAndEmpty, [],
            [Delete(dataAndEmpty, "d.txt")], [], Ct);
        Assert.Single(lastDataDeleted.Folders);
        Assert.False(lastDataDeleted.Folders[0].Raw);
        Assert.Equal(0, lastDataDeleted.FolderEntries[0].PlannedBlocks);
        Assert.Equal((ushort)0, lastDataDeleted.Folders[0].TypeCompress);
        Assert.Equal("z.txt", Assert.Single(lastDataDeleted.Expected.Members).Name);
        Assert.Equal(0u, Assert.Single(lastDataDeleted.Entries).UoffFolderStart);

        var source = Source(CabFixtures.B1().Build());
        var justEmpty = ArchiveCabTransformPlan.Create(Preserve, source, [Input(1, []), Input(2, [])], [],
            [new("n/z.txt", ArchiveMemberType.File, 1), new("n/a.txt", ArchiveMemberType.File, 2)], Ct);
        Assert.Equal(3, justEmpty.Folders.Count);
        Assert.All(justEmpty.Folders, folder => Assert.True(folder.Raw));
        Assert.Equal(["n/a.txt", "n/z.txt"], justEmpty.Expected.Members.TakeLast(2).Select(member => member.Name));
        Assert.Equal([40005u, 40005u], justEmpty.Entries.TakeLast(2).Select(entry => entry.UoffFolderStart));
        Assert.Equal(-1, justEmpty.Facts.NewFolderBytes);
    }

    [Fact]
    public void Replacement_keeps_its_source_position_and_output_folders_follow_source_order()
    {
        var source = Source(CabFixtures.B1().Build());
        var plan = ArchiveCabTransformPlan.Create(Preserve, source,
            [new ArchiveTransformInput(1, 1000, Hash([1]),
                new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero))],
            [Replace(source, "m/two.txt", 1), Delete(source, "l/one.bin"), Delete(source, "l/two.bin")],
            [], Ct);

        Assert.Equal([0, 2], plan.Folders.Select(folder => folder.SourceFolder));
        Assert.Equal(["m/one.txt", "m/two.txt", "m/three.txt", "s/one.txt", "s/two.txt"],
            plan.Expected.Members.Select(member => member.Name));
        Assert.Equal([0u, 50000u, 51000u, 0u, 5u],
            plan.Entries.Select(entry => entry.UoffFolderStart));
        Assert.Equal([0, 0, 0, 1, 1], plan.Entries.Select(entry => (int)entry.IFolder));
        Assert.Equal([0, 1, 2], plan.Folders[0].Files.Select(file => file.OutputMember));
        Assert.Equal([-1], plan.Folders[0].Files.Where(file => file.InputId == 1)
            .Select(file => file.SourceMember));
        Assert.Equal([0], plan.EncodedFolders);
        Assert.Equal([(1, source.FolderWitnesses![2].Sha256)], plan.RequiredWitnesses);
    }

    [Fact]
    public void Empty_file_attachment_follows_surviving_data_and_new_folder_order()
    {
        var source = Source(CabFixtures.Empties().Build());
        var withoutStored = ArchiveCabTransformPlan.Create(Preserve, source, [],
            [Delete(source, "e/data.txt"), Delete(source, "s/one.txt"), Delete(source, "s/two.txt")], [], Ct);
        Assert.Equal([0, 1], withoutStored.Folders.Select(folder => folder.SourceFolder));
        Assert.Equal(["e/zero1.txt", "e/zero2.txt"],
            withoutStored.Expected.Members.TakeLast(2).Select(member => member.Name));
        Assert.Equal([70005u, 70005u],
            withoutStored.Entries.TakeLast(2).Select(entry => entry.UoffFolderStart));
        Assert.All(withoutStored.Entries.TakeLast(2), entry => Assert.Equal((ushort)1, entry.IFolder));

        var replacedEmpty = ArchiveCabTransformPlan.Create(Preserve, source, [Input(1, [])],
            [Replace(source, "e/data.txt", 1)], [], Ct);
        Assert.Equal(["e/data.txt", "e/zero1.txt", "e/zero2.txt"],
            replacedEmpty.Expected.Members.TakeLast(3).Select(member => member.Name));
        Assert.Equal([40005u, 40005u, 40005u],
            replacedEmpty.Entries.TakeLast(3).Select(entry => entry.UoffFolderStart));

        var addedEmpty = ArchiveCabTransformPlan.Create(Preserve, source, [Input(1, [])],
            [Delete(source, "e/data.txt")], [new("q.txt", ArchiveMemberType.File, 1)], Ct);
        Assert.Equal(["e/zero1.txt", "e/zero2.txt", "q.txt"],
            addedEmpty.Expected.Members.TakeLast(3).Select(member => member.Name));
        Assert.Equal([40005u, 40005u, 40005u],
            addedEmpty.Entries.TakeLast(3).Select(entry => entry.UoffFolderStart));

        var addedData = ArchiveCabTransformPlan.Create(Preserve, source, [Input(1, new byte[10])],
            [Delete(source, "e/data.txt")], [new("n.bin", ArchiveMemberType.File, 1)], Ct);
        Assert.Equal((ushort)1, addedData.Folders[^1].TypeCompress);
        Assert.Equal(["n.bin", "e/zero1.txt", "e/zero2.txt"],
            addedData.Expected.Members.TakeLast(3).Select(member => member.Name));
        Assert.Equal([0u, 10u, 10u],
            addedData.Entries.TakeLast(3).Select(entry => entry.UoffFolderStart));
        Assert.All(addedData.Entries.TakeLast(3), entry =>
            Assert.Equal((ushort)(addedData.Folders.Count - 1), entry.IFolder));

        var onlyEmpty = Source(File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.OnlyEmpty.cab")));
        var kept = ArchiveCabTransformPlan.Create(Preserve, onlyEmpty, [Input(1, [])], [],
            [new("z.txt", ArchiveMemberType.File, 1)], Ct);
        Assert.Single(kept.Folders);
        Assert.True(kept.Folders[0].Raw);
        Assert.Equal(["empty.txt", "z.txt"], kept.Expected.Members.Select(member => member.Name));
        Assert.Equal([0u, 0u], kept.Entries.Select(entry => entry.UoffFolderStart));
    }

    [Fact]
    public void Header_reserve_set_fields_and_signature_follow_rule_nine()
    {
        byte[] reserve = Enumerable.Range(0, 40).Select(i => (byte)(i * 3)).ToArray();
        var reserved = Source(CabFixtures.B0().Reserve(40, 0, 0, reserve).Build());
        var kept = ArchiveCabTransformPlan.Create(Preserve, reserved, [], [], [], Ct);
        Assert.Equal((ushort)4, kept.Header.Flags);
        Assert.Equal((ushort)40, kept.Header.CbCFHeader);
        Assert.Equal(Hash(reserve), kept.Header.HeaderReserveSha256);
        Assert.False(kept.RemovesSignature);
        var set = Source(CabFixtures.B0().Field("setID", 0x1234).Field("iCabinet", 7).Build());
        var setPlan = ArchiveCabTransformPlan.Create(Preserve, set, [], [], [], Ct);
        Assert.Equal((ushort)0x1234, setPlan.Header.SetId);
        Assert.Equal((ushort)7, setPlan.Header.ICabinet);
        var signed = Source(CabFixtures.Signed());
        var unsigned = ArchiveCabTransformPlan.Create(Preserve, signed, [], [], [], Ct);
        Assert.True(unsigned.RemovesSignature);
        Assert.Equal((ushort)0, unsigned.Header.Flags);
        Assert.Equal(Hash([]), unsigned.Header.HeaderReserveSha256);
        Assert.Equal((byte)0, unsigned.Expected.Features[1]);
    }

    [Fact]
    public void OutputBound_follows_the_written_block_maxima()
    {
        var input = new ArchiveTransformInput(1, 100000, Hash([1]),
            new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        foreach (var (profile, bound) in new[]
        {
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), 131166L),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: 2), 131194L),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2), 147550L),
        })
        {
            var plan = ArchiveCabTransformPlan.Create(profile, null, [input], [],
                [new("a", ArchiveMemberType.File, 1)], Ct);
            Assert.Equal(bound, ArchiveCabTransformPlan.OutputBound(plan));
        }
        var empty = ArchiveCabTransformPlan.Create(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored),
            null, [], [], [], Ct);
        Assert.Equal(1024, ArchiveCabTransformPlan.OutputBound(empty));
        Assert.Empty(empty.Folders);
    }

    [Fact]
    public void Operation_limits_and_refusal_precedence_are_checked_before_output_work()
    {
        static ArchiveTransformInput Declared(int id, long length) => new(id, length, Hash([1]),
            new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        static ArchiveTransformAddition Add(string name, int id) => new(name, ArchiveMemberType.File, id);
        static void Refuses(string id, ArchiveWriteReason reason, Action plan)
        {
            var error = Assert.Throws<ArchiveWriteException>(plan);
            Assert.Equal(reason, error.Reason);
            Assert.Equal(id, error.Data[CabTexts.RefusalIdKey]);
            Assert.Equal(error.Message, ArchiveWriteMessages.Attached(error));
        }
        var stored = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored);
        var lzx = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 3);
        var b1 = Source(CabFixtures.B1().Build());
        var reserved = Source(CabFixtures.B0().Reserve(40, 2, 5).Build());
        var manyFolders = Source(CabFixtures.Folders1024().Build());
        var lzxSource = Source(File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Lzx16.cab")));
        string longName = new('n', 256);
        long overFile = CabFormat.MaxFolderBytes + 1L;

        Refuses("CAB-OP-06", ArchiveWriteReason.UnsupportedFeature, () =>
            ArchiveCabTransformPlan.Create(Preserve, reserved, [Input(1, [1])], [], [Add(longName, 1)], Ct));
        Refuses("CAB-OP-02", ArchiveWriteReason.InvalidRequest, () =>
            ArchiveCabTransformPlan.Create(stored, null, [Declared(1, overFile)], [], [Add(longName, 1)], Ct));
        Refuses("CAB-OP-03", ArchiveWriteReason.InvalidRequest, () =>
            ArchiveCabTransformPlan.Create(stored, null, [Declared(1, overFile)], [], [Add("large", 1)], Ct));
        Refuses("CAB-OP-03", ArchiveWriteReason.InvalidRequest, () =>
            ArchiveCabTransformPlan.Create(Preserve, b1, [Declared(1, overFile)],
                [Replace(b1, "s/one.txt", 1)], [], Ct));
        Refuses("CAB-OP-11", ArchiveWriteReason.InvalidRequest, () =>
            ArchiveCabTransformPlan.Create(Preserve, b1, [Declared(1, CabFormat.MaxFolderBytes)],
                [Replace(b1, "s/one.txt", 1)], [], Ct));
        Refuses("CAB-OP-05", ArchiveWriteReason.InvalidRequest, () =>
            ArchiveCabTransformPlan.Create(Preserve, manyFolders, [Input(1, [1])], [], [Add("new", 1)], Ct));
        Refuses("CAB-OP-04", ArchiveWriteReason.InvalidRequest, () =>
            ArchiveCabTransformPlan.Create(stored, null, [Declared(1, 1L << 30), Declared(2, 1L << 30)], [],
                [Add("a", 1), Add("b", 2)], Ct));
        Refuses("CAB-OP-10a", ArchiveWriteReason.BudgetExceeded, () =>
            ArchiveCabTransformPlan.Create(lzx, null, [Declared(1, 1195L << 20)], [], [Add("a", 1)], Ct));
        Refuses("CAB-OP-10b", ArchiveWriteReason.BudgetExceeded, () =>
            ArchiveCabTransformPlan.Create(Preserve, lzxSource, [Declared(1, 1195L << 20)], [], [Add("a", 1)], Ct));
    }

    [Fact]
    public void More_than_65535_files_are_refused_before_a_name_limit()
    {
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored);
        var inputs = Enumerable.Range(1, 65536).Select(id => Input(id, [1])).ToArray();
        var additions = Enumerable.Range(1, 65535)
            .Select(id => new ArchiveTransformAddition($"f{id:D5}", ArchiveMemberType.File, id)).ToArray();
        var accepted = ArchiveCabTransformPlan.Create(profile, null, inputs[..65535], [], additions, Ct);
        Assert.Equal(65535, accepted.Expected.Members.Count);
        Assert.Single(accepted.Folders);
        Assert.Equal(65535, accepted.Folders[0].Files.Count);

        var overflow = additions.Append(new ArchiveTransformAddition(new string('n', 256),
            ArchiveMemberType.File, 65536)).ToArray();
        var error = Assert.Throws<ArchiveWriteException>(() =>
            ArchiveCabTransformPlan.Create(profile, null, inputs, [], overflow, Ct));
        Assert.Equal(ArchiveWriteReason.InvalidRequest, error.Reason);
        Assert.Equal("CAB-OP-01", error.Data[CabTexts.RefusalIdKey]);
        Assert.Contains("65,536", ArchiveWriteMessages.Attached(error));
    }

    [Fact]
    public void Profile_and_assessment_preconditions_are_checked_before_planning()
    {
        var source = Source(CabFixtures.B1().Build());
        void Invalid(ArchiveWriteProfile profile, ArchiveAssessment? assessed) =>
            Assert.Equal(ArchiveWriteReason.InvalidRequest,
                Assert.Throws<ArchiveWriteException>(() =>
                    ArchiveCabTransformPlan.Create(profile, assessed, [], [], [], Ct)).Reason);
        Invalid(Preserve, null);
        Invalid(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), source);
        Invalid(new ArchiveWriteProfile(ArchiveWriteFormat.Tar), source);
        Invalid(Preserve, source with { FolderWitnesses = null });
        Invalid(Preserve, source with { FolderWitnesses = [] });
        Invalid(Preserve, source with { CatalogRevision = Hash([1]) });
        var otherProfile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored);
        Invalid(Preserve, source with { Manifest = new ArchiveWriteManifest(otherProfile,
            source.Manifest.Members, source.Manifest.Features) });
    }

    [Fact]
    public void ExtraCpu_counts_only_LZX_encoding_and_stored_jobs_are_not_cpu_refused()
    {
        const long threeMiB = 3L << 20;
        var data = new ArchiveTransformInput(1, threeMiB, Hash([1]),
            new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        foreach (var (profile, seconds) in new[]
        {
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), 0d),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: 2), 0d),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2), 3d),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 3), 12d),
        })
        {
            var plan = ArchiveCabTransformPlan.Create(profile, null, [data], [],
                [new("new", ArchiveMemberType.File, 1)], Ct);
            Assert.Equal(seconds, plan.ExtraCpu.TotalSeconds);
            Assert.Equal(plan.ExtraCpu, plan.Facts.ExtraCpu);
            Assert.Equal(seconds == 0 ? 0 : threeMiB, plan.Facts.LzxEncodedBytes);
        }

        var lzxSource = CabPlanFixtures.Forged(100000,
            new CabPlanFixtures.Folder(0x1503, (uint)threeMiB, 10000, 0,
                new CabPlanFixtures.File("big", threeMiB - 5), new CabPlanFixtures.File("small", 5)));
        var touched = ArchiveCabTransformPlan.Create(Preserve, lzxSource, [Input(1, [1, 2, 3, 4, 5])],
            [Replace(lzxSource, "small", 1)], [], Ct);
        Assert.Equal(12, touched.ExtraCpu.TotalSeconds);
        Assert.Equal(threeMiB, touched.Facts.LzxEncodedBytes);

        const long largeStored = 2097152000;
        var storedSource = CabPlanFixtures.Forged(2097664068,
            new CabPlanFixtures.Folder(0, (uint)largeStored, 2097664000, 0,
                new CabPlanFixtures.File("big.bin", largeStored)));
        var replacement = new ArchiveTransformInput(2, largeStored, Hash([2]),
            new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var planned = ArchiveCabTransformPlan.Create(Preserve, storedSource, [replacement],
            [Replace(storedSource, "big.bin", 2)], [], Ct);
        Assert.Equal(TimeSpan.Zero, planned.ExtraCpu);
        Assert.True(30 + 2d * (storedSource.SourceLength + replacement.Length) / (1 << 20) > 7200);
    }

    [Fact]
    public void Output_bound_and_CPU_ceiling_refuse_the_first_byte_over_the_worked_limits()
    {
        var rows = new (ArchiveWriteProfile Profile, int NameBytes, int EmptyNameBytes,
            long Planned, long Refused, long Bound, string Refusal)[]
        {
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), 1, 0,
                2146959360, 2146959361, 2147483582, "CAB-OP-04"),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), 66, 0,
                2146959360, 2146959361, 2147483647, "CAB-OP-04"),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), 67, 0,
                2146926592, 2146926593, 2147450872, "CAB-OP-04"),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: 2), 1, 0,
                2146500608, 2146500609, 2147483260, "CAB-OP-04"),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: 2), 186, 185,
                2146500608, 2146500609, 2147483647, "CAB-OP-04"),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: 2), 186, 186,
                2146467840, 2146467841, 2147450865, "CAB-OP-04"),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2), 1, 0,
                1908441088, 1908441089, 2147462214, "CAB-OP-04"),
            (ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 3), 1, 0,
                1253047296, 1253048320, 0, "CAB-OP-10a"),
        };
        foreach (var row in rows)
        {
            string dataName = new('a', row.NameBytes);
            string? emptyName = row.EmptyNameBytes == 0 ? null : new string('b', row.EmptyNameBytes);
            ArchiveCabTransformPlan Create(long length)
            {
                var inputs = new List<ArchiveTransformInput>
                {
                    new(1, length, Hash([1]), new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero)),
                };
                var additions = new List<ArchiveTransformAddition> { new(dataName, ArchiveMemberType.File, 1) };
                if (emptyName is not null)
                {
                    inputs.Add(Input(2, []));
                    additions.Add(new(emptyName, ArchiveMemberType.File, 2));
                }
                return ArchiveCabTransformPlan.Create(row.Profile, null, inputs, [], additions, Ct);
            }
            var planned = Create(row.Planned);
            if (row.Bound != 0) Assert.Equal(row.Bound, ArchiveCabTransformPlan.OutputBound(planned));
            var failure = Assert.Throws<ArchiveWriteException>(() => Create(row.Refused));
            Assert.Equal(row.Refusal, failure.Data[CabTexts.RefusalIdKey]);
            Assert.Equal(row.Refusal == "CAB-OP-10a" ? ArchiveWriteReason.BudgetExceeded : ArchiveWriteReason.InvalidRequest,
                failure.Reason);
        }
    }

    [Fact]
    public void LZX_name_table_bytes_can_use_the_last_byte_of_the_CAB_limit()
    {
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2);
        foreach (var (dataNameBytes, allowed, refused, bound) in new[]
        {
            (218, 1908441088L, 1908441089L, 2147483647L),
            (219, 1908408320L, 1908408321L, 2147446776L),
        })
        {
            var emptyInputs = Enumerable.Range(2, 78).Select(id => Input(id, [])).ToArray();
            var emptyNames = Enumerable.Range(0, 78)
                .Select(i => $"e{i:D2}" + new string('x', 252)).ToArray();
            Assert.All(emptyNames, name => Assert.Equal(255, name.Length));
            ArchiveCabTransformPlan Plan(long length)
            {
                var data = new ArchiveTransformInput(1, length, Hash([1]),
                    new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
                var additions = emptyNames.Select((name, i) =>
                    new ArchiveTransformAddition(name, ArchiveMemberType.File, i + 2)).ToList();
                additions.Add(new(new string('a', dataNameBytes), ArchiveMemberType.File, 1));
                return ArchiveCabTransformPlan.Create(profile, null, [data, .. emptyInputs], [], additions, Ct);
            }
            Assert.Equal(bound, ArchiveCabTransformPlan.OutputBound(Plan(allowed)));
            var error = Assert.Throws<ArchiveWriteException>(() => Plan(refused));
            Assert.Equal("CAB-OP-04", error.Data[CabTexts.RefusalIdKey]);
        }
    }

    [Fact]
    public void LZX_CPU_ceiling_counts_every_member_of_a_full_file_table()
    {
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 3);
        var emptyInputs = Enumerable.Range(2, 65534).Select(id => Input(id, [])).ToArray();
        var additions = Enumerable.Range(1, 65535)
            .Select(id => new ArchiveTransformAddition($"{id - 1:D5}", ArchiveMemberType.File, id)).ToArray();
        ArchiveCabTransformPlan Plan(long length)
        {
            var data = new ArchiveTransformInput(1, length, Hash([1]),
                new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
            return ArchiveCabTransformPlan.Create(profile, null, [data, .. emptyInputs], [], additions, Ct);
        }
        var accepted = Plan(1140L << 20);
        Assert.Equal(65535, accepted.Expected.Members.Count);
        Assert.Equal(7197.675, 30 + 2d * (1140L << 20) / (1 << 20) +
            accepted.ExtraCpu.TotalSeconds + 0.005 * accepted.Expected.Members.Count, 3);
        var error = Assert.Throws<ArchiveWriteException>(() => Plan(1141L << 20));
        Assert.Equal(ArchiveWriteReason.BudgetExceeded, error.Reason);
        Assert.Equal("CAB-OP-10a", error.Data[CabTexts.RefusalIdKey]);
    }

    [Fact]
    public void Added_and_replaced_files_follow_the_CAB_attribute_table()
    {
        var source = Source(CabFixtures.PlanAttributes().Build());
        var additions = new (string Name, int? Dos, ushort Expected)[]
        {
            ("added", 0x23, 0x23), ("added", 0, 0), ("added", 0x27, 0x27),
            ("é.txt", 0x21, 0xA1), ("added", null, 0x20),
        };
        foreach (var row in additions)
        {
            var input = new ArchiveTransformInput(1, 1, Hash([1]),
                (ArchiveTimestamp)new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero),
                localOffsetMinutes: 0, dosAttributes: row.Dos);
            var plan = ArchiveCabTransformPlan.Create(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), null,
                [input], [], [new(row.Name, ArchiveMemberType.File, 1)], Ct);
            Assert.Equal(row.Expected, Assert.Single(plan.Entries).Attribs);
        }

        var replacements = new (string Name, int? Dos, ushort Expected)[]
        {
            ("old-ro.txt", 0x20, 0x20), ("old-all.txt", 0, 0xC0),
            ("old-exec.txt", 0x23, 0x63), ("old-none.txt", 0x27, 0x27),
            ("old-ro.txt", null, 0x21), ("old-all.txt", null, 0xE7),
            ("old-c6.txt", null, 0xE6), ("old-exec.txt", null, 0x60),
            ("old-none.txt", null, 0x20),
        };
        foreach (var row in replacements)
        {
            var input = new ArchiveTransformInput(1, 5, Hash([1]),
                (ArchiveTimestamp)new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero),
                localOffsetMinutes: 0, dosAttributes: row.Dos);
            var plan = ArchiveCabTransformPlan.Create(Preserve, source, [input],
                [Replace(source, row.Name, 1)], [], Ct);
            var old = Assert.Single(source.Manifest.Members, item => item.Name == row.Name);
            var changed = Assert.Single(plan.Expected.Members, item => item.Name == row.Name);
            var oldMetadata = ArchiveCabMetadata.Decode(old.Metadata, old.Name);
            var metadata = ArchiveCabMetadata.Decode(changed.Metadata, changed.Name);
            Assert.Equal(row.Expected, metadata.Attribs);
            Assert.Equal(oldMetadata.NameBytes, metadata.NameBytes);
        }
        var unchanged = ArchiveCabTransformPlan.Create(Preserve, source, [], [], [], Ct);
        Assert.Equal(source.Manifest.Members.Last().Metadata.ToArray(), unchanged.Expected.Members.Last().Metadata.ToArray());
    }

    [Fact]
    public void CAB_times_use_the_captured_local_offset_and_count_only_clamping()
    {
        var cases = new (DateTimeOffset Instant, int OffsetMinutes, ushort Date, ushort Time, int Adjusted)[]
        {
            (new(2026, 1, 15, 12, 34, 57, TimeSpan.Zero), 60, 0x5C2F, 0x6C5C, 0),
            (new(2026, 1, 15, 12, 34, 57, TimeSpan.Zero), -300, 0x5C2F, 0x3C5C, 0),
            (new(1979, 12, 31, 23, 59, 59, TimeSpan.Zero), 0, 0x0021, 0x0000, 1),
            (new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero), 0, 0x0021, 0x0000, 0),
            (new(1979, 12, 31, 23, 30, 0, TimeSpan.Zero), 60, 0x0021, 0x03C0, 0),
            (new(2107, 12, 31, 23, 59, 59, TimeSpan.Zero), 0, 0xFF9F, 0xBF7D, 0),
            (new(2108, 1, 1, 0, 0, 0, TimeSpan.Zero), 0, 0xFF9F, 0xBF7D, 1),
        };
        foreach (var row in cases)
        {
            var input = new ArchiveTransformInput(1, 1, Hash([1]), (ArchiveTimestamp)row.Instant,
                localOffsetMinutes: row.OffsetMinutes);
            var plan = ArchiveCabTransformPlan.Create(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored),
                null, [input], [], [new("file", ArchiveMemberType.File, 1)], Ct);
            var entry = Assert.Single(plan.Entries);
            Assert.Equal(row.Date, entry.Date);
            Assert.Equal(row.Time, entry.Time);
            Assert.Equal(row.Adjusted, plan.Facts.AdjustedTimes);
        }
    }

    [Fact]
    public void Review_facts_count_raw_encoded_removed_and_new_CAB_folders()
    {
        var source = Source(CabFixtures.B1().Build());
        var newInput = new ArchiveTransformInput(1, 1000, Hash([1]),
            new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var plan = ArchiveCabTransformPlan.Create(Preserve, source, [newInput],
            [Delete(source, "m/two.txt"), Delete(source, "l/one.bin"), Delete(source, "l/two.bin"),
                Rename(source, "s/one.txt", "s/uno.txt")],
            [new("n.bin", ArchiveMemberType.File, 1)], Ct);
        Assert.Equal(1, plan.Facts.RawFolders);
        Assert.Equal(1, plan.Facts.ReencodedFolders);
        Assert.Equal(70000, plan.Facts.ReencodedBytes);
        Assert.Equal(1, plan.Facts.RemovedFolders);
        Assert.Equal(1000, plan.Facts.NewFolderBytes);
        Assert.Equal((ushort)0, plan.Facts.NewFolderType);
        Assert.Equal(0, plan.Facts.LzxEncodedBytes);
        Assert.Equal(TimeSpan.Zero, plan.Facts.ExtraCpu);
        Assert.Equal(8, plan.Facts.Blocks);
        Assert.Equal(0, plan.Facts.BlocksWithoutChecksum);
        Assert.False(plan.Facts.ReencodesBlocksWithoutChecksum);
        Assert.Equal(0, plan.Facts.OmittedDirectories);
        Assert.Equal(0, plan.Facts.AdjustedTimes);
        Assert.Equal(0, plan.Facts.ReencodedNames);
        Assert.False(plan.Facts.RemovesSignature);
        Assert.Equal(0, plan.Facts.VanishedDirectories);
        Assert.Empty(plan.Facts.VanishedDirectorySamples);
        Assert.Equal([0, 2], plan.EncodedFolders);
        Assert.Equal([(1, source.FolderWitnesses![2].Sha256)], plan.RequiredWitnesses);
        Assert.Equal([0, 2, -1], plan.Folders.Select(folder => folder.SourceFolder));
    }

    [Fact]
    public void Renamed_files_follow_the_raw_CAB_name_byte_table()
    {
        var rows = new (string OldHex, bool OldUtf8, string NewPath, string NewHex,
            bool NewUtf8, bool Reencoded)[]
        {
            ("636166E95C612E747874", false, "café/b.txt", "636166E95C622E747874", false, false),
            ("636166E95C612E747874", false, "café/ž.txt", "636166C3A95CC5BE2E747874", true, true),
            ("7468C3A95C612E747874", true, "thé/b.txt", "7468C3A95C622E747874", true, false),
            ("C3A92E747874", true, "e.txt", "652E747874", false, false),
            ("612E747874", false, "é.txt", "C3A92E747874", true, false),
            ("6469722F612E747874", false, "dir/b.txt", "6469722F622E747874", false, false),
            ("636166E95C612E747874", false, "bar/a.txt", "6261725C612E747874", false, false),
            ("636166E95C9E2E747874", false, "bar/ž.txt", "6261725C9E2E747874", false, false),
            ("74E92E747874", false, "x/té.txt", "785C74C3A92E747874", true, true),
            ("706C61696E2E747874", false, "x/plain.txt", "785C706C61696E2E747874", false, false),
        };
        foreach (var row in rows)
        {
            byte[] oldBytes = Convert.FromHexString(row.OldHex);
            ushort oldAttributes = (ushort)(0x21 | (row.OldUtf8 ? CabFormat.Utf8Name : 0));
            string oldPath = CabNames.Decode(oldBytes, oldAttributes, out _, out _);
            byte[] cabinet = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([17]))
                .AddFile(new CabTestBuilder.Entry(oldBytes, 0, 0, 1, oldAttributes,
                    Date: 0x0021, Time: 0x0001)).Build();
            var source = Source(cabinet);
            var plan = ArchiveCabTransformPlan.Create(Preserve, source, [],
                [Rename(source, oldPath, row.NewPath)], [], Ct);
            var entry = Assert.Single(plan.Entries);
            Assert.Equal(row.NewHex, Convert.ToHexString(entry.NameBytes.Span));
            Assert.Equal(row.NewUtf8, (entry.Attribs & CabFormat.Utf8Name) != 0);
            Assert.Equal((ushort)0x21, (ushort)(entry.Attribs & ~CabFormat.Utf8Name));
            Assert.Equal((ushort)0x0021, entry.Date);
            Assert.Equal((ushort)0x0001, entry.Time);
            Assert.Equal(row.Reencoded ? 1 : 0, plan.Facts.ReencodedNames);
            Assert.True(Assert.Single(plan.Folders).Raw);
            Assert.Equal(Assert.Single(source.FolderWitnesses!).Sha256,
                Assert.Single(plan.RequiredWitnesses).Witness);
        }
    }

    [Fact]
    public void Reencoding_a_CAB_folder_reports_its_missing_block_checksums()
    {
        var source = Source(CabFixtures.ZeroChecksums(secondOnly: true));
        var deleted = ArchiveCabTransformPlan.Create(Preserve, source, [],
            [Delete(source, "b.txt")], [], Ct);
        Assert.True(deleted.Facts.ReencodesBlocksWithoutChecksum);
        Assert.Equal(1, deleted.Facts.BlocksWithoutChecksum);
        Assert.Equal(2, deleted.Facts.Blocks);
        var renamed = ArchiveCabTransformPlan.Create(Preserve, source, [],
            [Rename(source, "b.txt", "c.txt")], [], Ct);
        Assert.False(renamed.Facts.ReencodesBlocksWithoutChecksum);
        Assert.Equal(-1, renamed.Facts.NewFolderBytes);
    }

    [Fact]
    public void Vanished_directories_are_counted_by_path_components_and_named_ancestors()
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
        string[] many = Enumerable.Range(0, 200).Select(i => $"d{i:D3}/file").ToArray();
        var capped = ArchiveCabTransformPlan.VanishedDirectories(many, [], [], 128);
        Assert.Equal(200, capped.Count);
        Assert.Equal(many.Take(128).Select(name => name[..4]), capped.Samples);
    }

    [Fact]
    public void Planning_is_a_pure_function_of_its_declared_inputs()
    {
        var source = Source(CabFixtures.B1().Build());
        var inputs = new[] { Input(1, [1, 2, 3]) };
        var edits = new[] { Replace(source, "m/two.txt", 1) };
        var first = ArchiveCabTransformPlan.Create(Preserve, source, inputs, edits, [], Ct);
        var second = ArchiveCabTransformPlan.Create(Preserve, source, inputs, edits, [], Ct);
        var captured = ArchiveCabTransformPlan.CreateCaptured(Preserve, source, inputs, edits, [], default, Ct);
        foreach (var other in new[] { second, captured })
        {
            Assert.Equal(first.Header, other.Header);
            Assert.Equal(first.Expected.Digest, other.Expected.Digest);
            Assert.Equal(first.Expected.Features.ToArray(), other.Expected.Features.ToArray());
            Assert.Equal(first.Folders.Select(folder => (folder.TypeCompress, folder.SourceFolder, folder.Raw,
                folder.UncompressedBytes)), other.Folders.Select(folder => (folder.TypeCompress,
                folder.SourceFolder, folder.Raw, folder.UncompressedBytes)));
            Assert.Equal(first.Entries.Select(entry => (entry.CbFile, entry.UoffFolderStart, entry.IFolder,
                entry.Date, entry.Time, entry.Attribs, Name: Convert.ToHexString(entry.NameBytes.Span))),
                other.Entries.Select(entry => (entry.CbFile, entry.UoffFolderStart, entry.IFolder,
                    entry.Date, entry.Time, entry.Attribs, Name: Convert.ToHexString(entry.NameBytes.Span))));
        }
    }

    [Fact]
    public void Namespace_rules_bind_exact_occurrences_and_reject_new_collisions()
    {
        var source = Source(CabFixtures.B1().Build());
        var member = Assert.Single(source.Manifest.Members, item => item.Name == "m/two.txt");
        var stale = new ArchiveMemberKey(Hash([1]), member.Name, member.Type, member.Occurrence);
        var unknown = new ArchiveMemberKey(source.CatalogRevision, member.Name, member.Type, 1);
        foreach (var key in new[] { stale, unknown })
            Assert.Equal(ArchiveWriteReason.SourceChanged,
                Assert.Throws<ArchiveWriteException>(() => ArchiveCabTransformPlan.Create(Preserve, source, [],
                    [new(ArchiveChangeKind.Delete, key)], [], Ct)).Reason);
        Assert.Equal(ArchiveWriteReason.InvalidRequest,
            Assert.Throws<ArchiveWriteException>(() => ArchiveCabTransformPlan.Create(Preserve, source,
                [Input(1, [1])], [], [], Ct)).Reason);
        Assert.Equal(ArchiveWriteReason.InvalidRequest,
            Assert.Throws<ArchiveWriteException>(() => ArchiveCabTransformPlan.Create(Preserve, source, [],
                [Rename(source, "m/two.txt", "m/one.txt")], [], Ct)).Reason);
        Assert.Equal(ArchiveWriteReason.InvalidRequest,
            Assert.Throws<ArchiveWriteException>(() => ArchiveCabTransformPlan.Create(Preserve, source,
                [Input(1, [1])], [], [new("m/one.txt/child", ArchiveMemberType.File, 1)], Ct)).Reason);
        Assert.Equal(ArchiveWriteReason.InvalidRequest,
            Assert.Throws<ArchiveWriteException>(() => new ArchiveTransformAddition("../outside", ArchiveMemberType.File, 1)).Reason);

        byte[] duplicateBytes = new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored("abcd"u8.ToArray()))
            .AddFile("dup", 0, 0, 2).AddFile("dup", 0, 2, 2).Build();
        var duplicates = Source(duplicateBytes);
        Assert.Equal([0, 1], duplicates.Manifest.Members.Select(item => item.Occurrence));
        var second = duplicates.Manifest.Members[1];
        var renamed = ArchiveCabTransformPlan.Create(Preserve, duplicates, [],
            [new(ArchiveChangeKind.Rename,
                new(duplicates.CatalogRevision, second.Name, second.Type, second.Occurrence), newName: "other")], [], Ct);
        Assert.Equal(["dup", "other"], renamed.Expected.Members.Select(item => item.Name));
        Assert.True(renamed.Folders[0].Raw);
        var differentCase = ArchiveCabTransformPlan.Create(Preserve, source, [Input(1, [1])], [],
            [new("m/ONE.txt", ArchiveMemberType.File, 1)], Ct);
        Assert.Contains(differentCase.Expected.Members, item => item.Name == "m/ONE.txt");
    }

    [Fact]
    public void Directories_with_files_are_implicit_and_empty_directories_are_reported()
    {
        var newFile = Input(1, [1]);
        var created = ArchiveCabTransformPlan.Create(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), null,
            [newFile], [],
            [new("full", ArchiveMemberType.Directory), new("full/a.txt", ArchiveMemberType.File, 1),
                new("e1", ArchiveMemberType.Directory), new("e2", ArchiveMemberType.Directory),
                new("e2/inner", ArchiveMemberType.Directory)], Ct);
        Assert.Equal("full/a.txt", Assert.Single(created.Expected.Members).Name);
        Assert.Equal(3, created.Facts.OmittedDirectories);
        Assert.Equal(["e1", "e2", "e2/inner"], created.Facts.OmittedDirectorySamples);

        var source = Source(CabFixtures.B1().Build());
        var kept = ArchiveCabTransformPlan.Create(Preserve, source, [], [],
            [new("s", ArchiveMemberType.Directory)], Ct);
        Assert.Equal(0, kept.Facts.OmittedDirectories);
        var removed = ArchiveCabTransformPlan.Create(Preserve, source, [],
            [Delete(source, "s/one.txt"), Delete(source, "s/two.txt")],
            [new("s", ArchiveMemberType.Directory)], Ct);
        Assert.Equal(1, removed.Facts.OmittedDirectories);
        Assert.Equal(["s"], removed.Facts.OmittedDirectorySamples);
        var many = Enumerable.Range(0, 130).Reverse()
            .Select(i => new ArchiveTransformAddition($"e{i:D3}", ArchiveMemberType.Directory)).ToArray();
        var omitted = ArchiveCabTransformPlan.Create(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored),
            null, [], [], many, Ct);
        Assert.Equal(130, omitted.Facts.OmittedDirectories);
        Assert.Equal(many.Select(item => item.Name).Order(StringComparer.Ordinal).Take(128),
            omitted.Facts.OmittedDirectorySamples);
    }

    [Fact]
    public void With_no_file_left_raw_empty_folders_remain_and_other_outputs_are_header_only()
    {
        var b1 = Source(CabFixtures.B1().Build());
        var all = b1.Manifest.Members.Select(member => new ArchiveTransformEdit(ArchiveChangeKind.Delete,
            new(b1.CatalogRevision, member.Name, member.Type, member.Occurrence))).ToArray();
        var empty = ArchiveCabTransformPlan.Create(Preserve, b1, [], all, [], Ct);
        Assert.Empty(empty.Folders);
        Assert.Empty(empty.Entries);
        Assert.Empty(empty.Expected.Members);
        Assert.Equal(1024, ArchiveCabTransformPlan.OutputBound(empty));

        byte[] reserve = Enumerable.Range(0, 40).Select(i => (byte)(i * 7)).ToArray();
        var reserved = Source(CabFixtures.B0().Reserve(40, 0, 0, reserve).Build());
        var reservedEmpty = ArchiveCabTransformPlan.Create(Preserve, reserved, [],
            [Delete(reserved, "a.txt"), Delete(reserved, "b.txt")], [], Ct);
        Assert.Empty(reservedEmpty.Folders);
        Assert.Empty(reservedEmpty.Expected.Members);
        Assert.Equal((ushort)4, reservedEmpty.Header.Flags);
        Assert.Equal(Hash(reserve), reservedEmpty.Header.HeaderReserveSha256);

        var onlyEmpty = Source(File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.OnlyEmpty.cab")));
        var keepRaw = ArchiveCabTransformPlan.Create(Preserve, onlyEmpty, [],
            [Delete(onlyEmpty, "empty.txt")], [], Ct);
        Assert.Empty(keepRaw.Entries);
        Assert.Single(keepRaw.Folders);
        Assert.True(keepRaw.Folders[0].Raw);
        Assert.Equal(0, keepRaw.FolderEntries[0].PlannedBlocks);

        var emptyFolder = Source(File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.EmptyFolder.cab")));
        var renamed = ArchiveCabTransformPlan.Create(Preserve, emptyFolder, [],
            [Rename(emptyFolder, "text.txt", "renamed.txt")], [], Ct);
        Assert.All(renamed.Folders, folder => Assert.True(folder.Raw));
        Assert.Equal(0, renamed.FolderEntries[1].PlannedBlocks);
        Assert.Equal([0u, 0u], renamed.Entries.Where(entry => entry.IFolder == 1)
            .Select(entry => entry.UoffFolderStart));
    }

    [Fact]
    public void Folder_and_block_reserves_allow_only_changes_that_keep_every_source_folder_raw()
    {
        var reserved = Source(File.ReadAllBytes(CabFixtures.Committed("FileCat.Cab.Reserve.cab")));
        Assert.True(reserved.Manifest.Features[10] > 0);
        Assert.True(reserved.Manifest.Features[11] > 0);
        var editCases = new[]
        {
            new[] { Delete(reserved, "a.txt") },
            new[] { Delete(reserved, "a.txt"), Delete(reserved, "b.txt") },
            reserved.Manifest.Members.Select(member => Delete(reserved, member.Name)).ToArray(),
            new[] { Replace(reserved, "one.txt", 1) },
        };
        foreach (var edits in editCases)
        {
            var inputs = edits.Any(edit => edit.Kind == ArchiveChangeKind.Replace) ? new[] { Input(1, [1]) } : [];
            var error = Assert.Throws<ArchiveWriteException>(() =>
                ArchiveCabTransformPlan.Create(Preserve, reserved, inputs, edits, [], Ct));
            Assert.Equal(ArchiveWriteReason.UnsupportedFeature, error.Reason);
            Assert.Equal("CAB-OP-06", error.Data[CabTexts.RefusalIdKey]);
        }
        var added = Assert.Throws<ArchiveWriteException>(() => ArchiveCabTransformPlan.Create(Preserve,
            reserved, [Input(1, [1])], [], [new("new", ArchiveMemberType.File, 1)], Ct));
        Assert.Equal("CAB-OP-06", added.Data[CabTexts.RefusalIdKey]);

        var renamed = ArchiveCabTransformPlan.Create(Preserve, reserved, [],
            [Rename(reserved, "one.txt", "two.txt")], [], Ct);
        Assert.All(renamed.Folders, folder => Assert.True(folder.Raw));
        var empty = ArchiveCabTransformPlan.Create(Preserve, reserved, [Input(1, [])], [],
            [new("empty", ArchiveMemberType.File, 1)], Ct);
        Assert.All(empty.Folders, folder => Assert.True(folder.Raw));

        var headerOnly = Source(CabFixtures.B0().Reserve(40, 0, 0).Build());
        var changed = ArchiveCabTransformPlan.Create(Preserve, headerOnly, [Input(1, [1])],
            [Replace(headerOnly, "a.txt", 1)], [], Ct);
        Assert.Equal((ushort)4, changed.Header.Flags);
        Assert.False(changed.Folders[0].Raw);
        Assert.Equal((ushort)40, changed.Header.CbCFHeader);
    }

    [Fact]
    public void The_last_folder_limit_allows_an_empty_addition_and_names_of_255_bytes()
    {
        var source = Source(CabFixtures.Folders1024().Build());
        var empty = ArchiveCabTransformPlan.Create(Preserve, source, [Input(1, [])], [],
            [new("empty", ArchiveMemberType.File, 1)], Ct);
        Assert.Equal(1024, empty.Folders.Count);
        Assert.All(empty.Folders, folder => Assert.True(folder.Raw));
        Assert.Equal(1024, empty.RequiredWitnesses.Count);
        Assert.Empty(empty.EncodedFolders);

        var created = ArchiveCabTransformPlan.Create(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), null,
            [Input(1, [1])], [], [new(new string('n', 255), ArchiveMemberType.File, 1)], Ct);
        Assert.Equal(255, Assert.Single(created.Entries).NameBytes.Length);
        foreach (string name in new[] { new string('n', 256), string.Concat(Enumerable.Repeat("é", 128)) })
        {
            var error = Assert.Throws<ArchiveWriteException>(() => ArchiveCabTransformPlan.Create(
                ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), null, [Input(1, [1])], [],
                [new(name, ArchiveMemberType.File, 1)], Ct));
            Assert.Equal("CAB-OP-02", error.Data[CabTexts.RefusalIdKey]);
            Assert.Contains("256", ArchiveWriteMessages.Attached(error));
        }
    }

    [Fact]
    public void Overlong_name_refusal_uses_the_first_output_file_and_a_bounded_display_name()
    {
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored);
        string firstNew = new('a', 300), lastNew = new('z', 256);
        var additions = new[]
        {
            new ArchiveTransformAddition(lastNew, ArchiveMemberType.File, 1),
            new ArchiveTransformAddition(firstNew, ArchiveMemberType.File, 2),
        };
        var newError = Assert.Throws<ArchiveWriteException>(() =>
            ArchiveCabTransformPlan.Create(profile, null, [Input(1, [1]), Input(2, [2])], [], additions, Ct));
        Assert.Equal("CAB-OP-02", newError.Data[CabTexts.RefusalIdKey]);
        Assert.Equal(ArchiveWriteReason.InvalidRequest, newError.Reason);
        Assert.Contains("“" + new string('a', 39) + "…" + new string('a', 40) + "”",
            ArchiveWriteMessages.Attached(newError));
        Assert.Contains("300", ArchiveWriteMessages.Attached(newError));
        Assert.True(ArchiveWriteMessages.Attached(newError)!.ToString().Length <= 204);

        var source = Source(CabFixtures.B1().Build());
        string renamed = "s/" + new string('z', 255);
        var sourceError = Assert.Throws<ArchiveWriteException>(() =>
            ArchiveCabTransformPlan.Create(Preserve, source, [Input(1, [1])],
                [Rename(source, "s/one.txt", renamed)],
                [new(firstNew, ArchiveMemberType.File, 1)], Ct));
        Assert.Equal("CAB-OP-02", sourceError.Data[CabTexts.RefusalIdKey]);
        Assert.Contains("257", ArchiveWriteMessages.Attached(sourceError));
        Assert.Contains("“s/", ArchiveWriteMessages.Attached(sourceError));
        Assert.DoesNotContain(new string('a', 39), ArchiveWriteMessages.Attached(sourceError));
    }

    [Fact]
    public void Cabinet_limit_refusal_names_the_uncompressed_result_size()
    {
        const long existing = 1500L << 20, added = 600L << 20;
        var source = CabPlanFixtures.Forged(1_573_248_068,
            new CabPlanFixtures.Folder(0, (uint)existing, 1_573_248_000, 0,
                new CabPlanFixtures.File("big.bin", existing)));
        var input = new ArchiveTransformInput(1, added, Hash([1]),
            new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var error = Assert.Throws<ArchiveWriteException>(() =>
            ArchiveCabTransformPlan.Create(Preserve, source, [input], [],
                [new("added.bin", ArchiveMemberType.File, 1)], Ct));
        Assert.Equal("CAB-OP-04", error.Data[CabTexts.RefusalIdKey]);
        Assert.Equal(ArchiveWriteReason.InvalidRequest, error.Reason);
        // {size} in the application's size wording (UI_TEXT §1): 2,202,009,600 bytes are 2.05 GB.
        Assert.Equal(CabUiText.Text("CAB-OP-04").Replace("{size}", "2.05 GB", StringComparison.Ordinal),
            ArchiveWriteMessages.Attached(error));
    }

    [Fact]
    public void Oversized_input_refusal_shortens_a_long_file_name()
    {
        string name = new('n', 255);
        var input = new ArchiveTransformInput(1, CabFormat.MaxFolderBytes + 1L, Hash([1]),
            new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var error = Assert.Throws<ArchiveWriteException>(() =>
            ArchiveCabTransformPlan.Create(ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), null,
                [input], [], [new(name, ArchiveMemberType.File, 1)], Ct));
        Assert.Equal("CAB-OP-03", error.Data[CabTexts.RefusalIdKey]);
        Assert.Contains("“" + new string('n', 39) + "…" + new string('n', 40) + "”",
            ArchiveWriteMessages.Attached(error));
        Assert.True(ArchiveWriteMessages.Attached(error)!.ToString().Length <= 151);
    }

    [Fact]
    public void Oversized_folder_refusal_names_its_first_replacement_with_a_bounded_name()
    {
        string name = new('n', 255);
        var source = Source(new CabTestBuilder().AddFolder(0, CabTestBuilder.Block.Stored([1, 2]))
            .AddFile("first", 0, 0, 1).AddFile(name, 0, 1, 1).Build());
        var input = new ArchiveTransformInput(1, CabFormat.MaxFolderBytes, Hash([1]),
            new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var error = Assert.Throws<ArchiveWriteException>(() =>
            ArchiveCabTransformPlan.Create(Preserve, source, [input], [Replace(source, name, 1)], [], Ct));
        Assert.Equal("CAB-OP-11", error.Data[CabTexts.RefusalIdKey]);
        Assert.Contains("“" + new string('n', 39) + "…" + new string('n', 40) + "”",
            ArchiveWriteMessages.Attached(error));
        Assert.DoesNotContain("“first”", ArchiveWriteMessages.Attached(error));
        Assert.True(ArchiveWriteMessages.Attached(error)!.ToString().Length <= 217);
    }

    private static Task<ArchiveAssessment> Assess(byte[] bytes, ArchiveWriteProfile profile) =>
        new ArchiveAssessmentClient((nonce, _) => ArchiveAssessmentClientTests.Child.Start(nonce))
            .AssessAsync(new(profile, bytes.Length, Hash(bytes)), () => new MemoryStream(bytes, false), Ct);
}
