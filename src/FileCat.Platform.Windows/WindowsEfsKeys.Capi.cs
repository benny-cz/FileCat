using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows;

internal sealed unsafe partial class WindowsEfsKeys
{
    private const uint ParentedCapiFlags = 0x4 | 0x8 | 0x80; // COMPARE, NO_HEALING, WINDOW_HANDLE
    private sealed record CapiInteraction(nint Owner, int Parent);

    internal static bool CanRequestKeyAccess(StorageEfsKeyEvidence key) =>
        NeedsParentedCngAccess(key) || (NeedsParentedCapiAccess(key) && WindowsEfsCapiWorker.Available);

    private static bool NeedsParentedCapiAccess(StorageEfsKeyEvidence key) =>
        key is { State: StorageEfsKeyState.InteractionRequired, Provider: StorageEfsKeyProvider.Capi,
            CertificatePresent: true, ProviderAssociationPresent: true };

    internal StorageEfsKeyEvidence AccessReviewedCapiKey(StorageEfsAssociationSnapshot association, string certificateSha1,
        nint ownerWindow, bool explicitlyRequested, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(association);
        string sid = association.InvokerSid;
        ValidateRequest(sid, certificateSha1);
        ct.ThrowIfCancellationRequested();
        if (!WindowsStorageTransforms.SupportsHost(qualifyNativeArm64))
            return Unknown("efs-key-host", WindowsMsg.CryptoAPIInteractionRequiresQualifiedWindowsHostText);
        if (!explicitlyRequested || OwnedWindowThread(ownerWindow) == 0)
            return Unknown("efs-key-owner", WindowsMsg.RequestKeyProviderAccessFromVisibleText);
        if (association.Users.IsDefaultOrEmpty || association.CurrentUserKeys.IsDefaultOrEmpty ||
            !association.Users.Any(user => user.Sid == sid && user.CertificateSha1 == certificateSha1) ||
            association.CurrentUserKeys.FirstOrDefault(key => key.InvokerSid == sid && key.CertificateSha1 == certificateSha1 &&
                NeedsParentedCapiAccess(key)) is not { } reviewed)
            return Unknown("efs-key-review", WindowsMsg.ChooseCryptoAPIKeyThatRequiresAccessText);

        RequireInvoker(sid, ct);
        var result = WindowsEfsCapiWorker.Request(sid, certificateSha1, ownerWindow, export: false, ct);
        RequireInvoker(sid, ct);
        if (OwnedWindowThread(ownerWindow) == 0)
            return Unknown("efs-key-owner", WindowsMsg.ReviewedFileCatWindowClosedBeforeKeyText);
        if (result is { State: StorageEfsKeyState.MatchedAvailable, NativeError: 0 } matched)
            return Evidence(sid, certificateSha1, true, true, StorageEfsKeyState.MatchedAvailable, StorageEfsKeyProvider.Capi, null, null, null)
                with { Subject = reviewed.Subject, BackupProblem = matched.NonExportable ? NonExportable : null };
        if (result is { State: StorageEfsKeyState.Unavailable, NativeError: not 0 } refused)
            return Error(sid, certificateSha1, null, null, refused.NativeError, "efs-private-key",
                WindowsMsg.WindowsCouldNotCompareReviewedCryptoAPIText, StorageEfsKeyProvider.Capi);
        return Unknown("efs-capi-worker", WindowsMsg.IsolatedCryptoAPIComparisonDidNotEstablishText);

        StorageEfsKeyEvidence Unknown([Technical] string code, LocalizedText text) =>
            Evidence(sid, certificateSha1, null, null, StorageEfsKeyState.Unknown, StorageEfsKeyProvider.Capi, null, code, text);
    }

    private BackupResult BackUpCapiKey(StorageEfsAssociationSnapshot association, string hash, nint owner, CancellationToken ct)
    {
        string sid = association.InvokerSid;
        RequireInvoker(sid, ct);
        var result = WindowsEfsCapiWorker.Request(sid, hash, owner, export: true, ct);
        RequireInvoker(sid, CancellationToken.None);
        if (result is { Backup: BackupState.WindowsReportedComplete } completed &&
            (completed.State != StorageEfsKeyState.MatchedAvailable || OwnedWindowThread(owner) == 0))
            return new(BackupState.WindowsReportedComplete, null, new(StorageReasonKind.Unknown, "efs-backup-worker-unconfirmed",
                WindowsMsg.WindowsReportedThatExportCompletedKeyText, true));
        if (result is { Backup: { } backup } reported)
            return BackupOutcome(association, hash, new(backup, reported.BackupError));
        if (result is { State: StorageEfsKeyState.MatchedAvailable, NonExportable: true })
            return new(BackupState.Unavailable, null, NonExportable);
        if (result is { State: StorageEfsKeyState.Unavailable, NativeError: BadPublicKey })
            return Refused("efs-key-mismatch", WindowsMsg.PrivateKeyDoesNotMatchCertificateText, BadPublicKey);
        return Refused("efs-backup-worker", WindowsMsg.IsolatedCryptoAPIWorkerCouldNotVerifyText, result?.NativeError);
    }

    internal WindowsEfsCapiWorker.Result InspectCapiInWorker(string sid, string hash, nint owner, int parent, bool export, CancellationToken ct)
    {
        if (!ExternalCapiOwner(owner, parent))
            return new(StorageEfsKeyState.Unknown, 0, null, 0, NonExportable: false);
        NativeBackup? backup = null;
        var evidence = InspectAssociatedCertificate(sid, hash, ct, export ? (certificate, problem) =>
        {
            if (problem is null) backup = ExportPrivateKey(certificate, owner);
        } : null,
            capi: new(owner, parent));
        return new(evidence.State, evidence.NativeError ?? 0, backup?.State, backup?.Error ?? 0, evidence.BackupProblem == NonExportable);
    }

    private static StorageEfsKeyEvidence CompareIsolatedCapiKey(nint fresh, string sid, string hash,
        CapiInteraction window, uint expectedKeySpec, Action<nint, StorageProblem?>? useMatchedCertificate, CancellationToken ct)
    {
        if (!ExternalCapiOwner(window.Owner, window.Parent))
            return Unknown("efs-key-owner", WindowsMsg.LiveFileCatWindowCouldNotVerifiedText);

        // PP_CLIENT_HWND belongs to this one-request child process. Never set it in the application process.
        nint parent = window.Owner, key = 0;
        uint keySpec = 0;
        bool callerFree = false, acquired = false, reset, released;
        StorageEfsKeyEvidence result;
        try
        {
            acquired = Acquire(fresh, ParentedCapiFlags, (nint)(&parent), out key, out keySpec, out callerFree);
            int error = acquired ? 0 : Marshal.GetLastPInvokeError();
            RequireInvoker(sid, ct);
            if (!ExternalCapiOwner(window.Owner, window.Parent))
                result = Unknown("efs-key-owner", WindowsMsg.LiveFileCatWindowChangedDuringKeyText);
            else if (!acquired)
                result = Error(sid, hash, true, true, error, "efs-private-key", WindowsMsg.WindowsCouldNotAcquireCompareThisText,
                    StorageEfsKeyProvider.Capi);
            else if (!callerFree || key == 0 || keySpec != expectedKeySpec)
                result = Unknown("efs-key-comparison-unestablished", WindowsMsg.FreshOwnedCryptoAPIKeyComparisonCouldText);
            else
            {
                var backupProblem = ReadCapiBackupProblem(key, keySpec, ct);
                useMatchedCertificate?.Invoke(fresh, backupProblem);
                result = Evidence(sid, hash, true, true, StorageEfsKeyState.MatchedAvailable, StorageEfsKeyProvider.Capi, null, null, null)
                    with { BackupProblem = backupProblem };
            }
        }
        finally
        {
            nint cleared = 0;
            reset = SetCapiClientWindow(0, 1 /* PP_CLIENT_HWND */, &cleared, 0);
            released = !acquired || !callerFree || key == 0 ||
                (keySpec == uint.MaxValue ? FreeCng(key) == 0 : ReleaseCapi(key, 0));
        }
        RequireInvoker(sid, ct);
        if (!reset || !released)
            return Unknown("efs-key-window-cleanup", WindowsMsg.WindowsDidNotConfirmCleanupCryptoAPIText);
        if (!ExternalCapiOwner(window.Owner, window.Parent))
            return Unknown("efs-key-owner", WindowsMsg.LiveFileCatWindowChangedDuringKeyText);
        return result;

        StorageEfsKeyEvidence Unknown([Technical] string code, LocalizedText text) =>
            Evidence(sid, hash, true, true, StorageEfsKeyState.Unknown, StorageEfsKeyProvider.Capi, null, code, text);
    }

    private static StorageProblem? ReadCapiBackupProblem(nint provider, uint keySpec, CancellationToken ct)
    {
        using var charge = StorageNativeAllowance.RequireCurrent().ClaimScratch();
        ct.ThrowIfCancellationRequested();
        if (!CryptGetUserKey(provider, keySpec, out nint key) || key == 0) return null;
        try
        {
            uint permissions = 0, bytes = sizeof(uint);
            const uint export = 0x0004, archive = 0x0100;
            bool read = CryptGetKeyParam(key, 6 /* KP_PERMISSIONS */, &permissions, ref bytes, 0);
            ct.ThrowIfCancellationRequested();
            return read && bytes == sizeof(uint) && (permissions & (export | archive)) == 0 ? NonExportable : null;
        }
        finally { CryptDestroyKey(key); }
    }

    private static bool ExternalCapiOwner(nint window, int parent) =>
        parent > 0 && parent != Environment.ProcessId && window != 0 && IsWindowVisible(window) &&
        GetWindowThreadProcessId(window, out uint process) != 0 && process == (uint)parent;

    [LibraryImport("advapi32.dll", EntryPoint = "CryptSetProvParam", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCapiClientWindow(nint provider, uint param, nint* value, uint flags);
    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptGetUserKey(nint provider, uint keySpec, out nint key);
    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptGetKeyParam(nint key, uint parameter, uint* data, ref uint size, uint flags);
    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptDestroyKey(nint key);
}
