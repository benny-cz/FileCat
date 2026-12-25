using System.ComponentModel;
using System.Security.AccessControl;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Archives;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

internal sealed unsafe partial class WindowsStorageTransforms
{
    [Technical]
    private const string EfsSetupDirectory = "FileCat.EfsSetup";
    private const uint ReadControl = 0x20000;

    StorageEfsSetupResult IStorageEfsSetup.InspectSetup(string invokerSid, StorageEfsConsent scopeConsent, bool explicitSetupAccepted, CancellationToken ct) =>
        InspectEfsSetup(invokerSid, scopeConsent, explicitSetupAccepted, ct);

    internal StorageEfsSetupResult InspectEfsSetup(string invokerSid, StorageEfsConsent scopeConsent, bool explicitSetupAccepted,
        CancellationToken ct, Action<string>? createdForQualification = null, bool allowProviderInteraction = false)
    {
        ArgumentNullException.ThrowIfNull(scopeConsent);
        if (!explicitSetupAccepted) throw Refuse("efs-setup-consent", Windows2Msg.EfsSetupMayCreateEnrollKeyText);
        RequireEfsHost(scopeConsent.Action);
        if (scopeConsent.Action != StorageAction.EncryptEfs) throw Refuse("efs-setup-action", Windows2Msg.DecryptionAlreadySatisfiedWorkDoNotText);
        StorageEfsConsent.Require(scopeConsent, scopeConsent.ReviewRevision, scopeConsent.Action, scopeConsent.Scope, scopeConsent.RootIdentities);
        ct.ThrowIfCancellationRequested();
        if (EfsInvoker() != invokerSid) throw Changed("efs-invoker", Windows2Msg.InvokingEfsIdentityChangedBeforeSetupText);
        var allowance = StorageNativeAllowance.RequireCurrent();
        NativePath? path = null, windows = null; Held? directory = null, canary = null;
        NodeFacts? directoryFacts = null;
        StorageObjectIdentity? canaryIdentity = null;
        StorageEfsAssociationSnapshot? association = null;
        StorageProblem? problem = null, cleanup = null;
        string? capturedFile = null, apiFile = null, applicationBase = null, leaf = null;
        bool attempted = false, canceled = false, deleted = false;
        try
        {
            applicationBase = _efsSetupBaseDirectory();
            path = Walk(applicationBase, reviewLeaf: false, ct);
            if (!path.LeafFacts.IsDirectory || path.Nodes.Count is < 2 or > 62) throw Refuse("efs-setup-directory", Windows2Msg.SetupRequiresBoundedOrdinaryApplicationDirectoryText);
            windows = ProtectedWindowsPath(ct);
            var eligibility = Inspect(path, windows.LeafFacts.Identity, ct, compressionPolicy: false).For(StorageAction.EncryptEfs);
            if (eligibility.Ineligible is { } excluded) throw new StorageInspectionException(excluded);
            PromoteEfsGuards(path, applicationBase, ct);
            // l10n: technical (the name of a temporary file)
            leaf = "setup-" + Guid.NewGuid().ToString("N") + ".tmp";
            capturedFile = applicationBase.TrimEnd('\\') + "\\" + EfsSetupDirectory + "\\" + leaf;
            apiFile = EfsApiPath(path, applicationBase) + "\\" + EfsSetupDirectory + "\\" + leaf;
            if (capturedFile.Length > 32767 || apiFile.Length > 32767) throw Refuse("efs-setup-path-limit", Windows2Msg.CompleteSetupPathnameExceedsBoundedNativeText);
            using (var parent = OpenSetupParent(path, applicationBase, ct))
            {
                RequireSetupNamespace(parent.File, path.Volume.Binding, invokerSid, strict: false, ct);
                directory = OpenSetupDirectory(parent.File, path.Volume.Binding, invokerSid, ct);
            }
            directoryFacts = Facts(directory.File, path.Volume.Binding, ct);
            ValidateSetupPath(path, applicationBase, directory, directoryFacts, invokerSid, ct);
            IDisposable? charge = allowance.ClaimScratch(); SafeFileHandle? file = null;
            try
            {
                ct.ThrowIfCancellationRequested(); attempted = true;
                int status = NtFile.TryOpen(directory.File, leaf, NtFile.ReadData | NtFile.WriteData | NtFile.ReadAttributes | ReadControl | NtFile.Delete | NtFile.Synchronize,
                    NtFile.ShareRead, NtFile.Create, NtFile.NonDirectoryFile | NtFile.OpenReparsePoint | 0x400000 /* NO_RECALL */, out file,
                    (uint)FileAttributes.Encrypted, SetupSecurity(invokerSid, false), caseSensitive: true);
                if (status < 0) throw NtFile.Error(status, Windows2Msg.CreateExplicitZeroByteEncryptedSetupText);
                canary = new Held(file, charge); file = null; charge = null;
            }
            finally { file?.Dispose(); charge?.Dispose(); }
            canaryIdentity = Facts(canary.File, path.Volume.Binding, CancellationToken.None).Identity;
            ValidateCanary(ct);
            createdForQualification?.Invoke(capturedFile);
            ValidateCanary(ct);
            association = WindowsEfsAssociations.Read(apiFile, canaryIdentity, invokerSid, _efsKeys, ValidateCanary, ct);
            if (!association.HasMatchedCurrentUserKey && !(allowProviderInteraction &&
                association.CurrentUserKeys.Any(WindowsEfsKeys.CanRequestKeyAccess)))
                problem = Problem(StorageReasonKind.PermissionOrPolicy, "efs-setup-key-unavailable", Windows2Msg.ActualSetupFileHasNoFreshlyText);
        }
        catch (OperationCanceledException)
        { canceled = true; problem = Problem(StorageReasonKind.TransientFailure, "efs-setup-canceled", Windows2Msg.SetupStoppedWindowsCreatedKeysRetainedText); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or Win32Exception)
        { problem = error is StorageInspectionException inspection ? inspection.Problem : Problem(StorageReasonKind.Unknown, "efs-setup-failed", ErrorText.ForPeople(error)); }
        finally
        {
            if (canary is not null)
            {
                try
                {
                    // Cleanup uses the exact created object, never a pathname reopen or recursive delete.
                    var facts = Facts(canary.File, path!.Volume.Binding, CancellationToken.None);
                    if (canaryIdentity is null || facts.Identity != canaryIdentity || facts.IsDirectory || facts.Size != 0 || facts.Links != 1)
                        throw Fault.New<IOException>(Windows2Msg.CreatedSetupObjectNoLongerVerifiedText);
                    var streams = WindowsEfsStreams.Read(canary.File, canaryIdentity, false, CancellationToken.None);
                    if (streams.Length != 1 || streams[0].NativeName != "::$DATA" || streams[0].Length != 0)
                        throw Fault.New<IOException>(Windows2Msg.CreatedSetupFileGainedAnotherStreamText);
                    NtFile.DeleteOpen(canary.File); deleted = true;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
                { cleanup = Problem(StorageReasonKind.Unknown, "efs-setup-cleanup", Windows2Msg.OwnedSetupArtifactRetainedItsLastText(ErrorText.ForPeople(error))); }
            }
            try { canary?.Dispose(); }
            finally { try { directory?.Dispose(); } finally { try { windows?.Dispose(); } finally { path?.Dispose(); } } }
        }
        return new(association, attempted, canceled, problem, cleanup, canary is not null && !deleted ? capturedFile : null,
            canary is not null && !deleted ? canaryIdentity : null) { AttemptedSetupPath = attempted ? capturedFile : null };

        void ValidateCanary(CancellationToken token)
        {
            if (EfsInvoker() != invokerSid) throw Changed("efs-invoker", Windows2Msg.InvokingIdentityChangedDuringSetupText);
            ValidateSetupPath(path!, applicationBase!, directory!, directoryFacts!, invokerSid, token);
            var facts = Facts(canary!.File, path!.Volume.Binding, token);
            if (facts.Identity != canaryIdentity || facts.IsDirectory || facts.DeletePending || facts.Size != 0 || facts.Links != 1 ||
                (facts.Attributes & (uint)FileAttributes.Encrypted) == 0 || (facts.Attributes & (uint)FileAttributes.ReparsePoint) != 0 || ManagedAttributes(facts.Attributes))
                throw Changed("efs-setup-changed", Windows2Msg.SetupFileNoLongerOrdinaryEncryptedText);
            WindowsArchiveNative.RequirePrivateSecurity(canary.File, invokerSid);
            using (StorageNativeAllowance.RequireCurrent().ClaimScratch())
            {
                int status = NtFile.TryOpen(directory!.File, leaf!, NtFile.ReadAttributes | NtFile.Synchronize, NtFile.ShareAll, NtFile.Open,
                    NtFile.NonDirectoryFile | NtFile.OpenReparsePoint, out var current, caseSensitive: true);
                using (current)
                    if (status < 0 || Facts(current, path.Volume.Binding, token).Identity != canaryIdentity)
                        throw Changed("efs-setup-spelling", Windows2Msg.CapturedSetupSpellingNoLongerNamesText);
            }
            var streams = WindowsEfsStreams.Read(canary.File, canaryIdentity!, false, token);
            if (streams.Length != 1 || streams[0].NativeName != "::$DATA" || streams[0].Length != 0)
                throw Changed("efs-setup-streams", Windows2Msg.SetupFileGainedAnotherStreamDataText);
        }
    }

    private static Held OpenSetupParent(NativePath path, string captured, CancellationToken ct)
    {
        var charge = StorageNativeAllowance.RequireCurrent().ClaimScratch(); SafeFileHandle? file = null;
        try
        {
            var parent = path.Nodes[^2];
            string name = captured.TrimEnd('\\'); string opened = name[(name.LastIndexOf('\\') + 1)..];
            int status = NtFile.TryOpen(parent.Handle.File, opened, NtFile.ListDirectory | NtFile.AddSubdirectory | NtFile.ReadAttributes | ReadControl | NtFile.Synchronize,
                NtFile.ShareRead | NtFile.ShareWrite, NtFile.Open, NtFile.DirectoryFile | NtFile.OpenReparsePoint, out file, caseSensitive: true);
            if (status < 0) throw NtFile.Error(status, Windows2Msg.OpenVerifiedSetupApplicationNamespaceText);
            if (Facts(file, path.Volume.Binding, ct).Identity != path.LeafFacts.Identity) throw Changed("efs-setup-parent", Windows2Msg.SetupApplicationDirectoryChangedText);
            var held = new Held(file, charge); file = null; return held;
        }
        catch { charge.Dispose(); throw; }
        finally { file?.Dispose(); }
    }
    private static Held OpenSetupDirectory(SafeFileHandle parent, string volumeBinding, string owner, CancellationToken ct)
    {
        IDisposable? charge = StorageNativeAllowance.RequireCurrent().ClaimScratch(); SafeFileHandle? file = null;
        try
        {
            uint access = NtFile.ListDirectory | NtFile.WriteData | NtFile.ReadAttributes | ReadControl | NtFile.Synchronize;
            ct.ThrowIfCancellationRequested();
            int status = NtFile.TryOpen(parent, EfsSetupDirectory, access, NtFile.ShareRead | NtFile.ShareWrite, NtFile.Open,
                NtFile.DirectoryFile | NtFile.OpenReparsePoint, out file, caseSensitive: true);
            if (status == NtFile.NameNotFound)
            {
                file.Dispose(); file = null; ct.ThrowIfCancellationRequested();
                status = NtFile.TryOpen(parent, EfsSetupDirectory, access, NtFile.ShareRead | NtFile.ShareWrite, NtFile.Create,
                    NtFile.DirectoryFile | NtFile.OpenReparsePoint, out file, (uint)FileAttributes.Directory, SetupSecurity(owner, true), caseSensitive: true);
            }
            if (status < 0) throw NtFile.Error(status, Windows2Msg.OpenPrivateEfsSetupDirectoryText);
            RequireSetupNamespace(file, volumeBinding, owner, strict: true, ct);
            var held = new Held(file, charge); file = null; charge = null; return held;
        }
        finally { file?.Dispose(); charge?.Dispose(); }
    }
    private static void ValidateSetupPath(NativePath path, string captured, Held directory, NodeFacts originalDirectory, string owner, CancellationToken ct)
    {
        ValidateCapturedEfsPath(path, captured, ct);
        var facts = Facts(directory.File, path.Volume.Binding, ct);
        EfsPathBinding.ValidateNode(facts, originalDirectory);
        if (!facts.IsDirectory) throw Changed("efs-setup-namespace", Windows2Msg.PrivateSetupNamespaceNotDirectoryText);
        using (StorageNativeAllowance.RequireCurrent().ClaimScratch())
        {
            int status = NtFile.TryOpen(path.Leaf.File, EfsSetupDirectory, NtFile.ReadAttributes | NtFile.Synchronize, NtFile.ShareAll, NtFile.Open,
                NtFile.DirectoryFile | NtFile.OpenReparsePoint, out var current, caseSensitive: true);
            using (current)
            {
                if (status < 0) throw Changed("efs-setup-namespace", Windows2Msg.SetupDirectorySpellingCouldNotReopenedText);
                EfsPathBinding.ValidateNode(Facts(current, path.Volume.Binding, ct), originalDirectory);
            }
        }
        RequireSetupNamespace(directory.File, path.Volume.Binding, owner, strict: true, ct);
    }
    /// <summary>
    /// The application directory is the leaf of the held no-follow walk, and the setup directory is opened from it without
    /// following reparse points, so membership uses the held-walk rule: a drive where no Cloud Files filter answers is
    /// admitted only when no sync root of any account is registered on it. Neither directory may be reparse-backed.
    /// </summary>
    private static void RequireSetupNamespace(SafeFileHandle file, string volumeBinding, string owner, bool strict, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); WindowsArchiveNative.SourceDirectory(file);
        uint attributes = NtFile.GetBasic(file).FileAttributes;
        if ((attributes & (uint)FileAttributes.ReparsePoint) != 0 || ManagedAttributes(attributes) ||
            SyncRootProblemAfterHeldWalk(file, volumeBinding, ct) is not null)
            throw Refuse("efs-setup-managed", Windows2Msg.SetupNamespaceCloudManagedUnavailableText);
        if (strict) { WindowsArchiveNative.RequirePrivateEditSecurity(file, owner, directory: true); return; }
        // The application folder is FileCat's ordinary state folder: an administrator FileCat that made it left
        // Administrators as its owner, which the shared namespace rule accepts.
        switch (WindowsUserNamespace.Check(new RawSecurityDescriptor(WindowsArchiveNative.ReadOwnerDaclSecurity(file), 0), owner))
        {
            case WindowsUserNamespace.Problem.NotUserNamespace:
                throw Fault.New<UnauthorizedAccessException>(Windows2Msg.SetupApplicationNamespaceNotOwnedByText);
            case WindowsUserNamespace.Problem.UnqualifiedEntry:
                throw Fault.New<UnauthorizedAccessException>(Windows2Msg.SetupNamespacePermissionsUnqualifiedText);
            case WindowsUserNamespace.Problem.ForeignWriter:
                throw Fault.New<UnauthorizedAccessException>(Windows2Msg.AnotherIdentityCanChangeSetupApplicationText);
        }
    }
    private static byte[] SetupSecurity(string owner, bool directory)
    {
        // l10n: technical (flags of a security descriptor)
        string inheritance = directory ? "OICI" : "";
        // l10n: technical (a security descriptor in its text form)
        var descriptor = new RawSecurityDescriptor($"O:{owner}D:P(A;{inheritance};FA;;;{owner})(A;{inheritance};FA;;;SY)");
        byte[] bytes = new byte[descriptor.BinaryLength]; descriptor.GetBinaryForm(bytes, 0); return bytes;
    }
}
