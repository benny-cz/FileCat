using System.Collections.Immutable;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows;

internal sealed unsafe partial class WindowsStorageTransforms
{
    private const int SelectedBackupKeyLimit = 256;

    private StorageEfsFileBackupReview InspectBackupFiles(IStorageEfsFileBackup adapter, ImmutableArray<StorageTarget> targets,
        CancellationToken ct, bool canInvokeProviderOwner)
    {
        RequireEfsHost(StorageAction.DecryptEfs);
        if (targets.IsDefaultOrEmpty || targets.Length > 64) throw Fault.Attach(new ArgumentException(Windows2Msg.SelectBetween164FilesEfs, nameof(targets)), Windows2Msg.SelectBetween164FilesEfsText);
        string sid = EfsInvoker();
        var items = ImmutableArray.CreateBuilder<StorageEfsFileBackupItem>(targets.Length);
        var keys = new Dictionary<string, StorageEfsFileBackupKey>(StringComparer.Ordinal);
        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            var (association, problem) = ReadBackupAssociation(target, sid, expected: null, ct);
            var hashes = ImmutableArray.CreateBuilder<string>();
            if (association is not null)
            {
                foreach (var key in association.CurrentUserKeys)
                {
                    var observed = new StorageEfsFileBackupKey(key.CertificateSha1, key.Subject, key.State, key.Problem,
                        RequiresProviderAccess: canInvokeProviderOwner && WindowsEfsKeys.CanRequestKeyAccess(key), BackupProblem: key.BackupProblem);
                    if (!keys.TryGetValue(key.CertificateSha1, out var option))
                    {
                        if (keys.Count == SelectedBackupKeyLimit)
                            throw Refuse("efs-backup-key-limit", Windows2Msg.SelectionHasMoreThan256EfsText);
                        keys.Add(key.CertificateSha1, observed);
                    }
                    else if (option.CanBackUp && (!observed.CanBackUp || observed.RequiresProviderAccess && !option.RequiresProviderAccess))
                    {
                        // A later observation cannot make an earlier unavailable key eligible or remove required interaction.
                        keys[key.CertificateSha1] = observed with { Subject = observed.Subject ?? option.Subject };
                    }
                    hashes.Add(key.CertificateSha1);
                }
                if (hashes.Count == 0)
                    problem = Problem(StorageReasonKind.PermissionOrPolicy, "efs-backup-no-user-key", Windows2Msg.SelectedFileHasNoEfsCertificateText);
            }
            items.Add(new(target, association?.Identity, hashes.ToImmutable(), problem));
        }
        return new(adapter, sid, items.MoveToImmutable(), keys.Values.OrderBy(key => key.CertificateSha1, StringComparer.Ordinal).ToImmutableArray());
    }

    private StorageEfsFileBackupResult BackUpFileKey(IStorageEfsFileBackup adapter, StorageEfsFileBackupReview review,
        string certificateSha1, nint ownerWindow, CancellationToken ct, WindowsEfsKeys.InvokeBackupWizard? invokeWizard,
        Action<Action>? invokeProviderOwner)
    {
        RequireEfsHost(StorageAction.DecryptEfs);
        if (!ReferenceEquals(review.Adapter, adapter) || review.InvokerSid != EfsInvoker() ||
            review.Keys.FirstOrDefault(key => key.CertificateSha1 == certificateSha1) is not { CanBackUp: true } selected ||
            (selected.RequiresProviderAccess && invokeProviderOwner is null))
            throw Refuse("efs-backup-reviewed-key", Windows2Msg.ChooseAvailableCertificateFromCurrentSelectionText);

        bool allowProviderAccess = selected.RequiresProviderAccess;
        StorageEfsAssociationSnapshot? reviewed = null;
        foreach (var item in review.Items)
        {
            ct.ThrowIfCancellationRequested();
            if ((reviewed = RecheckBackupAssociation(item, review.InvokerSid, certificateSha1, allowProviderAccess, ct)) is not null) break;
        }
        if (reviewed is null)
            return new(false, false, [], Problem(StorageReasonKind.IdentityChanged, "efs-backup-association-changed",
                Windows2Msg.NoneOriginallyReviewedFilesCouldStillText));

        var backup = _efsKeys.BackUpAssociatedCertificate(reviewed, certificateSha1, ownerWindow, explicitlyRequested: true, ct,
            invokeWizard, allowProviderAccess ? invokeProviderOwner : null);
        if (backup.Completion is null) return new(backup.State == WindowsEfsKeys.BackupState.WindowsReportedComplete,
            backup.State == WindowsEfsKeys.BackupState.Canceled, [], backup.Problem);

        var covered = ImmutableArray.CreateBuilder<int>();
        try
        {
            for (int i = 0; i < review.Items.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (RecheckBackupAssociation(review.Items[i], review.InvokerSid, certificateSha1, allowProviderAccess, ct) is not null)
                    covered.Add(i);
            }
            return new(true, false, covered.ToImmutable(), null);
        }
        catch (OperationCanceledException)
        {
            return new(true, false, covered.ToImmutable(), Problem(StorageReasonKind.Unknown, "efs-backup-coverage-stopped",
                Windows2Msg.WindowsReportedThatExportCompletedRemainingText));
        }
    }

    private StorageEfsAssociationSnapshot? RecheckBackupAssociation(StorageEfsFileBackupItem item, string sid, string hash,
        bool allowProviderAccess, CancellationToken ct)
    {
        if (item.Identity is not { } identity || !item.Certificates.Contains(hash, StringComparer.Ordinal)) return null;
        var (association, _) = ReadBackupAssociation(item.Target, sid, identity, ct);
        return association?.CurrentUserKeys.Any(key => key.InvokerSid == sid && key.CertificateSha1 == hash &&
            (key.State == StorageEfsKeyState.MatchedAvailable || (allowProviderAccess && WindowsEfsKeys.CanRequestKeyAccess(key)))) == true
            ? association : null;
    }

    private (StorageEfsAssociationSnapshot? Association, StorageProblem? Problem) ReadBackupAssociation(
        StorageTarget target, string sid, StorageObjectIdentity? expected, CancellationToken ct)
    {
        if (target.Source.Kind != EntryKind.File)
            return (null, Problem(StorageReasonKind.FileCatBoundary, "efs-backup-file-only", Windows2Msg.SelectIndividualEncryptedFilesToReviewText));
        if (StoragePaths.Capture([target.Source])[0] != target)
            return (null, Problem(StorageReasonKind.FileCatBoundary, "target-spelling", Windows2Msg.EfsTargetDoesNotMatchItsText));
        try
        {
            using var path = Walk(target.Path, reviewLeaf: false, ct);
            if (expected is { } reviewed && reviewed != path.LeafFacts.Identity)
                throw Changed("efs-backup-identity-changed", Windows2Msg.SelectedFileNoLongerNamesOriginallyText);
            using var windows = ProtectedWindowsPath(ct);
            RequireEncryptedFile(ct);
            PromoteEfsGuards(path, target.Path, ct);
            var association = WindowsEfsAssociations.Read(EfsApiPath(path, target.Path), path.LeafFacts.Identity, sid, _efsKeys, Validate, ct);
            return (association, null);

            void Validate(CancellationToken token)
            {
                ValidateCapturedEfsPath(path, target.Path, token);
                foreach (var node in windows.Nodes)
                    EfsPathBinding.ValidateNode(Facts(node.Handle.File, windows.Volume.Binding, token), node.Facts);
                RequireEncryptedFile(token);
            }

            void RequireEncryptedFile(CancellationToken token)
            {
                var current = Inspect(path, windows.LeafFacts.Identity, token, compressionPolicy: false).Basic;
                if (current.Ineligible is { } reason) throw new StorageInspectionException(reason);
                if (current.IsDirectory || current.Efs != StorageObservationState.Enabled)
                    throw Refuse("efs-backup-encrypted-file", Windows2Msg.HeldItemNoLongerKnownToText);
            }
        }
        catch (StorageInspectionException error) { return (null, error.Problem); }
        catch (UnauthorizedAccessException)
        {
            return (null, Problem(StorageReasonKind.PermissionOrPolicy, "efs-backup-access", Windows2Msg.SelectedFileItsCertificateEvidenceCouldText));
        }
        catch (IOException)
        {
            return (null, Problem(StorageReasonKind.Unknown, "efs-backup-unreadable", Windows2Msg.SelectedFilesCertificateEvidenceCouldNotText));
        }
    }
}
