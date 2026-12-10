using System.Runtime.ExceptionServices;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Archives.Cab;

internal sealed class CabReader : IMemberReader, IVolumeStreams, IVolumeRediscovery, IArchiveLength, IListingNotes, IWriteRefusalSource,
    IRetainedMemory
{
    internal const int MaxCachedFolderBytes = 16 * 1024 * 1024; // C-CAB-FOLDER-CACHE

    private readonly CabLayout layout;
    private readonly IReadOnlyList<CabSetVolume> held;
    private readonly IDisposable? access;
    private readonly Action verifyLookups;
    private readonly string? setNote, setWarning;
    private readonly bool signed;
    private readonly byte[] frame = new byte[CabFormat.FrameBytes];
    // One decoder at a time: the cursor is dropped before the cache is filled and before a new cursor is made.
    private readonly CabDecoderSet decoders = new();
    private CabMemberStream? active;
    private FolderCache? cache;
    private FolderCursor? cursor;
    private bool disposed;

    private CabReader(CabSet set, bool isSet, IDisposable? access, CancellationToken ct)
    {
        this.access = access;
        held = set.Held;
        verifyLookups = set.VerifyLookups;
        bool later = set.OpenedIndex != 0;
        layout = later ? new([], [], []) : CabLayout.Build(set.Volumes, isSet, ct);
        IsSet = isSet;
        IncompleteReason = !later ? set.IncompleteReason : null;
        CoveredBy = later ? set.Volumes[0].Path : null;
        var selected = set.Volumes[set.OpenedIndex];
        WriteRefusal = CabRules.ClassifyHeader(selected.Header, selected.Stream.Length) is { } finding
            ? CabRules.Text(finding.Rule) : null;
        signed = CabSignatureLocator.Find(selected.Header, selected.Stream.Length, out _) is not null;
        VolumeStreams = held.Select(volume => volume.Stream).OfType<FileStream>().ToArray();
        VolumePaths = held.Select(volume => volume.Path).ToArray();
        TestVolumes = set.Volumes.Select(volume => new ArchiveTestVolume(volume.Path, volume.Identity, volume.ChangeToken)).ToArray();
        ArchiveLength = later ? selected.Stream.Length : held.Sum(volume => volume.Stream.Length);
        Format = isSet && !later ? CabTexts.SetFormat(set.Volumes.Count) : "CAB";
        if (later) setNote = CabTexts.LaterCabinet(set.Volumes[0].Name);
        else if (isSet)
        {
            if (set.Complete) setNote = CabTexts.CompleteSet(set.Volumes.Count);
            else if (set.IncompleteReason is { } reason) setWarning = CabTexts.IncompleteSet(reason, set.Volumes.Count);
        }
    }

    internal static CabReader Open(string path, Action<string, SafeFileHandle>? verifyOpened, CancellationToken ct,
        bool allowCabSiblings = false, bool volumeFallbacks = false)
    {
        var files = new CabDiskFiles(verifyOpened, allowCabSiblings, ct, volumeFallbacks);
        return Open(path, files, ct, files);
    }

    internal static CabReader Open(string path, ICabFileAccess files, CancellationToken ct) => Open(path, files, ct, null);

    private static CabReader Open(string path, ICabFileAccess files, CancellationToken ct, IDisposable? access)
    {
        Stream? stream = null;
        CabSet? set = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            stream = files.OpenRead(path, followFinalLink: true);
            string? before = stream is FileStream file ? SourceChangeToken.FromHandle(file.SafeFileHandle) : null;
            string? identity = stream is FileStream selected
                ? ReadIdentity(path, selected.SafeFileHandle, (files as CabDiskFiles)?.VolumeFallbacks ?? false) : null;
            var source = new CabStreamSource(stream);
            var header = CabHeader.Read(source, 0, source.Length, ct);
            bool isSet = (header.Flags & (CabFormat.HasPrevious | CabFormat.HasNext)) != 0;
            if (isSet) set = CabSetResolver.Resolve(path, stream, header, files, ct, before, identity);
            else
            {
                var volume = new CabSetVolume(path, stream, header, identity, before);
                set = new([volume], 0, true, null, [], [volume], static () => { });
            }
            return new CabReader(set, isSet, access, ct);
        }
        catch
        {
            try
            {
                if (set is null) stream?.Dispose();
                else CloseVolumes(set.Held, null);
            }
            finally { access?.Dispose(); }
            throw;
        }
    }

    public string Format { get; }
    public string? WriteRefusal { get; }
    public bool SharesCursor => true;
    public IReadOnlyList<string> Notes { get; private set; } = [];
    public IReadOnlyList<FileStream> VolumeStreams { get; }
    public IReadOnlyList<string> VolumePaths { get; }
    public long ArchiveLength { get; }
    internal object ReplayRevision { get; set; } = new object();
    internal CabLayout Layout => layout;

    /// <summary>
    /// What the reader keeps while it is open (plan §5.2.1): each held cabinet's tables as stored, 24 bytes for each CAB
    /// folder entry and 40 for each file entry, and the layout.
    /// </summary>
    public long RetainedBytes => layout.RetainedBytes + held.Sum(volume =>
        volume.Header.TableBytes + 24L * volume.Header.Folders.Count + 40L * volume.Header.Files.Count);
    internal bool IsSet { get; }
    internal bool Signed => signed;
    internal string? IncompleteReason { get; }
    internal string? CoveredBy { get; }
    internal IReadOnlyList<ArchiveTestVolume> TestVolumes { get; }
    internal CabSetVolume PrimaryVolume => held[0];

    private static string? ReadIdentity(string path, SafeFileHandle handle, bool volumeFallbacks)
    {
        try { return CabDirectory.ObserveOpened(Path.GetFileName(path), handle, volumeFallbacks).Identity; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    public IReadOnlyList<string> Rediscover()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        verifyLookups();
        foreach (var volume in held)
            if (volume.Stream is FileStream file && volume.ChangeToken is not null &&
                !SourceChangeToken.Holds(SourceChangeToken.FromHandle(file.SafeFileHandle), volume.ChangeToken))
                throw new IOException("An archive volume changed while it was being read.");
        return VolumePaths;
    }

    public IEnumerable<MemberInfo> List(Action<string> warn, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        bool invalidUtf8 = false, legacy = false;
        for (int i = 0; i < layout.Members.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var member = layout.Members[i];
            var entry = member.Entry;
            string path = CabNames.Decode(entry.NameBytes.Span, entry.Attribs, out bool invalid, out bool legacyBytes);
            invalidUtf8 |= invalid;
            legacy |= legacyBytes;
            string attributes = CabTexts.Attributes(entry.Attribs);
            string details = member.Folder is { } folder
                ? CabTexts.MemberDetails(CabTexts.Method(folder.Compression, includeReservedBits: false),
                    folder.Number + 1, layout.FolderCount, attributes)
                : CabTexts.InvalidFolderDetails(attributes);
            yield return new(i, path, MemberKind.File, entry.CbFile, member.PackedSize, Modified(entry.Date, entry.Time), false, null, details);
        }
        foreach (string damage in layout.TableDamage) warn(CabTexts.FileTableWarning(damage));
        if (setWarning is not null) warn(setWarning);
        var notes = new List<string>(4);
        if (setNote is not null) notes.Add(setNote);
        if (legacy) notes.Add(CabTexts.LegacyNames);
        if (invalidUtf8) notes.Add(CabTexts.InvalidUtf8);
        if (signed) notes.Add(CabTexts.SignedNote);
        Notes = notes;
    }

    public Stream Open(int index, CancellationToken ct) => Open(index, ct, operation: null);

    internal Stream Open(int index, CancellationToken ct, ArchiveReadOperation? operation, Func<bool>? contentDisposed = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        active?.Dispose();
        active = null;
        ct.ThrowIfCancellationRequested();
        if ((uint)index >= (uint)layout.Members.Length) throw new ArgumentOutOfRangeException(nameof(index));
        var member = layout.Members[index];
        if (member.SetUnavailable) throw new InvalidDataException(CabTexts.SetError);
        var folder = member.Folder ?? throw new InvalidDataException(CabTexts.RangeError);
        if (cache is { } kept && kept.Folder != folder.Number) DropCache();
        if (member.Entry.CbFile != 0)
        {
            if (folder.Runs[0].Damaged) throw new InvalidDataException(CabTexts.RunError);
            _ = CabFolderDecoder.CheckMethod(folder.Compression);
        }
        return active = new CabMemberStream(this, member, ct, operation, contentDisposed);
    }

    private static DateTime? Modified(ushort date, ushort time)
    {
        int year = 1980 + (date >> 9), month = (date >> 5) & 15, day = date & 31;
        int hour = time >> 11, minute = (time >> 5) & 63, seconds = (time & 31) * 2;
        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) ||
            hour > 23 || minute > 59 || seconds > 59) return null;
        return new DateTime(year, month, day, hour, minute, seconds, DateTimeKind.Local).ToUniversalTime();
    }

    private int Read(CabMemberStream member, long at, Span<byte> destination)
    {
        member.Check();
        var folder = member.Folder;
        try
        {
            if (folder.Needed <= MaxCachedFolderBytes)
            {
                cache ??= FillCache(member, folder);
                if (at + destination.Length > cache.Data.Length)
                {
                    cache.Failure?.Throw();
                    throw new InvalidDataException(CabTexts.RangeError);
                }
                cache.Data.GetBuffer().AsSpan((int)at, destination.Length).CopyTo(destination);
                return destination.Length;
            }

            if (cursor is null || cursor.Folder != folder.Number || cursor.Position > at || cursor.Operation != member.Operation)
            {
                DropCursor();
                cursor = NewCursor(folder, member.Operation);
            }
            while (cursor.Position < at)
            {
                EnsureFrame(member, cursor);
                cursor.Position = Math.Min(cursor.FrameEnd, at);
            }
            EnsureFrame(member, cursor);
            int count = (int)Math.Min(destination.Length, cursor.FrameEnd - at);
            frame.AsSpan((int)(at - cursor.FrameStart), count).CopyTo(destination);
            cursor.Position += count;
            return count;
        }
        catch
        {
            DropCursor();
            member.Check();
            throw;
        }
    }

    private FolderCache FillCache(CabMemberStream member, CabLogicalFolder folder)
    {
        DropCursor();
        using var decode = NewCursor(folder, member.Operation);
        var data = new MemoryStream();
        ExceptionDispatchInfo? failure = null;
        try
        {
            try
            {
                while (data.Length < folder.Needed)
                {
                    member.Check();
                    int read = decode.Decoder.ReadBlock(frame);
                    member.Check();
                    if (read == 0) break;
                    data.Write(frame, 0, (int)Math.Min(read, folder.Needed - data.Length));
                }
            }
            catch (InvalidDataException error) { failure = ExceptionDispatchInfo.Capture(error); }
            member.Check();
            return new(folder.Number, data, failure);
        }
        catch
        {
            data.Dispose();
            throw;
        }
    }

    private FolderCursor NewCursor(CabLogicalFolder folder, ArchiveReadOperation? operation)
    {
        Action<long, int, long, int>? beforeRecord = operation is null ? null : (plainAt, plain, physicalAt, physical) =>
            operation.ChargeCabRecord(ReplayRevision, folder.Number, plainAt, plain, physicalAt, physical);
        var blocks = new CabSetBlocks(folder, () => active?.Check(), beforeRecord);
        return new(folder.Number, operation, new CabFolderDecoder(folder.Compression, blocks, folder.Number + 1, reuse: decoders));
    }

    private void EnsureFrame(CabMemberStream member, FolderCursor read)
    {
        if (read.Position < read.FrameEnd) return;
        member.Check();
        int length = read.Decoder.ReadBlock(frame);
        member.Check();
        if (length == 0) throw new InvalidDataException(CabTexts.RangeError);
        read.FrameStart = read.Position;
        read.FrameEnd = read.Position + length;
    }

    private void DropCache()
    {
        cache?.Data.Dispose();
        cache = null;
    }

    private void DropCursor()
    {
        cursor?.Dispose();
        cursor = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        active?.Dispose();
        active = null;
        DropCache();
        DropCursor();
        CloseVolumes(held, access);
    }

    private static void CloseVolumes(IReadOnlyList<CabSetVolume> volumes, IDisposable? access)
    {
        ExceptionDispatchInfo? failure = null;
        foreach (var volume in volumes)
        {
            try { volume.Stream.Dispose(); }
            catch (Exception error) { failure ??= ExceptionDispatchInfo.Capture(error); }
        }
        try { access?.Dispose(); }
        catch (Exception error) { failure ??= ExceptionDispatchInfo.Capture(error); }
        failure?.Throw();
    }

    private sealed record FolderCache(int Folder, MemoryStream Data, ExceptionDispatchInfo? Failure);

    private sealed class FolderCursor(int folder, ArchiveReadOperation? operation, CabFolderDecoder decoder) : IDisposable
    {
        internal int Folder => folder;
        internal CabFolderDecoder Decoder => decoder;
        internal ArchiveReadOperation? Operation => operation;
        internal long Position, FrameStart, FrameEnd;
        public void Dispose() => decoder.Dispose();
    }

    private sealed class CabMemberStream(CabReader owner, CabLogicalMember member, CancellationToken ct,
        ArchiveReadOperation? operation, Func<bool>? contentDisposed) : Stream
    {
        private volatile bool disposed;
        private long position;
        internal CabLogicalFolder Folder => member.Folder!;
        internal ArchiveReadOperation? Operation => operation;
        internal void Check()
        {
            ObjectDisposedException.ThrowIf(disposed || contentDisposed?.Invoke() == true, this);
            ct.ThrowIfCancellationRequested();
        }

        public override bool CanRead => !disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => member.Entry.CbFile;
        public override long Position { get => position; set => throw new NotSupportedException(); }

        public override int Read(Span<byte> buffer)
        {
            Check();
            int want = (int)Math.Min(buffer.Length, Length - position);
            if (want == 0) return 0;
            int count = owner.Read(this, member.Entry.UoffFolderStart + position, buffer[..want]);
            position += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        protected override void Dispose(bool disposing)
        {
            if (disposing) disposed = true;
            base.Dispose(disposing);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
    }
}
