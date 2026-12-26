using System.Collections.Immutable;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows;

internal sealed unsafe partial class WindowsStorageTransforms
{
    /// <summary>Internal qualification composition. The product platform continues to control mutation availability.</summary>
    internal IStorageTransforms CreateEfsJobCandidate(
        Func<Job, string, StorageEfsConsent, CancellationToken, StorageEfsRecoveryApproval?> recoveryDecision,
        Action<StorageAction, bool>? nativeCallReturnedForQualification = null) =>
        new EfsJobs(this, recoveryDecision ?? throw new ArgumentNullException(nameof(recoveryDecision)),
            nativeCallReturnedForQualification: nativeCallReturnedForQualification);

    internal IStorageTransforms CreateEfsJobCandidate(WindowsEfsKeys.InvokeBackupWizard? invokeWizard = null,
        Action<Action>? invokeProviderOwner = null) =>
        new EfsJobs(this, (job, sid, consent, ct) => ReviewEfsRecovery(job, sid, consent, ct, invokeWizard, invokeProviderOwner),
            invokeWizard, invokeProviderOwner);

    private sealed class EfsJobs(WindowsStorageTransforms adapter,
        Func<Job, string, StorageEfsConsent, CancellationToken, StorageEfsRecoveryApproval?> recoveryDecision,
        WindowsEfsKeys.InvokeBackupWizard? invokeWizard = null, Action<Action>? invokeProviderOwner = null,
        Action<StorageAction, bool>? nativeCallReturnedForQualification = null)
        : IStorageTransforms, IStorageEfsJobAdapter, IStorageEfsFileBackup
    {
        public StorageProblem? Unavailable(StorageAction action)
        {
            if (!StorageJournalPolicy.IsEfs(action)) return adapter.Unavailable(action);
            return SupportsHost(adapter._qualifyNativeArm64) && EfsEdition.Value ? null : Problem(StorageReasonKind.WindowsLimitation, "efs-build",
                EfsEditionReason);
        }

        public StorageProblem? ScopeUnavailable(StorageScope scope) => Enum.IsDefined(scope) ? null
            : Problem(StorageReasonKind.FileCatBoundary, "efs-scope", Windows2Msg.ChooseExplicitEfsScopeText);

        public StorageEfsFileBackupReview InspectFiles(ImmutableArray<StorageTarget> targets, CancellationToken ct) =>
            adapter.InspectBackupFiles(this, targets, ct, invokeProviderOwner is not null);

        public StorageEfsFileBackupResult BackUpFileKey(StorageEfsFileBackupReview review, string certificateSha1, nint ownerWindow, CancellationToken ct) =>
            adapter.BackUpFileKey(this, review, certificateSha1, ownerWindow, ct, invokeWizard, invokeProviderOwner);

        public IStorageReviewLease InspectRoot(StorageTarget target, StorageAction? action, CancellationToken ct) =>
            action is StorageAction.EncryptEfs or StorageAction.DecryptEfs
                ? adapter.InspectEfsRoot(target, action.Value, ct) : adapter.InspectRoot(target, action, ct);

        public StorageObservation? EvaluatePinnedRoot(IStorageReviewLease root, StorageAction? action) =>
            action is StorageAction.EncryptEfs or StorageAction.DecryptEfs || adapter.RequirePin(root).InvokerSid is not null
                ? null : adapter.EvaluatePinnedRoot(root, action);

        public StorageObservation InspectPinnedRoot(IStorageReviewLease root, StorageAction? action, CancellationToken ct)
        {
            var pin = adapter.RequirePin(root);
            bool efs = action is StorageAction.EncryptEfs or StorageAction.DecryptEfs;
            if (!efs && pin.InvokerSid is null) return adapter.InspectPinnedRoot(root, action, ct);
            if (!efs || pin.InvokerSid is null) throw Refuse("efs-review-action", Windows2Msg.OpenNewReviewToSwitchBetweenText);
            adapter.RequireEfsHost(action!.Value);
            StorageReviewResources.RequireRootInspection(pin.Target);
            if (EfsInvoker() != pin.InvokerSid) throw Changed("efs-invoker", Windows2Msg.InvokingEfsUserChangedCreateNewText);
            using var path = Walk(pin.Target.Path, reviewLeaf: false, ct);
            if (path.LeafFacts.Identity != pin.Observation.Identity || Facts(pin.Handle.File, path.Volume.Binding, ct).Identity != pin.Observation.Identity)
                throw Changed("review-stale", Windows2Msg.CapturedEfsPathNoLongerNamesItsText);
            using var windows = adapter.ProtectedWindowsPath(ct);
            return pin.Update(Inspect(path, windows.LeafFacts.Identity, ct, compressionPolicy: false), action);
        }

        public IStorageTraversal OpenReviewedRoot(IStorageReviewLease root, StorageAction action, CancellationToken ct) =>
            adapter.OpenReviewedRoot(root, action, ct);

        public IDisposable? StartScopeCount(IReadOnlyList<IStorageReviewLease> roots, StorageAction action, StorageScope scope,
            IStorageScopeCountSink sink) => adapter.StartScopeCount(roots, action, scope, sink);

        public IStorageTraversal OpenReviewedEfsRoot(IStorageReviewLease root, Job job, int sourceIndex,
            StorageEfsRecoverySession recovery, CancellationToken ct)
        {
            if (ScopeUnavailable(recovery.Consent.Scope) is { } unavailable) throw new StorageInspectionException(unavailable);
            var pin = adapter.RequirePin(root);
            var binding = adapter.OpenEfsBinding(pin, recovery.Consent, null, true, ct, InvokeEfsForJob, sourceIndex,
                token => recovery.Resolve(job, pin.InvokerSid!, recoveryDecision, token));
            return new EfsTraversal(binding);
        }

        private EfsNativeReturn InvokeEfsForJob(string path, StorageAction action)
        {
            var result = InvokeEfs(path, action);
            nativeCallReturnedForQualification?.Invoke(action, result.Succeeded);
            return result;
        }
    }

    private sealed class EfsTraversal(EfsPathBinding root) : IStorageTraversal
    {
        public IStorageObjectLease Root => root;
        public IReadOnlyList<StorageObjectIdentity> RootAncestors(CancellationToken ct) => root.Ancestors(ct);
        public IEnumerable<IStorageObjectLease> Children(IStorageObjectLease directory, CancellationToken ct)
        {
            foreach (var entry in Entries(directory, ct))
                yield return entry.Object ?? throw new StorageInspectionException(entry.Problem ??
                    Problem(StorageReasonKind.Unknown, "child-open", Windows2Msg.EfsChildNotAdmittedText));
        }
        public IEnumerable<StorageTraversalEntry> Entries(IStorageObjectLease directory, CancellationToken ct)
        {
            if (directory is not EfsPathBinding parent || !parent.BelongsTo(root))
                throw Fault.Attach(new ArgumentException(Windows2Msg.DirectoryDoesNotBelongToThis, nameof(directory)), Windows2Msg.DirectoryDoesNotBelongToThisText);
            return parent.EnumerateChildren(ct);
        }
        public void Dispose() => root.Dispose();
    }

    private sealed partial class EfsPathBinding
    {
        private WindowsStorageDirectoryCursor? _cursor;
        private bool _enumerating;

        internal bool BelongsTo(EfsPathBinding root) => ReferenceEquals(_root, root);

        internal IReadOnlyList<StorageObjectIdentity> Ancestors(CancellationToken ct)
        {
            Check(); ValidateSpelling(ct);
            return _path.Nodes.Take(_path.Nodes.Count - 1).Select(node => node.Facts.Identity).ToArray();
        }

        internal IEnumerable<StorageTraversalEntry> EnumerateChildren(CancellationToken ct)
        {
            if (_consent.Scope != StorageScope.ExistingDescendants)
                throw Refuse("efs-scope", Windows2Msg.ReviewedEfsScopeCoversSelectedItemsText);
            if (_path.Nodes.Count >= 64)
                throw Refuse("depth-limit", Windows2Msg.HeldEfsPathReached64LevelText);
            RequireDirectory(ct);
            EnsureGuards(ct); // Even an already-satisfied directory must guard itself while holding its cursor.
            _cursor ??= new(_path.Leaf.File);
            if (_enumerating) throw Fault.New<InvalidOperationException>(Windows2Msg.ThisHeldEfsDirectoryCursorAlreadyText);
            _enumerating = true;
            try
            {
                while (!_cursor.IsComplete)
                {
                    RequireDirectory(ct);
                    foreach (var entry in _cursor.ReadBatch(ct)) yield return OpenChildEntry(entry, ct);
                }
            }
            finally { _enumerating = false; }
        }

        private void RequireDirectory(CancellationToken ct)
        {
            var observed = Observe(ct);
            if (observed.Ineligible is { } problem) throw new StorageInspectionException(problem);
            if (!observed.IsDirectory) throw Refuse("efs-directory", Windows2Msg.OnlyHeldEfsDirectoryCanEnumerateText);
        }

        private StorageTraversalEntry OpenChildEntry(WindowsStorageDirectoryCursor.Entry entry, CancellationToken ct)
        {
            RequireDirectory(ct);
            string captured = Path + "\\" + entry.Name;
            if (captured.Length > 32767) return new(captured, entry.IsDirectory, null,
                Problem(StorageReasonKind.FileCatBoundary, "path-limit", Windows2Msg.DiscoveredEfsPathExceedsQualifiedLengthText));

            Held? child = null;
            NativePath? borrowed = null;
            try
            {
                child = Open(_path.Leaf.File, entry.Name, directory: false, pin: false, ct);
                var facts = Facts(child.File, _path.Volume.Binding, ct);
                var cursorProblem = CompareCursorEntry(facts, entry);
                borrowed = _path.BorrowAncestorsAndAppend(new(child, facts));
                child = null;
                var binding = new EfsPathBinding(_pin, borrowed, _windows, _consent, _invoke, _recovery, _requireRecovery,
                    _resolveRecovery, this, captured, cursorProblem);
                borrowed = null;
                return new(captured, facts.IsDirectory, binding, null);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                int code = error.HResult & 0xffff;
                var problem = error is StorageInspectionException inspection ? inspection.Problem :
                    Problem(error is UnauthorizedAccessException ? StorageReasonKind.PermissionOrPolicy : code is 2 or 3 ? StorageReasonKind.IdentityChanged : StorageReasonKind.TransientFailure,
                        code is 32 or 33 ? "sharing-violation" : "child-open", Fmt.Sentences(Windows2Msg.EfsChildNotAdmittedText, ErrorText.ForPeople(error)));
                return new(captured, entry.IsDirectory, null, problem) { Retry = token => OpenChildEntry(entry, token) };
            }
            finally { borrowed?.Dispose(); child?.Dispose(); }
        }
    }
}
