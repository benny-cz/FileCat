using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using FileCat.Core.Content;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Archives;

/// <summary>
/// How one encrypted ZIP member is stored, from its central-directory record: traditional PKWARE encryption ("ZipCrypto",
/// APPNOTE 6.1) or WinZip AES (method 99 with the 0x9901 extra field; AE-1 keeps the content's CRC-32, AE-2 leaves it zero
/// and relies on the authentication code alone).
/// </summary>
internal sealed record ZipEncryptedMember(int EntryIndex, ushort Flags, ushort Method, ushort Time, uint Crc, long Compressed,
    long Uncompressed, long LocalHeader, int AesVersion, int AesStrength, ushort AesMethod)
{
    internal bool IsAes => Method == 99;
    internal bool DataDescriptor => (Flags & 8) != 0;
    internal ushort ContentMethod => IsAes ? AesMethod : Method;
    internal int SaltLength => AesStrength * 4 + 4;
    internal int KeyLength => AesStrength * 8 + 8;
    internal uint? ExpectedCrc => IsAes && AesVersion == 2 ? null : Crc;

    /// <summary>What keeps FileCat from decrypting this member, or null.</summary>
    internal ZipUnsupportedProtection? Unsupported => (Flags & 0x40) != 0 ? ZipUnsupportedProtection.StrongEncryption
        : (Flags & 0x2000) != 0 ? ZipUnsupportedProtection.EncryptedDirectory
        : IsAes && AesVersion is not (1 or 2) ? ZipUnsupportedProtection.UnknownAes
        : IsAes && AesStrength is not (1 or 2 or 3) ? ZipUnsupportedProtection.UnknownAesKeyLength
        : ContentMethod is not (0 or 8) ? ZipUnsupportedProtection.CompressionMethod
        : null;

    /// <summary>What the person is told about it; null for a member that FileCat can decrypt.</summary>
    internal LocalizedText? UnsupportedText => Unsupported switch
    {
        null => null,
        ZipUnsupportedProtection.CompressionMethod => ArchivesMsg.UnsupportedCompressionUnderEncryptionText(ContentMethod),
        { } protection => ArchivesMsg.UnsupportedProtectionText(protection),
    };
}

/// <summary>A protection of a ZIP member that FileCat cannot decrypt.</summary>
internal enum ZipUnsupportedProtection { StrongEncryption, EncryptedDirectory, UnknownAes, UnknownAesKeyLength, CompressionMethod }

/// <summary>
/// The central-directory records of encrypted members. .NET's reader exposes neither a member's local header nor its
/// method, so the directory is walked again here, and every record must agree with .NET's entry (checksum and sizes) at
/// the same position, or nothing is decrypted.
/// </summary>
internal static class ZipCentralRecords
{
    private const uint EndSignature = 0x06054B50, Zip64LocatorSignature = 0x07064B50, Zip64EndSignature = 0x06064B50,
        CentralSignature = 0x02014B50;

    internal static Dictionary<int, ZipEncryptedMember> ReadEncrypted(SafeFileHandle handle, IReadOnlyList<ZipArchiveEntry> entries, CancellationToken ct)
    {
        long length = RandomAccess.GetLength(handle);
        var (count, start, size) = Directory(handle, length);
        if (count < entries.Count || start < 0 || size < 0 || start > length || size > length - start) throw Mismatch();
        var reader = new PositionalReader(handle, start, start + size);
        var result = new Dictionary<int, ZipEncryptedMember>();
        for (int i = 0; i < entries.Count; i++)
        {
            if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
            var record = reader.Take(46);
            if (U32(record, 0) != CentralSignature) throw Mismatch();
            ushort flags = U16(record, 8), method = U16(record, 10), time = U16(record, 12);
            uint crc = U32(record, 16);
            long compressed = U32(record, 20), uncompressed = U32(record, 24), offset = U32(record, 42);
            int nameLength = U16(record, 28), extraLength = U16(record, 30), commentLength = U16(record, 32);
            reader.Skip(nameLength);
            var extra = reader.Take(extraLength);
            int aesVersion = 0, aesStrength = 0;
            ushort aesMethod = 0;
            for (int at = 0; at + 4 <= extra.Length;)
            {
                ushort id = U16(extra, at);
                int fieldLength = U16(extra, at + 2);
                if (fieldLength > extra.Length - at - 4) break;
                var data = extra.Slice(at + 4, fieldLength);
                if (id == 0x0001)
                {
                    // ZIP64 values come in this order, each only for a saturated header field.
                    int z = 0;
                    if (uncompressed == uint.MaxValue && z + 8 <= data.Length) { uncompressed = (long)U64(data, z); z += 8; }
                    if (compressed == uint.MaxValue && z + 8 <= data.Length) { compressed = (long)U64(data, z); z += 8; }
                    if (offset == uint.MaxValue && z + 8 <= data.Length) offset = (long)U64(data, z);
                }
                else if (id == 0x9901 && fieldLength >= 7 && data[2] == (byte)'A' && data[3] == (byte)'E')
                {
                    aesVersion = U16(data, 0);
                    aesStrength = data[4];
                    aesMethod = U16(data, 5);
                }
                at += 4 + fieldLength;
            }
            reader.Skip(commentLength);
            var entry = entries[i];
            if (entry.Crc32 != crc || entry.CompressedLength != compressed || entry.Length != uncompressed) throw Mismatch();
            if ((flags & 1) != 0)
                result[i] = new(i, flags, method, time, crc, compressed, uncompressed, offset, aesVersion, aesStrength, aesMethod);
        }
        return result;
    }

    private static (long Count, long Start, long Size) Directory(SafeFileHandle handle, long length)
    {
        int tailLength = (int)Math.Min(length, 22 + ushort.MaxValue + 20);
        byte[] tail = new byte[tailLength];
        ZipDecryption.ReadExactly(handle, tail, length - tailLength);
        // As .NET finds it: the last end record, searching backwards over the longest comment there can be.
        for (int p = tailLength - 22; p >= 0; p--)
        {
            if (U32(tail, p) != EndSignature) continue;
            long count = U16(tail, p + 10), size = U32(tail, p + 12), start = U32(tail, p + 16);
            bool saturated = count == ushort.MaxValue || size == uint.MaxValue || start == uint.MaxValue || U16(tail, p + 4) == ushort.MaxValue;
            if (saturated && p >= 20 && U32(tail, p - 20) == Zip64LocatorSignature)
            {
                long at = (long)U64(tail, p - 12);
                if (at < 0 || at > length - 56) throw Mismatch();
                byte[] zip64 = new byte[56];
                ZipDecryption.ReadExactly(handle, zip64, at);
                if (U32(zip64, 0) != Zip64EndSignature) throw Mismatch();
                count = (long)U64(zip64, 32); size = (long)U64(zip64, 40); start = (long)U64(zip64, 48);
            }
            return (count, start, size);
        }
        throw Mismatch();
    }

    private static InvalidDataException Mismatch() =>
        Fault.New<InvalidDataException>(ArchivesMsg.FileCatReadsThisArchivesDirectoryDifferentlyText);

    private static ushort U16(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);
    private static uint U32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);
    private static ulong U64(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt64LittleEndian(b[at..]);

    /// <summary>Forward reads at explicit offsets of one handle; a span it returns is valid until the next call.</summary>
    private sealed class PositionalReader(SafeFileHandle handle, long position, long end)
    {
        private byte[] _buffer = new byte[64 * 1024];
        private int _offset, _length;
        private long _next = position;

        internal ReadOnlySpan<byte> Take(int count)
        {
            if (_length - _offset < count) Fill(count);
            var taken = _buffer.AsSpan(_offset, count);
            _offset += count;
            return taken;
        }

        internal void Skip(int count)
        {
            while (count > 0)
            {
                int step = Math.Min(count, _buffer.Length);
                Take(step);
                count -= step;
            }
        }

        private void Fill(int count)
        {
            int kept = _length - _offset;
            if (count > _buffer.Length)
            {
                var larger = new byte[count];
                _buffer.AsSpan(_offset, kept).CopyTo(larger);
                _buffer = larger;
            }
            else _buffer.AsSpan(_offset, kept).CopyTo(_buffer);
            _offset = 0;
            _length = kept;
            while (_length < count)
            {
                int want = (int)Math.Min(_buffer.Length - _length, end - _next);
                if (want <= 0) throw Fault.New<InvalidDataException>(ArchivesMsg.ArchivesCentralDirectoryTruncatedText);
                int read = RandomAccess.Read(handle, _buffer.AsSpan(_length, want), _next);
                if (read <= 0) throw Fault.New<InvalidDataException>(ArchivesMsg.ArchivesCentralDirectoryTruncatedText);
                _length += read;
                _next += read;
            }
        }
    }
}

/// <summary>Opening an encrypted member's content with one encoding of its password.</summary>
internal static class ZipDecryption
{
    private const int ZipCryptoHeader = 12, AesVerifier = 2, AesMac = 10;

    /// <summary>
    /// The member's decrypted, decompressed content, or null when this password fails its quick check (ZipCrypto's check
    /// byte, AES's verification value). The content's checksum or authentication code is checked as it ends; a stream
    /// derives and owns its keys, so it outlives the password it came from.
    /// </summary>
    internal static Stream? Open(ReadOnlySpan<byte> password, ZipEncryptedMember member, SafeFileHandle handle)
    {
        if (member.UnsupportedText is { } unsupported) throw Fault.New<NotSupportedException>(unsupported);
        var (dataStart, localTime) = LocalData(handle, member);
        var raw = new HandleRangeStream(handle, dataStart, member.Compressed);
        Stream? decrypted = null;
        try
        {
            decrypted = member.IsAes ? OpenAes(password, member, raw) : OpenZipCrypto(password, member, localTime, raw);
            if (decrypted is null) { raw.Dispose(); return null; }
            Stream content = member.ContentMethod == 8 ? new DeflateStream(decrypted, CompressionMode.Decompress, leaveOpen: true) : decrypted;
            return new DecryptedMemberStream(content, decrypted);
        }
        catch
        {
            if (decrypted is not null) decrypted.Dispose(); else raw.Dispose();
            throw;
        }
    }

    private static Stream? OpenZipCrypto(ReadOnlySpan<byte> password, ZipEncryptedMember member, ushort localTime, Stream raw)
    {
        if (member.Compressed < ZipCryptoHeader) throw Fault.New<InvalidDataException>(ArchivesMsg.ProtectedMemberShorterThanItsEncryptionText);
        Span<byte> header = stackalloc byte[ZipCryptoHeader];
        raw.ReadExactly(header);
        var keys = ZipCryptoKeys.From(password);
        keys.Decrypt(header);
        byte check = header[ZipCryptoHeader - 1];
        CryptographicOperations.ZeroMemory(header);
        // The last header byte repeats the CRC's high byte; a writer that sends the CRC after the data (bit 3) uses the
        // modification time's high byte instead. Either is accepted, and the CRC itself is checked at the end.
        bool unlocks = check == (byte)(member.Crc >> 24) ||
            member.DataDescriptor && (check == (byte)(localTime >> 8) || check == (byte)(member.Time >> 8));
        var stream = unlocks ? new ZipCryptoReadStream(raw, keys) : null;
        keys.Clear();
        return stream;
    }

    private static Stream? OpenAes(ReadOnlySpan<byte> password, ZipEncryptedMember member, Stream raw)
    {
        long ciphertext = member.Compressed - member.SaltLength - AesVerifier - AesMac;
        if (ciphertext < 0) throw Fault.New<InvalidDataException>(ArchivesMsg.ProtectedMemberShorterThanItsAesText);
        byte[] salt = new byte[member.SaltLength];
        Span<byte> verifier = stackalloc byte[AesVerifier];
        raw.ReadExactly(salt);
        raw.ReadExactly(verifier);
        // WinZip AES: PBKDF2-HMAC-SHA1, 1,000 iterations, giving the AES key, the HMAC key and a two-byte verification value.
        byte[] derived = Rfc2898DeriveBytes.Pbkdf2(password, salt, 1000, HashAlgorithmName.SHA1, 2 * member.KeyLength + AesVerifier);
        try
        {
            if (!CryptographicOperations.FixedTimeEquals(derived.AsSpan(2 * member.KeyLength, AesVerifier), verifier)) return null;
            return new WinZipAesReadStream(raw, derived.AsSpan(0, member.KeyLength), derived.AsSpan(member.KeyLength, member.KeyLength), ciphertext);
        }
        finally { CryptographicOperations.ZeroMemory(derived); }
    }

    /// <summary>Where the member's data starts (after its local header), and the time that header records.</summary>
    private static (long Start, ushort Time) LocalData(SafeFileHandle handle, ZipEncryptedMember member)
    {
        long length = RandomAccess.GetLength(handle);
        if (member.LocalHeader < 0 || member.LocalHeader > length - 30) throw Fault.New<InvalidDataException>(ArchivesMsg.ProtectedMembersLocalHeaderOutsideArchiveText);
        Span<byte> header = stackalloc byte[30];
        ReadExactly(handle, header, member.LocalHeader);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x04034B50 || (BinaryPrimitives.ReadUInt16LittleEndian(header[6..]) & 1) == 0)
            throw Fault.New<InvalidDataException>(ArchivesMsg.ProtectedMembersLocalHeaderDamagedText);
        long start = member.LocalHeader + 30 + BinaryPrimitives.ReadUInt16LittleEndian(header[26..]) + BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
        if (start > length || member.Compressed > length - start) throw Fault.New<InvalidDataException>(ArchivesMsg.ProtectedMemberRunsPastEndArchiveText);
        return (start, BinaryPrimitives.ReadUInt16LittleEndian(header[10..]));
    }

    internal static void ReadExactly(SafeFileHandle handle, Span<byte> buffer, long offset)
    {
        while (buffer.Length > 0)
        {
            int read = RandomAccess.Read(handle, buffer, offset);
            if (read <= 0) throw Fault.New<InvalidDataException>(ArchivesMsg.ArchiveTruncatedText);
            buffer = buffer[read..];
            offset += read;
        }
    }
}

/// <summary>
/// A ZIP's password while an unlocked listing holds it. The format does not record the password's encoding (WinZip uses
/// UTF-8, older tools the creating system's ANSI or OEM code page), so each likely encoding is a candidate until one
/// unlocks a member completely; from then on only that one is kept. The listing holds the session while it offers the
/// password, and a member being read holds it until that member is closed; the last release clears it.
/// </summary>
internal sealed class ZipPasswordSession : IDisposable
{
    private readonly object _gate = new();
    private List<byte[]>? _candidates;
    private byte[]? _accepted;
    private int _holders = 1;

    private ZipPasswordSession(List<byte[]> candidates) => _candidates = candidates;

    internal static ZipPasswordSession Create(ArchiveJobPassword password)
    {
        using var grant = password.CreateGrant();
        return grant.UseOnce(value => new ZipPasswordSession(Encodings(value)));
    }

    /// <summary>The password as UTF-8, then in the culture's ANSI and OEM code pages, Windows-1252 and IBM 437.</summary>
    internal static List<byte[]> Encodings(ReadOnlySpan<char> password)
    {
        TextDecoding.EnsureCodePages();
        var culture = CultureInfo.CurrentCulture.TextInfo;
        var result = new List<byte[]>();
        foreach (int page in new[] { 65001, culture.ANSICodePage, culture.OEMCodePage, 1252, 437 })
        {
            // Code pages 0 and 1 name no code page (a Unicode-only culture); UTF-16, UTF-32 and UTF-7 are no password encodings.
            if (page is 0 or 1 or 1200 or 1201 or 12000 or 12001 or 65000) continue;
            Encoding encoding;
            try
            {
                encoding = page == 65001 ? new UTF8Encoding(false, true)
                    : Encoding.GetEncoding(page, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { continue; }
            byte[] bytes;
            try
            {
                bytes = new byte[encoding.GetByteCount(password)];
                encoding.GetBytes(password, bytes);
            }
            catch (EncoderFallbackException) { continue; }
            if (result.Any(existing => existing.AsSpan().SequenceEqual(bytes))) { CryptographicOperations.ZeroMemory(bytes); continue; }
            result.Add(bytes);
        }
        return result;
    }

    /// <summary>The encodings still to try, in order: all of them until one is accepted, then that one.</summary>
    internal IReadOnlyList<byte[]> Candidates
    {
        get
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_candidates is null && _accepted is null, this);
                return _accepted is { } accepted ? [accepted] : [.. _candidates!];
            }
        }
    }

    /// <summary>Keeps <paramref name="password"/> (one of <see cref="Candidates"/>) and clears the others.</summary>
    internal void Accept(byte[] password)
    {
        lock (_gate)
        {
            if (_candidates is null) return;
            foreach (var candidate in _candidates)
                if (!ReferenceEquals(candidate, password)) CryptographicOperations.ZeroMemory(candidate);
            _candidates = null;
            _accepted = password;
        }
    }

    /// <summary>A member's content with the accepted password, or null when it does not unlock this member.</summary>
    internal Stream? Open(ZipEncryptedMember member, SafeFileHandle handle)
    {
        lock (_gate)
        {
            if (_holders == 0 || _accepted is not { } password) throw Fault.New<IOException>(ArchiveReadPasswords.LockedMember);
            return ZipDecryption.Open(password, member, handle);
        }
    }

    /// <summary>One more holder (a member being read), unless the session was already cleared.</summary>
    internal bool TryRetain()
    {
        lock (_gate)
        {
            if (_holders == 0) return false;
            _holders++;
            return true;
        }
    }

    /// <summary>Ends one holder; the last clears the password.</summary>
    internal void Release()
    {
        lock (_gate)
        {
            if (_holders == 0 || --_holders > 0) return;
            foreach (var candidate in _candidates ?? []) CryptographicOperations.ZeroMemory(candidate);
            if (_accepted is not null) CryptographicOperations.ZeroMemory(_accepted);
            _candidates = null;
            _accepted = null;
        }
    }

    /// <summary>Releases the creator's hold (the listing's, or a session that was never kept).</summary>
    public void Dispose() => Release();
}

/// <summary>Traditional PKWARE encryption's three keys (APPNOTE 6.1.5–6.1.6).</summary>
internal struct ZipCryptoKeys
{
    private static readonly uint[] CrcTable = BuildTable();
    private uint _k0, _k1, _k2;

    internal static ZipCryptoKeys From(ReadOnlySpan<byte> password)
    {
        var keys = new ZipCryptoKeys { _k0 = 0x12345678, _k1 = 0x23456789, _k2 = 0x34567890 };
        foreach (byte b in password) keys.Update(b);
        return keys;
    }

    internal void Decrypt(Span<byte> data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            uint t = (_k2 | 2) & 0xFFFF;
            byte plain = (byte)(data[i] ^ (byte)((t * (t ^ 1)) >> 8));
            data[i] = plain;
            Update(plain);
        }
    }

    internal void Clear() => _k0 = _k1 = _k2 = 0;

    private void Update(byte plain)
    {
        unchecked
        {
            _k0 = Crc(_k0, plain);
            _k1 = (_k1 + (_k0 & 0xFF)) * 134775813 + 1;
            _k2 = Crc(_k2, (byte)(_k1 >> 24));
        }
    }

    private static uint Crc(uint crc, byte b) => CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}

/// <summary>A read-only window of a file, read at explicit offsets (never through a shared stream's position).</summary>
internal sealed class HandleRangeStream(SafeFileHandle handle, long start, long length) : Stream
{
    private long _position;

    public override int Read(Span<byte> buffer)
    {
        long left = length - _position;
        if (left <= 0 || buffer.Length == 0) return 0;
        int read = RandomAccess.Read(handle, buffer[..(int)Math.Min(buffer.Length, left)], start + _position);
        if (read <= 0) throw Fault.New<InvalidDataException>(ArchivesMsg.ArchiveEndsInsideProtectedMemberText);
        _position += read;
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => _position; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>ZipCrypto-encrypted data, decrypted as it is read.</summary>
internal sealed class ZipCryptoReadStream(Stream source, ZipCryptoKeys keys) : Stream
{
    private ZipCryptoKeys _keys = keys;

    public override int Read(Span<byte> buffer)
    {
        int read = source.Read(buffer);
        _keys.Decrypt(buffer[..read]);
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _keys.Clear(); source.Dispose(); }
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// WinZip AES data: AES in counter mode (a little-endian block counter from 1 in the first eight bytes), authenticated by
/// HMAC-SHA1 over the ciphertext, of which the first ten bytes follow the data. The code is checked when the data ends.
/// </summary>
internal sealed class WinZipAesReadStream : Stream
{
    private const int MacLength = 10, Batch = 16 * 256;
    private readonly Stream _source;
    private readonly Aes _aes;
    private readonly IncrementalHash _mac;
    private readonly byte[] _counters = new byte[Batch], _keystream = new byte[Batch];
    private int _used = Batch;
    private ulong _block;
    private long _remaining;
    private bool? _authentic;

    internal WinZipAesReadStream(Stream source, ReadOnlySpan<byte> key, ReadOnlySpan<byte> macKey, long ciphertextLength)
    {
        _source = source;
        _remaining = ciphertextLength;
        _aes = Aes.Create();
        byte[] ownedKey = key.ToArray();
        try { _aes.Key = ownedKey; }
        finally { CryptographicOperations.ZeroMemory(ownedKey); }
        _mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA1, macKey);
    }

    public override int Read(Span<byte> buffer)
    {
        if (_remaining == 0) { Authenticate(); return 0; }
        if (buffer.Length == 0) return 0;
        int read = _source.Read(buffer[..(int)Math.Min(buffer.Length, _remaining)]);
        if (read <= 0) throw Fault.New<InvalidDataException>(ArchivesMsg.ArchiveEndsInsideProtectedMemberText);
        var data = buffer[..read];
        _mac.AppendData(data);
        Xor(data);
        _remaining -= read;
        if (_remaining == 0) Authenticate();
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    private void Xor(Span<byte> data)
    {
        while (data.Length > 0)
        {
            if (_used == Batch)
            {
                for (int at = 0; at < Batch; at += 16) BinaryPrimitives.WriteUInt64LittleEndian(_counters.AsSpan(at), ++_block);
                _aes.EncryptEcb(_counters, _keystream, PaddingMode.None);
                _used = 0;
            }
            int take = Math.Min(data.Length, Batch - _used);
            var stream = _keystream.AsSpan(_used, take);
            for (int i = 0; i < take; i++) data[i] ^= stream[i];
            data = data[take..];
            _used += take;
        }
    }

    private void Authenticate()
    {
        if (_authentic is null)
        {
            Span<byte> stored = stackalloc byte[MacLength];
            int read = 0;
            while (read < MacLength)
            {
                int n = _source.Read(stored[read..]);
                if (n <= 0) throw Fault.New<InvalidDataException>(ArchivesMsg.ProtectedMembersAuthenticationCodeMissingText);
                read += n;
            }
            Span<byte> mac = stackalloc byte[20];
            _mac.GetHashAndReset(mac);
            _authentic = CryptographicOperations.FixedTimeEquals(mac[..MacLength], stored);
        }
        if (_authentic == false)
            throw Fault.New<InvalidDataException>(ArchivesMsg.ProtectedMemberDoesNotAuthenticatePasswordText);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _aes.Dispose();
            _mac.Dispose();
            CryptographicOperations.ZeroMemory(_keystream);
            _source.Dispose();
        }
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// A decrypted member's content. When it ends, the rest of the decrypted data is read too, so AES's authentication code
/// is checked even where the decompressor stops before the last ciphertext byte.
/// </summary>
internal sealed class DecryptedMemberStream(Stream content, Stream decrypted) : Stream
{
    private bool _drained;

    public override int Read(Span<byte> buffer)
    {
        int read = content.Read(buffer);
        if (read == 0 && buffer.Length > 0 && !_drained)
        {
            Span<byte> rest = stackalloc byte[512];
            while (decrypted.Read(rest) > 0) { }
            _drained = true;
        }
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (!ReferenceEquals(content, decrypted)) content.Dispose();
            decrypted.Dispose();
        }
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
