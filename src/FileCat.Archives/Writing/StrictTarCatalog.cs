using System.Buffers;
using System.Formats.Tar;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FileCat.Core.Archives;
using FileCat.Core.Localization;

namespace FileCat.Archives.Writing;

internal sealed record TarWriteMember(string Name, ArchiveMemberType Type, long Offset, long Length,
    int Mode, int Uid, int Gid, string UserName, string GroupName, decimal Modified,
    decimal? Accessed, decimal? Changed, string Sha256, int Occurrence);

internal sealed record TarWriteCatalog(TarEntryFormat Format, IReadOnlyList<TarWriteMember> Members, string Revision, long Length);

/// <summary>
/// Raw framing/feature observer for writing, separate from tolerant browsing. All lengths and PAX record counts
/// are bounded before decoding strings or constructing TarReader entries. Every payload and all padding are read.
/// This runs in the archive worker; successful scanning alone never authorizes publication.
/// </summary>
internal static class StrictTarCatalog
{
    private const int Block = 512;
    private const int MaximumZeroPadding = 1 << 20;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    [Technical] private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
        { "path", "size", "mtime", "atime", "ctime", "uid", "gid", "uname", "gname" };

    internal static TarWriteCatalog Read(Stream input, CancellationToken ct)
    {
        using var reader = new RawReader(input, ct);
        var budget = new ArchiveWriteBudget();
        var members = new List<TarWriteMember>();
        var occurrences = new Dictionary<(string, ArchiveMemberType), int>();
        Dictionary<string, string>? pax = null;
        long paxBytes = 0;
        bool sawPax = false;
        byte[] header = new byte[Block];
        while (true)
        {
            reader.Exact(header);
            if (header.AsSpan().IndexOfAnyExcept((byte)0) < 0)
            {
                if (pax is not null) throw Invalid(WritingMsg.TarEndsWithMetadataThatHasText);
                reader.Exact(header);
                if (header.AsSpan().IndexOfAnyExcept((byte)0) >= 0) throw Invalid(WritingMsg.TarMissingItsSecondEndMarkerText);
                int padding = 0, read;
                while ((read = reader.Some(header)) != 0)
                {
                    if (read > MaximumZeroPadding - padding || header.AsSpan(0, read).IndexOfAnyExcept((byte)0) >= 0)
                        throw Invalid(WritingMsg.TarContainsUnsupportedTrailingDataExcessiveText);
                    padding += read;
                }
                if (padding % Block != 0) throw Invalid(WritingMsg.TarEndsWithPartialPaddingBlockText);
                return new TarWriteCatalog(sawPax ? TarEntryFormat.Pax : TarEntryFormat.Ustar,
                    members.AsReadOnly(), reader.Digest(), reader.Position);
            }
            ValidateHeader(header);
            long size = Octal(header.AsSpan(124, 12));
            if (header[156] == (byte)'x')
            {
                if (pax is not null) throw Unsupported(WritingMsg.RepeatedTarExtensionHeadersNotWritableText);
                if (size > ArchiveWritePolicy.MaxEntryMetadataBytes) throw Limit();
                // Reserve the byte buffer before allocation. Pair/string/object retention is charged by ParsePax.
                budget.AddMetadata(size, size);
                byte[] record = new byte[(int)size];
                reader.Exact(record);
                reader.Padding(size);
                pax = ParsePax(record, budget);
                paxBytes = size;
                sawPax = true;
                continue;
            }
            ArchiveMemberType type = header[156] switch
            {
                (byte)'0' => ArchiveMemberType.File,
                (byte)'5' => ArchiveMemberType.Directory,
                _ => throw Unsupported(WritingMsg.ThisTarContainsLinksSpecialEntriesText),
            };
            budget.AddMember();
            string name = Text(header.AsSpan(0, 100));
            string prefix = Text(header.AsSpan(345, 155));
            if (prefix.Length > 0) name = prefix + "/" + name;
            string user = Text(header.AsSpan(265, 32)), group = Text(header.AsSpan(297, 32));
            int mode = Integer(Octal(header.AsSpan(100, 8))), uid = Integer(Octal(header.AsSpan(108, 8))), gid = Integer(Octal(header.AsSpan(116, 8)));
            if ((mode & ~0xfff) != 0) throw Unsupported(WritingMsg.ThisTarRecordsUnsupportedPermissionBitsText);
            decimal modified = Octal(header.AsSpan(136, 12));
            decimal? accessed = null, changed = null;
            if (pax is not null)
            {
                if (pax.TryGetValue("path", out string? path)) name = path;
                if (pax.TryGetValue("size", out string? length))
                {
                    long effective = UnsignedDecimal(length);
                    if (effective != size && !(size == 0 && effective > 0x1ffffffffL))
                        throw Unsupported(WritingMsg.TARsStoredSizeExtendedSizeDisagreeText);
                    size = effective;
                }
                if (pax.TryGetValue("uid", out string? owner)) uid = Integer(UnsignedDecimal(owner));
                if (pax.TryGetValue("gid", out string? ownerGroup)) gid = Integer(UnsignedDecimal(ownerGroup));
                if (pax.TryGetValue("uname", out string? ownerName)) user = ownerName;
                if (pax.TryGetValue("gname", out string? groupName)) group = groupName;
                if (pax.TryGetValue("mtime", out string? mtime)) modified = Timestamp(mtime);
                if (pax.TryGetValue("atime", out string? atime)) accessed = Timestamp(atime);
                if (pax.TryGetValue("ctime", out string? ctime)) changed = Timestamp(ctime);
            }
            CheckTime(modified);
            if (size > ArchiveWritePolicy.MaxPayloadBytes || type == ArchiveMemberType.Directory && size != 0) throw Limit();
            ArchiveWritePolicy.ValidateName(name, type);
            budget.AddNameChars(name.Length);
            if (type == ArchiveMemberType.File && name.EndsWith('/')) throw Invalid(WritingMsg.RegularTarFileHasDirectoryNameText);
            // Strings, dictionary keys and fixed per-member objects are included in the retained-heap charge.
            long chars = (long)name.Length + user.Length + group.Length;
            if (paxBytes + chars * 4 + 256 > ArchiveWritePolicy.MaxEntryMetadataBytes) throw Limit();
            budget.AddMetadata(checked(chars * 4 + 256), checked(chars * 2 + 1024));
            budget.AddLogicalBytes(size);
            long offset = reader.Position;
            string digest = reader.Payload(size);
            reader.Padding(size);
            var occurrenceKey = (name, type);
            int occurrence = occurrences.GetValueOrDefault(occurrenceKey);
            occurrences[occurrenceKey] = occurrence + 1;
            members.Add(new TarWriteMember(name, type, offset, size, mode, uid, gid, user, group, modified,
                accessed, changed, digest, occurrence));
            pax = null;
            paxBytes = 0;
        }
    }

    /// <summary>Use the runtime decoder independently of raw framing; disagreement is refusal, never a tolerant catalog.</summary>
    internal static void CompareDecoder(Stream input, TarWriteCatalog catalog, CancellationToken ct)
    {
        // A seekable TarReader may skip to the next header, then seek backward into each returned payload. Force
        // this independent validation pass forward so a replayable compressed source is decompressed once, with
        // every payload read through the framing guard and no per-member replay or whole-payload buffering.
        using var forward = new ForwardView(input);
        using var guard = new TarHeaderGuard(forward, ArchiveWritePolicy.MaxEntryMetadataBytes);
        using var reader = new TarReader(guard, leaveOpen: true);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 << 10);
        try
        {
            foreach (var expected in catalog.Members)
            {
                ct.ThrowIfCancellationRequested();
                var actual = reader.GetNextEntry(copyData: false) ?? throw Invalid(WritingMsg.TarDecoderReturnedIncompleteCatalogText);
                guard.Returned(actual);
                if (actual is not PosixTarEntry posix || actual.Name != expected.Name || actual.Length != expected.Length ||
                    (actual.EntryType == TarEntryType.Directory) != (expected.Type == ArchiveMemberType.Directory) ||
                    actual.EntryType is not (TarEntryType.Directory or TarEntryType.RegularFile) ||
                    (int)actual.Mode != expected.Mode || actual.Uid != expected.Uid || actual.Gid != expected.Gid ||
                    posix.UserName != expected.UserName || posix.GroupName != expected.GroupName ||
                    actual.ModificationTime.UtcTicks != ToTime(expected.Modified).UtcTicks)
                    throw Invalid(WritingMsg.TarHeaderDecodedMemberMetadataDisagreeText);
                var attributes = (actual as PaxTarEntry)?.ExtendedAttributes;
                if (ReadTime(attributes, "atime") != expected.Accessed || ReadTime(attributes, "ctime") != expected.Changed ||
                    attributes is not null && ReadTime(attributes, "mtime") is { } mtime && mtime != expected.Modified ||
                    !ArchiveTimestamp.FromUnixSeconds(expected.Modified).FitsTicks && ReadTime(attributes, "mtime") != expected.Modified)
                    throw Invalid(WritingMsg.TarHeaderDecodedTimestampMetadataDisagreeText);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long total = 0;
                int n;
                while (actual.DataStream is { } data && (n = data.Read(buffer)) != 0)
                {
                    ct.ThrowIfCancellationRequested();
                    if (n > expected.Length - total) throw Invalid(WritingMsg.TarDecoderReturnedExcessMemberDataText);
                    total += n;
                    hash.AppendData(buffer, 0, n);
                }
                if (total != expected.Length || Convert.ToHexString(hash.GetHashAndReset()) != expected.Sha256)
                    throw Invalid(WritingMsg.TarDecoderRawPayloadDisagreeText);
            }
            if (reader.GetNextEntry() is not null) throw Invalid(WritingMsg.TarDecoderReturnedUnaccountedMembersText);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static decimal? ReadTime(IReadOnlyDictionary<string, string>? attributes, string key) =>
        attributes is not null && attributes.TryGetValue(key, out string? value) ? Timestamp(value) : null;

    private sealed class ForwardView(Stream input) : Stream
    {
        public override bool CanRead => input.CanRead; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] b, int o, int c) => input.Read(b, o, c);
        public override int Read(Span<byte> b) => input.Read(b);
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long n) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
        // Borrowed view. The caller retains the complete source/decoder lifetime.
    }

    private static void ValidateHeader(ReadOnlySpan<byte> header)
    {
        long checksum = Octal(header.Slice(148, 8));
        long sum = 8 * (byte)' ';
        for (int i = 0; i < Block; i++) if (i is < 148 or >= 156) sum += header[i];
        if (sum != checksum) throw Invalid(WritingMsg.TarHeaderChecksumInvalidText);
        if (!header.Slice(257, 6).SequenceEqual("ustar\0"u8) || !header.Slice(263, 2).SequenceEqual("00"u8))
            throw Unsupported(WritingMsg.OnlyUstarPaxTarArchivesWritableText);
        // Extension headers also pass through the runtime decoder: validate their otherwise hidden text and
        // numeric fields before it can decode or replace anything in them.
        _ = Text(header[..100]);
        _ = Text(header.Slice(265, 32));
        _ = Text(header.Slice(297, 32));
        _ = Text(header.Slice(345, 155));
        _ = Octal(header.Slice(100, 8));
        _ = Octal(header.Slice(108, 8));
        _ = Octal(header.Slice(116, 8));
        _ = Octal(header.Slice(124, 12));
        _ = Octal(header.Slice(136, 12));
        if (header.Slice(157, 100).IndexOfAnyExcept((byte)0) >= 0 ||
            Octal(header.Slice(329, 8)) != 0 || Octal(header.Slice(337, 8)) != 0 ||
            header[500..].IndexOfAnyExcept((byte)0) >= 0)
            throw Unsupported(WritingMsg.ThisTarContainsUnsupportedLinkDeviceText);
    }

    internal static Dictionary<string, string> ParsePax(ReadOnlySpan<byte> bytes, ArchiveWriteBudget budget)
    {
        // First pass counts records and rejects framing before constructing even one string or dictionary entry.
        int count = 0, offset = 0;
        while (offset < bytes.Length)
        {
            var (length, start, equal) = PaxRecord(bytes[offset..]);
            int keyBytes = equal - start, valueBytes = length - equal - 2;
            if (++count > ArchiveWritePolicy.MaxPaxPairsPerEntry || keyBytes > 256 || valueBytes > 256 << 10) throw Limit();
            offset += length;
        }
        budget.AddMetadata(0, checked(bytes.Length * 2L + count * 256L), count);
        var result = new Dictionary<string, string>(count, StringComparer.Ordinal);
        offset = 0;
        while (offset < bytes.Length)
        {
            var (length, start, equal) = PaxRecord(bytes[offset..]);
            string key = Decode(bytes.Slice(offset + start, equal - start));
            if (!AllowedKeys.Contains(key)) throw Unsupported(WritingMsg.ThisTarHasExtendedMetadataThatText);
            string value = Decode(bytes.Slice(offset + equal + 1, length - equal - 2));
            if (value.Length == 0 || value.Any(c => c == '\0' || c is '\r' or '\n') || !result.TryAdd(key, value))
                throw Invalid(WritingMsg.TarHasEmptyDuplicateConflictingExtendedText);
            offset += length;
        }
        return result;
    }

    private static (int Length, int Start, int Equal) PaxRecord(ReadOnlySpan<byte> bytes)
    {
        int space = bytes.IndexOf((byte)' ');
        if (space < 1 || space > 7 || bytes[0] == (byte)'0') throw Invalid(WritingMsg.PaxRecordLengthInvalidText);
        int length = 0;
        foreach (byte b in bytes[..space])
        {
            if (b is < (byte)'0' or > (byte)'9') throw Invalid(WritingMsg.PaxRecordLengthInvalidText);
            length = checked(length * 10 + b - '0');
        }
        if (length > bytes.Length || length <= space + 3 || bytes[length - 1] != (byte)'\n') throw Invalid(WritingMsg.PaxRecordTruncatedInvalidText);
        int equal = bytes.Slice(space + 1, length - space - 2).IndexOf((byte)'=');
        if (equal < 1) throw Invalid(WritingMsg.PaxRecordHasNoMetadataKeyText);
        return (length, space + 1, space + 1 + equal);
    }

    private static string Text(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        if (end < 0) end = bytes.Length;
        else if (bytes[end..].IndexOfAnyExcept((byte)0) >= 0) throw Unsupported(WritingMsg.TarTextFieldContainsHiddenTrailingText);
        return Decode(bytes[..end]);
    }

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        try { return Utf8.GetString(bytes); }
        catch (DecoderFallbackException) { throw Invalid(WritingMsg.TarContainsInvalidUtf8TextText); }
    }

    private static long Octal(ReadOnlySpan<byte> bytes)
    {
        if ((bytes[0] & 0x80) != 0) throw Unsupported(WritingMsg.ThisTarUsesUnsupportedBinaryNumericText);
        bytes = bytes.Trim((ReadOnlySpan<byte>)[0, (byte)' ']);
        long value = 0;
        foreach (byte b in bytes)
        {
            if (b is < (byte)'0' or > (byte)'7' || value > (long.MaxValue >> 3)) throw Invalid(WritingMsg.TarNumericFieldInvalidText);
            value = value * 8 + b - '0';
        }
        return value;
    }

    private static long UnsignedDecimal(string text)
    {
        if (text.Length == 0 || text.Any(c => c is < '0' or > '9') ||
            !long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value)) throw Invalid(WritingMsg.PaxIntegerInvalidText);
        return value;
    }

    private static int Integer(long value) => value <= int.MaxValue ? (int)value : throw Unsupported(WritingMsg.TarIdentityModeOutsideWritableRangeText);
    private static decimal Timestamp(string text)
    {
        ReadOnlySpan<char> number = text;
        if (!number.IsEmpty && number[0] is '-' or '+') number = number[1..];
        int decimalPoint = number.IndexOf('.');
        var whole = decimalPoint < 0 ? number : number[..decimalPoint];
        var fraction = decimalPoint < 0 ? ReadOnlySpan<char>.Empty : number[(decimalPoint + 1)..];
        if (whole.IsEmpty || whole.ContainsAnyExceptInRange('0', '9') ||
            decimalPoint >= 0 && (fraction.IsEmpty || fraction.ContainsAnyExceptInRange('0', '9')))
            throw Invalid(WritingMsg.PaxTimestampHasInvalidDecimalGrammarText);
        int point = text.IndexOf('.');
        if (point >= 0 && text.Length - point - 1 > 9)
            throw Unsupported(WritingMsg.PaxTimestampExceedsSupportedNanosecondPrecisionText);
        if (text.Length > 40 || !decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out decimal value)) throw Invalid(WritingMsg.PaxTimestampInvalidText);
        CheckTime(value);
        return value;
    }

    private static void CheckTime(decimal value)
    {
        _ = ArchiveTimestamp.FromUnixSeconds(value);
    }

    internal static DateTimeOffset ToTime(decimal value)
    {
        CheckTime(value);
        // The runtime decoder projects decimal seconds to ticks by truncating toward zero. This is only an
        // independent decoder comparison/writer placeholder; raw PAX values retain and verify the exact instant.
        return DateTimeOffset.UnixEpoch.AddTicks((long)(value * TimeSpan.TicksPerSecond));
    }

    private static ArchiveWriteException Invalid(LocalizedText message) => new(ArchiveWriteReason.InvalidArchive, message);
    private static ArchiveWriteException Unsupported(LocalizedText message) => new(ArchiveWriteReason.UnsupportedFeature, message);
    private static ArchiveWriteException Limit() => new ArchiveWriteException(ArchiveWriteReason.BudgetExceeded, WritingMsg.TarExceedsCurrentWritingResourceLimitsText);

    private sealed class RawReader(Stream input, CancellationToken ct) : IDisposable
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly byte[] _buffer = ArrayPool<byte>.Shared.Rent(64 << 10);
        public long Position { get; private set; }

        public int Some(Span<byte> buffer)
        {
            ct.ThrowIfCancellationRequested();
            int n = input.Read(buffer);
            if (n > ArchiveWritePolicy.MaxPhysicalBytes - Position) throw Limit();
            Position += n;
            _hash.AppendData(buffer[..n]);
            return n;
        }

        public void Exact(Span<byte> buffer)
        {
            while (buffer.Length > 0)
            {
                int n = Some(buffer);
                if (n == 0) throw Invalid(WritingMsg.TarTruncatedText);
                buffer = buffer[n..];
            }
        }

        public string Payload(long length)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            while (length > 0)
            {
                var chunk = _buffer.AsSpan(0, (int)Math.Min(length, _buffer.Length));
                Exact(chunk);
                hash.AppendData(chunk);
                length -= chunk.Length;
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }

        public void Padding(long length)
        {
            int padding = (int)((Block - length % Block) % Block);
            var bytes = _buffer.AsSpan(0, padding);
            Exact(bytes);
            if (bytes.IndexOfAnyExcept((byte)0) >= 0) throw Invalid(WritingMsg.TarContainsNonzeroMemberPaddingText);
        }

        public string Digest() => Convert.ToHexString(_hash.GetHashAndReset());
        public void Dispose() { _hash.Dispose(); ArrayPool<byte>.Shared.Return(_buffer); }
    }
}
