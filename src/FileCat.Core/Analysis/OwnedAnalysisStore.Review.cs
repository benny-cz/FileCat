using System.Security.Cryptography;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>One-use review of one current private inventory. It cannot be deserialized or rebound to another store.</summary>
public sealed class OwnedAnalysisDeleteReview
{
    internal readonly OwnedAnalysisStore Owner;
    internal readonly string MetadataIdentity, MetadataSha256;
    internal readonly string? PayloadIdentity, PayloadSha256;
    internal readonly Guid ExistingOperation;
    internal readonly AnalysisInventoryFormat.ContainerInspection? Inspection;
    internal readonly long? OpaqueBytes;
    private int _used;
    internal OwnedAnalysisDeleteReview(OwnedAnalysisStore owner, Guid catalog, AnalysisSavedEntry entry, Guid operation, bool payloadPresent,
        string metadataIdentity, string metadataSha, string? payloadIdentity, string? payloadSha,
        AnalysisInventoryFormat.ContainerInspection? inspection = null, long? opaqueBytes = null)
    {
        Owner = owner; CatalogId = catalog; Entry = entry; ExistingOperation = operation; PayloadPresent = payloadPresent;
        MetadataIdentity = metadataIdentity; MetadataSha256 = metadataSha; PayloadIdentity = payloadIdentity; PayloadSha256 = payloadSha;
        Inspection = inspection;
        OpaqueBytes = opaqueBytes;
    }
    public AnalysisSavedEntry Entry { get; }
    public Guid CatalogId { get; }
    public bool PayloadPresent { get; }
    public bool IsRecovery => ExistingOperation != Guid.Empty;
    internal void Consume(OwnedAnalysisStore owner)
    {
        if (!ReferenceEquals(owner, Owner)) throw Fault.New<ArgumentException>(Analysis2Msg.ThisReviewBelongsToAnotherPrivateText);
        if (Interlocked.Exchange(ref _used, 1) != 0) throw Fault.New<InvalidOperationException>(Analysis2Msg.ThisReviewAlreadyUsedInspectReviewText);
    }
}

public enum OwnedAnalysisDeletionState { Deleted, Restored, Kept, RecoveryRequired, Uncertain }
public sealed record OwnedAnalysisDeletionOutcome(OwnedAnalysisDeletionState State, Guid InventoryId, string Name,
    bool PayloadAbsentConfirmed, Guid? PendingOperationId, LocalizedText Detail);
public sealed class OwnedAnalysisDeletionException : IOException
{
    public OwnedAnalysisDeletionException(OwnedAnalysisDeletionOutcome outcome, Exception inner) : base(outcome.Detail.ToString(), inner)
    {
        Outcome = outcome;
        Fault.Attach(this, outcome.Detail);
    }
    public OwnedAnalysisDeletionOutcome Outcome { get; }
}

public sealed partial class OwnedAnalysisStore
{
    private sealed record Selected(Guid Catalog, AnalysisSavedEntry Entry, AnalysisPendingDeletion? Pending)
    {
        internal bool PayloadPresent => Pending?.PayloadPresent ?? true;
        internal string MetadataName => Pending is null ? AnalysisPrivateNames.CatalogEntry(Catalog, Entry.InventoryId)
            : AnalysisPrivateNames.PendingDeletion(Catalog, Entry.InventoryId, Pending.OperationId);
    }
    private static Selected Select(Contents data, Guid inventoryId, CancellationToken cancellation)
    {
        RequireProfile(data, cancellation);
        using var current = new AnalysisSavedCatalog(data.Store!).Read(cancellation);
        if (current.PendingReplacements.Any(p => p.Previous.InventoryId == inventoryId || p.IncomingId == inventoryId))
            throw Fault.New<InvalidOperationException>(Analysis2Msg.FinishRestorePendingReplacementBeforeAnotherText);
        var entry = current.Entries.SingleOrDefault(e => e.InventoryId == inventoryId);
        var pending = current.PendingDeletions.SingleOrDefault(p => p.Entry.InventoryId == inventoryId);
        entry ??= pending?.Entry;
        if (entry is null || current.CatalogId is not { } catalog) throw Fault.New<FileNotFoundException>(Analysis2Msg.SelectedSavedAnalysisAbsentFromThisText);
        return new(catalog, entry, pending);
    }
    private static (string Identity, string Sha256) ReadMetadataIdentity(AnalysisPrivateDirectory directory, string name)
    {
        var file = directory.OpenRead(name); using var close = new AnalysisWorkerClose(file);
        return MetadataIdentity(file);
    }
    private static (string Identity, string Sha256) MetadataIdentity(AnalysisPrivateFile file)
    {
        file.Verify();
        if (file.Stream.Length is < 1 or > AnalysisSavedCatalog.EntryBytes) throw Fault.New<InvalidDataException>(Analysis2Msg.SelectedCatalogEntryExceedsItsMetadataText);
        byte[] bytes = new byte[(int)file.Stream.Length]; file.Stream.ReadExactly(bytes); file.Verify();
        return (file.Identity, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }
    private static void RequireCatalog(Contents data, Guid catalog, CancellationToken cancellation)
    {
        RequireProfile(data, cancellation);
        if (new AnalysisSavedCatalog(data.Store!).ReadIdentity(cancellation) != catalog)
            throw Fault.New<InvalidDataException>(Analysis2Msg.PrivateCatalogIdentityChangedReviewCurrentText);
    }

    public Task<OwnedAnalysisDeleteReview> PrepareDeleteAsync(Guid inventoryId, CancellationToken cancellation = default)
        => PrepareDeleteCoreAsync(inventoryId, cancellation, opaque: false);
    private Task<OwnedAnalysisDeleteReview> PrepareDeleteCoreAsync(Guid inventoryId, CancellationToken cancellation, bool opaque)
    {
        if (inventoryId == Guid.Empty) throw Fault.Attach(new ArgumentException(Analysis2Msg.GeneratedInventoryIdentityRequired, nameof(inventoryId)), Analysis2Msg.GeneratedInventoryIdentityRequiredText);
        return _owned.UseAsync<OwnedAnalysisDeleteReview>(async data =>
        {
            AnalysisPrivateInventoryStore.DatasetRead? input = null;
            try
            {
                var basis = await AnalysisIo.Run(_io, _device, token =>
                {
                    if (opaque && !data.Rolling) throw Fault.New<InvalidOperationException>(Analysis2Msg.OpaqueRemovalLimitedToIsolatedHistoryText);
                    var selected = Select(data, inventoryId, token);
                    if (opaque && selected.Entry.Name != RollingName(inventoryId)) throw Fault.New<InvalidDataException>(Analysis2Msg.OpaqueRemovalLimitedToGeneratedHistoryText);
                    using var directory = data.Store!.BorrowDirectory();
                    var metadata = ReadMetadataIdentity(directory, selected.MetadataName);
                    string? payloadIdentity = null;
                    if (selected.PayloadPresent)
                    {
                        input = AnalysisPrivateInventoryStore.BeginDatasetRead(data.Store.BorrowDirectory(), selected.Entry.Name, token);
                        if (!opaque && input.Stream.Length != selected.Entry.Bytes) throw Fault.New<InvalidDataException>(Analysis2Msg.SavedAnalysisSizeChangedReviewItText);
                        payloadIdentity = input.Identity;
                    }
                    return (Selected: selected, Metadata: metadata, PayloadIdentity: payloadIdentity);
                }, cancellation).ConfigureAwait(false);
                AnalysisInventoryFormat.ContainerInspection? inspected = null;
                (long Bytes, string Sha256)? raw = null;
                if (input is not null)
                {
                    if (opaque) raw = await InspectOpaqueBytesAsync(input.Stream, input.Verify, cancellation).ConfigureAwait(false);
                    else
                    {
                        inspected = await AnalysisInventoryFormat.InspectContainerAsync(input, _io, _device, cancellation).ConfigureAwait(false);
                        ValidateContainer(basis.Selected.Entry, inspected);
                    }
                    await AnalysisIo.ReleaseScratchAsync(_io, _device, input).ConfigureAwait(false); input = null;
                }
                await AnalysisIo.Run(_io, _device, token =>
                {
                    var current = Select(data, inventoryId, token);
                    if (current != basis.Selected) throw Fault.New<InvalidDataException>(Analysis2Msg.SelectedCatalogEntryChangedReviewItText);
                    using var directory = data.Store!.BorrowDirectory();
                    // Probe the actual exclusive capabilities before displaying a destructive review.
                    var metadata = directory.OpenMaintenance(current.MetadataName); using var closeMetadata = new AnalysisWorkerClose(metadata);
                    if (MetadataIdentity(metadata) != basis.Metadata) throw Fault.New<InvalidDataException>(Analysis2Msg.SelectedMetadataObjectChangedReviewItText);
                    if (current.PayloadPresent)
                    {
                        var payload = directory.OpenMaintenance(current.Entry.Name); using var closePayload = new AnalysisWorkerClose(payload);
                        if (payload.Identity != basis.PayloadIdentity || payload.Stream.Length != (raw?.Bytes ?? current.Entry.Bytes))
                            throw Fault.New<InvalidDataException>(Analysis2Msg.SelectedSavedFileChangedReviewItText);
                    }
                    return true;
                }, cancellation).ConfigureAwait(false);
                return new(this, basis.Selected.Catalog, basis.Selected.Entry, basis.Selected.Pending?.OperationId ?? Guid.Empty,
                    basis.Selected.PayloadPresent, basis.Metadata.Identity, basis.Metadata.Sha256, basis.PayloadIdentity, raw?.Sha256 ?? inspected?.Sha256, inspected, raw?.Bytes);
            }
            finally { if (input is not null) await AnalysisIo.ReleaseScratchAsync(_io, _device, input).ConfigureAwait(false); }
        });
    }
    private static void ValidateContainer(AnalysisSavedEntry entry, AnalysisInventoryFormat.ContainerInspection inspected)
    {
        if (inspected.Id != entry.InventoryId || inspected.Bytes != entry.Bytes || inspected.Coverage != entry.Coverage || inspected.Taint != entry.Taint)
            throw Fault.New<InvalidDataException>(Analysis2Msg.SavedAnalysisIdentityProvenanceDoesNotText);
    }
}
