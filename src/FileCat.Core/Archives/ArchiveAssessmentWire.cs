using System.Buffers.Binary;
using System.Text;

namespace FileCat.Core.Archives;

public sealed record ArchiveAssessmentRequest(ArchiveWriteProfile Profile, long SourceLength, string SourceSha256);
public sealed record ArchiveAssessment(ArchiveWriteManifest Manifest, string CatalogRevision, long SourceLength, string SourceSha256)
{
    public IReadOnlyList<ArchiveCabFolderWitness>? FolderWitnesses { get; init; }
}
public sealed record ArchiveCatalogEnvelope(ArchiveWriteProfile Profile, int Members, long LogicalBytes, string CatalogRevision,
    string SourceSha256, string ManifestDigest, string ContentDigest, string MetadataDigest, byte[] Features);

/// <summary>Exact bounded schema for assessment. It carries numeric stream grants and semantic member data, never paths.</summary>
public static class ArchiveAssessmentWire
{
    public static ReadOnlySpan<byte> Hello => [1, 0, 2, 0, 0, 0, 0, 0]; // protocol 1, record generation 2, reserved 0
    // A fresh verifier derives the complete catalog independently. Its role cannot be substituted with an assessor
    // on the same framed channel, even though the read-only request/catalog schema is deliberately shared.
    public static ReadOnlySpan<byte> VerificationHello => [1, 0, 2, 0, 3, 0, 0, 0];
    public static ReadOnlySpan<byte> HelloFor(bool verification, ushort protocolVersion) => protocolVersion switch
    {
        ArchiveWorkerProtocol.Version => verification ? VerificationHello : Hello,
        ArchiveWorkerProtocol.SecretVersion => verification ? [2, 0, 2, 0, 3, 0, 0, 0] : [2, 0, 2, 0, 1, 0, 0, 0],
        _ => throw Fault(),
    };
    public static string RequestDigest(ArchiveAssessmentRequest request) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Request(request)));

    public static void Validate(ArchiveAssessmentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Profile);
        ArchiveWritePolicy.ValidateDigest(request.SourceSha256);
        if (request.SourceLength is < 0 or > ArchiveWritePolicy.MaxPhysicalBytes)
            throw new ArchiveWriteException(ArchiveWriteReason.InvalidRequest, "The assessed source length is invalid.");
    }

    public static byte[] Request(ArchiveAssessmentRequest request)
    {
        Validate(request);
        return Encode(writer => { writer.Write(ArchiveWriteManifest.Schema); Profile(writer, request.Profile);
            writer.Write(request.SourceLength); Digest(writer, request.SourceSha256); });
    }

    public static ArchiveAssessmentRequest ReadRequest(ReadOnlySpan<byte> data)
    {
        try
        {
            var reader = new Packet(data); reader.Schema();
            var profile = reader.Profile(); long length = reader.Long(); string digest = reader.Digest(); reader.End();
            var request = new ArchiveAssessmentRequest(profile, length, digest); Validate(request); return request;
        }
        catch (ArchiveWriteException) { throw Fault(); }
    }

    public static byte[] Catalog(ArchiveAssessment result)
    {
        var manifest = result.Manifest;
        ArchiveWritePolicy.ValidateDigest(result.CatalogRevision);
        ArchiveWritePolicy.ValidateDigest(result.SourceSha256);
        return Encode(writer =>
        {
            writer.Write(ArchiveWriteManifest.Schema); Profile(writer, manifest.Profile);
            writer.Write(manifest.Members.Count); writer.Write(manifest.LogicalBytes);
            Digest(writer, result.CatalogRevision); Digest(writer, result.SourceSha256);
            Digest(writer, manifest.Digest); Digest(writer, manifest.ContentDigest); Digest(writer, manifest.MetadataDigest);
            writer.Write(manifest.Features.Length); writer.Write(manifest.Features);
        });
    }

    public static ArchiveCatalogEnvelope ReadCatalog(ReadOnlySpan<byte> data, ArchiveAssessmentRequest expected, ArchiveWriteBudget budget)
    {
        try
        {
            var reader = new Packet(data); reader.Schema();
            var profile = reader.Profile();
            int count = reader.Integer(); long logical = reader.Long();
            if (profile != expected.Profile || count is < 0 or > ArchiveWritePolicy.MaxMembers ||
                profile.Format == ArchiveWriteFormat.Cab && count > Cab.CabFormat.MaxFiles ||
                logical is < 0 or > ArchiveWritePolicy.MaxLogicalBytes) throw Fault();
            string revision = reader.Digest(), source = reader.Digest(), manifest = reader.Digest(), content = reader.Digest(), metadata = reader.Digest();
            if (source != expected.SourceSha256 ||
                (profile.Format is ArchiveWriteFormat.Tar or ArchiveWriteFormat.Cab) && revision != source) throw Fault();
            var features = reader.Blob(ArchiveWritePolicy.MaxDataFrameBytes);
            if (profile.Format == ArchiveWriteFormat.Cab) ArchiveCabFeatures.Validate(features, count);
            budget.AddMetadata(features.Length, features.Length);
            byte[] frozen = features.ToArray(); reader.End();
            return new(profile, count, logical, revision, source, manifest, content, metadata, frozen);
        }
        catch (ArchiveWriteException ex) when (ex.Reason != ArchiveWriteReason.BudgetExceeded) { throw Fault(); }
    }

    public static byte[] Member(ArchiveManifestMember member)
    {
        int nameBytes = ArchiveWritePolicy.Utf8.GetByteCount(member.Name);
        int length = checked(2 + 4 + nameBytes + 4 + 4 + 8 + 32 + 4 + member.Metadata.Length);
        if (length > ArchiveWritePolicy.MaxEntryMetadataBytes) throw ArchiveWriteBudget.Limit();
        return Encode(writer =>
        {
            writer.Write(ArchiveWriteManifest.Schema); writer.Write(nameBytes); writer.Write(ArchiveWritePolicy.Utf8.GetBytes(member.Name));
            writer.Write((int)member.Type); writer.Write(member.Occurrence); writer.Write(member.Length); Digest(writer, member.Sha256);
            writer.Write(member.Metadata.Length); writer.Write(member.Metadata);
        }, length);
    }

    public static ArchiveManifestMember ReadMember(ReadOnlySpan<byte> data, ArchiveWriteBudget budget)
    {
        try
        {
            if (data.Length > ArchiveWritePolicy.MaxEntryMetadataBytes) throw Fault();
            var reader = new Packet(data); reader.Schema();
            var nameBytes = reader.Blob(ArchiveWritePolicy.MaxNameBytes);
            int chars;
            try { chars = ArchiveWritePolicy.Utf8.GetCharCount(nameBytes); }
            catch (DecoderFallbackException) { throw Fault(); }
            if (chars is <= 0 or > ArchiveWritePolicy.MaxNameChars) throw Fault();
            var type = (ArchiveMemberType)reader.Integer(); int occurrence = reader.Integer();
            long length = reader.Long(); string digest = reader.Digest();
            if (!Enum.IsDefined(type) || occurrence is < 0 or >= ArchiveWritePolicy.MaxMembers ||
                length is < 0 or > ArchiveWritePolicy.MaxPayloadBytes || type == ArchiveMemberType.Directory && length != 0) throw Fault();
            var metadata = reader.Blob(ArchiveWritePolicy.MaxEntryMetadataBytes); reader.End();
            ArchiveWriteManifest.Reserve(budget, chars, nameBytes.Length, metadata.Length, length);
            string name = ArchiveWritePolicy.Utf8.GetString(nameBytes);
            return new(name, type, occurrence, length, digest, metadata);
        }
        catch (ArchiveWriteException ex) when (ex.Reason != ArchiveWriteReason.BudgetExceeded) { throw Fault(); }
    }

    public static ArchiveManifestMember ReadCabMember(ReadOnlySpan<byte> data, ArchiveWriteBudget budget)
    {
        try
        {
            var member = ReadMember(data, budget);
            if (member.Type != ArchiveMemberType.File || member.Length > Cab.CabFormat.MaxFolderBytes) throw Fault();
            _ = ArchiveCabMetadata.Decode(member.Metadata, member.Name);
            return member;
        }
        catch (ArchiveWriteException error) when (error.Reason != ArchiveWriteReason.BudgetExceeded) { throw Fault(); }
    }

    public static byte[] FolderWitnesses(IReadOnlyList<ArchiveCabFolderWitness> witnesses)
    {
        ArgumentNullException.ThrowIfNull(witnesses);
        if (witnesses.Count > Cab.CabFormat.MaxWritableFolders) throw Fault();
        byte[] value = new byte[6 + 44 * witnesses.Count];
        BinaryPrimitives.WriteUInt16LittleEndian(value, 1);
        BinaryPrimitives.WriteInt32LittleEndian(value.AsSpan(2), witnesses.Count);
        for (int i = 0; i < witnesses.Count; i++)
        {
            var witness = witnesses[i] ?? throw Fault();
            ArchiveWritePolicy.ValidateDigest(witness.Sha256);
            if (witness.RunBytes < 0 || witness.BlocksWithoutChecksum is < 0 or > ushort.MaxValue ||
                witness.IncorrectZeroChecksums < 0 || witness.IncorrectZeroChecksums > witness.BlocksWithoutChecksum)
                throw Fault();
            Span<byte> row = value.AsSpan(6 + 44 * i, 44);
            Convert.FromHexString(witness.Sha256).CopyTo(row);
            BinaryPrimitives.WriteInt64LittleEndian(row[32..], witness.RunBytes);
            BinaryPrimitives.WriteUInt16LittleEndian(row[40..], (ushort)witness.BlocksWithoutChecksum);
            BinaryPrimitives.WriteUInt16LittleEndian(row[42..], (ushort)witness.IncorrectZeroChecksums);
        }
        return value;
    }

    public static IReadOnlyList<ArchiveCabFolderWitness> ReadFolderWitnesses(ReadOnlySpan<byte> data, int expectedCount)
    {
        if (data.Length < 6 || BinaryPrimitives.ReadUInt16LittleEndian(data) != 1 ||
            expectedCount is < 0 or > Cab.CabFormat.MaxWritableFolders)
            throw Fault();
        int count = BinaryPrimitives.ReadInt32LittleEndian(data[2..]);
        if (count != expectedCount || data.Length != 6 + 44 * count) throw Fault();
        var result = new ArchiveCabFolderWitness[count];
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> row = data.Slice(6 + 44 * i, 44);
            long bytes = BinaryPrimitives.ReadInt64LittleEndian(row[32..]);
            int without = BinaryPrimitives.ReadUInt16LittleEndian(row[40..]);
            int incorrect = BinaryPrimitives.ReadUInt16LittleEndian(row[42..]);
            if (bytes < 0 || incorrect > without) throw Fault();
            result[i] = new(Convert.ToHexString(row[..32]), bytes, without, incorrect);
        }
        return Array.AsReadOnly(result);
    }

    public static void ValidateCabResponse(ArchiveCatalogEnvelope catalog,
        IReadOnlyList<ArchiveManifestMember> members, IReadOnlyList<ArchiveCabFolderWitness> witnesses,
        long sourceLength)
    {
        if (catalog.Profile.Format != ArchiveWriteFormat.Cab ||
            sourceLength is < 0 or > ArchiveWritePolicy.MaxPhysicalBytes ||
            members.Count != catalog.Members) throw Fault();
        ReadOnlySpan<byte> features = catalog.Features;
        try { ArchiveCabFeatures.Validate(features, members.Count); }
        catch (ArchiveWriteException) { throw Fault(); }
        int folders = BinaryPrimitives.ReadUInt16LittleEndian(features[44..]);
        if (witnesses.Count != folders) throw Fault();
        int member = 0;
        long runSum = 0;
        for (int i = 0; i < folders; i++)
        {
            ReadOnlySpan<byte> row = features.Slice(46 + 10 * i, 10);
            ushort method = BinaryPrimitives.ReadUInt16LittleEndian(row);
            int blocks = BinaryPrimitives.ReadUInt16LittleEndian(row[2..]);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(row[4..]);
            int files = BinaryPrimitives.ReadUInt16LittleEndian(row[8..]);
            long fileBytes = 0;
            for (int j = 0; j < files; j++)
            {
                if (member >= members.Count) throw Fault();
                var item = members[member++];
                if (item.Type != ArchiveMemberType.File || item.Length > Cab.CabFormat.MaxFolderBytes)
                    throw Fault();
                try { _ = ArchiveCabMetadata.Decode(item.Metadata, item.Name); }
                catch (ArchiveWriteException) { throw Fault(); }
                fileBytes += item.Length;
                if (fileBytes > size) throw Fault();
            }
            if (fileBytes != size) throw Fault();
            var witness = witnesses[i];
            long minimum = (long)blocks * (Cab.CabFormat.DataHeaderBytes + features[11]);
            long maximum = (long)blocks * (Cab.CabFormat.DataHeaderBytes + features[11] + Cab.CabFormat.FdiBlockLimit(method));
            if (witness.RunBytes < minimum || witness.RunBytes > maximum ||
                witness.BlocksWithoutChecksum is < 0 or > ushort.MaxValue ||
                witness.IncorrectZeroChecksums < 0 ||
                witness.IncorrectZeroChecksums > witness.BlocksWithoutChecksum ||
                witness.BlocksWithoutChecksum > blocks ||
                witness.RunBytes > sourceLength - runSum)
                throw Fault();
            runSum += witness.RunBytes;
        }
        if (member != members.Count) throw Fault();
    }

    public static void VerifyComplete(ArchiveCatalogEnvelope envelope, ArchiveWriteManifest observed)
    {
        if (envelope.Members != observed.Members.Count || envelope.LogicalBytes != observed.LogicalBytes ||
            envelope.ManifestDigest != observed.Digest || envelope.ContentDigest != observed.ContentDigest ||
            envelope.MetadataDigest != observed.MetadataDigest) throw Fault();
    }

    private static byte[] Encode(Action<BinaryWriter> write, int capacity = 256)
    {
        using var stream = new MemoryStream(capacity);
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true)) write(writer);
        if (stream.Length > ArchiveWritePolicy.MaxEntryMetadataBytes) throw ArchiveWriteBudget.Limit();
        return stream.ToArray();
    }
    private static void Profile(BinaryWriter writer, ArchiveWriteProfile profile)
        => ArchiveWriteProfileEncoding.Write(writer, profile);
    private static void Digest(BinaryWriter writer, string digest)
    { ArchiveWritePolicy.ValidateDigest(digest); writer.Write(Convert.FromHexString(digest)); }
    internal static ArchiveWriteException Fault() => new(ArchiveWriteReason.ProtocolViolation, "The archive worker's assessment contract is invalid.");

    private ref struct Packet(ReadOnlySpan<byte> data)
    {
        private ReadOnlySpan<byte> _data = data;
        public ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > _data.Length) throw Fault();
            var result = _data[..count]; _data = _data[count..]; return result;
        }
        public int Integer() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public long Long() => BinaryPrimitives.ReadInt64LittleEndian(Take(8));
        public void Schema() { if (BinaryPrimitives.ReadUInt16LittleEndian(Take(2)) != ArchiveWriteManifest.Schema) throw Fault(); }
        public string Digest() => Convert.ToHexString(Take(32));
        public ArchiveWriteProfile Profile() => ArchiveWriteProfileEncoding.Read(ref _data);
        public ReadOnlySpan<byte> Blob(int maximum)
        { int length = Integer(); if (length < 0 || length > maximum) throw Fault(); return Take(length); }
        public void End() { if (_data.Length != 0) throw Fault(); }
    }
}
