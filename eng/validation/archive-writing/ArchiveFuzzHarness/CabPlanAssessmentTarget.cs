using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

/// <summary>Hostile CAB assessment records, as if a worker supplied their contents to the parent.</summary>
internal static class CabPlanAssessmentTarget
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly ArchiveWriteProfile Profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
    private const long ClaimedSourceLength = 1048576;

    internal static IEnumerable<(string Name, byte[] Bytes)> Seeds()
    {
        (string Name, byte[] Bytes)[] sources =
        [
            ("mixed", CabFixtures.B1().Build()),
            ("empties", new CabTestBuilder().AddFolder(0).AddFile("empty", 0, 0, 0).Build()),
            ("reserve", CabFixtures.B0().Reserve(40, 2, 5).Build()),
            ("signed", CabFixtures.Signed()),
        ];
        foreach (var (name, bytes) in sources)
        {
            string revision = Convert.ToHexString(SHA256.HashData(bytes));
            CabWriteCatalog catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false),
                revision, CancellationToken.None);
            ArchiveWriteManifest manifest = StrictCabCatalog.Manifest(Profile, catalog, CancellationToken.None);
            for (byte shape = 0; shape < 14; shape++)
                yield return ($"{name}-shape{shape}.bin", Serialize(manifest, catalog.Witnesses, shape));
        }
    }

    private static byte[] Serialize(ArchiveWriteManifest manifest,
        IReadOnlyList<ArchiveCabFolderWitness> witnesses, byte shape)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        writer.Write(checked((ushort)manifest.Features.Length)); writer.Write(manifest.Features);
        writer.Write(checked((byte)manifest.Members.Count));
        foreach (var member in manifest.Members)
        {
            byte[] name = Utf8.GetBytes(member.Name);
            writer.Write(checked((byte)name.Length)); writer.Write(name);
            writer.Write(checked((uint)member.Length)); writer.Write(Convert.FromHexString(member.Sha256));
            writer.Write(checked((byte)member.Metadata.Length)); writer.Write(member.Metadata);
        }
        writer.Write(checked((byte)witnesses.Count));
        foreach (var witness in witnesses)
        {
            writer.Write(Convert.FromHexString(witness.Sha256));
            writer.Write(witness.RunBytes); writer.Write(witness.BlocksWithoutChecksum);
        }
        writer.Write(shape); writer.Write("assessment-payload"u8);
        return output.ToArray();
    }

    internal static bool Exercise(ReadOnlySpan<byte> input)
    {
        if (input.Length < 4 || input.Length > 1048576) return false;
        var reader = new Reader(input);
        if (!reader.TryU16(out int featureLength) || featureLength > 46 + 10 * 64 ||
            !reader.TryBytes(featureLength, out ReadOnlySpan<byte> featureSpan) ||
            !reader.TryByte(out int memberCount) || memberCount > 64)
            return false;
        byte[] features = featureSpan.ToArray();
        var members = new ArchiveManifestMember[memberCount];
        bool metadataValid = true;
        try
        {
            var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < memberCount; i++)
            {
                if (!reader.TryByte(out int nameLength) || nameLength == 0 ||
                    !reader.TryBytes(nameLength, out var rawName) || !reader.TryU32(out uint length) ||
                    !reader.TryBytes(32, out var rawHash) || !reader.TryByte(out int metadataLength) ||
                    !reader.TryBytes(metadataLength, out var metadata)) return false;
                string name;
                try { name = Utf8.GetString(rawName); }
                catch (DecoderFallbackException) { return false; }
                int occurrence = occurrences.GetValueOrDefault(name);
                occurrences[name] = occurrence + 1;
                members[i] = new ArchiveManifestMember(name, ArchiveMemberType.File, occurrence,
                    length, Convert.ToHexString(rawHash), metadata);
                try { _ = ArchiveCabMetadata.Decode(metadata, name); }
                catch (ArchiveWriteException) { metadataValid = false; }
            }
            if (!reader.TryByte(out int witnessCount) || witnessCount > 64) return false;
            var witnesses = new ArchiveCabFolderWitness[witnessCount];
            long runTotal = 0;
            bool invalidRuns = false;
            for (int i = 0; i < witnessCount; i++)
            {
                if (!reader.TryBytes(32, out var hash) || !reader.TryI64(out long run) ||
                    !reader.TryI32(out int absent)) return false;
                witnesses[i] = new(Convert.ToHexString(hash), run, absent, 0);
                if (run < 0 || run > ClaimedSourceLength || runTotal > ClaimedSourceLength - run)
                    invalidRuns = true;
                else runTotal += run;
            }
            if (!reader.TryByte(out int shape)) return false;
            ReadOnlySpan<byte> payload = reader.Remaining;
            bool featuresValid = true;
            try { ArchiveCabFeatures.Validate(features, memberCount); }
            catch (ArchiveWriteException) { featuresValid = false; }
            var manifest = new ArchiveWriteManifest(Profile, members, features);
            string revision = Convert.ToHexString(SHA256.HashData(input));
            var assessment = new ArchiveAssessment(manifest, revision, ClaimedSourceLength, revision)
            { FolderWitnesses = witnesses };
            var inputs = new List<ArchiveTransformInput>();
            var edits = new List<ArchiveTransformEdit>();
            var additions = new List<ArchiveTransformAddition>();
            MakeRequest(shape % 14, payload, assessment, inputs, edits, additions);

            ArchiveCabTransformPlan plan;
            try { plan = ArchiveCabTransformPlan.Create(Profile, assessment, inputs, edits, additions); }
            catch (ArchiveWriteException) { return false; }
            if (!featuresValid || !metadataValid || invalidRuns)
                throw new InvalidOperationException("The CAB planner accepted malformed worker assessment facts.");
            if (plan.Folders.Count > CabFormat.MaxWritableFolders || plan.Expected.Members.Count > CabFormat.MaxFiles ||
                ArchiveCabTransformPlan.OutputBound(plan) is < 1024 or > CabFormat.MaxCabinetBytes)
                throw new InvalidOperationException("The CAB planner exceeded a format or output bound.");
            foreach (var member in plan.Expected.Members)
            {
                if (member.Type != ArchiveMemberType.File || !CabNames.TryEncode(member.Name, out byte[] name, out _) ||
                    name.Length > CabFormat.MaxNameBytes)
                    throw new InvalidOperationException("The CAB planner emitted an unsafe file name.");
                _ = ArchiveCabMetadata.Decode(member.Metadata, member.Name);
            }
            foreach (var (output, witness) in plan.RequiredWitnesses)
            {
                var folder = plan.Folders[output];
                if (!folder.Raw || folder.SourceFolder < 0 ||
                    witness != witnesses[folder.SourceFolder].Sha256 ||
                    folder.DataBytesBound != witnesses[folder.SourceFolder].RunBytes)
                    throw new InvalidOperationException("The CAB planner changed a raw folder witness.");
            }
            var repeated = ArchiveCabTransformPlan.Create(Profile, assessment, inputs, edits, additions);
            if (repeated.Expected.Digest != plan.Expected.Digest)
                throw new InvalidOperationException("The CAB planner changed its expected manifest on repetition.");
            if (plan.Facts.RawFolders > 0) Stats.MarkReach("class-unchanged");
            if (plan.Facts.RemovedFolders > 0) Stats.MarkReach("class-emptied");
            if (plan.Facts.ReencodedFolders > 0) Stats.MarkReach("class-touched");
            if (shape % 14 is 6 or 8 && plan.Expected.Members.Any(member => member.Length == 0))
                Stats.MarkReach("rule-7");
            return true;
        }
        catch (ArchiveWriteException) { return false; }
    }

    private static void MakeRequest(int shape, ReadOnlySpan<byte> payload, ArchiveAssessment source,
        List<ArchiveTransformInput> inputs, List<ArchiveTransformEdit> edits,
        List<ArchiveTransformAddition> additions)
    {
        var members = source.Manifest.Members;
        if (members.Count == 0 && shape is not (5 or 6 or 11 or 12 or 13)) return;
        ArchiveManifestMember first = members.Count == 0 ? null! : members[0];
        ArchiveMemberKey Key(ArchiveManifestMember member, string? revision = null, int? occurrence = null) =>
            new(revision ?? source.CatalogRevision, member.Name, member.Type, occurrence ?? member.Occurrence);
        void Input(byte[] bytes)
        {
            inputs.Add(new ArchiveTransformInput(1, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)),
                new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        }
        byte[] content = payload[..Math.Min(2048, payload.Length)].ToArray();
        switch (shape)
        {
            case 0: break;
            case 1: edits.Add(new(ArchiveChangeKind.Delete, Key(first))); break;
            case 2: edits.Add(new(ArchiveChangeKind.Rename, Key(first), newName: "renamed.bin")); break;
            case 3: Input(content); edits.Add(new(ArchiveChangeKind.Replace, Key(first), inputId: 1)); break;
            case 4: Input([]); edits.Add(new(ArchiveChangeKind.Replace, Key(first), inputId: 1)); break;
            case 5: Input(content); additions.Add(new("new.bin", ArchiveMemberType.File, 1)); break;
            case 6: Input([]); additions.Add(new("empty.bin", ArchiveMemberType.File, 1)); break;
            case 7:
                int count = source.Manifest.Features.Length >= 56 ?
                    BinaryPrimitives.ReadUInt16LittleEndian(source.Manifest.Features[54..]) : 1;
                for (int i = 0; i < Math.Min(count, members.Count); i++)
                    edits.Add(new(ArchiveChangeKind.Delete, Key(members[i])));
                break;
            case 8:
                var empty = members.FirstOrDefault(member => member.Length == 0) ?? first;
                edits.Add(new(ArchiveChangeKind.Delete, Key(empty))); break;
            case 9: edits.Add(new(ArchiveChangeKind.Delete, Key(first, new string('0', 64)))); break;
            case 10: edits.Add(new(ArchiveChangeKind.Delete, Key(first, occurrence: first.Occurrence + 1))); break;
            case 11: Input(content); break;
            case 12: Input(content); additions.Add(new("../x", ArchiveMemberType.File, 1)); break;
            case 13: Input(content); additions.Add(new(new string('z', 256), ArchiveMemberType.File, 1)); break;
        }
    }

    private ref struct Reader(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> remaining = bytes;
        internal ReadOnlySpan<byte> Remaining => remaining;
        internal bool TryBytes(int count, out ReadOnlySpan<byte> value)
        {
            if (count < 0 || count > remaining.Length) { value = default; return false; }
            value = remaining[..count]; remaining = remaining[count..]; return true;
        }
        internal bool TryByte(out int value)
        {
            if (!TryBytes(1, out var bytes)) { value = 0; return false; }
            value = bytes[0]; return true;
        }
        internal bool TryU16(out int value)
        {
            if (!TryBytes(2, out var bytes)) { value = 0; return false; }
            value = BinaryPrimitives.ReadUInt16LittleEndian(bytes); return true;
        }
        internal bool TryU32(out uint value)
        {
            if (!TryBytes(4, out var bytes)) { value = 0; return false; }
            value = BinaryPrimitives.ReadUInt32LittleEndian(bytes); return true;
        }
        internal bool TryI32(out int value)
        {
            if (!TryBytes(4, out var bytes)) { value = 0; return false; }
            value = BinaryPrimitives.ReadInt32LittleEndian(bytes); return true;
        }
        internal bool TryI64(out long value)
        {
            if (!TryBytes(8, out var bytes)) { value = 0; return false; }
            value = BinaryPrimitives.ReadInt64LittleEndian(bytes); return true;
        }
    }
}
