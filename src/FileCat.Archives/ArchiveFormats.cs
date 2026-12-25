using System.Formats.Tar;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.ExceptionServices;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Archives;
using FileCat.Core.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using DiscUtils;
using DiscUtils.Iso9660;
using DiscUtils.Udf;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Common.SevenZip;

using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.Xz;
using SharpCompress.Readers;

namespace FileCat.Archives;

public enum ArchiveKind
{
    Tar, TarGzip, TarBzip2, TarXz, TarZstd,
    Gzip, Bzip2, Xz, Zstd,
    SevenZip, Rar, DiscImage,
    Cab, EmbeddedCabinets,
}

public enum MemberKind { File, Directory, SymbolicLink, HardLink, Special }

/// <summary>One member as its format lists it; <see cref="Index"/> is its position for <see cref="IMemberReader.Open"/>.</summary>
public sealed record MemberInfo(int Index, string Path, MemberKind Kind, long Size, long CompressedSize, DateTime? ModifiedUtc,
    bool Encrypted, string? LinkTarget = null, LocalizedText? Details = null);

/// <summary>A format reader over one archive. Callers serialize access; sequential formats keep a forward cursor.</summary>
public interface IMemberReader : IDisposable
{
    LocalizedText Format { get; }

    /// <summary>Members in archive order. Damage after some members ends the list with a warning.</summary>
    IEnumerable<MemberInfo> List(Action<LocalizedText> warn, CancellationToken ct);

    /// <summary>The content of member <paramref name="index"/>; valid until the next call. Disposing it is allowed.</summary>
    Stream Open(int index, CancellationToken ct);

    /// <summary>Members share one forward cursor: opening one invalidates a stream opened before.</summary>
    bool SharesCursor { get; }
}

/// <summary>A reader whose content comes from several opened volume files, every one of which must stay the file it was.</summary>
internal interface IVolumeStreams
{
    IReadOnlyList<FileStream> VolumeStreams { get; }
    IReadOnlyList<string> VolumePaths { get; }
}

internal interface IVolumeRediscovery
{
    IReadOnlyList<string> Rediscover();
}

internal interface IArchiveLength
{
    long ArchiveLength { get; }
}

/// <summary>A reader that keeps tables or a layout of its own while its index is cached: the index estimate counts them.</summary>
internal interface IRetainedMemory
{
    long RetainedBytes { get; }
}

public interface IListingNotes
{
    IReadOnlyList<LocalizedText> Notes { get; }
}

/// <summary>A listed reader's header-level reason for refusing changes to its archive.</summary>
public interface IWriteRefusalSource
{
    LocalizedText? WriteRefusal { get; }
}

/// <summary>Formats FileCat reads (ADR-07, P8), recognized by name or by signature, all read-only.</summary>
public static class ArchiveFormats
{
    [Technical] private static readonly (string Suffix, ArchiveKind Kind)[] Suffixes =
    [
        (".tar.gz", ArchiveKind.TarGzip), (".tgz", ArchiveKind.TarGzip), (".taz", ArchiveKind.TarGzip),
        (".tar.bz2", ArchiveKind.TarBzip2), (".tbz2", ArchiveKind.TarBzip2), (".tbz", ArchiveKind.TarBzip2), (".tb2", ArchiveKind.TarBzip2),
        (".tar.xz", ArchiveKind.TarXz), (".txz", ArchiveKind.TarXz),
        (".tar.zst", ArchiveKind.TarZstd), (".tzst", ArchiveKind.TarZstd),
        (".tar", ArchiveKind.Tar), (".cbt", ArchiveKind.Tar),
        (".gz", ArchiveKind.Gzip), (".bz2", ArchiveKind.Bzip2), (".xz", ArchiveKind.Xz), (".zst", ArchiveKind.Zstd),
        (".7z", ArchiveKind.SevenZip), (".cb7", ArchiveKind.SevenZip),
        (".rar", ArchiveKind.Rar), (".cbr", ArchiveKind.Rar),
        (".iso", ArchiveKind.DiscImage), (".udf", ArchiveKind.DiscImage),
        (".cab", ArchiveKind.Cab),
    ];

    public static ArchiveKind? ByName(string fileName)
    {
        foreach (var (suffix, kind) in Suffixes)
            if (fileName.Length > suffix.Length && fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return kind;
        return null;
    }

    public static ArchiveKind? KindOf(string? session, string fileName)
        => session is not null && Enum.IsDefined(typeof(ArchiveKind), session)
            ? Enum.Parse<ArchiveKind>(session) : ByName(fileName);

    /// <summary>The format from the file's first bytes (Ctrl+PgDn on a file without a known extension).</summary>
    public static ArchiveKind? BySignature(Stream s)
    {
        Span<byte> head = stackalloc byte[512];
        s.Position = 0;
        int n = s.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        head = head[..n];
        if (n >= 6 && head[..6].SequenceEqual((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C])) return ArchiveKind.SevenZip;
        if (n >= 7 && head[..6].SequenceEqual("Rar!\x1A\x07"u8) &&
            (head[6] == 0 || n >= 8 && head[6] == 1 && head[7] == 0)) return ArchiveKind.Rar;
        if (CabHeader.LooksLikeCabinet(head)) return ArchiveKind.Cab;
        if (n >= 2 && head[0] == 0x1F && head[1] == 0x8B) return ArchiveKind.Gzip;
        if (n >= 3 && head[..3].SequenceEqual("BZh"u8)) return ArchiveKind.Bzip2;
        if (n >= 6 && head[..6].SequenceEqual((ReadOnlySpan<byte>)[0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00])) return ArchiveKind.Xz;
        if (n >= 4 && head[..4].SequenceEqual((ReadOnlySpan<byte>)[0x28, 0xB5, 0x2F, 0xFD])) return ArchiveKind.Zstd;
        if (n >= 262 && head.Slice(257, 5).SequenceEqual("ustar"u8)) return ArchiveKind.Tar;
        if (s.Length > 0x8006)
        {
            Span<byte> cd = stackalloc byte[5];
            s.Position = 0x8001;
            if (s.ReadAtLeast(cd, 5, throwOnEndOfStream: false) == 5 && (cd.SequenceEqual("CD001"u8) || cd.SequenceEqual("BEA01"u8))) return ArchiveKind.DiscImage;
        }
        if (n >= 2 && head[..2].SequenceEqual("MZ"u8)) return ArchiveKind.EmbeddedCabinets;
        if (n >= 8 && head[..8].SequenceEqual((ReadOnlySpan<byte>)[0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1]))
            return ArchiveKind.EmbeddedCabinets;
        return null;
    }

    /// <summary>What an archive of this kind is called inside a sentence.</summary>
    public static LocalizedText Describe(ArchiveKind kind) => kind switch
    {
        ArchiveKind.TarGzip => FormatsMsg.TarCompressedWithText(NameOf(ArchiveKind.Gzip)),
        ArchiveKind.TarBzip2 => FormatsMsg.TarCompressedWithText(NameOf(ArchiveKind.Bzip2)),
        ArchiveKind.TarXz => FormatsMsg.TarCompressedWithText(NameOf(ArchiveKind.Xz)),
        ArchiveKind.TarZstd => FormatsMsg.TarCompressedWithText(NameOf(ArchiveKind.Zstd)),
        ArchiveKind.DiscImage => FormatsMsg.DiscImageText,
        ArchiveKind.EmbeddedCabinets => FormatsMsg.CabinetsInsideFileText, // CAB-D-22
        _ => NameText(kind),
    };

    /// <summary>The name of a format as the formats themselves define it, the same in every language.</summary>
    [FormatIdentifiers]
    private static string NameOf(ArchiveKind kind) => kind switch
    {
        ArchiveKind.Tar => "TAR",
        ArchiveKind.TarGzip => "TAR (gzip)",
        ArchiveKind.TarBzip2 => "TAR (bzip2)",
        ArchiveKind.TarXz => "TAR (xz)",
        ArchiveKind.TarZstd => "TAR (zstd)",
        ArchiveKind.Gzip => "gzip",
        ArchiveKind.Bzip2 => "bzip2",
        ArchiveKind.Xz => "xz",
        ArchiveKind.Zstd => "zstd",
        ArchiveKind.SevenZip => "7z",
        ArchiveKind.Rar => "RAR",
        ArchiveKind.Cab => "CAB", // CAB-D-20
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    internal static LocalizedText NameText(ArchiveKind kind) => LocalizedText.Of(MessageArg.Code(NameOf(kind)));

    /// <summary>Opens a reader; the archive file is read-shared so others may keep using it.</summary>
    public static IMemberReader Open(string path, ArchiveKind kind, string displayName) => Open(path, kind, displayName, null);

    public static IMemberReader Open(string path, ArchiveKind kind, string displayName,
        Action<string, Microsoft.Win32.SafeHandles.SafeFileHandle>? verifyOpened = null, CancellationToken ct = default,
        bool allowCabSiblings = false) => kind switch
    {
        ArchiveKind.Tar => new TarMemberReader(path, null, NameOf(kind), verifyOpened),
        ArchiveKind.TarGzip => new TarMemberReader(path, s => new GZipStream(s, System.IO.Compression.CompressionMode.Decompress), NameOf(kind), verifyOpened),
        ArchiveKind.TarBzip2 => new TarMemberReader(path, s => BZip2Stream.Create(s, SharpCompress.Compressors.CompressionMode.Decompress, false, false, true), NameOf(kind), verifyOpened),
        ArchiveKind.TarXz => new TarMemberReader(path, s => new XZStream(s), NameOf(kind), verifyOpened),
        ArchiveKind.TarZstd => new TarMemberReader(path, s => new SharpCompress.Compressors.ZStandard.DecompressionStream(s, 0, false, false), NameOf(kind), verifyOpened),
        ArchiveKind.Gzip => new SingleStreamReader(path, s => new GZipStream(s, System.IO.Compression.CompressionMode.Decompress), NameOf(kind), displayName, ".gz", verifyOpened),
        ArchiveKind.Bzip2 => new SingleStreamReader(path, s => BZip2Stream.Create(s, SharpCompress.Compressors.CompressionMode.Decompress, false, false, true), NameOf(kind), displayName, ".bz2", verifyOpened),
        ArchiveKind.Xz => new SingleStreamReader(path, s => new XZStream(s), NameOf(kind), displayName, ".xz", verifyOpened),
        ArchiveKind.Zstd => new SingleStreamReader(path, s => new SharpCompress.Compressors.ZStandard.DecompressionStream(s, 0, false, false), NameOf(kind), displayName, ".zst", verifyOpened),
        ArchiveKind.SevenZip => SharpArchiveReader.Open(path, verifyOpened),
        ArchiveKind.Rar => Rar.RarReader.Open(path, verifyOpened),
        ArchiveKind.DiscImage => new DiscImageReader(path, verifyOpened),
        ArchiveKind.Cab => Cab.CabReader.Open(path, verifyOpened, ct, allowCabSiblings),
        ArchiveKind.EmbeddedCabinets => Cab.EmbeddedCabinetHostReader.Open(path, verifyOpened, ct, allowCabSiblings),
        _ => throw Unrecognized(),
    };

    public static bool ContainsCabinets(string path, CancellationToken ct)
    {
        using var reader = Cab.EmbeddedCabinetHostReader.Open(path, null, ct, allowCabSiblings: true);
        return reader.CabinetCount > 0 || reader.Cut;
    }

    private static InvalidDataException Unrecognized() => Fault.New<InvalidDataException>(FormatsMsg.ThisFileNotArchiveFormatFileCatText);

    internal static FileStream OpenShared(string path) => OpenShared(path, null);

    internal static FileStream OpenShared(string path, Action<string, Microsoft.Win32.SafeHandles.SafeFileHandle>? verifyOpened = null)
    {
        // A named pipe or device can have an archive-volume name. Opening it by path on
        // Unix can wait indefinitely for a peer before we can inspect the descriptor.
        var file = OperatingSystem.IsWindows()
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan)
            : new FileStream(UnixFiles.OpenRegularFileForRead(path), FileAccess.Read, 64 * 1024, isAsync: false);
        try { verifyOpened?.Invoke(path, file.SafeFileHandle); return file; }
        catch { file.Dispose(); throw; }
    }

    internal static FileStream OpenSharedNoFollow(Cab.CabDirectory parent, string leaf,
        Action<string, Microsoft.Win32.SafeHandles.SafeFileHandle>? verifyOpened = null)
    {
        var file = parent.OpenRegular(leaf, followFinalLink: false);
        try
        {
            verifyOpened?.Invoke(Path.Combine(parent.Path, leaf), file);
            return new FileStream(file, FileAccess.Read, bufferSize: 1, isAsync: false);
        }
        catch { file.Dispose(); throw; }
    }

    internal static DateTime? Utc(DateTime? time) => time switch
    {
        null => null,
        { Kind: DateTimeKind.Local } t => t.ToUniversalTime(),
        { Kind: DateTimeKind.Unspecified } t => DateTime.SpecifyKind(t, DateTimeKind.Utc),
        var t => t,
    };
}

/// <summary>A read-only view of part of a stream (a plain TAR member), without copying.</summary>
internal sealed class SliceStream(Stream inner, long start, long length) : Stream
{
    private long _position;

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position
    {
        get => _position;
        set => _position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        long left = length - _position;
        if (left <= 0) return 0;
        if (buffer.Length > left) buffer = buffer[..(int)left];
        inner.Position = start + _position;
        int n = inner.Read(buffer);
        _position += n;
        return n;
    }

    public override void Flush() { }

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _position + offset,
        _ => length + offset,
    };

    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>A stream the caller may dispose without closing the reader's cursor underneath.</summary>
/// <summary>
/// A 7z member's data as FileCat reads it, refused with <see cref="InvalidDataException"/> as soon as it is known to be
/// damaged:
/// - SharpCompress's decoders signal bad data with their own exception types; they become refusals here.
/// - A member that ends short of its size is refused.
/// - Once all of it has been read, it is checked against the CRC-32 its archive header records. Data a decoder took as
///   valid but that is not what was packed (a flipped bit in a stored member, a damaged stream that still decodes)
///   would otherwise read as if whole.
/// Like <see cref="BorrowedStream"/>, it leaves the reader's stream open.
/// </summary>
internal sealed class SevenZipMemberStream(Stream inner, uint? expected, long size) : Stream
{
    private uint _crc;
    private long _read;
    private bool _checked;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int n;
        try { n = inner.Read(buffer); }
        catch (SharpCompressException ex) { throw Fault.New<InvalidDataException>(FormatsMsg.MemberDataDamagedText(ErrorText.ForPeople(ex)), ex); }
        if (n > 0)
        {
            if (expected is not null) _crc = FileCat.Core.Jobs.Crc32.Append(_crc, buffer[..n]);
            _read += n;
            if (_read >= size) Check();
        }
        else if (buffer.Length > 0) Check();
        return n;
    }

    private void Check()
    {
        if (_read > size) throw Fault.New<InvalidDataException>(FormatsMsg.MemberGaveMoreThanItsSizeText(size));
        if (_checked) return;
        _checked = true;
        if (_read < size) throw Fault.New<InvalidDataException>(FormatsMsg.MemberEndsBeforeItsSizeText(_read, size));
        if (expected is { } crc && _crc != crc)
            throw Fault.New<InvalidDataException>(FormatsMsg.MemberCrcDiffersText($"0x{_crc:X8}", $"0x{crc:X8}"));
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal sealed class BorrowedStream(Stream inner) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
    public override int Read(Span<byte> buffer) => inner.Read(buffer);
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// Counts what a decompressor produced. Given its compressed <paramref name="source"/>, it also stops the decompressor
/// once more than <see cref="RatioAfter"/> came out at over <see cref="MaxRatio"/> times what was read in. That is checked
/// on every read: a reader that skips a member's data internally would otherwise decompress all of it, however large its
/// header says it is, before any caller could look.
/// </summary>
internal sealed class CountingStream(Stream inner, Stream? source = null) : Stream
{
    public const long MaxRatio = 1000;
    public const long RatioAfter = 1L << 30;

    public long Count { get; private set; }

    /// <summary>Observed on every read, so that a member skipped inside a reader can be canceled.</summary>
    public CancellationToken Cancellation { get; set; }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => Count; set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        Cancellation.ThrowIfCancellationRequested();
        int n = inner.Read(buffer);
        Count += n;
        if (source is not null && Count > RatioAfter && Count / Math.Max(1, source.Position) > MaxRatio)
            throw ExpansionLimit.Exceeded();
        return n;
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>A decompressor stopped by <see cref="CountingStream"/>: a likely decompression bomb.</summary>
internal static class ExpansionLimit
{
    [Technical] private const string Key = "FileCat.ExpansionLimit";

    public static InvalidDataException Exceeded()
    {
        var ex = Fault.New<InvalidDataException>(FormatsMsg.ArchiveExpandsTooMuchText(ArchiveProvider.MaxExpansionRatio));
        ex.Data[Key] = true;
        return ex;
    }

    public static bool Is(Exception ex) => ex is InvalidDataException && ex.Data.Contains(Key);
}

/// <summary>
/// TAR through .NET's <see cref="TarReader"/>: a plain file reads members in place; a compressed one keeps one forward
/// cursor, so extracting members in archive order decompresses the stream once.
/// </summary>
internal sealed class TarMemberReader(string path, Func<Stream, Stream>? decompress, [Technical] string format, Action<string, Microsoft.Win32.SafeHandles.SafeFileHandle>? verifyOpened = null) : IMemberReader
{
    private bool _disposed;
    public TarMemberReader(string path, Func<Stream, Stream>? decompress, [Technical] string format) : this(path, decompress, format, null) { }

    private readonly List<(long Offset, long Length)> _plainData = [];
    private FileStream? _plain;
    private FileStream? _cursorFile;
    private Stream? _cursorStream;
    private TarHeaderGuard? _cursorGuard;
    private TarReader? _cursorReader;
    private TarEntry? _cursorEntry;
    private int _cursorIndex = -1;

    public LocalizedText Format => LocalizedText.Of(MessageArg.Code(format));

    public bool SharesCursor => decompress is not null;

    private (FileStream File, Stream Data) OpenStream()
    {
        var file = ArchiveFormats.OpenShared(path, verifyOpened);
        try
        {
            // Beyond 1000:1 (after 1 GiB) the stream stops, also inside a member the TAR reader skips: a likely bomb.
            return (file, decompress is null ? file : new CountingStream(decompress(file), file));
        }
        catch
        {
            try { file.Dispose(); }
            catch (Exception ex) { AppLog.Warn("TAR source cleanup after open failure: " + ex.GetType().Name); }
            throw;
        }
    }

    public IEnumerable<MemberInfo> List(Action<LocalizedText> warn, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var (file, data) = OpenStream();
        if (data is CountingStream counting) counting.Cancellation = ct;
        var guard = new TarHeaderGuard(data);
        using (file)
        using (data)
        using (var reader = new TarReader(guard, leaveOpen: true))
        {
            int index = -1;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                TarEntry? entry;
                try
                {
                    entry = reader.GetNextEntry(copyData: false);
                    if (entry is not null) guard.Returned(entry);
                }
                catch (InvalidDataException ex) when (ExpansionLimit.Is(ex))
                {
                    warn(FormatsMsg.ArchiveExpandsTooMuchListingStoppedText(ArchiveProvider.MaxExpansionRatio));
                    yield break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Any damage, including a decompressor's own error types, ends the list here.
                    warn(index < 0 ? FormatsMsg.FileNotTarArchiveText(ErrorText.ForPeople(ex)) : FormatsMsg.ArchiveDamagedAfterMembersListedText(ErrorText.ForPeople(ex)));
                    if (index < 0) throw Fault.New<InvalidDataException>(FormatsMsg.NotTarArchiveText, ex);
                    yield break;
                }
                if (entry is null) yield break;
                index++;
                if (decompress is null) _plainData.Add((entry.DataOffset, entry.Length));
                var kind = entry.EntryType switch
                {
                    TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile => MemberKind.File,
                    TarEntryType.Directory => MemberKind.Directory,
                    TarEntryType.SymbolicLink => MemberKind.SymbolicLink,
                    TarEntryType.HardLink => MemberKind.HardLink,
                    TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes or TarEntryType.LongLink or TarEntryType.LongPath => (MemberKind?)null,
                    _ => MemberKind.Special,
                };
                if (kind is null) continue;
                DateTime? modified;
                try { modified = entry.ModificationTime.UtcDateTime; }
                catch (ArgumentOutOfRangeException) { modified = null; }
                yield return new MemberInfo(index, entry.Name, kind.Value, kind == MemberKind.File ? entry.Length : 0, -1, modified, false,
                    kind is MemberKind.SymbolicLink or MemberKind.HardLink ? entry.LinkName : null);
            }
        }
    }

    public Stream Open(int index, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (decompress is null)
        {
            _plain ??= ArchiveFormats.OpenShared(path, verifyOpened);
            var (offset, length) = _plainData[index];
            if (offset < 0) throw Fault.New<InvalidDataException>(FormatsMsg.MembersDataCannotLocatedText);
            return new SliceStream(_plain, offset, length);
        }
        if (_cursorReader is null || index <= _cursorIndex) Restart();
        if (_cursorStream is CountingStream counting) counting.Cancellation = ct;
        try
        {
            while (_cursorIndex < index)
            {
                ct.ThrowIfCancellationRequested();
                _cursorEntry = _cursorReader!.GetNextEntry(copyData: false) ?? throw Fault.New<FileNotFoundException>(FormatsMsg.MemberNoLongerInArchiveText);
                _cursorGuard!.Returned(_cursorEntry);
                _cursorIndex++;
            }
        }
        catch
        {
            // The cursor stopped inside a member it was passing: the next member starts over.
            try { CloseCursor(); }
            catch (Exception cleanup) { AppLog.Warn("TAR cursor cleanup after a stopped pass: " + cleanup.GetType().Name); }
            throw;
        }
        return new BorrowedStream(_cursorEntry!.DataStream ?? Stream.Null);
    }

    private void Restart()
    {
        CloseCursor();
        (_cursorFile, _cursorStream) = OpenStream();
        _cursorGuard = new TarHeaderGuard(_cursorStream);
        _cursorReader = new TarReader(_cursorGuard, leaveOpen: true);
        _cursorIndex = -1;
    }

    private void CloseCursor()
    {
        var reader = _cursorReader;
        var data = _cursorStream;
        var file = _cursorFile;
        _cursorReader = null;
        _cursorGuard = null;
        _cursorStream = null;
        _cursorFile = null;
        _cursorEntry = null;
        _cursorIndex = -1;
        Exception? failure = null;
        Close(reader);
        Close(data);
        Close(file);
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();

        void Close(IDisposable? resource)
        {
            try { resource?.Dispose(); }
            catch (Exception ex)
            {
                if (failure is null) failure = ex;
                else AppLog.Warn("Secondary TAR cursor cleanup failure: " + ex.GetType().Name);
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        verifyOpened = null;
        CloseCursor();
        _plain?.Dispose();
    }
}

/// <summary>A single compressed file (.gz, .bz2, .xz, .zst): one member named after the file.</summary>
internal sealed class SingleStreamReader(string path, Func<Stream, Stream> decompress, [Technical] string format, string displayName, [Technical] string suffix, Action<string, Microsoft.Win32.SafeHandles.SafeFileHandle>? verifyOpened = null) : IMemberReader
{
    private bool _disposed;
    public SingleStreamReader(string path, Func<Stream, Stream> decompress, [Technical] string format, string displayName, [Technical] string suffix)
        : this(path, decompress, format, displayName, suffix, null) { }

    private FileStream? _file;
    private Stream? _data;

    public LocalizedText Format => LocalizedText.Of(MessageArg.Code(format));

    public bool SharesCursor => true;

    public IEnumerable<MemberInfo> List(Action<LocalizedText> warn, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // The stream must at least start like its format; the content itself is only read when opened.
        using (var file = ArchiveFormats.OpenShared(path, verifyOpened))
        {
            var kind = ArchiveFormats.BySignature(file);
            if (kind is not (ArchiveKind.Gzip or ArchiveKind.Bzip2 or ArchiveKind.Xz or ArchiveKind.Zstd))
                throw Fault.New<InvalidDataException>(FormatsMsg.NotFileOfFormatText(format));
        }
        // l10n: technical (the end of a member's file name)
        string name = displayName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && displayName.Length > suffix.Length
            ? displayName[..^suffix.Length]
            : displayName + ".data";
        yield return new MemberInfo(0, name, MemberKind.File, -1, new FileInfo(path).Length, File.GetLastWriteTimeUtc(path), false);
    }

    public Stream Open(int index, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CloseMember();
        try
        {
            _file = ArchiveFormats.OpenShared(path, verifyOpened);
            _data = decompress(_file);
            return new BorrowedStream(_data);
        }
        catch
        {
            try { CloseMember(); }
            catch (Exception ex) { AppLog.Warn("Archive member close failed after opening failed", ex); }
            throw;
        }
    }

    private void CloseMember()
    {
        var data = _data;
        var file = _file;
        _data = null;
        _file = null;
        Exception? failure = null;
        try { data?.Dispose(); }
        catch (Exception ex) { failure = ex; }
        try { file?.Dispose(); }
        catch (Exception ex)
        {
            if (failure is null) failure = ex;
            else AppLog.Warn("Archive source close failed after member close", ex);
        }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    public void Dispose()
    {
        _disposed = true;
        verifyOpened = null;
        CloseMember();
    }
}

/// <summary>
/// 7z through FileCat's build of SharpCompress (src/ThirdParty/SharpCompress). Every 7z keeps a forward reader: 7z packs
/// several members into one compressed block, and opening one member out of order yields an empty stream in
/// SharpCompress. Extracting in archive order decompresses each block once. RAR archives have their own reader
/// (<see cref="Rar.RarReader"/>).
/// </summary>
internal sealed class SharpArchiveReader : IMemberReader, IVolumeStreams
{
    // SharpCompress reports a missing 7z compression folder as encrypted. Its public entry API does
    // not expose HasStream. Read that pinned header metadata only; missing metadata keeps the original refusal.
    internal const int MaxSevenZipNextHeaderBytes = 16 << 20;

    /// <summary>Bound the 7z header on the same opened source before SharpCompress parses and allocates it.</summary>
    internal static void AdmitSevenZipHeader(FileStream stream)
    {
        Span<byte> header = stackalloc byte[32];
        long original = stream.Position;
        try
        {
            stream.Position = 0;
            if (stream.Length < header.Length) throw Fault.New<InvalidDataException>(FormatsMsg.N7zStartHeaderIncompleteText);
            stream.ReadExactly(header);
            if (!header[..6].SequenceEqual((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]))
                throw Fault.New<InvalidDataException>(FormatsMsg.N7zStartSignatureInvalidText);
            ulong offset = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(header[12..20]);
            ulong size = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(header[20..28]);
            if (size > MaxSevenZipNextHeaderBytes)
                throw Fault.New<InvalidDataException>(FormatsMsg.SevenZipHeaderExceedsLimitText(MaxSevenZipNextHeaderBytes));
            ulong remaining = (ulong)(stream.Length - header.Length);
            if (offset > remaining || size > remaining - offset)
                throw Fault.New<InvalidDataException>(FormatsMsg.N7zMetadataHeaderExtendsBeyondArchiveText);
        }
        finally { stream.Position = original; }
    }
    private static readonly PropertyInfo? s_sevenZipFilePart = typeof(SevenZipArchiveEntry).BaseType?
        .GetProperty("FilePart", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly PropertyInfo? s_sevenZipHeader = s_sevenZipFilePart?.PropertyType
        .GetProperty("Header", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly PropertyInfo? s_sevenZipHasStream = s_sevenZipHeader?.PropertyType
        .GetProperty("HasStream", BindingFlags.Instance | BindingFlags.Public);

    // The folder (compressed stream) holding an entry's data; null without data.
    private static object? FolderOf(IEntry entry) => (entry as SevenZipEntry)?.FilePart.Folder;

    private static bool HasNoSevenZipStream(IArchiveEntry entry)
    {
        if (entry is not SevenZipArchiveEntry { IsDirectory: false, Size: 0 } sevenZip) return false;
        object? part = s_sevenZipFilePart?.GetValue(sevenZip);
        object? header = part is null ? null : s_sevenZipHeader?.GetValue(part);
        return header is not null && s_sevenZipHasStream?.GetValue(header) is false;
    }

    private readonly IArchive _archive;
    private readonly List<IArchiveEntry> _entries;
    private readonly List<FileStream> _volumes; // the archive file: one stream, kept as the volume list cleanup walks
    // The reader visits entries in its own order (7z puts empty entries elsewhere than its entry list), so members are
    // matched by name and occurrence, never by position.
    private readonly int[] _ordinals;
    private readonly Dictionary<string, int> _seen = new(StringComparer.Ordinal);
    private IReader? _reader;
    // The entry stream handed out last, and its folder: the cursor may be anywhere inside it.
    private Stream? _current;
    private object? _currentFolder;
    // What passing entries decoded since the reader started over.
    private long _passed;
    private bool _disposed;

    private SharpArchiveReader(IArchive archive, List<FileStream> volumes, string path)
    {
        _archive = archive;
        _volumes = volumes;
        VolumePaths = [path];
        _entries = archive.Entries.ToList();
        _ordinals = new int[_entries.Count];
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < _entries.Count; i++)
        {
            var key = _entries[i].Key ?? string.Empty;
            _ordinals[i] = counts.TryGetValue(key, out var n) ? n : 0;
            counts[key] = _ordinals[i] + 1;
        }
    }

    public LocalizedText Format => ArchiveFormats.NameText(ArchiveKind.SevenZip);

    public bool SharesCursor => true;

    // The provider retains this reader while its index is live: the archive file is the source of its catalog and members.
    public IReadOnlyList<FileStream> VolumeStreams => _volumes;
    public IReadOnlyList<string> VolumePaths { get; }

    public static SharpArchiveReader Open(string path) => Open(path, null);

    public static SharpArchiveReader Open(string path, Action<string, Microsoft.Win32.SafeHandles.SafeFileHandle>? verifyOpened) =>
        OpenCore(path, verifyOpened, null);

    internal static SharpArchiveReader OpenWithPassword(string path, SevenZipReadPasswordSession password,
        Action<string, Microsoft.Win32.SafeHandles.SafeFileHandle>? verifyOpened = null) => OpenCore(path, verifyOpened, password);

    private static SharpArchiveReader OpenCore(string path, Action<string, Microsoft.Win32.SafeHandles.SafeFileHandle>? verifyOpened,
        SevenZipReadPasswordSession? password)
    {
        var volumes = new List<FileStream> { ArchiveFormats.OpenShared(path, verifyOpened) };
        try
        {
            AdmitSevenZipHeader(volumes[0]);
            var options = new ReaderOptions { LeaveStreamOpen = true, LookForHeader = false };
            if (password is not null) options.ArchiveDecryptorFactory = password.CreateDecryptor;
            return new SharpArchiveReader(SevenZipArchive.OpenArchive(volumes[0], options), volumes, path);
        }
        catch (Exception ex)
        {
            foreach (var v in volumes) v.Dispose();
            if (ex is IOException or UnauthorizedAccessException or OperationCanceledException) throw;
            throw Unreadable(ex);
        }
    }

    // FileCat's own exceptions carry a reason; the archive library says it only in words.
    private static InvalidDataException Unreadable(Exception ex) =>
        Fault.Reason<ArchivePasswordProblem>(ex) == ArchivePasswordProblem.ExistingPasswordNeeded ||
        ex is System.Security.Cryptography.CryptographicException ||
        ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase) // l10n: technical (the library's exception text)
            ? Rar.RarArchive.EncryptedList(ex) : Fault.New<InvalidDataException>(FormatsMsg.ArchiveCannotBeReadText(ErrorText.ForPeople(ex)), ex);

    public IEnumerable<MemberInfo> List(Action<LocalizedText> warn, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!_archive.IsComplete)
            warn(Rar.RarArchiveWarnings.MissingVolumes);
        for (int i = 0; i < _entries.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var e = _entries[i];
            if (e is SevenZipArchiveEntry { IsAnti: true }) continue; // deletion markers of an update, not content
            var kind = e.IsDirectory ? MemberKind.Directory : e.LinkTarget is { Length: > 0 } ? MemberKind.SymbolicLink : MemberKind.File;
            yield return new MemberInfo(i, e.Key ?? string.Empty, kind, e.IsDirectory ? 0 : e.Size, e.CompressedSize, ArchiveFormats.Utc(e.LastModifiedTime),
                e.IsEncrypted && !HasNoSevenZipStream(e), e.LinkTarget);
        }
    }

    public Stream Open(int index, CancellationToken ct)
    {
        try
        {
            if (HasNoSevenZipStream(_entries[index])) return Stream.Null;
            string key = _entries[index].Key ?? string.Empty;
            int ordinal = _ordinals[index];
            // Already passed (or current, its stream consumed): start over; otherwise continue forward.
            if (_reader is null || _seen.GetValueOrDefault(key) > ordinal)
            {
                StartOver();
                _reader = _archive.ExtractAllEntries();
            }
            // SharpCompress decodes every entry it moves past, with no limit, even one in another folder (compressed
            // stream) than the next; and it does not finish an entry FileCat opened but did not read to its end, so the
            // next entry of that folder would start inside it. So the cursor opens each entry it passes itself: one in
            // the member's own folder is read here, under the archive's expansion limit and cancelable; one in another
            // folder is left unread, as the reader starts each folder's stream afresh.
            object? folder = FolderOf(_entries[index]);
            if (_current is { } unfinished)
            {
                _current = null;
                if (folder is null || ReferenceEquals(_currentFolder, folder)) Pass(unfinished, ct);
            }
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (!_reader.MoveToNextEntry()) throw Fault.New<FileNotFoundException>(FormatsMsg.MemberNoLongerInArchiveText);
                var current = _reader.Entry.Key ?? string.Empty;
                int seen = _seen[current] = _seen.GetValueOrDefault(current) + 1;
                var stream = _reader.OpenEntryStream();
                if (current != key || seen - 1 != ordinal)
                {
                    // Not disposed: SharpCompress would decode whatever a stopped pass left of it, unbounded.
                    if (folder is null || ReferenceEquals(FolderOf(_reader.Entry), folder)) Pass(stream, ct);
                    continue;
                }
                _current = stream;
                _currentFolder = folder;
                // SharpCompress checks a 7z member's CRC-32 only when it extracts to a file itself, never on this stream.
                var entry = _reader.Entry;
                uint? crc = entry is SevenZipEntry { Checksum: { IsAvailable: true, Kind: ChecksumKind.Crc32 } checksum } ? unchecked((uint)checksum.ExpectedValue) : null;
                return new SevenZipMemberStream(stream, crc, entry.Size);
            }
        }
        catch (Exception ex)
        {
            // The cursor stopped somewhere unknown: the next member starts over. Closing it may fail as well; this
            // error is the one to report.
            try { StartOver(); }
            catch (Exception cleanup) { AppLog.Warn("7z cursor cleanup after a failed open: " + cleanup.GetType().Name); }
            if (ex is IOException or OperationCanceledException or InvalidDataException) throw;
            throw Unreadable(ex);
        }
    }

    /// <summary>
    /// Reads the rest of an entry the cursor moves past. Beyond 64 MiB, what passing decodes may not exceed
    /// <see cref="ArchiveProvider.MaxExpansionRatio"/> times the archive's size: more than any real 7z holds.
    /// </summary>
    private void Pass(Stream entry, CancellationToken ct)
    {
        long archiveLength = Math.Max(1, _volumes.Sum(volume => volume.Length));
        var sink = new byte[64 * 1024];
        int n;
        while ((n = entry.Read(sink)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            _passed += n;
            if (_passed > FileCat.Core.Content.MemberLimits.RatioAfter && _passed / archiveLength > ArchiveProvider.MaxExpansionRatio)
                throw Fault.New<InvalidDataException>(FormatsMsg.ReachingMemberExpandsTooMuchText(ArchiveProvider.MaxExpansionRatio));
        }
    }

    // Retires the cursor before closing it: if closing fails, that is reported, and the cursor is never used or closed
    // again.
    private void StartOver()
    {
        var previous = _reader;
        _reader = null;
        _current = null;
        _currentFolder = null;
        _passed = 0;
        _seen.Clear();
        previous?.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var reader = _reader;
        _reader = null;
        Exception? failure = null;
        void Close(IDisposable? resource)
        {
            try { resource?.Dispose(); }
            catch (Exception ex) { failure ??= ex; }
        }
        Close(reader);
        Close(_archive);
        foreach (var volume in _volumes) Close(volume);
        _volumes.Clear();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}

/// <summary>ISO 9660 (with Joliet names) and UDF images through DiscUtils; UDF is preferred when both are present.</summary>
internal sealed class DiscImageReader : IMemberReader
{
    private const int MaxDepth = 64;
    private readonly FileStream _file;
    private readonly DiscFileSystem _fs;
    private readonly List<string> _paths = [];
    private bool _disposed;

    public DiscImageReader(string path) : this(path, null) { }

    public DiscImageReader(string path, Action<string, Microsoft.Win32.SafeHandles.SafeFileHandle>? verifyOpened = null)
    {
        _file = ArchiveFormats.OpenShared(path, verifyOpened);
        try
        {
            if (UdfReader.Detect(_file))
            {
                _fs = new UdfReader(_file);
                Format = FormatsMsg.UdfImageText;
            }
            else if (CDReader.Detect(_file))
            {
                _fs = new CDReader(_file, joliet: true, hideVersions: true);
                Format = FormatsMsg.Iso9660ImageText;
            }
            else throw Fault.New<InvalidDataException>(FormatsMsg.ThisNotIso9660UdfDiscText);
        }
        catch
        {
            _file.Dispose();
            throw;
        }
    }

    public LocalizedText Format { get; }

    public bool SharesCursor => false;

    public IEnumerable<MemberInfo> List(Action<LocalizedText> warn, CancellationToken ct)
    {
        var pending = new Queue<(string Path, int Depth)>();
        pending.Enqueue((string.Empty, 0));
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, depth) = pending.Dequeue();
            string[] dirs, files;
            try
            {
                dirs = _fs.GetDirectories(dir).ToArray();
                files = _fs.GetFiles(dir).ToArray();
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                warn(FormatsMsg.ImageFolderNotReadText(new PathValue(dir, PathSyntax.Windows), ErrorText.ForPeople(ex)));
                continue;
            }
            foreach (var d in dirs)
            {
                if (depth + 1 > MaxDepth)
                {
                    warn(FormatsMsg.ImageFoldersNestedTooDeepText(MaxDepth));
                    continue;
                }
                _paths.Add(d);
                yield return new MemberInfo(_paths.Count - 1, Clean(d), MemberKind.Directory, 0, -1, Time(d), false);
                pending.Enqueue((d, depth + 1));
            }
            foreach (var f in files)
            {
                long length;
                try { length = _fs.GetFileLength(f); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException) { length = -1; }
                _paths.Add(f);
                yield return new MemberInfo(_paths.Count - 1, Clean(f), MemberKind.File, length, -1, Time(f), false);
            }
        }
    }

    private DateTime? Time(string path)
    {
        try { return _fs.GetLastWriteTimeUtc(path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or NotSupportedException or ArgumentOutOfRangeException) { return null; }
    }

    private static string Clean(string path) => path.Replace('\\', '/').Trim('/');

    public Stream Open(int index, CancellationToken ct) => _fs.OpenFile(_paths[index], FileMode.Open, FileAccess.Read);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Exception? failure = null;
        try { _fs.Dispose(); }
        catch (Exception ex) { failure = ex; }
        try { _file.Dispose(); }
        catch (Exception ex) { failure ??= ex; }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
