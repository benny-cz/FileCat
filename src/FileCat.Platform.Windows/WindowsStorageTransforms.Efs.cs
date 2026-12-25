using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Security.Principal;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

internal sealed unsafe partial class WindowsStorageTransforms
{
    // Native qualification seam only. Product admission still rejects EFS until the key, output,
    // approval/journal and architecture gates have been implemented and qualified together.
    internal sealed record EfsNativeReturn(bool Succeeded, int Error);
    private static readonly Lazy<bool> EfsEdition = new(() => GetProductInfo(10, 0, 0, 0, out uint product) &&
        product is 0x30 or 0x31 /* Pro, Pro N */ or 0x04 or 0x1B /* Enterprise, Enterprise N */ or 0x79 or 0x7A /* Education, Education N */);
    /// <summary>Whether this Windows edition is one EFS changes are qualified on; Home and unlisted editions are not.</summary>
    internal static bool IsEfsEdition => EfsEdition.Value;
    internal static LocalizedText EfsEditionReason =>
        Windows2Msg.EfsEditionReasonText;

    internal IStorageReviewLease InspectEfsRoot(StorageTarget target, StorageAction action, CancellationToken ct)
    {
        RequireEfsHost(action);
        if (StoragePaths.Capture([target.Source])[0] != target) throw Refuse("target-spelling", Windows2Msg.EfsTargetDoesNotMatchItsText);
        StorageReviewResources.RequireRootInspection(target);
        string sid = EfsInvoker();
        using var path = Walk(target.Path, reviewLeaf: true, ct);
        using var windows = ProtectedWindowsPath(ct);
        var inspection = Inspect(path, windows.LeafFacts.Identity, ct, compressionPolicy: false);
        if (inspection.Basic.IsDirectory != (target.Source.Kind == Core.Resources.EntryKind.Directory))
            throw Changed("kind-changed", Windows2Msg.SelectedItemsKindChangedInspectSelectionText);
        return new Pin(this, target, inspection, action, path.TakeLeaf(), sid);
    }

    internal IStorageObjectLease OpenEfsPath(IStorageReviewLease root, StorageEfsConsent consent,
        StorageEfsRecoveryApproval? recovery, CancellationToken ct, int sourceIndex = 0) =>
        OpenEfsBinding(root, consent, recovery, requireRecovery: true, ct, InvokeEfs, sourceIndex);

    internal IStorageObjectLease OpenEfsPathForQualification(IStorageReviewLease root, StorageEfsConsent consent, CancellationToken ct,
        Func<string, StorageAction, EfsNativeReturn>? invoke = null, int sourceIndex = 0)
        => OpenEfsBinding(root, consent, null, requireRecovery: false, ct, invoke ?? InvokeEfs, sourceIndex);

    private EfsPathBinding OpenEfsBinding(IStorageReviewLease root, StorageEfsConsent consent, StorageEfsRecoveryApproval? recovery,
        bool requireRecovery, CancellationToken ct, Func<string, StorageAction, EfsNativeReturn> invoke, int sourceIndex,
        Func<CancellationToken, StorageEfsRecoveryApproval>? resolveRecovery = null)
    {
        ArgumentNullException.ThrowIfNull(consent);
        RequireEfsHost(consent.Action);
        var pin = RequirePin(root);
        try { StorageEfsConsent.Require(consent, consent.ReviewRevision, consent.Action, consent.Scope, consent.RootIdentities); }
        catch (ArgumentException) { throw Refuse("efs-consent", Windows2Msg.EfsNeedsFreshActionScopeRevisionText); }
        if (pin.InvokerSid is null || pin.Action != consent.Action || (uint)sourceIndex >= (uint)consent.RootIdentities.Length ||
            consent.RootIdentities[sourceIndex] != pin.Observation.Identity)
            throw Refuse("efs-consent", Windows2Msg.EfsNeedsSeparateIdentityBoundAcknowledgmentText);
        if (EfsInvoker() != pin.InvokerSid) throw Changed("efs-invoker", Windows2Msg.InvokingEfsUserChangedCreateNewText);
        if (recovery is not null && !recovery.Matches(consent, pin.InvokerSid))
            throw Refuse("efs-recovery-scope", Windows2Msg.EfsRecoveryArrangementBelongsToDifferentText);
        NativePath? path = null, windows = null;
        try
        {
            path = Walk(pin.Target.Path, reviewLeaf: false, ct);
            if (path.LeafFacts.Identity != pin.Observation.Identity || Facts(pin.Handle.File, path.Volume.Binding, ct).Identity != pin.Observation.Identity)
                throw Changed("review-stale", Windows2Msg.CapturedEfsPathNoLongerNamesText);
            windows = ProtectedWindowsPath(ct);
            var observation = Inspect(path, windows.LeafFacts.Identity, ct, compressionPolicy: false).For(consent.Action);
            if (observation.Ineligible is { } excluded) throw new StorageInspectionException(excluded);
            var binding = new EfsPathBinding(pin, path, windows, consent, invoke, recovery, requireRecovery, resolveRecovery);
            path = null; windows = null;
            return binding;
        }
        finally { windows?.Dispose(); path?.Dispose(); }
    }

    internal StorageEfsAssociationSnapshot InspectEfsAssociations(IStorageObjectLease item, CancellationToken ct)
    {
        if (item is not EfsPathBinding binding || !binding.IsFrom(this)) throw Fault.Attach(new ArgumentException(Windows2Msg.InspectEfsAssociationsThroughThisAdapters, nameof(item)), Windows2Msg.InspectEfsAssociationsThroughThisAdaptersText);
        return binding.ReadAssociations(ct);
    }

    private void RequireEfsHost(StorageAction action)
    {
        if (action is not (StorageAction.EncryptEfs or StorageAction.DecryptEfs)) throw Fault.Attach(new ArgumentException(Windows2Msg.ChooseEfsAction, nameof(action)), Windows2Msg.ChooseEfsActionText);
        if (!SupportsHost(_qualifyNativeArm64) || !EfsEdition.Value) throw Refuse("efs-build", EfsEditionReason);
    }
    // Windows' own software and TPM providers answer a silent check without waiting for hardware. A missing key there fails
    // at once; a TPM key that needs a PIN already reports interaction.
    [Technical]
    internal static readonly HashSet<string> LocalKeyProviders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft Base Cryptographic Provider v1.0", "Microsoft Enhanced Cryptographic Provider v1.0", "Microsoft Strong Cryptographic Provider",
        "Microsoft Enhanced RSA and AES Cryptographic Provider", "Microsoft Software Key Storage Provider", "Microsoft Platform Crypto Provider",
    };

    /// <summary>The question to ask before Windows waits for an EFS key, or null when nothing suggests a wait: one of the
    /// user's own keys on the file matches now, the user has none on it, or each is simply missing from a local software
    /// provider, which Windows refuses at once. A key that needs interaction, reports a smart-card error, or sits with any
    /// other provider (a smart card's container can be unknown until its card is present) leads to the question.</summary>
    internal static StorageProblem? KeyWaitProblem(StorageEfsAssociationSnapshot association, string fileName)
    {
        var own = association.CurrentUserKeys;
        if (own.IsDefaultOrEmpty || own.Any(key => key.State == StorageEfsKeyState.MatchedAvailable)) return null;
        var waiting = own.FirstOrDefault(key => key.State == StorageEfsKeyState.InteractionRequired || IsSmartCardError(key.NativeError) ||
            key.ProviderName is { } provider && !LocalKeyProviders.Contains(provider));
        if (waiting is null) return null;
        string? name = association.Users.IsDefault ? null
            : association.Users.FirstOrDefault(user => user.CertificateSha1 == waiting.CertificateSha1)?.Display;
        var certificate = string.IsNullOrWhiteSpace(name) ? LocalizedText.Of(MessageArg.Code(waiting.CertificateSha1))
            : Windows2Msg.CertificateOfOwnerText(name.Trim(), waiting.CertificateSha1[..8]);
        return Problem(StorageReasonKind.PermissionOrPolicy, "efs-key-not-reachable",
            Windows2Msg.EfsKeyNotReachableText(certificate, fileName, KeyWaitReason(waiting)));
    }

    private static bool IsSmartCardError(int? error) => error is { } code && (code & unchecked((int)0xFFFF0000)) == unchecked((int)0x80100000);

    private static LocalizedText KeyWaitReason(StorageEfsKeyEvidence key) => key.NativeError switch
    {
        unchecked((int)0x8010002E) => Windows2Msg.EfsNoSmartCardReaderText,
        unchecked((int)0x8010000C) => Windows2Msg.EfsNoSmartCardText,
        unchecked((int)0x80100069) => Windows2Msg.EfsSmartCardRemovedText,
        unchecked((int)0x8010001D) => Windows2Msg.EfsSmartCardServiceStoppedText,
        _ when key.State == StorageEfsKeyState.InteractionRequired => Windows2Msg.EfsKeyNeedsInteractionText,
        _ when key.ProviderName?.Contains("Smart Card", StringComparison.OrdinalIgnoreCase) == true =>
            Windows2Msg.EfsKeyOnAbsentCardText,
        _ when key.ProviderName is { } provider => Windows2Msg.EfsKeyNotConfirmedByProviderText(provider),
        { } error => Windows2Msg.EfsKeyProviderSilentWithCodeText($"0x{error:X8}"),
        null => Windows2Msg.EfsKeyProviderSilentText,
    };

    private static string EfsInvoker()
    {
        using var charge = StorageNativeAllowance.RequireCurrent().ClaimScratch();
        if (WindowsTokenAuthority.IsHighIntegrity) throw Refuse("efs-normal-user", Windows2Msg.RunEfsAsNormalInvokingUserText);
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw Refuse("efs-invoker-unknown", Windows2Msg.InvokingEfsUsersSidCouldNotText);
    }

    private static void PromoteEfsGuards(NativePath path, string captured, CancellationToken ct)
    {
        // Attribute-only opens do not participate in Windows' data/delete sharing checks.
        // Establish each read/list guard after metadata eligibility; keep old and replacement
        // simultaneously until identity validation succeeds, with only one rolling scratch slot.
        string raw = captured.StartsWith(@"\\?\", StringComparison.Ordinal) ? captured[4..] : captured;
        int prefix = raw.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase) ? 45 : 3;
        string[] names = raw[prefix..].TrimEnd('\\').Split('\\');
        string deviceRoot = EfsDeviceRoot(path);
        for (int i = path.OwnedFrom; i < path.Nodes.Count; i++)
        {
            var node = path.Nodes[i];
            var facts = Facts(node.Handle.File, path.Volume.Binding, ct);
            EfsPathBinding.ValidateNode(facts, node.Facts);
            IDisposable? charge = StorageNativeAllowance.RequireCurrent().ClaimScratch();
            SafeFileHandle? file = null;
            try
            {
                int status = NtFile.TryOpen(i == 0 ? null : path.Nodes[i - 1].Handle.File, i == 0 ? deviceRoot : names[i - 1],
                    NtFile.ReadData | NtFile.ReadAttributes | NtFile.Synchronize, NtFile.ShareRead | NtFile.ShareWrite, NtFile.Open,
                    NtFile.OpenReparsePoint | (facts.IsDirectory ? NtFile.DirectoryFile : NtFile.NonDirectoryFile | 0x400000 /* NO_RECALL */),
                    out file, caseSensitive: true);
                if (status < 0) throw new StorageInspectionException(Problem(StorageReasonKind.PermissionOrPolicy, "efs-guard-open",
                    Windows2Msg.AcquireEfsGuardAtComponentText(i,
                        ErrorText.ForPeople(NtFile.Error(status, Windows2Msg.ExactHeldRelativeOpenText)))));
                EfsPathBinding.ValidateNode(Facts(file, path.Volume.Binding, ct), facts);
                var replacement = new Held(file, charge); file = null; charge = null;
                path.Nodes[i] = node with { Handle = replacement };
                node.Handle.Dispose(); replacement.AdoptTraversalCharge();
            }
            finally { file?.Dispose(); charge?.Dispose(); }
        }
    }

    private sealed partial class EfsPathBinding : IStorageEfsObjectLease
    {
        private readonly Pin _pin;
        private readonly NativePath _path, _windows;
        private readonly EfsPathBinding? _parent;
        private readonly EfsPathBinding _root;
        private readonly NodeFacts _reviewedRoot, _admitted;
        private readonly StorageProblem? _cursorProblem;
        private readonly HashSet<EfsPathBinding> _children = [];
        private readonly StorageNativeAllowance _allowance;
        private readonly StorageEfsConsent _consent;
        private StorageEfsRecoveryApproval? _recovery;
        private readonly bool _requireRecovery;
        private readonly Func<CancellationToken, StorageEfsRecoveryApproval>? _resolveRecovery;
        private readonly Func<string, StorageAction, EfsNativeReturn> _invoke;
        private readonly string _apiPath;
        private StorageObservation? _prepared;
        private bool _preparedNeeded;
        private bool _guards;
        private bool _keyWaitAccepted;
        private bool _disposed;
        internal ImmutableArray<WindowsEfsStream> PreparedStreams { get; private set; } = [];
        // The containing type owns construction; callers receive no unpinned ID-to-path authority.
        internal EfsPathBinding(Pin pin, NativePath path, NativePath windows, StorageEfsConsent consent,
            Func<string, StorageAction, EfsNativeReturn> invoke, StorageEfsRecoveryApproval? recovery, bool requireRecovery,
            Func<CancellationToken, StorageEfsRecoveryApproval>? resolveRecovery,
            EfsPathBinding? parent = null, string? capturedPath = null, StorageProblem? cursorProblem = null)
        {
            _pin = pin; _path = path; _windows = windows; _consent = consent; _invoke = invoke;
            _parent = parent;
            _root = parent?._root ?? this;
            _reviewedRoot = parent?._reviewedRoot ?? path.LeafFacts;
            _cursorProblem = cursorProblem;
            _recovery = recovery;
            _requireRecovery = requireRecovery;
            _resolveRecovery = resolveRecovery;
            _allowance = StorageNativeAllowance.RequireCurrent();
            Path = capturedPath ?? pin.Target.Path;
            _admitted = path.LeafFacts;
            Identity = _admitted.Identity;
            _apiPath = EfsApiPath(path, Path);
            parent?._children.Add(this);
        }
        public string Path { get; }
        public StorageObjectIdentity Identity { get; }
        public long RewrittenBytes(StorageAction action) =>
            _admitted.IsDirectory ? 0 : RewriteLength(action, _admitted.Attributes, _admitted.Size);
        public StorageEfsRecoveryApproval? RecoveryApproval => _recovery;
        internal bool IsFrom(WindowsStorageTransforms adapter) => ReferenceEquals(_pin.Adapter, adapter);
        internal StorageEfsAssociationSnapshot ReadAssociations(CancellationToken ct)
        {
            Check(); var before = Observe(ct);
            if (before.Ineligible is { } excluded) throw new StorageInspectionException(excluded);
            if (before.Efs != StorageObservationState.Enabled) throw Refuse("efs-association-state", Windows2Msg.HeldItemNotKnownToEfsText);
            EnsureGuards(ct);
            return WindowsEfsAssociations.Read(_apiPath, Identity, _pin.InvokerSid!, _pin.Adapter._efsKeys, token =>
            {
                var observed = Observe(token);
                if (observed.Efs != StorageObservationState.Enabled || observed.Ineligible is not null)
                    throw Changed("efs-association-changed", Windows2Msg.HeldEncryptedItemChangedDuringItsText);
            }, ct);
        }
        private void Check()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_pin.IsAlive || _parent is { _disposed: true } || !ReferenceEquals(StorageNativeAllowance.RequireCurrent(), _allowance))
                throw Changed("review-pin", Windows2Msg.EfsPathRequiresItsOriginalLiveText);
            if (EfsInvoker() != _pin.InvokerSid) throw Changed("efs-invoker", Windows2Msg.InvokingEfsUserChangedText);
        }
        public StorageObservation Observe(CancellationToken ct)
        {
            Check();
            if (_cursorProblem is { } problem)
                return new(StorageObservationState.Unknown, StorageObservationState.Unknown, Identity, _path.LeafFacts.IsDirectory, problem);
            if (_parent is not null)
            {
                var child = Inspect(_path, _windows.LeafFacts.Identity, ct, compressionPolicy: false).For(_consent.Action);
                if (child.Ineligible is null || child.Ineligible.Code == "read-only-file") ValidateSpelling(ct);
                return child;
            }
            ValidateSpelling(ct);
            return Inspect(_path, _windows.LeafFacts.Identity, ct, compressionPolicy: false).For(_consent.Action);
        }
        public StorageObservation PrepareMutation(StorageAction action, CancellationToken ct)
        {
            RequireAction(action); _prepared = null;
            var before = InspectMutationPrerequisites(ct);
            if (before.Ineligible is null && action == StorageAction.EncryptEfs && NeedsChange(before.Efs, action) &&
                _recovery is null && _resolveRecovery is { } resolve)
            {
                _recovery = resolve(ct);
                before = InspectMutationPrerequisites(ct);
            }
            if (before.Ineligible is null && NeedsChange(before.Efs, action)) RequireRecoveryKey(action, ct);
            _preparedNeeded = before.Ineligible is null && NeedsChange(before.Efs, action);
            _prepared = before; return before;
        }

        private StorageObservation InspectMutationPrerequisites(CancellationToken ct)
        {
            PreparedStreams = [];
            var before = Observe(ct);
            if (before.Ineligible is not null || !NeedsChange(before.Efs, _consent.Action)) return before;
            if (!_guards)
            {
                ConfirmKeyReachable(before, ct);
                EnsureGuards(ct);
                before = Observe(ct);
                if (before.Ineligible is not null || !NeedsChange(before.Efs, _consent.Action)) return before;
            }

            RequireNativeStatus(before, ct);
            PreparedStreams = WindowsEfsStreams.Read(_path.Leaf.File, Identity, before.IsDirectory, ct, includeSparseLayouts: true);
            return Observe(ct);
        }
        public StorageMutationResult ApplyAdmitted(StorageAction action)
        {
            RequireAction(action);
            var before = _prepared ?? throw Fault.New<InvalidOperationException>(Windows2Msg.PrepareSameEfsObjectBeforeDurableText);
            _prepared = null; bool attempted = false;
            StorageObservation? observedAfter = null;
            StorageEfsResultKeys? observedKeys = null;
            try
            {
                before = Observe(CancellationToken.None);
                if (before.Ineligible is { } excluded) return new(before, before, StorageEffect.Skipped, excluded);
                if (!NeedsChange(before.Efs, action)) return new(before, before, StorageEffect.AlreadySatisfied, null);
                if (!_preparedNeeded) return new(before, before, StorageEffect.NotProcessed,
                    Problem(StorageReasonKind.IdentityChanged, "new-preparation-required", Windows2Msg.EfsStateChangedAfterNoOpText));
                // Complete metadata again after preparation. Consent covers compressed streams added meanwhile.
                var streamsBefore = WindowsEfsStreams.Read(_path.Leaf.File, Identity, before.IsDirectory, CancellationToken.None, includeSparseLayouts: true);
                if (!WindowsEfsStreams.SameSparseLayouts(PreparedStreams, streamsBefore))
                    return new(before, before, StorageEffect.NotProcessed,
                        Problem(StorageReasonKind.IdentityChanged, "efs-sparse-preparation-changed",
                            Windows2Msg.ObservedSparseStreamLayoutsChangedAfterText));
                RequireRecoveryKey(action, CancellationToken.None);
                RequireNativeStatus(before, CancellationToken.None);
                before = Observe(CancellationToken.None);
                if (before.Ineligible is { } changed) return new(before, before, StorageEffect.NotProcessed, changed);
                if (!NeedsChange(before.Efs, action)) return new(before, before, StorageEffect.AlreadySatisfied, null);
                // Supported pathname API: the acknowledged in-place reparse race remains possible after this check.
                attempted = true;
                var call = _invoke(_apiPath, action);
                var after = observedAfter = Observe(CancellationToken.None);
                if (after.Ineligible is not null || after.Efs is not (StorageObservationState.Enabled or StorageObservationState.Disabled))
                    return Result(after, StorageEffect.Uncertain, after.Ineligible ?? Problem(StorageReasonKind.Unknown, "efs-postcondition-unknown", Windows2Msg.HeldEfsEffectCouldNotEstablishedText));
                if (_recovery is { } recovery && after.Efs == StorageObservationState.Enabled)
                {
                    var association = ReadAssociations(CancellationToken.None);
                    observedKeys = StorageEfsResultKeys.FromAssociation(association, recovery.InvokerSid);
                    if (!observedKeys.Matches(recovery.Evidence))
                    {
                        var unexpected = association.Users.FirstOrDefault(user => user.Sid == recovery.InvokerSid && user.CertificateSha1 != recovery.CertificateSha1);
                        var observed = unexpected is null ? Windows2Msg.EfsAssociationNotConfirmedText : Windows2Msg.EfsUnexpectedKeyText(unexpected.CertificateSha1);
                        return Result(after, StorageEffect.Uncertain, Problem(StorageReasonKind.PermissionOrPolicy, "efs-recovery-review-required",
                            Fmt.Sentences(observed, Windows2Msg.EfsItemEncryptedReviewText(recovery.CertificateSha1))));
                    }
                }
                var streamsAfter = WindowsEfsStreams.Read(_path.Leaf.File, Identity, after.IsDirectory, CancellationToken.None, includeSparseLayouts: true);
                if (!WindowsEfsStreams.SameSparseLayouts(streamsBefore, streamsAfter))
                    return Result(after, StorageEffect.Uncertain, Problem(StorageReasonKind.Unknown, "efs-sparse-postcondition-changed",
                        Windows2Msg.SparseStreamsStateLengthReportedHoleText));
                if (!NeedsChange(after.Efs, action)) return Result(after, StorageEffect.Changed,
                    call.Succeeded ? null : Problem(StorageReasonKind.TransientFailure, "efs-native-" + call.Error, Windows2Msg.DesiredHeldEfsStateObservedAfterText));
                return Result(after, call.Succeeded ? StorageEffect.Uncertain : StorageEffect.Failed,
                    Problem(call.Succeeded ? StorageReasonKind.Unknown : StorageReasonKind.TransientFailure, "efs-postcondition",
                        call.Succeeded ? Windows2Msg.EfsSuccessWithoutStateText : Windows2Msg.EfsDesiredStateNotEstablishedText(call.Error)));
            }
            catch (Exception error)
            {
                if (!attempted && error is StorageInspectionException inspection)
                    return new(before, null, StorageEffect.NotProcessed, inspection.Problem);
                return new(before, observedAfter, attempted ? StorageEffect.Uncertain : StorageEffect.NotProcessed,
                    Problem(StorageReasonKind.Unknown, attempted ? "efs-postcondition-unreadable" : "efs-precall-failed",
                        attempted ? Windows2Msg.EfsPostconditionNotVerifiedText(ErrorText.ForPeople(error))
                            : Windows2Msg.EfsCallNotAttemptedText(ErrorText.ForPeople(error)))) { NativeCallAttempted = attempted, EfsKeys = observedKeys };
            }
            StorageMutationResult Result(StorageObservation after, StorageEffect effect, StorageProblem? issue) =>
                new(before, after, effect, issue) { NativeCallAttempted = true, EfsKeys = observedKeys };
        }
        private void RequireAction(StorageAction action)
        { if (action != _consent.Action) throw Fault.Attach(new ArgumentException(Windows2Msg.ThisEfsBindingBelongsToOne, nameof(action)), Windows2Msg.ThisEfsBindingBelongsToOneText); }

        private void EnsureGuards(CancellationToken ct)
        {
            if (_guards) return;
            PromoteEfsGuards(_path, Path, ct);
            _guards = true;
        }

        // The data guard on an encrypted file makes Windows fetch the file's key. If that key sits behind a provider that
        // cannot answer now, such as a removed smart card, Windows waits minutes without a visible prompt. Ask first. This
        // is advisory: it never refuses by itself, and a silent failure is not proof that Windows cannot decrypt.
        private void ConfirmKeyReachable(StorageObservation before, CancellationToken ct)
        {
            if (_consent.Action != StorageAction.DecryptEfs || before.IsDirectory || before.Efs != StorageObservationState.Enabled ||
                _keyWaitAccepted) return;
            StorageEfsAssociationSnapshot association;
            try
            {
                association = WindowsEfsAssociations.Read(_apiPath, Identity, _pin.InvokerSid!, _pin.Adapter._efsKeys, token =>
                {
                    var observed = Observe(token);
                    if (observed.Efs != StorageObservationState.Enabled || observed.Ineligible is not null)
                        throw Changed("efs-association-changed", Windows2Msg.HeldEncryptedItemChangedDuringItsText);
                }, ct);
            }
            catch (StorageInspectionException) { return; } // The guarded preparation decides; this check only asks.
            if (KeyWaitProblem(association, System.IO.Path.GetFileName(Path)) is { } problem)
                throw new StorageKeyWaitException(problem, () => _keyWaitAccepted = true);
        }

        private void RequireRecoveryKey(StorageAction action, CancellationToken ct)
        {
            if (!_requireRecovery || action != StorageAction.EncryptEfs) return;
            var recovery = _recovery ?? throw Refuse("efs-recovery-required", Windows2Msg.ReviewActualEfsSetupKeyChooseText);
            var evidence = _pin.Adapter._efsKeys.ProbeAssociatedCertificate(recovery.InvokerSid, recovery.CertificateSha1, ct);
            if (!recovery.Matches(evidence))
                throw new StorageInspectionException(Problem(StorageReasonKind.PermissionOrPolicy, "efs-recovery-key-unavailable",
                    Windows2Msg.ReviewedEfsCertificatesExactPrivateKeyText));
        }
        private void RequireNativeStatus(StorageObservation before, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!EncryptionStatus(_apiPath, out uint status)) throw NativeFailure(Marshal.GetLastPInvokeError(), Windows2Msg.InspectEfsNativeStatusText);
            ct.ThrowIfCancellationRequested();
            uint expected = before.Efs == StorageObservationState.Enabled ? 1u : 0u;
            if (status == 5) throw new StorageInspectionException(Problem(StorageReasonKind.Unknown, "efs-status-5",
                Windows2Msg.WindowsCouldNotDetermineEfsStatusText));
            if (status != expected) throw new StorageInspectionException(Problem(status is 2 or 3 or 4 or 6 ? StorageReasonKind.WindowsLimitation : StorageReasonKind.PermissionOrPolicy,
                "efs-status-" + status, Windows2Msg.EfsStatusRefusedText(status)));
        }
        private void ValidateSpelling(CancellationToken ct)
        {
            ValidateCapturedEfsPath(_path, Path, ct);
            ValidateNode(Facts(_pin.Handle.File, _path.Volume.Binding, ct), _reviewedRoot);
            foreach (var node in _windows.Nodes) ValidateNode(Facts(node.Handle.File, _windows.Volume.Binding, ct), node.Facts);
        }
        internal static void ValidateNode(NodeFacts current, NodeFacts original)
        {
            if (current.Identity != original.Identity || current.IsDirectory != original.IsDirectory || current.CaseFlags != original.CaseFlags || current.DeletePending ||
                (current.Attributes & (uint)FileAttributes.ReparsePoint) != 0 || ManagedAttributes(current.Attributes) || !current.IsDirectory && current.Links != 1)
                throw Changed("efs-path-changed", Windows2Msg.HeldEfsItemAncestorChangedIdentityText);
        }
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { foreach (var child in _children.ToArray()) child.Dispose(); }
            finally
            {
                try { _path.Dispose(); }
                finally { if (_parent is null) _windows.Dispose(); else _parent._children.Remove(this); }
            }
        }
    }

    private static void ValidateCapturedEfsPath(NativePath path, string captured, CancellationToken ct)
    {
        string raw = captured.StartsWith(@"\\?\", StringComparison.Ordinal) ? captured[4..] : captured;
        int prefix = raw.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase) ? 45 : 3;
        string[] names = raw[prefix..].TrimEnd('\\').Split('\\');
        for (int i = 0; i < path.Nodes.Count; i++)
        {
            var node = path.Nodes[i]; EfsPathBinding.ValidateNode(Facts(node.Handle.File, path.Volume.Binding, ct), node.Facts);
            using var scratch = StorageNativeAllowance.RequireCurrent().ClaimScratch();
            int status = NtFile.TryOpen(i == 0 ? null : path.Nodes[i - 1].Handle.File, i == 0 ? @"\??\" + raw[..prefix] : names[i - 1],
                NtFile.ReadAttributes | NtFile.Synchronize, NtFile.ShareRead | NtFile.ShareWrite, NtFile.Open,
                NtFile.OpenReparsePoint | (node.Facts.IsDirectory ? NtFile.DirectoryFile : 0), out var current, caseSensitive: i != 0);
            using (current)
            {
                if (status < 0) throw Changed("efs-path-changed", Windows2Msg.CapturedEfsSpellingCouldNotReopenedText);
                EfsPathBinding.ValidateNode(Facts(current, path.Volume.Binding, ct), node.Facts);
            }
        }
    }

    private static string EfsApiPath(NativePath path, string captured)
    {
        // Derive only the physical root from its handle, then append captured exact components.
        // Do not chase a renamed leaf or let a drive-letter/session DOS-device remap redirect the API.
        string root = EfsDeviceRoot(path);
        string raw = captured.StartsWith(@"\\?\", StringComparison.Ordinal) ? captured[4..] : captured;
        int prefix = raw.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase) ? 45 : 3;
        // l10n: technical (the kernel's notation of a path)
        string result = @"\\?\GLOBALROOT" + root + raw[prefix..].TrimEnd('\\');
        if (result.Length > 32767) throw Refuse("efs-path-limit", Windows2Msg.PhysicalEfsPathnameExceedsQualifiedBoundText);
        return result;
    }
    private static string EfsDeviceRoot(NativePath path)
    {
        Span<char> buffer = stackalloc char[256]; uint count;
        fixed (char* text = buffer) count = FinalPath(path.Nodes[0].Handle.File, text, (uint)buffer.Length, 10 /* NT | OPENED */);
        if (count == 0 || count >= buffer.Length) throw Refuse("efs-device-root", Windows2Msg.HeldPhysicalEfsVolumeRootCouldText);
        string root = new(buffer[..(int)count]);
        // l10n: technical (the kernel's names of volumes)
        const string start = @"\Device\HarddiskVolume";
        if (!root.StartsWith(start, StringComparison.Ordinal) || !root.EndsWith('\\') || root.Length <= start.Length + 1 ||
            root.AsSpan(start.Length, root.Length - start.Length - 1).IndexOfAnyExceptInRange('0', '9') >= 0)
            throw Refuse("efs-device-root", Windows2Msg.HeldEfsDeviceRootOutsideQualifiedText);
        return root;
    }
    private static EfsNativeReturn InvokeEfs(string path, StorageAction action)
    {
        bool result = action == StorageAction.EncryptEfs ? Encrypt(path) : Decrypt(path, 0);
        return new(result, result ? 0 : Marshal.GetLastPInvokeError());
    }
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetProductInfo(uint major, uint minor, uint spMajor, uint spMinor, out uint product);
    [LibraryImport("advapi32.dll", EntryPoint = "FileEncryptionStatusW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EncryptionStatus(string path, out uint status);
    [LibraryImport("advapi32.dll", EntryPoint = "EncryptFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool Encrypt(string path);
    [LibraryImport("advapi32.dll", EntryPoint = "DecryptFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool Decrypt(string path, uint reserved);
}
