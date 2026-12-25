using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

internal sealed partial class WindowsStorageReviewEvidence
{
    private static StorageHistoryEvidence OpenHistory(string directory, string leaf, CancellationToken ct, bool qualifyNativeArm64)
    {
        if (StorageNativeAllowance.Current is not null) throw Fault.New<IOException>(Windows2Msg.ReleaseNativeObservationOwnershipBeforeReadingText);
        var envelope = StorageEvidenceLanes.EnterEnvelope(ct); NativeHandle? held = null;
        try
        {
            string owner = OrdinaryOwner(envelope.Claim, qualifyNativeArm64), full = FullDirectory(directory); Leaf(leaf);
            if (!StorageJournalPolicy.IsCandidate(leaf)) throw Fault.New<IOException>(Windows2Msg.OnlyStorageJournalsBelongToThisText);
            using var root = Walk(full, envelope.Claim, writable: false, ct); RequireNamespace(root.Handle, owner, ct);
            string binding = WindowsStorageTransforms.ActualVolumeBinding(root.Handle, false, ct);
            string directoryIdentity = Identity(root.Handle, binding);
            IDisposable? charge = envelope.Claim(); SafeFileHandle? file = null;
            try
            {
                int status = NtFile.TryOpen(root.Handle, leaf, NtFile.ReadData | NtFile.ReadAttributes | ReadControl | NtFile.Synchronize,
                    NtFile.ShareRead | NtFile.ShareWrite, NtFile.Open, NtFile.NonDirectoryFile | NtFile.OpenReparsePoint | NoRecall,
                    out file, caseSensitive: true);
                if (status < 0) throw NtFile.Error(status, Windows2Msg.ReadBoundStorageHistoryText);
                RequireFile(file, owner, binding, ct);
                held = new(file, charge); file = null; charge = null;
            }
            finally { file?.Dispose(); charge?.Dispose(); }
            var result = new History(held, envelope, directoryIdentity, Identity(held.Handle, binding), owner, qualifyNativeArm64);
            held = null; return result;
        }
        catch { held?.Dispose(); envelope.Dispose(); throw; }
    }

    private sealed class History : StorageHistoryEvidence
    {
        private readonly NativeHandle _file;
        private readonly StorageEvidenceEnvelope _envelope;
        private readonly FileStream _stream;
        private readonly string _owner;
        private readonly bool _qualifyNativeArm64;
        internal override string DirectoryIdentity { get; }
        internal override string Identity { get; }
        internal override Stream Stream => _stream;
        internal override IDisposable ClaimExportOutput() => _envelope.Claim();
        internal override StorageEvidenceExport CreateExport(string destination, CancellationToken ct) =>
            CreateBoundExport(_envelope, DirectoryIdentity, _owner, destination, ct, _qualifyNativeArm64);
        internal History(NativeHandle file, StorageEvidenceEnvelope envelope, string directoryIdentity, string identity, string owner,
            bool qualifyNativeArm64)
        {
            _file = file; _envelope = envelope; _stream = new(file.Handle, FileAccess.Read);
            DirectoryIdentity = directoryIdentity; Identity = identity; _owner = owner;
            _qualifyNativeArm64 = qualifyNativeArm64;
        }
        public override void Dispose()
        {
            try { _stream.Dispose(); } finally { try { _file.Dispose(); } finally { _envelope.Dispose(); } }
        }
    }
}
