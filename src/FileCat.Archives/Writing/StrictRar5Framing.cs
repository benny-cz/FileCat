using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using FileCat.Archives.Rar;
using FileCat.Core.Archives;
using FileCat.Core.Localization;

namespace FileCat.Archives.Writing;

internal sealed record Rar5RawOwner(ulong Flags, byte[]? UserName, byte[]? GroupName, ulong? UserId, ulong? GroupId);
internal sealed record Rar5RawTimes(ulong Flags, ArchiveTimestamp? Modified, ArchiveTimestamp? Created, ArchiveTimestamp? Accessed);
internal sealed record Rar5PhysicalMember(string Name, ArchiveMemberType Type, int Occurrence, long HeaderOffset,
    long DataOffset, long PackedLength, long Length, uint Attributes, int Host, ulong Compression,
    ArchiveTimestamp? BasicModified, uint? Crc32, Rar5RawTimes? Times, byte[]? Blake2sp,
    Rar5RawOwner? Owner, Rar5CryptoParameters? Encryption)
{
    internal ulong HeaderFlags { get; init; }
    internal int Method => (int)((Compression >> 7) & 7);
    internal int AlgorithmVersion => (int)(Compression & 63);
    internal long DictionaryBytes
    {
        get
        {
            if (Method == 0) return 0;
            long dictionary = 0x20000L << (int)((Compression >> 10) & 31);
            return AlgorithmVersion == 1 ? dictionary + dictionary / 32 * (long)((Compression >> 15) & 31) : dictionary;
        }
    }
    internal ArchiveTimestamp? Modified => Times?.Modified ?? BasicModified;
}

/// <summary>
/// Complete admitted physical framing, not a content assessment or permission to rewrite. Every payload byte has
/// been read into the physical revision hash, but its plaintext SHA/CRC, compressed end and filter features still
/// require a separate strict decoder pass. Salt/IV/check records stay job-local; this object is never a journal DTO.
/// </summary>
internal sealed record Rar5PhysicalCatalog(IReadOnlyList<Rar5PhysicalMember> Members, string Revision, long Length,
    bool HiddenNames, int? HeaderKdfPower)
{
    internal long RetainedHeapBytes { get; init; }
    internal ulong MainHeaderFlags { get; init; }
    internal ulong EndHeaderFlags { get; init; }
    internal ulong EncryptionHeaderFlags { get; init; }
    internal bool? HeaderPasswordCheckPresent { get; init; }
}

/// <summary>
/// Bounded stream-only observer of RAR5 raw headers, independent from tolerant browsing. Exact optional metadata,
/// occurrences and extents survive observation; unknown/unsupported structures refuse instead of disappearing.
/// No pathname, file opening, publication, deletion or implicit producer-based admission.
/// </summary>
internal static class StrictRar5Framing
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const long FileTimeEpochSeconds = -11644473600;

    internal static Rar5PhysicalCatalog Read(Stream input, CancellationToken ct, Rar5ReadPasswordSession? password = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanRead || !input.CanSeek || input.Position != 0 || input.Length < 8)
            throw Invalid(WritingMsg.RarFramingSourceGrantInvalidText);
        if (input.Length > ArchiveWritePolicy.MaxPhysicalBytes) throw Limit();
        ct.ThrowIfCancellationRequested();
        using var source = new Forward(input, ct);
        var budget = new ArchiveWriteBudget();
        // Reserve the peak owned raw/decrypted/cipher header arrays and the fixed streaming buffer up front.
        budget.AddMetadata(0, 3L * ArchiveWritePolicy.MaxEntryMetadataBytes + (128 << 10));
        var members = new List<Rar5PhysicalMember>();
        var occurrences = new Dictionary<(string, ArchiveMemberType), int>();
        Rar5CryptoParameters? headers = null;
        bool main = false; int records = 0; ulong mainFlags = 0, encryptionFlags = 0;
        try
        {
            Span<byte> signature = stackalloc byte[8]; source.ReadExactly(signature);
            if (!signature.SequenceEqual((ReadOnlySpan<byte>)[0x52, 0x61, 0x72, 0x21, 0x1a, 7, 1, 0]))
                throw Unsupported(WritingMsg.ThisSourceNotUnprefixedRar5ContainerText);
            while (source.Position < source.Length)
            {
                ct.ThrowIfCancellationRequested();
                if (++records > ArchiveWritePolicy.MaxMembers + 3) throw Limit();
                long position = source.Position; byte[]? raw = null;
                try
                {
                    int sizeBytes, size;
                    if (headers is null) raw = PlainHeader(source, budget, out sizeBytes, out size);
                    else
                    {
                        raw = password!.ReadHeader(source, position, headers, out sizeBytes, out size, out long end, ct,
                            ArchiveWritePolicy.MaxEntryMetadataBytes, bytes => budget.AddMetadata(bytes, 0));
                        if (end != source.Position) throw Invalid(WritingMsg.EncryptedRarHeaderChangedItsPhysicalText);
                    }
                    var fields = new RarHeaderReader(raw.AsSpan(4 + sizeBytes, size));
                    int kind = fields.Int(int.MaxValue); ulong flags = fields.VarInt();
                    if ((flags & ~7UL) != 0) throw Unsupported(WritingMsg.RarVolumeDependentUnknownHeaderFlagsText);
                    long extraLength = (flags & 1) == 0 ? 0 : fields.Size();
                    long packed = (flags & 2) == 0 ? 0 : fields.Size();
                    if (extraLength > fields.Remaining || packed > source.Length - source.Position)
                        throw Invalid(WritingMsg.RarHeaderPayloadExtendsBeyondItsText);
                    var body = new RarHeaderReader(fields.Bytes(fields.Remaining - extraLength));
                    var extras = fields.Rest();
                    if (kind == 4)
                    {
                        if (main || headers is not null || records != 1 || packed != 0 || extraLength != 0 || (flags & 3) != 0)
                            throw Invalid(WritingMsg.RarEncryptionHeaderMisplacedHasUnsupportedText);
                        headers = Rar5CryptoParameters.Parse(body.Rest(), header: true);
                        encryptionFlags = flags;
                        if (password is null) throw ArchiveWriteException.PasswordRequired();
                        password.Keys(headers);
                    }
                    else if (kind == 1)
                    {
                        if (main || members.Count != 0 || packed != 0 || extraLength != 0 || (flags & 3) != 0)
                            throw Unsupported(WritingMsg.RepeatedRarMainHeadersArchiveMetadataText);
                        if (body.VarInt() != 0) throw Unsupported(WritingMsg.RarVolumeSolidRecoveryLockedArchiveText);
                        End(body); main = true; mainFlags = flags;
                    }
                    else if (kind == 2)
                    {
                        if (!main) throw Invalid(WritingMsg.RarMemberPrecedesMainHeaderText);
                        budget.AddMember();
                        var member = Member(ref body, extras, position, source.Position, packed, budget, occurrences) with { HeaderFlags = flags };
                        members.Add(member); source.Drain(packed);
                    }
                    else if (kind == 5)
                    {
                        if (!main || packed != 0 || extraLength != 0 || (flags & 3) != 0)
                            throw Invalid(WritingMsg.RarEndHeaderMisplacedHasUnexpectedText);
                        if (body.VarInt() != 0) throw Unsupported(WritingMsg.ContinuingRarVolumeCannotRewrittenByText);
                        End(body); source.End();
                        return new(members.AsReadOnly(), source.Digest(), source.Length, headers is not null, headers?.CountPower)
                            { RetainedHeapBytes = budget.RetainedHeapBytes, MainHeaderFlags = mainFlags, EndHeaderFlags = flags,
                                EncryptionHeaderFlags = encryptionFlags, HeaderPasswordCheckPresent = headers is null ? null : headers.Check.Length != 0 };
                    }
                    else throw Unsupported(WritingMsg.RarServiceRecoveryUnknownRecordsRequireText);
                }
                finally { if (raw is not null) CryptographicOperations.ZeroMemory(raw); }
            }
            throw Invalid(WritingMsg.RarContainerMissingItsEndHeaderText);
        }
        catch (ArchiveWriteException) { throw; }
        catch (InvalidDataException ex) when (ex.InnerException is ArchiveWriteException) { throw (ArchiveWriteException)ex.InnerException; }
        catch (InvalidDataException ex) when (RarData.IsUnsupported(ex)) { throw new ArchiveWriteException(ArchiveWriteReason.UnsupportedFeature, WritingMsg.RarFramingUsesUnsupportedFeatureText, ex); }
        catch (InvalidDataException ex) { throw new ArchiveWriteException(ArchiveWriteReason.InvalidArchive, WritingMsg.RarFramingPasswordCheckInvalidText, ex); }
        catch (EndOfStreamException ex) { throw new ArchiveWriteException(ArchiveWriteReason.InvalidArchive, WritingMsg.RarFramingEndsUnexpectedlyText, ex); }
    }

    private static byte[] PlainHeader(Forward source, ArchiveWriteBudget budget, out int sizeBytes, out int size)
    {
        Span<byte> prefix = stackalloc byte[7]; source.ReadExactly(prefix[..4]); size = 0; sizeBytes = 0;
        while (true)
        {
            if (sizeBytes == 3) throw Invalid(WritingMsg.RarHeaderSizeExceedsItsEncodedText);
            int value = source.ReadByte(); if (value < 0) throw Invalid(WritingMsg.RarHeaderEndsInsideItsSizeText);
            prefix[4 + sizeBytes] = (byte)value; size |= (value & 127) << (7 * sizeBytes++);
            if ((value & 128) == 0) break;
        }
        if (size < 2) throw Invalid(WritingMsg.RarHeaderSizeInvalidText);
        if (size > ArchiveWritePolicy.MaxEntryMetadataBytes) throw Limit();
        int length = checked(4 + sizeBytes + size);
        if (size > source.Length - source.Position) throw Invalid(WritingMsg.RarHeaderExtendsBeyondItsSourceText);
        budget.AddMetadata(length, 0); byte[] raw = new byte[length];
        try
        {
            prefix[..(4 + sizeBytes)].CopyTo(raw); source.ReadExactly(raw.AsSpan(4 + sizeBytes));
            if (ArchiveCrc32.Compute(raw.AsSpan(4)) != BinaryPrimitives.ReadUInt32LittleEndian(raw))
                throw Invalid(WritingMsg.RarHeaderChecksumDoesNotMatchText);
            return raw;
        }
        catch { CryptographicOperations.ZeroMemory(raw); throw; }
    }

    private static Rar5PhysicalMember Member(ref RarHeaderReader body, ReadOnlySpan<byte> extra, long headerOffset,
        long dataOffset, long packed, ArchiveWriteBudget budget, Dictionary<(string, ArchiveMemberType), int> occurrences)
    {
        ulong flags = body.VarInt();
        if ((flags & ~15UL) != 0 || (flags & 8) != 0) throw Unsupported(WritingMsg.UnknownRarMemberFlagsUnknownUnpackedText);
        long length = body.Size();
        if (length > ArchiveWritePolicy.MaxPayloadBytes) throw Limit();
        var type = (flags & 1) != 0 ? ArchiveMemberType.Directory : ArchiveMemberType.File;
        if (type == ArchiveMemberType.Directory && (length != 0 || packed != 0)) throw Invalid(WritingMsg.RarDirectoryCarriesUnexpectedPayloadBytesText);
        budget.AddLogicalBytes(length);
        ulong attr = body.VarInt(); if (attr > uint.MaxValue) throw Unsupported(WritingMsg.RarAttributesExceedUnderstoodFieldWidthText);
        ArchiveTimestamp? basic = (flags & 2) == 0 ? null : new(body.UInt32(), 0);
        uint? crc = (flags & 4) == 0 ? null : body.UInt32();
        ulong compression = body.VarInt(); int algorithm = (int)(compression & 63), method = (int)((compression >> 7) & 7);
        int dictionary = (int)((compression >> 10) & 31);
        if (algorithm > 1 || method > 5 || (compression & 64) != 0 ||
            algorithm == 0 && ((compression & ~0x7fffUL) != 0 || dictionary > 15) ||
            algorithm == 1 && ((compression & ~0x1fffffUL) != 0 || dictionary > 23))
            throw Unsupported(WritingMsg.RarAlgorithmSolidStateCompressionPropertiesText);
        int host = body.Int(int.MaxValue);
        if (host is not (0 or 1)) throw Unsupported(WritingMsg.RarHostAttributeLayoutUnknownText);
        if (host == 1 && ((attr >> 12) & 15) is not (0 or 4 or 8)) throw Unsupported(WritingMsg.RarSpecialFileAttributesNotAdmittedText);
        if (host == 1 && (attr & 0xf000) != 0 && (attr & 0xf000) != (type == ArchiveMemberType.Directory ? 0x4000UL : 0x8000UL))
            throw Invalid(WritingMsg.RarMemberKindUnixAttributesDisagreeText);
        int nameBytes = body.Int(Math.Min(RarLimits.MaxNameBytes, ArchiveWritePolicy.MaxNameBytes));
        var encodedName = body.Bytes(nameBytes); int characters;
        try { characters = Utf8.GetCharCount(encodedName); }
        catch (DecoderFallbackException) { throw Invalid(WritingMsg.RarMemberNameNotExactUtfText); }
        budget.AddNameChars(characters); budget.AddMetadata(0, checked(2L * nameBytes + 768));
        if (characters > ArchiveWritePolicy.MaxNameChars) throw Limit();
        string name = Utf8.GetString(encodedName);
        try { ArchiveWritePolicy.ValidateName(name, type); }
        catch (ArchiveWriteException ex) when (ex.Reason == ArchiveWriteReason.InvalidRequest)
        { throw new ArchiveWriteException(ArchiveWriteReason.UnsupportedFeature, WritingMsg.RarMemberNameCannotPreservedByText, ex); }
        if (name.Contains('\ufffe')) throw Unsupported(WritingMsg.MappedNativeRarNamesNotPortableText);
        End(body);
        Rar5CryptoParameters? crypto = null; Rar5RawTimes? times = null; Rar5RawOwner? owner = null; byte[]? blake = null;
        var extras = new RarHeaderReader(extra); int seen = 0;
        while (extras.Remaining != 0)
        {
            long count = extras.Size(); if (count is < 1 or > ArchiveWritePolicy.MaxEntryMetadataBytes) throw Invalid(WritingMsg.RarExtraRecordExtentInvalidText);
            var record = new RarHeaderReader(extras.Bytes(count)); int kind = record.Int(int.MaxValue);
            if (kind is not (1 or 2 or 3 or 6)) throw Unsupported(WritingMsg.RarExtraRecordNeedsAdditionalPreservationText);
            if ((seen & (1 << kind)) != 0) throw Invalid(WritingMsg.RarExtraRecordRepeatedAmbiguouslyText);
            seen |= 1 << kind;
            if (kind == 1)
            {
                if (type != ArchiveMemberType.File) throw Unsupported(WritingMsg.EncryptedRarDirectoryRecordsNotAdmittedText);
                budget.AddMetadata(0, 256); crypto = Rar5CryptoParameters.Parse(record.Rest(), header: false);
                if ((packed & 15) != 0) throw Invalid(WritingMsg.EncryptedRarMemberDataNotBlockText);
            }
            else if (kind == 2)
            {
                if (record.VarInt() != 0) throw Unsupported(WritingMsg.RarExtraHashTypeUnknownText);
                budget.AddMetadata(0, 64); blake = record.Bytes(32).ToArray(); End(record);
            }
            else if (kind == 3) times = Times(ref record);
            else owner = Owner(ref record, budget);
        }
        if (method == 0 && (crypto is null ? packed != length : packed < length || packed - length > 15))
            throw Invalid(WritingMsg.StoredRarMemberExtentsDisagreeText);
        int occurrence = occurrences.GetValueOrDefault((name, type)); occurrences[(name, type)] = occurrence + 1;
        return new(name, type, occurrence, headerOffset, dataOffset, packed, length, (uint)attr, host, compression, basic,
            crc, times, blake, owner, crypto);
    }

    private static Rar5RawTimes Times(ref RarHeaderReader record)
    {
        ulong flags = record.VarInt();
        if ((flags & ~31UL) != 0 || (flags & 16) != 0 && (flags & 1) == 0) throw Unsupported(WritingMsg.RarTimeFlagsNotUnderstoodText);
        bool unix = (flags & 1) != 0;
        ArchiveTimestamp? modified = (flags & 2) == 0 ? null : Time(ref record, unix);
        ArchiveTimestamp? created = (flags & 4) == 0 ? null : Time(ref record, unix);
        ArchiveTimestamp? accessed = (flags & 8) == 0 ? null : Time(ref record, unix);
        // All whole-second fields precede all fractional fields in the RAR layout.
        if ((flags & 16) != 0)
        {
            if (modified is { } m) modified = new(m.Seconds, Nanos(ref record));
            if (created is { } c) created = new(c.Seconds, Nanos(ref record));
            if (accessed is { } a) accessed = new(a.Seconds, Nanos(ref record));
        }
        End(record); return new(flags, modified, created, accessed);
    }

    private static ArchiveTimestamp Time(ref RarHeaderReader reader, bool unix)
    {
        if (unix) return new(reader.UInt32(), 0);
        ulong ticks = reader.UInt64(); return new(checked((long)(ticks / 10_000_000) + FileTimeEpochSeconds), (int)(ticks % 10_000_000) * 100);
    }
    private static int Nanos(ref RarHeaderReader reader)
    { uint value = reader.UInt32(); if (value >= 1_000_000_000) throw Invalid(WritingMsg.RarNanosecondFieldInvalidText); return (int)value; }

    private static Rar5RawOwner Owner(ref RarHeaderReader record, ArchiveWriteBudget budget)
    {
        ulong flags = record.VarInt(); if ((flags & ~15UL) != 0) throw Unsupported(WritingMsg.RarOwnerFlagsUnknownText);
        byte[]? user = (flags & 1) == 0 ? null : NativeName(ref record, budget);
        byte[]? group = (flags & 2) == 0 ? null : NativeName(ref record, budget);
        ulong? uid = (flags & 4) == 0 ? null : record.VarInt(), gid = (flags & 8) == 0 ? null : record.VarInt();
        End(record); return new(flags, user, group, uid, gid);
    }
    private static byte[] NativeName(ref RarHeaderReader record, ArchiveWriteBudget budget)
    {
        int length = record.Int(ArchiveWritePolicy.MaxEntryMetadataBytes); budget.AddMetadata(0, checked(length + 32L));
        return record.Bytes(length).ToArray(); // Native encoding is unspecified: preserve exact bytes and presence.
    }
    private static void End(RarHeaderReader reader)
    { if (reader.Remaining != 0) throw Unsupported(WritingMsg.RarRecordHasTrailingFieldsWithoutText); }

    internal sealed class Forward : Stream
    {
        private readonly Stream input;
        private readonly CancellationToken ct;
        private readonly long length;
        private readonly IncrementalHash hash;
        private readonly byte[] buffer = new byte[ArchiveIoAuthority.MaximumReadBytes];
        private long position;
        internal Forward(Stream input, CancellationToken ct)
        { this.input = input; this.ct = ct; length = input.Length; hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); }
        public override int Read(Span<byte> bytes)
        {
            ct.ThrowIfCancellationRequested(); int wanted = (int)Math.Min(Math.Min(bytes.Length, ArchiveIoAuthority.MaximumReadBytes), length - position);
            if (wanted == 0) return 0;
            int count = input.Read(bytes[..wanted]); if (count < 0 || count > wanted) throw Invalid(WritingMsg.RarSourceViolatedItsReadGrantText);
            hash.AppendData(bytes[..count]); position += count; return count;
        }
        public override int Read(byte[] bytes, int offset, int count) => Read(bytes.AsSpan(offset, count));
        public override int ReadByte() { Span<byte> value = stackalloc byte[1]; return Read(value) == 0 ? -1 : value[0]; }
        internal void Drain(long count)
        {
            while (count != 0) { int read = Read(buffer.AsSpan(0, (int)Math.Min(count, buffer.Length))); if (read == 0) throw Invalid(WritingMsg.RarPayloadEndsEarlyText); count -= read; }
        }
        internal void End()
        {
            ct.ThrowIfCancellationRequested(); if (position != length) throw Unsupported(WritingMsg.TrailingRarDataCannotPreservedByText);
            Span<byte> extra = stackalloc byte[1];
            try
            {
                if (input.Read(extra) != 0 || input.Length != length)
                    throw new ArchiveWriteException(ArchiveWriteReason.SourceChanged, WritingMsg.RarSourceChangedDuringItsFramingText);
            }
            finally { CryptographicOperations.ZeroMemory(extra); }
        }
        internal string Digest() => Convert.ToHexString(hash.GetHashAndReset());
        protected override void Dispose(bool disposing)
        { if (disposing) { hash.Dispose(); CryptographicOperations.ZeroMemory(buffer); } base.Dispose(disposing); }
        public override long Length => length;
        public override long Position { get => position; set { if (value != position) throw Invalid(WritingMsg.RarFramingReaderCannotSeekOutsideText); } }
        public override bool CanRead => true; public override bool CanSeek => true; public override bool CanWrite => false;
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] bytes, int offset, int count) => throw new NotSupportedException();
    }

    private static ArchiveWriteException Invalid(LocalizedText message) => new(ArchiveWriteReason.InvalidArchive, message);
    private static ArchiveWriteException Unsupported(LocalizedText message) => new(ArchiveWriteReason.UnsupportedFeature, message);
    private static ArchiveWriteException Limit() => new ArchiveWriteException(ArchiveWriteReason.BudgetExceeded, WritingMsg.RarFramingMetadataExceedsWriteProfileText);
}
