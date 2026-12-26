using System.Runtime.InteropServices;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Archives.Unix;

internal sealed partial class UnixArchiveFile
{
    private bool cleanupOwned, removed;
    internal bool IsRemoved { get { lock (parent.Gate) return removed; } }

    internal void MarkCleanupOwned() { lock (parent.Gate) { Live(); cleanupOwned = true; } }

    /// <summary>
    /// Exact cleanup of one recorded transaction object held by this process, in a creator-owned directory that grants no
    /// group/other namespace writes (see UNIX_PRIVATE_CLEANUP_DECISION.md). The content is destroyed first through the held
    /// descriptor, so no copy of archive data survives a later name race. The name is then removed only after it is
    /// re-observed to bind the held object; afterwards the held object's link count must be zero. If an equivalent-
    /// privilege process substitutes the name between those calls, the held object keeps its link: that is reported
    /// for review and nothing else is touched. Resumable: an already emptied held object proceeds to name removal.
    /// </summary>
    internal void DestroyOwned(ArchiveObjectVersion expected, string? expectedMetadataDigest, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(expected);
        lock (parent.Gate)
        {
            Live(); ct.ThrowIfCancellationRequested();
            if (!(cleanupOwned || artifact && createdWritable) || writable)
                throw new ArchiveWriteException(ArchiveWriteReason.InvalidRequest, ArchivesMsg.OnlyThisTransactionsRecordedPrivateObjectsText);
            parent.VerifyNamespace(); parent.CheckCreationNamespace(); parent.RequireName(KnownName, Identity);
            var metadata = CaptureOuterMetadata(ct);
            if (Identity.ToString() != expected.Identity || metadata.Native.LinkCount != 1 || metadata.Native.Owner != UnixArchiveNative.GetEuid())
                throw Review(ArchivesMsg.RecordedTransactionObjectHasAnotherIdentityText);
            int fd = UnixArchiveNative.Fd(held);
            if (metadata.Native.Length != 0 || expected.Length == 0)
            {
                if (metadata.Native.Length != expected.Length) throw Review(ArchivesMsg.RecordedTransactionObjectChangedSizeRetainText);
                if (expectedMetadataDigest is not null ? metadata.Digest != expectedMetadataDigest : CaptureVersion(ct) != expected)
                    throw Review(ArchivesMsg.RecordedTransactionObjectChangedAfterItText);
                ct.ThrowIfCancellationRequested();
                if (Ftruncate(fd, 0) != 0) throw Review(ArchivesMsg.TransactionContentNotRemovedText(Marshal.GetLastPInvokeError()));
                UnixArchiveNative.SyncFile(held);
            }
            RemoveEmptiedName();
        }
    }

    /// <summary>
    /// Discard of an unpublished transaction's own scratch object (a partial stage or unsealed sidecar) that has no recorded
    /// version. It must be a cleanup-owned object reopened by its recorded identity inside FileCat's creator-private stage
    /// folder: this user, a single link, a regular file. Content is destroyed through the held descriptor first, then the
    /// re-observed name is removed and the held object must have no link left (same order as <see cref="DestroyOwned"/>).
    /// </summary>
    internal void DestroyScratch(CancellationToken ct)
    {
        lock (parent.Gate)
        {
            Live(); ct.ThrowIfCancellationRequested();
            if (!cleanupOwned || writable || !parent.IsPrivateStageDirectory)
                throw new ArchiveWriteException(ArchiveWriteReason.InvalidRequest, ArchivesMsg.OnlyRecordedObjectFileCatsPrivateStageText);
            parent.VerifyNamespace(); parent.CheckCreationNamespace(); parent.RequireName(KnownName, Identity);
            var metadata = CaptureOuterMetadata(ct);
            if (metadata.Native.LinkCount != 1 || metadata.Native.Owner != UnixArchiveNative.GetEuid())
                throw Review(ArchivesMsg.RecordedTransactionObjectHasAnotherOwnerText);
            if (metadata.Native.Length != 0)
            {
                if (Ftruncate(UnixArchiveNative.Fd(held), 0) != 0)
                    throw Review(ArchivesMsg.TransactionContentNotRemovedText(Marshal.GetLastPInvokeError()));
                UnixArchiveNative.SyncFile(held);
            }
            RemoveEmptiedName();
        }
    }

    // Content is gone from the exact object. Finish name removal without cancellation.
    private void RemoveEmptiedName()
    {
        if (Validate().Size != 0) throw Review(ArchivesMsg.TransactionObjectRewrittenDuringCleanupRetainText);
        parent.RequireName(KnownName, Identity);
        if (UnlinkAt(UnixArchiveNative.Fd(parent.Handle), KnownName, 0) != 0)
            throw Review(ArchivesMsg.EmptiedTransactionNameNotRemovedText(Marshal.GetLastPInvokeError()));
        removed = true;
        ulong links = ArchiveUnixOuterMetadata.Capture(held).Native.LinkCount;
        UnixArchiveNative.SyncDirectory(parent.Handle);
        if (links != 0)
            throw Review(ArchivesMsg.AnotherObjectReplacedFileCatsPrivateTransactionText);
        disposed = true; held.Dispose(); parent.ReleaseChild();
    }

    private static ArchiveWriteException Review(LocalizedText text) => new(ArchiveWriteReason.NeedsReview, text);
    [LibraryImport("libc", EntryPoint = "ftruncate", SetLastError = true)]
    private static partial int Ftruncate(int fd, long length);
    [LibraryImport("libc", EntryPoint = "unlinkat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int UnlinkAt(int directory, string leaf, int flags);
}
