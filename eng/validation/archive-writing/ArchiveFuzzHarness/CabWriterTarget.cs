using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Archives.Cab;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

/// <summary>Real CAB plan, transform role, fresh verifier and decoded-member oracle.</summary>
internal static class CabWriterTarget
{
    private const ushort WorkerVersion = ArchiveWorkerProtocol.SecretVersion;
    private sealed record FileModel(string Name, byte[] Bytes, int Folder = -1, bool PreserveMetadata = false);
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static ArchiveTransformInput Input(int id, byte[] bytes, int? attributes = null) =>
        new(id, bytes.Length, Hash(bytes), new ArchiveTimestamp(1577836800, 0),
            localOffsetMinutes: 0, dosAttributes: attributes);

    internal static IEnumerable<(string Name, byte[] Bytes)> Seeds()
    {
        for (byte method = 0; method < 3; method++)
            for (byte mode = 0; mode < 5; mode++)
                for (byte shape = 0; shape < (mode == 1 ? 14 : mode is 2 or 3 ? 2 : 1); shape++)
                {
                    using var stream = new MemoryStream();
                    using var writer = new BinaryWriter(stream);
                    writer.Write(method); writer.Write((byte)15); writer.Write((byte)3); writer.Write(mode);
                    if (mode == 0)
                    {
                        writer.Write((byte)2);
                        WriteMember("b.txt", "bravo"u8, 0x21);
                        WriteMember("a.txt", "alpha"u8, 0x20);
                    }
                    else if (mode == 1)
                    {
                        writer.Write((byte)2); // The target maps the byte to 1 + (value % 6) folders.
                        for (byte folder = 0; folder < 3; folder++)
                        {
                            writer.Write(folder);
                            WriteMember($"d{folder}/f{folder}.bin", folder == 0 ? "first"u8 :
                                folder == 1 ? "second"u8 : "third"u8, 0x20);
                        }
                        writer.Write(shape); writer.Write((ushort)7); writer.Write("changed"u8);
                    }
                    else if (mode == 2)
                    {
                        writer.Write((ushort)8); writer.Write("mutating"u8);
                        writer.Write((byte)(shape == 0 ? 1 : 0));
                        if (shape == 0) { writer.Write((ushort)11); writer.Write((byte)0x5a); }
                    }
                    else if (mode == 3)
                    {
                        writer.Write((ushort)8); writer.Write("mutating"u8);
                        writer.Write((byte)0x5a); writer.Write(shape);
                    }
                    else
                    {
                        writer.Write((ushort)8); writer.Write("mutating"u8);
                    }
                    yield return ($"method{method}-mode{mode}-shape{shape}.bin", stream.ToArray());

                    void WriteMember(string name, ReadOnlySpan<byte> bytes, byte attributes)
                    {
                        byte[] encoded = System.Text.Encoding.ASCII.GetBytes(name);
                        writer.Write(checked((byte)encoded.Length)); writer.Write(encoded);
                        writer.Write(checked((ushort)bytes.Length)); writer.Write(bytes);
                        writer.Write(attributes);
                    }
                }
    }

    internal static bool Exercise(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data.Length > 1048576) return false;
        var reader = new FuzzReader(data);
        int method = reader.Byte() % 3, window = 15 + reader.Byte() % 7, level = 2 + reader.Byte() % 2;
        int mode = reader.Byte() % 5;
        try
        {
            return mode switch
            {
                0 => Create(ref reader, method, window, level),
                1 => Update(ref reader, window),
                2 => MutateCreated(ref reader, method, window, level),
                3 => MutateRaw(ref reader),
                _ => MutateEncodedChecksum(ref reader),
            };
        }
        catch (ArchiveWriteException) { return false; }
    }

    private static ArchiveWriteProfile Profile(int method, int window, int level) => method switch
    {
        0 => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored),
        1 => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Mszip, level: level),
        _ => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, window, level),
    };

    private static bool Create(ref FuzzReader reader, int method, int window, int level)
    {
        ArchiveWriteProfile profile = Profile(method, window, level);
        int count = reader.Byte() % 9;
        var model = new List<FileModel>();
        var inputs = new List<ArchiveTransformInput>();
        var additions = new List<ArchiveTransformAddition>();
        var payloads = new Dictionary<int, byte[]>();
        for (int i = 0; i < count; i++)
        {
            string name = reader.Text(255);
            if (name.Length == 0) name = $"file{i}.bin";
            byte[] bytes = reader.Bytes(reader.UInt16() % 2049);
            int attributes = reader.Byte() & 0x27;
            int id = i + 1;
            model.Add(new(name, bytes)); payloads.Add(id, bytes);
            inputs.Add(Input(id, bytes, attributes));
            additions.Add(new(name, ArchiveMemberType.File, id));
        }
        ArchiveCabTransformPlan plan;
        try { plan = ArchiveCabTransformPlan.Create(profile, null, inputs, [], additions); }
        catch (ArchiveWriteException) { return false; }
        byte[] stage = WriterRun.RebuildAndVerify(ArchiveTransformWire.Prepare(plan, CancellationToken.None),
            WriterRun.Throwing, id => new MemoryStream(payloads[id], writable: false), cabPlan: plan);
        CheckStage(stage, plan, model, null);
        return true;
    }

    private static bool Update(ref FuzzReader reader, int window)
    {
        int count = 1 + reader.Byte() % 6;
        var builder = new CabTestBuilder();
        var model = new List<FileModel>();
        for (int i = 0; i < count; i++)
        {
            ushort method = (reader.Byte() % 3) switch
            {
                0 => (ushort)0, 1 => (ushort)1, _ => (ushort)(3 | window << 8),
            };
            string raw = reader.Text(32);
            string suffix = new(raw.Where(char.IsAsciiLetterOrDigit).Take(16).ToArray());
            string name = $"d{i}/f{i}{suffix}.bin";
            byte[] content = reader.Bytes(reader.UInt16() % 2049);
            _ = reader.Byte(); // Source attributes are fixed here; mutated request bytes select the edits.
            CabTestBuilder.Block[] blocks = content.Length == 0 ? [] :
                [method == 0 ? CabTestBuilder.Block.Stored(content) : method == 1 ?
                    CabTestBuilder.Block.Mszip(content) : CabTestBuilder.Block.LzxRaw(content)];
            builder.AddFolder(method, blocks);
            builder.AddFile(name, (ushort)i, 0, (uint)content.Length);
            builder.AddFile($"d{i}/empty{i}.bin", (ushort)i, (uint)content.Length, 0);
            model.Add(new(name, content, i, PreserveMetadata: true));
            model.Add(new($"d{i}/empty{i}.bin", [], i, PreserveMetadata: true));
        }
        byte[] original = builder.Build();
        string revision = Hash(original);
        ArchiveWriteProfile profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        CabWriteCatalog catalog = StrictCabCatalog.Read(new MemoryStream(original, false), revision, CancellationToken.None);
        var assessment = new ArchiveAssessment(StrictCabCatalog.Manifest(profile, catalog, CancellationToken.None),
            revision, original.Length, revision) { FolderWitnesses = catalog.Witnesses };
        int shape = reader.Byte() % 14;
        byte[] payload = reader.Bytes(reader.UInt16() % 2049);
        var inputs = new List<ArchiveTransformInput>();
        var edits = new List<ArchiveTransformEdit>();
        var additions = new List<ArchiveTransformAddition>();
        var grants = new Dictionary<int, byte[]>();
        var members = assessment.Manifest.Members;
        ArchiveManifestMember first = members.First(member => member.Length != 0 || members.All(item => item.Length == 0));
        ArchiveMemberKey Key(ArchiveManifestMember member, string? catalogRevision = null, int? occurrence = null) =>
            new(catalogRevision ?? revision, member.Name, member.Type, occurrence ?? member.Occurrence);
        void Grant(byte[] bytes)
        { inputs.Add(Input(1, bytes)); grants.Add(1, bytes); }
        int at = model.FindIndex(file => file.Name == first.Name);
        switch (shape)
        {
            case 0: edits.Add(new(ArchiveChangeKind.Delete, Key(first))); model.RemoveAt(at); break;
            case 1:
                edits.Add(new(ArchiveChangeKind.Rename, Key(first), newName: "renamed.bin"));
                model[at] = model[at] with { Name = "renamed.bin", PreserveMetadata = false }; break;
            case 2:
                foreach (var member in members.Where(member => member.Name.StartsWith("d0/", StringComparison.Ordinal)))
                {
                    string renamed = "renamed/" + member.Name[3..];
                    edits.Add(new(ArchiveChangeKind.Rename, Key(member), newName: renamed));
                    int index = model.FindIndex(file => file.Name == member.Name);
                    model[index] = model[index] with { Name = renamed, PreserveMetadata = false };
                }
                break;
            case 3: Grant(payload); edits.Add(new(ArchiveChangeKind.Replace, Key(first), inputId: 1));
                model[at] = model[at] with { Bytes = payload, PreserveMetadata = false }; break;
            case 4: Grant([]); edits.Add(new(ArchiveChangeKind.Replace, Key(first), inputId: 1));
                model[at] = model[at] with { Bytes = [], PreserveMetadata = false }; break;
            case 5: Grant(payload); additions.Add(new("new.bin", ArchiveMemberType.File, 1));
                model.Add(new("new.bin", payload)); break;
            case 6: Grant([]); additions.Add(new("empty.bin", ArchiveMemberType.File, 1));
                model.Add(new("empty.bin", [])); break;
            case 7:
                foreach (var member in members.Where(member => member.Name.StartsWith("d0/", StringComparison.Ordinal)))
                    edits.Add(new(ArchiveChangeKind.Delete, Key(member)));
                model.RemoveAll(file => file.Name.StartsWith("d0/", StringComparison.Ordinal)); break;
            case 8:
                var empty = members.First(member => member.Length == 0);
                edits.Add(new(ArchiveChangeKind.Delete, Key(empty)));
                model.RemoveAt(model.FindIndex(file => file.Name == empty.Name)); break;
            case 9: edits.Add(new(ArchiveChangeKind.Delete, Key(first, new string('0', 64)))); break;
            case 10: edits.Add(new(ArchiveChangeKind.Delete, Key(first, occurrence: first.Occurrence + 1))); break;
            case 11: Grant(payload); break;
            case 12: Grant(payload); additions.Add(new("../x", ArchiveMemberType.File, 1)); break;
            case 13: Grant(payload); additions.Add(new(new string('z', 256), ArchiveMemberType.File, 1)); break;
        }
        ArchiveCabTransformPlan plan;
        try { plan = ArchiveCabTransformPlan.Create(profile, assessment, inputs, edits, additions); }
        catch (ArchiveWriteException) { return false; }
        if (shape >= 9)
            throw new InvalidOperationException("CAB planner accepted a request that must be refused.");
        var held = new Held(original);
        var binding = new ArchiveRetainedBinding(held, held.Observe(CancellationToken.None));
        byte[] stage = WriterRun.RebuildAndVerify(ArchiveTransformWire.Prepare(plan, CancellationToken.None),
            () => new MemoryStream(original, writable: false), id => new MemoryStream(grants[id], writable: false),
            cabPlan: plan, cabOriginal: binding);
        CheckStage(stage, plan, model, original);
        if (plan.Facts.RawFolders > 0) Stats.MarkReach("class-unchanged");
        if (plan.Facts.RemovedFolders > 0) Stats.MarkReach("class-emptied");
        if (plan.Facts.ReencodedFolders > 0) Stats.MarkReach("class-touched");
        if (shape == 6 || model.Any(file => file.Bytes.Length == 0 && file.Folder >= 0 &&
                !plan.Folders.Any(folder => folder.SourceFolder == file.Folder)))
            Stats.MarkReach("rule-7");
        if (plan.Folders.Any(folder => folder.Raw) && plan.Folders.Any(folder => !folder.Raw))
            Stats.MarkReach("raw-and-encoded");
        return true;
    }

    private static bool MutateCreated(ref FuzzReader reader, int method, int window, int level)
    {
        byte[] payload = reader.Bytes(reader.UInt16() % 2049);
        var profile = Profile(method, window, level);
        var input = Input(1, payload);
        ArchiveCabTransformPlan plan = ArchiveCabTransformPlan.Create(profile, null, [input], [],
            [new("payload.bin", ArchiveMemberType.File, 1)]);
        byte[] stage = WriterRun.RebuildAndVerify(ArchiveTransformWire.Prepare(plan, CancellationToken.None),
            WriterRun.Throwing, _ => new MemoryStream(payload, false), cabPlan: plan);
        int changes = reader.Byte() % 9;
        for (int i = 0; i < changes; i++)
        {
            int at = reader.UInt16(); byte value = reader.Byte();
            if (stage.Length == 0) break;
            stage[at % stage.Length] ^= value == 0 ? (byte)1 : value;
        }
        if (!VerifyMutated(stage, plan, null)) return false;
        CheckStage(stage, plan, [new("payload.bin", payload)], null);
        return true;
    }

    private static bool MutateRaw(ref FuzzReader reader)
    {
        byte[] original = CabFixtures.B1().Build();
        string revision = Hash(original);
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var catalog = StrictCabCatalog.Read(new MemoryStream(original, false), revision, CancellationToken.None);
        var source = new ArchiveAssessment(StrictCabCatalog.Manifest(profile, catalog, CancellationToken.None),
            revision, original.Length, revision) { FolderWitnesses = catalog.Witnesses };
        byte[] replacement = reader.Bytes(reader.UInt16() % 2049);
        var old = source.Manifest.Members[0];
        var edit = new ArchiveTransformEdit(ArchiveChangeKind.Replace,
            new(revision, old.Name, old.Type, old.Occurrence), inputId: 1);
        var plan = ArchiveCabTransformPlan.Create(profile, source, [Input(1, replacement)], [edit], []);
        var held = new Held(original);
        var binding = new ArchiveRetainedBinding(held, held.Observe(CancellationToken.None));
        byte[] stage = WriterRun.RebuildAndVerify(ArchiveTransformWire.Prepare(plan, CancellationToken.None),
            () => new MemoryStream(original, false), _ => new MemoryStream(replacement, false),
            cabPlan: plan, cabOriginal: binding);
        var parsed = CabTestParser.Parse(stage);
        int rawFolder = plan.Folders.Select((folder, index) => (folder, index)).First(pair => pair.folder.Raw).index;
        var block = parsed.Folders[rawFolder].Blocks[0];
        stage[block.Start + 8 + block.Reserve.Length] ^= (byte)(reader.Byte() | 1);
        if ((reader.Byte() & 1) != 0)
        {
            uint checksum = CabChecksum.Compute(stage.AsSpan(block.Start + 4, 4 + block.Reserve.Length),
                stage.AsSpan(block.Start + 8 + block.Reserve.Length, block.Packed));
            BinaryPrimitives.WriteUInt32LittleEndian(stage.AsSpan(block.Start), checksum);
        }
        if (VerifyMutated(stage, plan, binding))
            throw new InvalidOperationException("The CAB verifier accepted a changed raw folder.");
        return true;
    }

    private static bool MutateEncodedChecksum(ref FuzzReader reader)
    {
        byte[] payload = reader.Bytes(reader.UInt16() % 2049);
        if (payload.Length == 0) payload = "encoded-data"u8.ToArray();
        byte[] original = CabFixtures.B1().Build();
        string revision = Hash(original);
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var catalog = StrictCabCatalog.Read(new MemoryStream(original, false), revision, CancellationToken.None);
        var source = new ArchiveAssessment(StrictCabCatalog.Manifest(profile, catalog, CancellationToken.None),
            revision, original.Length, revision) { FolderWitnesses = catalog.Witnesses };
        var old = source.Manifest.Members[0];
        var edit = new ArchiveTransformEdit(ArchiveChangeKind.Replace,
            new(revision, old.Name, old.Type, old.Occurrence), inputId: 1);
        var plan = ArchiveCabTransformPlan.Create(profile, source, [Input(1, payload)], [edit], []);
        var held = new Held(original);
        var binding = new ArchiveRetainedBinding(held, held.Observe(CancellationToken.None));
        byte[] stage = WriterRun.RebuildAndVerify(ArchiveTransformWire.Prepare(plan, CancellationToken.None),
            () => new MemoryStream(original, false), _ => new MemoryStream(payload, false),
            cabPlan: plan, cabOriginal: binding);
        var parsed = CabTestParser.Parse(stage);
        int encodedFolder = plan.Folders.Select((folder, index) => (folder, index))
            .First(pair => !pair.folder.Raw && parsed.Folders[pair.index].Blocks.Length > 0).index;
        var block = parsed.Folders[encodedFolder].Blocks[0];
        BinaryPrimitives.WriteUInt32LittleEndian(stage.AsSpan(block.Start), 0);
        if (VerifyMutated(stage, plan, binding))
            throw new InvalidOperationException("The CAB verifier accepted an encoded block without its checksum.");
        return true;
    }

    private static bool VerifyMutated(byte[] stage, ArchiveCabTransformPlan plan, ArchiveRetainedBinding? source)
    {
        var proof = ArchiveCabVerificationProof.ForTransform(source,
            plan.Folders.Select((folder, index) => (folder, index)).Where(pair => pair.folder.Raw)
                .Select(pair => (Output: pair.index, Source: pair.folder.SourceFolder)).ToArray());
        try
        {
            _ = new ArchiveVerificationClient((nonce, _) => new InProcessWorker(nonce, verification: true, WorkerVersion),
                    WorkerFixtures.Queue, WorkerVersion)
                .VerifyAsync(WorkerFixtures.Version(stage), plan.Expected, () => new MemoryStream(stage, false),
                    CancellationToken.None, requiredWitnesses: plan.RequiredWitnesses,
                    encodedFolders: plan.EncodedFolders, cabProof: proof).GetAwaiter().GetResult();
            return true;
        }
        catch (ArchiveWriteException) { return false; }
    }

    private static void CheckStage(byte[] stage, ArchiveCabTransformPlan plan,
        IReadOnlyList<FileModel> model, byte[]? original)
    {
        string revision = Hash(stage);
        var catalog = StrictCabCatalog.Read(new MemoryStream(stage, false), revision, CancellationToken.None);
        var manifest = StrictCabCatalog.Manifest(plan.Expected.Profile, catalog, CancellationToken.None);
        if (manifest.Digest != plan.Expected.Digest)
            throw new InvalidOperationException("CAB writer output differs from the planned manifest.");
        string[] expected = model.Select(file => $"{file.Name}\0{file.Bytes.Length}\0{Hash(file.Bytes)}")
            .Order(StringComparer.Ordinal).ToArray();
        string[] actual = catalog.Files.Select(file => $"{file.Name}\0{file.Length}\0{file.Sha256}")
            .Order(StringComparer.Ordinal).ToArray();
        if (!actual.SequenceEqual(expected))
            throw new InvalidOperationException("CAB writer output differs from the independent member model.");
        using var reader = CabReader.Open("virtual/one.cab", new SingleCab(stage), CancellationToken.None);
        var listed = reader.List(static _ => { }, CancellationToken.None).ToArray();
        if (listed.Length != catalog.Files.Count)
            throw new InvalidOperationException("CAB reader lists a different file count.");
        for (int i = 0; i < listed.Length; i++)
        {
            using var stream = reader.Open(i, CancellationToken.None);
            if (listed[i].Path != catalog.Files[i].Name || listed[i].Size != catalog.Files[i].Length ||
                Convert.ToHexString(SHA256.HashData(stream)) != catalog.Files[i].Sha256)
                throw new InvalidOperationException("CAB reader disagrees with the writer's catalog.");
        }
        var parsed = CabTestParser.Parse(stage);
        foreach (int folder in plan.EncodedFolders)
            foreach (var block in parsed.Folders[folder].Blocks)
                if (block.Checksum == 0)
                    throw new InvalidOperationException("CAB writer left an encoded block without a checksum.");
        if (original is null) return;
        var source = CabTestParser.Parse(original);
        foreach (var file in model.Where(file => file.PreserveMetadata))
        {
            var before = source.Entries.Single(entry => entry.TextName == file.Name);
            var after = parsed.Entries.Single(entry => entry.TextName == file.Name);
            if (!before.Name.AsSpan().SequenceEqual(after.Name) || before.Attributes != after.Attributes ||
                before.Date != after.Date || before.Time != after.Time)
                throw new InvalidOperationException("CAB writer changed untouched file metadata.");
        }
        for (int output = 0; output < plan.Folders.Count; output++)
        {
            var folder = plan.Folders[output];
            if (!folder.Raw) continue;
            var before = source.Folders[folder.SourceFolder];
            var after = parsed.Folders[output];
            if (before.Method != after.Method || !before.Reserve.AsSpan().SequenceEqual(after.Reserve))
                throw new InvalidOperationException("CAB writer changed a raw folder header.");
            var from = source.Folders[folder.SourceFolder].Blocks;
            var to = parsed.Folders[output].Blocks;
            if (from.Length != to.Length || from.Where((block, index) =>
                !original.AsSpan(block.Start, block.TotalBytes).SequenceEqual(stage.AsSpan(to[index].Start, to[index].TotalBytes))).Any())
                throw new InvalidOperationException("CAB writer changed a raw folder record.");
        }
    }

    private sealed class SingleCab(byte[] bytes) : ICabFileAccess
    {
        public Stream OpenRead(string path, bool followFinalLink) => new MemoryStream(bytes, false);
        public IReadOnlyList<string> ListNames(string directory) => ["one.cab"];
        public CabLeafState ObserveLeaf(string leaf) => new(leaf, true, leaf, bytes.Length, Hash(bytes));
    }

    private sealed class Held(byte[] bytes) : IArchiveRetainedFile
    {
        private readonly ArchiveFileObservation observation = new(new("held", bytes.Length, Hash(bytes)),
            "parent", "cabinet.cab", new string('A', 64),
            ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier), null, null);
        public string ObjectIdentity => "held";
        public ArchiveFileObservation Observe(CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); return observation; }
        public void Review(ArchiveFileObservation expected, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); if (!observation.Matches(expected)) throw new IOException("Changed CAB source."); }
        public Stream OpenReadView(ArchiveFileObservation expected, CancellationToken ct)
        { Review(expected, ct); return new MemoryStream(bytes, false); }
    }
}
