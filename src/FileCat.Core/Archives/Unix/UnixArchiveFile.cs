using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Archives.Unix;

/// <summary>Parent-owned bounded held-inode stream. Disposal retains evidence. No handle is granted to a codec/worker.</summary>
internal sealed partial class UnixArchiveFile : Stream, IArchiveCreatePublicationStage, IUnixArchiveExchangeStage
{
    private readonly UnixArchiveDirectory parent;
    private readonly SafeFileHandle held;
    private readonly long maximum;
    private readonly bool artifact, createdWritable;
    private readonly UnixArchiveArtifactKind? createdKind;
    private bool rebuildClaimed, evidenceClaimed, verificationSealed;
    private bool writable, disposed, namespaceChanged, crossParentTerminal;
    private long position;
    internal FileIdentity Identity { get; }
    internal string KnownName { get; private set; }
    internal string DisplayPath => Path.Combine(parent.DisplayPath, KnownName);
    internal UnixArchiveFile(UnixArchiveDirectory parent, SafeFileHandle held, string leaf, FileIdentity identity, long maximum, bool artifact, bool writable, UnixArchiveArtifactKind? createdKind = null)
    { this.parent = parent; this.held = held; KnownName = leaf; Identity = identity; this.maximum = maximum; this.artifact = artifact; this.writable = writable; createdWritable = writable; this.createdKind = createdKind; }
    public override bool CanRead { get { lock (parent.Gate) return !disposed && !crossParentTerminal && !removed; } }
    public override bool CanSeek => CanRead;
    public override bool CanWrite { get { lock (parent.Gate) return !disposed && !crossParentTerminal && writable; } }
    public override long Length { get { lock (parent.Gate) { Live(); return Validate().Size; } } }
    public override long Position
    {
        get { lock (parent.Gate) { Live(); return position; } }
        set { lock (parent.Gate) { Live(); Range(value, 0); position = value; } }
    }
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        lock (parent.Gate)
        {
            Live(); Validate(); int count = (int)Math.Min(buffer.Length, maximum - position);
            int read = RandomAccess.Read(held, buffer[..count], position); position += read; return read;
        }
    }
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        lock (parent.Gate)
        { Writeable(); Range(position, buffer.Length); Validate(); parent.CheckPrivate(held); RandomAccess.Write(held, buffer, position); position += buffer.Length; }
    }
    public override long Seek(long offset, SeekOrigin origin)
    {
        lock (parent.Gate)
        {
            Live(); long start = origin switch { SeekOrigin.Begin => 0, SeekOrigin.Current => position, SeekOrigin.End => Length, _ => throw new ArgumentOutOfRangeException(nameof(origin)) };
            long next; try { next = checked(start + offset); } catch (OverflowException) { throw Budget(); }
            Range(next, 0); return position = next;
        }
    }
    public override void SetLength(long value)
    { lock (parent.Gate) { Writeable(); Range(value, 0); Validate(); parent.CheckPrivate(held); RandomAccess.SetLength(held, value); } }
    public override void Flush() { lock (parent.Gate) { Live(); if (writable) UnixArchiveNative.SyncFile(held); } }
    internal ArchiveObjectVersion Seal(CancellationToken ct = default)
    {
        lock (parent.Gate)
        { Writeable(); writable = false; ct.ThrowIfCancellationRequested(); Validate(); parent.CheckPrivate(held); UnixArchiveNative.SyncFile(held); return CaptureVersion(ct); }
    }
    internal ArchiveUnixOuterMetadata CaptureOuterMetadata(CancellationToken ct = default)
    { lock (parent.Gate) { Live(); if (writable) throw Fault.New<InvalidOperationException>(ArchivesMsg.SealPrivateArtifactBeforeReviewingMetadataText); Validate(); return ArchiveUnixOuterMetadata.Capture(held, ct); } }
    internal ArchiveObjectVersion CaptureVersion(CancellationToken ct = default)
    {
        lock (parent.Gate)
        {
            Live(); if (writable) throw Fault.New<InvalidOperationException>(ArchivesMsg.SealPrivateArtifactBeforeReviewingItsText);
            var before = CaptureOuterMetadata(ct); long length = before.Native.Length; long offset = 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); byte[] bytes = new byte[1 << 20];
            while (offset < length)
            {
                ct.ThrowIfCancellationRequested(); int read = RandomAccess.Read(held, bytes.AsSpan(0, (int)Math.Min(bytes.Length, length - offset)), offset);
                if (read == 0) throw Changed(); hash.AppendData(bytes.AsSpan(0, read)); offset += read;
            }
            ct.ThrowIfCancellationRequested(); Validate(); if (CaptureOuterMetadata(ct).Digest != before.Digest) throw Changed();
            return new(Identity.ToString(), length, Convert.ToHexString(hash.GetHashAndReset()));
        }
    }
    internal void RenameNoReplace(string leaf, ArchiveObjectVersion version, ArchiveUnixOuterMetadata metadata, CancellationToken ct = default)
    {
        UnixArchiveNative.Leaf(leaf); ArgumentNullException.ThrowIfNull(version); ArgumentNullException.ThrowIfNull(metadata);
        lock (parent.Gate)
        {
            Live(); if (!artifact || writable) throw Fault.New<InvalidOperationException>(ArchivesMsg.OnlySealedPrivateArtifactHasNamespaceText);
            if (leaf == KnownName) throw Fault.New<ArgumentException>(ArchivesMsg.DistinctPublicationNameRequiredText);
            parent.VerifyNamespace(); parent.RequireName(KnownName, Identity); parent.CheckPrivate(held); Validate();
            if (version.Identity != Identity.ToString() || metadata.Identity != Identity || CaptureOuterMetadata(ct).Digest != metadata.Digest || CaptureVersion(ct) != version || CaptureOuterMetadata(ct).Digest != metadata.Digest)
                throw Changed();
            UnixArchiveNative.SyncFile(held);
            ct.ThrowIfCancellationRequested();
            int result = UnixArchiveNative.Mac ? RenameMac(UnixArchiveNative.Fd(parent.Handle), KnownName, UnixArchiveNative.Fd(parent.Handle), leaf, 4 /* EXCL */)
                : RenameLinux(UnixArchiveNative.Fd(parent.Handle), KnownName, UnixArchiveNative.Fd(parent.Handle), leaf, 1 /* NOREPLACE */);
            if (result != 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == 17 /* EEXIST: another object has the name; the no-replace rename changed nothing */) throw ArchiveWriteMessages.NameTaken(leaf);
                throw Fault.New<IOException>(ArchivesMsg.ExclusiveArchiveNameNotClaimedText(error));
            }
            KnownName = leaf; namespaceChanged = true; // The syscall happened. Never hide this fact if post-review/durability fails.
            try
            {
                // Unix pathname rename is not a conditional held-inode operation. Reconcile the actual destination,
                // content and promised fields after it; any anomaly is NeedsReview, never pathname cleanup/rollback.
                parent.VerifyNamespace(); parent.RequireName(leaf, Identity); parent.CheckPrivate(held);
                var after = CaptureOuterMetadata(CancellationToken.None);
                if (after.Native with { Changed = metadata.Native.Changed } != metadata.Native ||
                    after.Origin.Digest != metadata.Origin.Digest || after.AclPresent != metadata.AclPresent || !after.AclBytes.SequenceEqual(metadata.AclBytes) ||
                    after.ExtendedAttributes?.Digest != metadata.ExtendedAttributes?.Digest ||
                    CaptureVersion(CancellationToken.None) != version) throw Changed();
                UnixArchiveNative.SyncDirectory(parent.Handle);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { throw new ArchiveWriteException(ArchiveWriteReason.NeedsReview, ArchivesMsg.RenamedArchiveRequiresReconciliationText(PathValue.Local(DisplayPath))); }
        }
    }
    internal void DeleteReviewed(ArchiveObjectVersion version, ArchiveUnixOuterMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(version); ArgumentNullException.ThrowIfNull(metadata);
        lock (parent.Gate) { Live(); throw new ArchiveWriteException(ArchiveWriteReason.PublicationUnavailable, ArchivesMsg.NoQualifiedExactObjectUnixUnlinkText); }
    }
    private UnixStat Validate()
    {
        var info = UnixFiles.Stat(held) ?? throw UnixArchiveNative.Unavailable();
        if (!info.IsRegular || info.Identity != Identity) throw Changed();
        if (info.Size < 0 || info.Size > maximum) throw Budget();
        // Link count is obtained in the complete native snapshot. Private admission/namespace review additionally
        // checks it there; no assumption is made that Unix sharing modes exclude another writer or rename.
        return info;
    }
    private void Live()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (crossParentTerminal)
            throw new ArchiveWriteException(ArchiveWriteReason.NeedsReview,
                ArchivesMsg.ThisHeldArchiveParticipatedCrossDirectoryText);
        if (removed)
            throw new ArchiveWriteException(ArchiveWriteReason.NeedsReview, ArchivesMsg.ThisTransactionObjectsNameRemovedItText);
    }
    private void Writeable() { Live(); if (!writable) throw Fault.New<NotSupportedException>(ArchivesMsg.HeldUnixArchiveReadOnlyText); }
    private void Range(long offset, int count) { if (offset < 0 || offset > maximum || count < 0 || count > maximum - offset) throw Budget(); }
    private static ArchiveWriteException Budget() => new ArchiveWriteException(ArchiveWriteReason.BudgetExceeded, ArchivesMsg.UnixArchiveRequestExceedsItsPhysicalText);
    private static ArchiveWriteException Changed() => new ArchiveWriteException(ArchiveWriteReason.SourceChanged, ArchivesMsg.HeldUnixArchiveContentMetadataChangedText);
    protected override void Dispose(bool disposing)
    {
        UnixArchiveFile? moved = null;
        lock (parent.Gate) { if (!disposed) { disposed = true; held.Dispose(); if (!privateSlotReleased) parent.ReleaseChild(); moved = createdPublic; } }
        moved?.Dispose();
        base.Dispose(disposing);
    }
    [LibraryImport("libc", EntryPoint = "renameat2", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int RenameLinux(int sourceParent, string source, int destinationParent, string destination, uint flags);
    [LibraryImport("libc", EntryPoint = "renameatx_np", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int RenameMac(int sourceParent, string source, int destinationParent, string destination, uint flags);
}
