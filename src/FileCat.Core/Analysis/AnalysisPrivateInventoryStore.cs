using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>A process-owned native directory capability. It is never reconstructed from inventory data.</summary>
public abstract class AnalysisPrivateDirectory : IDisposable
{
    internal AnalysisPrivateDirectory() { }
    /// <summary>Compare this held native directory with an application-prepared exclusion root on an admitted worker. This does not grant operation authority.</summary>
    public virtual bool MatchesRoot(IAnalysisBackend root) => false;
    internal abstract void Verify();
    internal abstract (UInt128 Capacity, UInt128 Available) Space();
    internal abstract AnalysisPrivateFile CreateStaging();
    // Temporary files have no publication operation and disappear when their last native handle closes.
    internal virtual AnalysisPrivateScratchFile CreateScratch() => throw Fault.New<NotSupportedException>(AnalysisMsg.PrivateAnalysisScratchUnavailableText);
    internal abstract AnalysisPrivateFile OpenRead(string name);
    internal virtual AnalysisPrivateFile OpenPermissionJournal(string name) => throw Fault.New<NotSupportedException>(AnalysisMsg.PrivatePermissionsHistoryUnavailableText);
    internal virtual AnalysisPrivateFile OpenPermissionJournalMaintenance(string name) => throw Fault.New<NotSupportedException>(AnalysisMsg.PrivatePermissionsRetentionUnavailableText);
    internal virtual AnalysisPrivateFile OpenMaintenance(string name) => throw Fault.New<NotSupportedException>(AnalysisMsg.GuardedPrivateStoreMaintenanceUnavailableText);
    internal virtual AnalysisPrivateFile OpenReplacementFile(string name) => throw Fault.New<NotSupportedException>(AnalysisMsg.AtomicPrivateInventoryReplacementUnavailableText);
    internal virtual string[] Entries(CancellationToken cancellation) => throw Fault.New<NotSupportedException>(AnalysisMsg.PrivateCatalogEnumerationUnavailableText);
    public abstract void Dispose();
}

/// <summary>Native file ownership stays with this lease, including interrupted publication.</summary>
internal abstract class AnalysisPrivateFile : IDisposable
{
    internal virtual string Identity => throw Fault.New<NotSupportedException>(AnalysisMsg.PrivateFileIdentityUnavailableText);
    internal virtual string PublishedIdentity => throw Fault.New<NotSupportedException>(AnalysisMsg.PublishedPrivateFileIdentityUnavailableText);
    internal virtual string? MaintenanceName => null;
    internal virtual bool RemovalRequested => false;
    internal virtual void MoveOwnedNew(string name) => throw Fault.New<NotSupportedException>(AnalysisMsg.GuardedPrivateMetadataMovementUnavailableText);
    internal virtual void RemoveOwned() => throw Fault.New<NotSupportedException>(AnalysisMsg.GuardedPrivateFileRemovalUnavailableText);
    internal virtual void ReplaceOwned(AnalysisPrivateFile destination) => throw Fault.New<NotSupportedException>(AnalysisMsg.AtomicPrivateInventoryReplacementUnavailableText);
    public abstract Stream Stream { get; }
    public abstract void Verify();
    public abstract void Flush();
    // Create-only and source-handle-bound. Once the name is committed, subsequent errors must be reported as uncertain.
    public abstract void PublishNew(string name);
    // Runtime-only ownership on this exact immutable file. Released by actual native handle close.
    internal virtual bool TryLockCapacity() => throw Fault.New<NotSupportedException>(AnalysisMsg.PrivateProfileCapacityLocksUnavailableText);
    public abstract void Dispose();
}

/// <summary>The file was published, but its post-publication durability could not be confirmed. Never retry as replace.</summary>
public sealed class AnalysisPublicationUncertainException : IOException
{
    public AnalysisPublicationUncertainException(string name, Exception inner) : this(AnalysisMsg.InventoryPublicationUncertainText, name, inner) { }
    private AnalysisPublicationUncertainException(LocalizedText text, string name, Exception inner) : base(text.ToString(), inner)
    {
        InventoryName = name;
        Fault.Attach(this, text);
    }
    public string InventoryName { get; }
}

public sealed record AnalysisInventoryReceipt(Guid InventoryId, string Name, long Bytes);

/// <summary>
/// Synchronous private storage for admitted I/O workers. There is deliberately no replace or ordinary path fallback.
/// Loading always uses the inert, bounded importer; the receipt and filename grant no live filesystem authority.
/// </summary>
public sealed partial class AnalysisPrivateInventoryStore : IDisposable
{
    private readonly AnalysisPrivateDirectory directory;
    private readonly bool leaveOpen;
    public AnalysisPrivateInventoryStore(AnalysisPrivateDirectory directory, bool leaveOpen = false)
    { this.directory = directory ?? throw new ArgumentNullException(nameof(directory)); this.leaveOpen = leaveOpen; }
    private readonly object _gate = new();
    private bool _disposed;

    public AnalysisInventoryReceipt SaveNew(string name, AnalysisSnapshot snapshot, Guid inventoryId, CancellationToken cancellation = default)
    {
        ValidateName(name);
        long bytes = WriteNew(name, stream => AnalysisInventoryFormat.Write(stream, snapshot, inventoryId, cancellation), cancellation);
        return new(inventoryId, name, bytes);
    }

    private long WriteNew(string name, Action<Stream> write, CancellationToken cancellation)
    {
        lock (_gate)
        {
            Guard(); cancellation.ThrowIfCancellationRequested();
            bool published = false;
            try
            {
                var file = directory.CreateStaging(); using var close = new AnalysisWorkerClose(file);
                using var stream = new GuardedWriteStream(file.Stream, () => { Guard(); file.Verify(); }, directory.Space, cancellation);
                using (var buffered = new BufferedStream(stream, 64 * 1024))
                {
                    write(buffered);
                    buffered.Flush();
                }
                cancellation.ThrowIfCancellationRequested(); Guard(); file.Verify();
                file.Flush();
                cancellation.ThrowIfCancellationRequested(); Guard(); file.Verify();
                try { file.PublishNew(name); published = true; }
                catch (AnalysisPublicationUncertainException) { published = true; throw; }
                return stream.Written;
            }
            catch (AnalysisPublicationUncertainException) { throw; }
            catch (Exception error) when (published) { throw new AnalysisPublicationUncertainException(name, error); }
        }
    }

    // The async dataset save owns this new store exclusively. Every call, including disposal,
    // runs on the captured source+destination Background turn; no monitor spans an await.
    internal static DatasetWrite BeginDatasetWrite(AnalysisPrivateDirectory directory, string name, CancellationToken cancellation)
        => BeginWrite(directory, name, replacement: false, cancellation);
    internal static DatasetWrite BeginBoundedDatasetWrite(AnalysisPrivateDirectory directory, string name, long maximumBytes, CancellationToken cancellation)
        => BeginWrite(directory, name, replacement: false, cancellation, maximumBytes);
    internal static DatasetWrite BeginReplacementWrite(AnalysisPrivateDirectory directory, string name, CancellationToken cancellation)
        => BeginWrite(directory, name, replacement: true, cancellation);
    internal static DatasetWrite BeginComparisonWrite(AnalysisPrivateDirectory directory, string name, CancellationToken cancellation)
        => BeginWrite(directory, name, replacement: false, cancellation, comparison: true);
    private static DatasetWrite BeginWrite(AnalysisPrivateDirectory directory, string name, bool replacement, CancellationToken cancellation, long? maximumBytes = null, bool comparison = false)
    {
        ArgumentNullException.ThrowIfNull(directory);
        var store = new AnalysisPrivateInventoryStore(directory);
        try
        {
            if (maximumBytes is < 1 or > AnalysisLimits.InventoryBytes) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
            if (replacement)
            {
                if (!AnalysisPrivateNames.IsReplacementPayload(name)) throw Fault.Attach(new ArgumentException(AnalysisMsg.GeneratedPrivateReplacementPayloadNameRequired, nameof(name)), AnalysisMsg.GeneratedPrivateReplacementPayloadNameRequiredText);
            }
            else if (comparison) ValidateComparisonName(name);
            else ValidateName(name);
            store.Guard(); cancellation.ThrowIfCancellationRequested();
            var file = directory.CreateStaging();
            try { return new(store, file, name, cancellation, directory.Space, maximumBytes); }
            catch { AnalysisIo.CloseOnWorker(file); throw; }
        }
        catch { AnalysisIo.CloseOnWorker(store); throw; }
    }
    internal sealed class DatasetWrite : IAnalysisScratchOwned, IAnalysisInventoryWriteSink
    {
        private readonly AnalysisPrivateInventoryStore _store;
        private AnalysisPrivateFile? _file;
        private readonly string _name;
        private readonly CancellationToken _cancel;
        private readonly GuardedWriteStream _guarded;
        private BufferedStream? _buffer;
        private bool _prepared, _published;
        internal Stream Stream => !_prepared ? _buffer ?? throw new ObjectDisposedException(nameof(DatasetWrite)) : throw Fault.New<InvalidOperationException>(AnalysisMsg.PreparedInventoryImmutableText);
        Stream IAnalysisInventoryWriteSink.Stream => Stream;
        void IAnalysisInventoryWriteSink.FlushBatch() => FlushBatch();
        internal Stream PreparedStream => _prepared ? (_file ?? throw new ObjectDisposedException(nameof(DatasetWrite))).Stream : throw Fault.New<InvalidOperationException>(AnalysisMsg.PrepareInventoryBeforeReadingItText);
        internal long Bytes => _guarded.Written;
        internal string PublishedIdentity => _published ? (_file ?? throw new ObjectDisposedException(nameof(DatasetWrite))).PublishedIdentity
            : throw Fault.New<InvalidOperationException>(AnalysisMsg.PreparedInventoryHasNotPublishedText);
        internal void Verify() { _store.Guard(); (_file ?? throw new ObjectDisposedException(nameof(DatasetWrite))).Verify(); }
        internal DatasetWrite(AnalysisPrivateInventoryStore store, AnalysisPrivateFile file, string name, CancellationToken cancellation,
            Func<(UInt128 Capacity, UInt128 Available)> space, long? maximumBytes = null)
        {
            _store = store; _file = file; _name = name; _cancel = cancellation;
            _guarded = new(file.Stream, () => { store.Guard(); file.Verify(); }, space, cancellation, maximumBytes);
            _buffer = new(_guarded, 64 * 1024);
        }
        internal void FlushBatch() { _cancel.ThrowIfCancellationRequested(); _buffer!.Flush(); }
        internal AnalysisInventoryReceipt Commit(Guid inventoryId)
        { Prepare(); return PublishPrepared(inventoryId, _cancel); }
        internal void Prepare()
        {
            var file = _file ?? throw new ObjectDisposedException(nameof(DatasetWrite));
            if (_prepared) { Verify(); return; }
            _cancel.ThrowIfCancellationRequested(); _buffer!.Flush();
            _cancel.ThrowIfCancellationRequested(); _store.Guard(); file.Verify(); file.Flush();
            _cancel.ThrowIfCancellationRequested(); _store.Guard(); file.Verify(); file.Stream.Position = 0; _prepared = true;
        }
        internal AnalysisInventoryReceipt PublishPrepared(Guid inventoryId, CancellationToken cancellation)
        {
            if (!_prepared || _published || inventoryId == Guid.Empty) throw Fault.New<InvalidOperationException>(AnalysisMsg.OnlyOnePreparedInventoryCanPublishedText);
            var file = _file ?? throw new ObjectDisposedException(nameof(DatasetWrite));
            cancellation.ThrowIfCancellationRequested(); _store.Guard(); file.Verify();
            try { file.PublishNew(_name); _published = true; }
            catch (AnalysisPublicationUncertainException) { _published = true; throw; }
            return new(inventoryId, _name, _guarded.Written);
        }
        public void Dispose()
        {
            // Deliberately discard buffered unfinished bytes. BufferedStream.Dispose would flush
            // after cancellation/failure. The separately owned native file owns its underlying
            // stream and is ALWAYS closed, whether publication succeeded or remained anonymous.
            _buffer = null;
            try { Interlocked.Exchange(ref _file, null)?.Dispose(); }
            finally { _store.Dispose(); }
        }
    }

    // Reserved metadata is available only to the trusted catalog/private-state codec. Public inventory
    // SaveNew/Load still require .fcdsa, so decoded names cannot select arbitrary JSON/profile artifacts.
    internal long WriteMetadataNew(string name, byte[] bytes, CancellationToken cancellation)
    {
        AnalysisPrivateNames.Metadata(name); ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length is < 1 or > AnalysisPrivateNames.MetadataBytes) throw Fault.New<InvalidDataException>(AnalysisMsg.PrivateAnalysisMetadataExceedsItsSizeText);
        return WriteNew(name, stream => stream.Write(bytes), cancellation);
    }

    internal byte[] ReadMetadata(string name, CancellationToken cancellation, int maximum = AnalysisPrivateNames.MetadataBytes)
    {
        AnalysisPrivateNames.Metadata(name);
        if (maximum is < 1 or > AnalysisPrivateNames.MetadataBytes) throw new ArgumentOutOfRangeException(nameof(maximum));
        lock (_gate)
        {
            Guard(); cancellation.ThrowIfCancellationRequested();
            var file = directory.OpenRead(name); using var close = new AnalysisWorkerClose(file); file.Verify();
            if (file.Stream.Length < 1 || file.Stream.Length > maximum) throw Fault.New<InvalidDataException>(AnalysisMsg.PrivateAnalysisMetadataExceedsItsSizeText);
            using var source = new GuardedReadStream(file.Stream, () => { Guard(); file.Verify(); }, cancellation);
            using var result = new MemoryStream(); byte[] buffer = new byte[64 * 1024];
            int count;
            while ((count = source.Read(buffer)) != 0)
            {
                if (count > maximum - result.Length) throw Fault.New<InvalidDataException>(AnalysisMsg.PrivateAnalysisMetadataExceedsItsSizeText);
                result.Write(buffer, 0, count);
            }
            Guard(); file.Verify(); return result.ToArray();
        }
    }

    internal string[] Entries(CancellationToken cancellation)
    {
        lock (_gate) { Guard(); cancellation.ThrowIfCancellationRequested(); return directory.Entries(cancellation); }
    }

    public AnalysisInventory Load(string name, CancellationToken cancellation = default)
    {
        ValidateName(name);
        lock (_gate)
        {
            Guard(); cancellation.ThrowIfCancellationRequested();
            AnalysisInventory? loaded = null;
            try
            {
                var file = directory.OpenRead(name); using var close = new AnalysisWorkerClose(file);
                file.Verify();
                using var stream = new GuardedReadStream(file.Stream, () => { Guard(); file.Verify(); }, cancellation);
                return loaded = AnalysisInventoryFormat.Read(stream, cancellation);
            }
            catch { loaded?.Dispose(); throw; }
        }
    }

    // A streaming import owns this store and file until its actual read/close returns.
    internal static DatasetRead BeginDatasetRead(AnalysisPrivateDirectory directory, string name, CancellationToken cancellation)
        => BeginRead(directory, name, replacement: false, cancellation);
    internal static DatasetRead BeginReplacementRead(AnalysisPrivateDirectory directory, string name, CancellationToken cancellation)
        => BeginRead(directory, name, replacement: true, cancellation);
    internal static DatasetRead BeginComparisonRead(AnalysisPrivateDirectory directory, string name, CancellationToken cancellation)
        => BeginRead(directory, name, replacement: false, cancellation, comparison: true);
    private static DatasetRead BeginRead(AnalysisPrivateDirectory directory, string name, bool replacement, CancellationToken cancellation, bool comparison = false)
    {
        ArgumentNullException.ThrowIfNull(directory);
        var store = new AnalysisPrivateInventoryStore(directory);
        try
        {
            if (replacement)
            {
                if (!AnalysisPrivateNames.IsReplacementPayload(name)) throw Fault.Attach(new ArgumentException(AnalysisMsg.GeneratedPrivateReplacementPayloadRequired, nameof(name)), AnalysisMsg.GeneratedPrivateReplacementPayloadRequiredText);
            }
            else if (comparison) ValidateComparisonName(name);
            else ValidateName(name);
            store.Guard(); cancellation.ThrowIfCancellationRequested();
            var file = directory.OpenRead(name);
            try
            {
                file.Verify();
                if (file.Stream.Length is < 0 or > AnalysisLimits.InventoryBytes) throw Fault.New<InvalidDataException>(AnalysisMsg.InventoryExceedsSizeText(AnalysisLimits.InventoryBytes));
                return new(store, file, cancellation);
            }
            catch { AnalysisIo.CloseOnWorker(file); throw; }
        }
        catch { AnalysisIo.CloseOnWorker(store); throw; }
    }
    internal sealed class DatasetRead : AnalysisInventoryInput
    {
        private readonly AnalysisPrivateInventoryStore _store;
        private AnalysisPrivateFile? _file;
        internal override Stream Stream { get; }
        internal DatasetRead(AnalysisPrivateInventoryStore store, AnalysisPrivateFile file, CancellationToken cancellation)
        { _store = store; _file = file; Stream = new GuardedReadStream(file.Stream, () => { store.Guard(); file.Verify(); }, cancellation); }
        internal override void Verify() { _store.Guard(); (_file ?? throw new ObjectDisposedException(nameof(DatasetRead))).Verify(); }
        internal override string Identity => (_file ?? throw new ObjectDisposedException(nameof(DatasetRead))).Identity;
        public override void Dispose()
        { try { Interlocked.Exchange(ref _file, null)?.Dispose(); } finally { _store.Dispose(); } }
    }

    private void Guard()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (AnalysisAdmission.Refusal() is { } refusal) throw Fault.New<InvalidOperationException>(refusal);
        directory.Verify();
    }

    public static void ValidateName([Technical] string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length is < 7 or > 120 || !name.EndsWith(".fcdsa", StringComparison.Ordinal) ||
            !AnalysisNames.IsOrdinaryChild(name, windows: true) ||
            System.Text.Encoding.UTF8.GetByteCount(name) > 240 || !WellFormedText(name))
            throw Fault.Attach(new ArgumentException(AnalysisMsg.ChoosePortableFilenameAtMost120, nameof(name)), AnalysisMsg.ChoosePortableFilenameAtMost120Text);
    }

    internal static bool WellFormedText(string value)
    {
        for (int i = 0; i < value.Length;)
        {
            if (!System.Text.Rune.TryGetRuneAt(value, i, out var rune)) return false;
            i += rune.Utf16SequenceLength;
        }
        return true;
    }

    public void Dispose()
    {
        lock (_gate) { if (_disposed) return; _disposed = true; if (!leaveOpen) AnalysisIo.CloseOnWorker(directory); }
    }

    internal static UInt128 RequiredReserve(UInt128 capacity) =>
        UInt128.Min(2UL * 1024 * 1024 * 1024, UInt128.Max(256UL * 1024 * 1024, capacity / 100 + (capacity % 100 == 0 ? 0u : 1u)));

    private abstract class GuardedStream(Stream inner, Action verify, CancellationToken cancellation) : Stream
    {
        protected readonly Stream Inner = inner;
        protected void Check() { cancellation.ThrowIfCancellationRequested(); verify(); }
        public override bool CanSeek => false;
        public override long Length => Inner.Length;
        public override long Position { get => Inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { Check(); Inner.Flush(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        // The enclosing native lease owns the stream and descriptor.
    }

    private sealed class GuardedWriteStream(Stream inner, Action verify,
        Func<(UInt128 Capacity, UInt128 Available)> space, CancellationToken cancellation, long? maximumBytes = null) : GuardedStream(inner, verify, cancellation)
    {
        public long Written { get; private set; }
        public override bool CanRead => false;
        public override bool CanWrite => true;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (buffer.Length > (maximumBytes ?? AnalysisLimits.InventoryBytes) - Written)
            {
                if (maximumBytes is { } maximum) throw new AnalysisInventoryWriteLimitException(maximum);
                throw Fault.New<IOException>(AnalysisMsg.InventoryFileLimitReachedText);
            }
            while (!buffer.IsEmpty)
            {
                Check(); int take = Math.Min(buffer.Length, 64 * 1024);
                var current = space();
                if (current.Capacity == 0 || current.Available > current.Capacity ||
                    current.Available < RequiredReserve(current.Capacity) + (uint)take)
                    throw Fault.New<IOException>(AnalysisMsg.NotEnoughPrivateDestinationSpaceRemainsText);
                Inner.Write(buffer[..take]); Written += take; buffer = buffer[take..];
            }
        }
    }

    private sealed class GuardedReadStream(Stream inner, Action verify, CancellationToken cancellation) : GuardedStream(inner, verify, cancellation)
    {
        public override bool CanRead => true;
        public override bool CanWrite => false;
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer) { Check(); return Inner.Read(buffer[..Math.Min(buffer.Length, 64 * 1024)]); }
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
