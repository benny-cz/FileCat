using System.ComponentModel;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using FileCat.Platform.Windows.Shell;
using Microsoft.Win32.SafeHandles;
using static FileCat.Platform.Windows.Elevation.NtFile;

namespace FileCat.Platform.Windows;

public partial class WindowsFileOperations : IReviewedCopyDestinationProvider
{
    IReviewedCopyDestinationLease IReviewedCopyDestinationProvider.PrepareReviewedCopyDestination(
        DestinationPathReview review, string path, string? expectedParentIdentity,
        Action<SafeFileHandle, string> recordCreation, Action requireRecovery, CancellationToken ct)
        => new ReviewedCopyDestination(path, review, ct, recordCreation, requireRecovery, expectedParentIdentity);

    string IReviewedCopyDestinationProvider.CreateReviewedCopyDirectory(DestinationPathReview review,
        string path, string expectedParentIdentity, Action<string> recordCreation,
        Action requireRecovery, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string full = Path.GetFullPath(path);
        string parentPath = Path.GetDirectoryName(full) ?? throw Fault.New<IOException>(WindowsMsg.CopyFolderHasNoParentText);
        string name = Path.GetFileName(full);
        if (!OperatingSystem.IsWindows() || review.Identity is null ||
            !PathUtil.IsSameOrUnder(parentPath, review.ExistingAncestor) ||
            FileCat.Core.Jobs.SafeNames.Validate(name) is not null)
            throw Fault.New<IOException>(WindowsMsg.CopyFolderOutsideItsReviewedParentText);
        using var anchor = LocalIconFileLease.TryOpenDirectory(review.ExistingAncestor, LeaseLinks.Refuse, removable: true)
            ?? throw Fault.New<IOException>(WindowsMsg.ReviewedCopyParentLinkedCannotHeldText);
        using var parent = LocalIconFileLease.TryOpenDirectory(parentPath, LeaseLinks.Refuse, removable: true)
            ?? throw Fault.New<IOException>(WindowsMsg.CopyFoldersParentLinkedCannotHeldText);
        if (!string.Equals(GetOpenedFileIdentity(anchor.LastHandle), review.Identity, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(GetOpenedFileIdentity(parent.LastHandle), expectedParentIdentity, StringComparison.OrdinalIgnoreCase))
            throw Fault.New<IOException>(WindowsMsg.ReviewedCopyParentChangedBeforeFolderText);
        ct.ThrowIfCancellationRequested();
        int status = NtFile.TryOpen(parent.LastHandle, name, NtFile.ListDirectory | NtFile.ReadAttributes | NtFile.Synchronize,
            NtFile.ShareRead, NtFile.Create, NtFile.DirectoryFile | NtFile.OpenReparsePoint, out var created);
        if (status == NtFile.NameCollision) throw Fault.New<IOException>(WindowsMsg.CopyFolderWithThisNameAppearedText);
        if (status < 0) throw NtFile.Error(status, WindowsMsg.CreateReviewedCopyFolderText);
        try
        {
            using (created)
            {
                string identity = GetOpenedFileIdentity(created) ??
                    throw Fault.New<IOException>(WindowsMsg.WindowsDidNotIdentifyNewCopyText);
                recordCreation(identity); // Durable while the no-delete creation handle still owns this exact folder.
                using var named = NtFile.OpenOrThrow(parent.LastHandle, name,
                    NtFile.ReadAttributes | NtFile.Synchronize, NtFile.ShareAll, NtFile.Open,
                    NtFile.DirectoryFile | NtFile.OpenReparsePoint, WindowsMsg.ReopenReviewedCopyFolderText);
                using var fresh = LocalIconFileLease.TryOpenDirectory(full, LeaseLinks.Refuse, removable: true)
                    ?? throw Fault.New<IOException>(WindowsMsg.CreatedCopyFolderNoLongerNamedText);
                if (!string.Equals(GetOpenedFileIdentity(named), identity, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(GetOpenedFileIdentity(fresh.LastHandle), identity, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(GetOpenedFileIdentity(anchor.LastHandle), review.Identity, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(GetOpenedFileIdentity(parent.LastHandle), expectedParentIdentity, StringComparison.OrdinalIgnoreCase))
                    throw Fault.New<IOException>(WindowsMsg.CreatedCopyFolderChangedBeforeItsText);
                return identity;
            }
        }
        catch { requireRecovery(); throw; }
    }

    /// <summary>
    /// Holds the reviewed destination root and the output's parent while CopyFile2 resolves its pathname. At each
    /// stream start, compare CopyFile2's actual output handle with the child opened below that held parent. Keep the
    /// child's handle through the caller's publication check so its native identity cannot be reused. A creation
    /// callback records the identity durably before CopyFile2 writes the first stream byte. Recovery cleanup is
    /// deliberately separate from this live-job binding.
    /// </summary>
    private sealed class ReviewedCopyDestination : IReviewedCopyDestinationLease
    {
        private readonly LocalIconFileLease _root;
        private readonly LocalIconFileLease _parent;
        private readonly string _parentPath;
        private readonly string _name;
        private readonly string _expectedRoot;
        private readonly string? _expectedParent;
        private readonly string _parentIdentity;
        private readonly Action<SafeFileHandle, string>? _recordCreation;
        private readonly Action? _requireRecovery;
        private SafeFileHandle? _file;
        private string? _identity;
        private bool _confirmed;

        internal ReviewedCopyDestination(string path, DestinationPathReview review, CancellationToken ct,
            Action<SafeFileHandle, string>? recordCreation = null, Action? requireRecovery = null,
            string? expectedParentIdentity = null)
        {
            ct.ThrowIfCancellationRequested();
            string full = Path.GetFullPath(path);
            string parentPath = Path.GetDirectoryName(full) ?? throw Fault.New<IOException>(WindowsMsg.CopyOutputHasNoFolderText);
            if (!OperatingSystem.IsWindows() || !IsReplaceVolume(full) || review.CreatesDirectory ||
                review.Identity is null || !PathUtil.IsSameOrUnder(parentPath, review.Directory))
                throw Fault.New<IOException>(WindowsMsg.CopyOutputOutsideQualifiedReviewedLocalText);
            _name = Path.GetFileName(full);
            if (_name.Length == 0) throw Fault.New<IOException>(WindowsMsg.CopyOutputHasNoFileNameText);
            _parentPath = parentPath;
            _expectedRoot = review.Identity;
            _expectedParent = expectedParentIdentity;
            _recordCreation = recordCreation;
            _requireRecovery = requireRecovery;
            _root = LocalIconFileLease.TryOpenDirectory(review.Directory, LeaseLinks.Refuse, removable: true)
                ?? throw Fault.New<IOException>(WindowsMsg.ReviewedCopyDestinationLinkedCannotHeldText);
            try
            {
                _parent = LocalIconFileLease.TryOpenDirectory(parentPath, LeaseLinks.Refuse, removable: true)
                    ?? throw Fault.New<IOException>(WindowsMsg.CopyOutputFolderLinkedCannotHeldText);
                _parentIdentity = RequireIdentity(_parent.LastHandle);
                VerifyParent();
                ct.ThrowIfCancellationRequested();
            }
            catch
            {
                _parent?.Dispose();
                _root.Dispose();
                throw;
            }
        }

        internal void CheckStream(nint outputHandle)
        {
            using var actual = new SafeFileHandle(outputHandle, ownsHandle: false);
            try
            {
                VerifyParent();
                string identity = RequireIdentity(actual);
                using var named = OpenOrThrow(_parent.LastHandle, _name, ReadAttributes | Synchronize,
                    ShareAll, Open, NonDirectoryFile | OpenReparsePoint, WindowsMsg.OpenReviewedCopyOutputText);
                if (IsLink(named) || !string.Equals(RequireIdentity(named), identity,
                        StringComparison.OrdinalIgnoreCase) ||
                    _identity is not null && !string.Equals(_identity, identity, StringComparison.OrdinalIgnoreCase))
                    throw Fault.New<IOException>(WindowsMsg.CopyFile2OpenedDifferentDestinationFromReviewedText);
                if (_file is null)
                {
                    _file = OpenOrThrow(_parent.LastHandle, _name, ReadAttributes | Synchronize,
                        ShareAll, Open, NonDirectoryFile | OpenReparsePoint, WindowsMsg.HoldReviewedCopyOutputText);
                    if (!string.Equals(RequireIdentity(_file), identity,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        _file.Dispose();
                        _file = null;
                        throw Fault.New<IOException>(WindowsMsg.CopyOutputChangedWhileItsHandleText);
                    }
                    _identity = identity;
                    _recordCreation?.Invoke(_file,
                        unchecked((ulong)GetBasic(_file).CreationTime).ToString("X16"));
                }
            }
            catch (Win32Exception ex) { throw Fault.New<IOException>(WindowsMsg.OpenedCopyOutputCouldNotVerifiedText, ex); }
        }

        public bool Created => _file is not null;
        public string? Identity => _identity;
        public string ParentIdentity => _parentIdentity;
        public long Size => _file is not null && _identity is not null &&
            string.Equals(RequireIdentity(_file), _identity, StringComparison.OrdinalIgnoreCase)
                ? RandomAccess.GetLength(_file) : throw Fault.New<IOException>(WindowsMsg.HeldCopyOutputChangedText);

        public bool IsNamedAt(string path)
        {
            if (_file is null || _identity is null ||
                !PathUtil.SafetyComparer.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), _parentPath)) return false;
            try
            {
                VerifyParent();
                using var named = OpenOrThrow(_parent.LastHandle, Path.GetFileName(path), ReadAttributes | Synchronize,
                    ShareAll, Open, NonDirectoryFile | OpenReparsePoint, WindowsMsg.CheckHeldCopyOutputText);
                return !IsLink(named) && string.Equals(RequireIdentity(named), _identity,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
            { return false; }
        }

        public bool ParentStillNamed()
        {
            try
            {
                VerifyParent();
                using var fresh = LocalIconFileLease.TryOpenDirectory(_parentPath, LeaseLinks.Refuse, removable: true);
                return fresh is not null && string.Equals(RequireIdentity(fresh.LastHandle), _parentIdentity,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
            { return false; }
        }

        public void Confirm() => _confirmed = true;

        internal void VerifyAtEnd()
        {
            try
            {
                VerifyParent();
                if (_file is null || _identity is null || IsLink(_file) ||
                    !string.Equals(RequireIdentity(_file), _identity,
                        StringComparison.OrdinalIgnoreCase))
                    throw Fault.New<IOException>(WindowsMsg.HeldCopyOutputCouldNotConfirmedText);
                using var named = OpenOrThrow(_parent.LastHandle, _name, ReadAttributes | Synchronize,
                    ShareAll, Open, NonDirectoryFile | OpenReparsePoint, WindowsMsg.ReopenReviewedCopyOutputText);
                if (IsLink(named) || !string.Equals(RequireIdentity(named), _identity,
                        StringComparison.OrdinalIgnoreCase))
                    throw Fault.New<IOException>(WindowsMsg.AnotherFileNowHasCopyOutputsText);
            }
            catch (Win32Exception ex) { throw Fault.New<IOException>(WindowsMsg.CopyOutputCouldNotConfirmedText, ex); }
        }

        private void VerifyParent()
        {
            if (IsLink(_root.LastHandle) || IsLink(_parent.LastHandle) ||
                !string.Equals(RequireIdentity(_root.LastHandle), _expectedRoot,
                    StringComparison.OrdinalIgnoreCase) ||
                _expectedParent is not null && !string.Equals(_parentIdentity, _expectedParent,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(RequireIdentity(_parent.LastHandle), _parentIdentity,
                    StringComparison.OrdinalIgnoreCase))
                throw Fault.New<IOException>(WindowsMsg.ReviewedCopyDestinationFolderChangedText);
        }

        private static string RequireIdentity(SafeFileHandle file)
        {
            var identity = ProtectedHexFile.Identity(file);
            if (identity.VolumeSerial == 0 || identity.FileId.All(digit => digit == '0'))
                throw Fault.New<IOException>(WindowsMsg.WindowsDidNotProvideUsableCopyText);
            return identity.ToString();
        }

        public void Dispose()
        {
            try { if (Created && !_confirmed) _requireRecovery?.Invoke(); }
            finally
            {
                try { _file?.Dispose(); }
                finally { try { _parent.Dispose(); } finally { _root.Dispose(); } }
            }
        }
    }
}
