using System.Collections.Immutable;
using System.Security.Principal;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows;

internal sealed unsafe partial class WindowsStorageTransforms
{
    internal sealed class EfsRecoveryProviderAccess(string invokerSid)
    {
        private readonly HashSet<string> _accessed = new(StringComparer.Ordinal);

        internal bool Record(string selectedCertificate, StorageEfsKeyEvidence compared)
        {
            if (compared is not { State: StorageEfsKeyState.MatchedAvailable, CertificatePresent: true,
                    ProviderAssociationPresent: true } || compared.InvokerSid != invokerSid ||
                compared.CertificateSha1 != selectedCertificate)
                return false;
            _accessed.Add(selectedCertificate);
            return true;
        }

        internal Action<Action>? OwnerForBackup(string certificateSha1, Action<Action>? invokeProviderOwner) =>
            _accessed.Contains(certificateSha1) ? invokeProviderOwner : null;
    }

    private StorageEfsRecoveryApproval? ReviewEfsRecovery(Job job, string invokerSid, StorageEfsConsent consent, CancellationToken ct,
        WindowsEfsKeys.InvokeBackupWizard? invokeWizard, Action<Action>? invokeProviderOwner)
    {
        string account;
        using (StorageNativeAllowance.RequireCurrent().ClaimScratch())
        using (var identity = WindowsIdentity.GetCurrent())
        {
            if (identity.User?.Value != invokerSid) throw Changed("efs-invoker", Windows2Msg.InvokingEfsUserChangedBeforeSetupText);
            account = identity.Name;
        }

        var setupDecision = job.Ask(new ConfirmRequest(Windows2Msg.SetUpEfsTitle, Windows2Msg.SetUpEfsQuestion(account, invokerSid),
            "", "efs-setup", [DecisionAction.Proceed, DecisionAction.CancelJob])
        { ProceedLabel = Windows2Msg.SetUpEfsButton, InitialAction = DecisionAction.CancelJob, OffersApplyToAll = false });
        if (setupDecision.Action != DecisionAction.Proceed || setupDecision.ApplyToAll) return null;

        var setup = InspectEfsSetup(invokerSid, consent, explicitSetupAccepted: true, ct, allowProviderInteraction: invokeProviderOwner is not null);
        RecordSetupCleanupIssue(job, setup);
        ct.ThrowIfCancellationRequested();
        if (setup.Canceled) return null;
        if (setup.Problem is { } failed) throw new StorageInspectionException(failed);
        var association = setup.Association ?? throw Refuse("efs-setup-association", Windows2Msg.WindowsDidNotEstablishActualSetupText);
        string? previous = null;
        string? selectedCertificate = null;
        var providerAccess = new EfsRecoveryProviderAccess(invokerSid);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var keys = association.CurrentUserKeys.Where(key => key.InvokerSid == invokerSid &&
                key.CertificatePresent == true && key.ProviderAssociationPresent == true &&
                association.Users.Any(user => user.Sid == invokerSid && user.CertificateSha1 == key.CertificateSha1) &&
                (key.State == StorageEfsKeyState.MatchedAvailable ||
                 (invokeProviderOwner is not null && WindowsEfsKeys.CanRequestKeyAccess(key))))
                .Select(key => new StorageEfsRecoveryKeyOption(key.CertificateSha1, key.Subject,
                    RequiresProviderAccess: key.State == StorageEfsKeyState.InteractionRequired, BackupProblem: key.BackupProblem)).ToImmutableArray();
            if (keys.IsEmpty) throw Refuse("efs-setup-key-unavailable", Windows2Msg.ActualSetupKeyCouldNotMatchedText);
            var decision = job.Ask(new StorageEfsRecoveryDecision(account, invokerSid, keys, previous, setup.CleanupProblem,
                setup.RetainedSetupPath, selectedCertificate));
            if (decision.Action == DecisionAction.CancelJob) return null;
            if (decision.ApplyToAll || decision.EfsRecovery is not { } selected ||
                keys.FirstOrDefault(key => key.CertificateSha1 == selected.CertificateSha1) is not { } option)
                throw Refuse("efs-recovery-selection", Windows2Msg.ChooseCertificateFromThisJobsActualText);
            ct.ThrowIfCancellationRequested();
            selectedCertificate = option.CertificateSha1;
            if (option.RequiresProviderAccess)
            {
                if (decision.Action != DecisionAction.AccessEfsKey)
                    throw Refuse("efs-recovery-access", Windows2Msg.VerifyAccessToThisEfsKeyText);
                var provider = association.CurrentUserKeys.First(key =>
                    key.InvokerSid == invokerSid && key.CertificateSha1 == selected.CertificateSha1).Provider;
                var compared = job.RunEfsRecoveryInteraction(() => provider == StorageEfsKeyProvider.Capi
                    ? _efsKeys.AccessReviewedCapiKey(association, selected.CertificateSha1, selected.OwnerWindow, explicitlyRequested: true, ct)
                    : _efsKeys.AccessReviewedCngKey(association, selected.CertificateSha1, selected.OwnerWindow, explicitlyRequested: true, ct, invokeProviderOwner));
                ct.ThrowIfCancellationRequested();
                if (providerAccess.Record(selectedCertificate, compared))
                {
                    association = association with { CurrentUserKeys = association.CurrentUserKeys.Select(key =>
                        key.InvokerSid == invokerSid && key.CertificateSha1 == selectedCertificate ? compared : key).ToImmutableArray() };
                    setup = setup with { Association = association };
                    previous = null;
                }
                else previous = compared.Problem?.Text ?? Windows2Msg.EfsKeyAccessNotVerifiedText;
                continue;
            }
            if (decision.Action == DecisionAction.DeclareEfsRecovery)
                return StorageEfsRecoveryApproval.DeclareArrangement(consent, setup, selected.CertificateSha1, acknowledged: true);
            if (decision.Action != DecisionAction.BackUpEfsKey)
                throw Refuse("efs-recovery-action", Windows2Msg.ChooseRecoveryDeclarationRequestWindowsBackupText);
            if (option.BackupProblem is { } blocked)
            {
                previous = blocked.Text;
                continue;
            }

            var backup = job.RunEfsRecoveryInteraction(() => _efsKeys.BackUpAssociatedCertificate(association,
                selected.CertificateSha1, selected.OwnerWindow, explicitlyRequested: true, ct, invokeWizard,
                providerAccess.OwnerForBackup(selected.CertificateSha1, invokeProviderOwner)));
            ct.ThrowIfCancellationRequested();
            if (backup.Completion is { } completed) return StorageEfsRecoveryApproval.RecordWindowsExport(consent, setup, completed);
            previous = backup.Problem?.Text ?? Windows2Msg.EfsBackupCanceledText;
        }
    }

    internal static void RecordSetupCleanupIssue(Job job, StorageEfsSetupResult setup)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(setup);
        if (setup.CleanupProblem is not { } cleanup) return;
        // Setup may also have failed or been canceled. A separate issue keeps the exact retained
        // artifact visible even when no recovery-choice dialog can be shown afterward.
        job.AddIssue(new JobIssue(IssueSeverity.Error,
            setup.RetainedSetupPath ?? setup.AttemptedSetupPath ?? Windows2Msg.EfsSetupArtifact,
            cleanup.Text, StepOutcome.PartiallyApplied)
        {
            Cause = cleanup.Code,
            RequestedAction = Windows2Msg.EfsKeySetupText,
            CommittedEffect = Windows2Msg.EfsSetupArtifactRetainedText,
            SourceDisposition = Windows2Msg.EfsSetupChangedNoItemText,
            Certainty = setup.RetainedSetupIdentity is { } identity
                ? Windows2Msg.EfsSetupIdentityCapturedText(identity.ToString())
                : Windows2Msg.EfsSetupIdentityLostText,
        });
    }
}
