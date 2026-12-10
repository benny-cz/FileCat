using System.ComponentModel;
using FileCat.Core.FileSystem;
using FileCat.Platform.Windows.Elevation;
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
        string parentPath = Path.GetDirectoryName(full) ?? throw new IOException("The copy folder has no parent.");
        string name = Path.GetFileName(full);
        if (!OperatingSystem.IsWindows() || review.Identity is null ||
            !PathUtil.IsSameOrUnder(parentPath, review.ExistingAncestor) ||
            FileCat.Core.Jobs.SafeNames.Validate(name) is not null)
            throw new IOException("The copy folder is outside its reviewed parent or has an invalid name.");
        using var anchor = LocalIconFileLease.TryOpenDirectory(review.ExistingAncestor, LeaseLinks.Refuse, removable: true)
            ?? throw new IOException("The reviewed copy parent is linked or cannot be held.");
        using var parent = LocalIconFileLease.TryOpenDirectory(parentPath, LeaseLinks.Refuse, removable: true)
            ?? throw new IOException("The copy folder's parent is linked or cannot be held.");
        if (!string.Equals(GetOpenedFileIdentity(anchor.LastHandle), review.Identity, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(GetOpenedFileIdentity(parent.LastHandle), expectedParentIdentity, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The reviewed copy parent changed before folder creation.");
        ct.ThrowIfCancellationRequested();
        int status = NtFile.TryOpen(parent.LastHandle, name, NtFile.ListDirectory | NtFile.ReadAttributes | NtFile.Synchronize,
            NtFile.ShareRead, NtFile.Create, NtFile.DirectoryFile | NtFile.OpenReparsePoint, out var created);
        if (status == NtFile.NameCollision) throw new IOException("A copy folder with this name appeared; review the destination again.");
        if (status < 0) throw NtFile.Error(status, "Create reviewed copy folder");
        try
        {
            using (created)
            {
                string identity = GetOpenedFileIdentity(created) ??
                    throw new IOException("Windows did not identify the new copy folder.");
                recordCreation(identity); // Durable while the no-delete creation handle still owns this exact folder.
                using var named = NtFile.OpenOrThrow(parent.LastHandle, name,
                    NtFile.ReadAttributes | NtFile.Synchronize, NtFile.ShareAll, NtFile.Open,
                    NtFile.DirectoryFile | NtFile.OpenReparsePoint, "Reopen reviewed copy folder");
                using var fresh = LocalIconFileLease.TryOpenDirectory(full, LeaseLinks.Refuse, removable: true)
                    ?? throw new IOException("The created copy folder is no longer named under its reviewed parent.");
                if (!string.Equals(GetOpenedFileIdentity(named), identity, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(GetOpenedFileIdentity(fresh.LastHandle), identity, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(GetOpenedFileIdentity(anchor.LastHandle), review.Identity, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(GetOpenedFileIdentity(parent.LastHandle), expectedParentIdentity, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The created copy folder changed before its contents were copied.");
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
            string parentPath = Path.GetDirectoryName(full) ?? throw new IOException("The copy output has no folder.");
            if (!OperatingSystem.IsWindows() || !IsReplaceVolume(full) || review.CreatesDirectory ||
                review.Identity is null || !PathUtil.IsSameOrUnder(parentPath, review.Directory))
                throw new IOException("The copy output is outside a qualified reviewed local folder.");
            _name = Path.GetFileName(full);
            if (_name.Length == 0) throw new IOException("The copy output has no file name.");
            _parentPath = parentPath;
            _expectedRoot = review.Identity;
            _expectedParent = expectedParentIdentity;
            _recordCreation = recordCreation;
            _requireRecovery = requireRecovery;
            _root = LocalIconFileLease.TryOpenDirectory(review.Directory, LeaseLinks.Refuse, removable: true)
                ?? throw new IOException("The reviewed copy destination is linked or cannot be held.");
            try
            {
                _parent = LocalIconFileLease.TryOpenDirectory(parentPath, LeaseLinks.Refuse, removable: true)
                    ?? throw new IOException("The copy output folder is linked or cannot be held.");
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
                    ShareAll, Open, NonDirectoryFile | OpenReparsePoint, "Open reviewed copy output");
                if (IsLink(named) || !string.Equals(RequireIdentity(named), identity,
                        StringComparison.OrdinalIgnoreCase) ||
                    _identity is not null && !string.Equals(_identity, identity, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("CopyFile2 opened a different destination from the reviewed output.");
                if (_file is null)
                {
                    _file = OpenOrThrow(_parent.LastHandle, _name, ReadAttributes | Synchronize,
                        ShareAll, Open, NonDirectoryFile | OpenReparsePoint, "Hold reviewed copy output");
                    if (!string.Equals(RequireIdentity(_file), identity,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        _file.Dispose();
                        _file = null;
                        throw new IOException("The copy output changed while its handle was being held.");
                    }
                    _identity = identity;
                    _recordCreation?.Invoke(_file,
                        unchecked((ulong)GetBasic(_file).CreationTime).ToString("X16"));
                }
            }
            catch (Win32Exception ex) { throw new IOException("The opened copy output could not be verified.", ex); }
        }

        public bool Created => _file is not null;
        public string? Identity => _identity;
        public string ParentIdentity => _parentIdentity;
        public long Size => _file is not null && _identity is not null &&
            string.Equals(RequireIdentity(_file), _identity, StringComparison.OrdinalIgnoreCase)
                ? RandomAccess.GetLength(_file) : throw new IOException("The held copy output changed.");

        public bool IsNamedAt(string path)
        {
            if (_file is null || _identity is null ||
                !PathUtil.SafetyComparer.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), _parentPath)) return false;
            try
            {
                VerifyParent();
                using var named = OpenOrThrow(_parent.LastHandle, Path.GetFileName(path), ReadAttributes | Synchronize,
                    ShareAll, Open, NonDirectoryFile | OpenReparsePoint, "Check held copy output");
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
                    throw new IOException("The held copy output could not be confirmed.");
                using var named = OpenOrThrow(_parent.LastHandle, _name, ReadAttributes | Synchronize,
                    ShareAll, Open, NonDirectoryFile | OpenReparsePoint, "Reopen reviewed copy output");
                if (IsLink(named) || !string.Equals(RequireIdentity(named), _identity,
                        StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Another file now has the copy output's name.");
            }
            catch (Win32Exception ex) { throw new IOException("The copy output could not be confirmed.", ex); }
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
                throw new IOException("The reviewed copy destination folder changed.");
        }

        private static string RequireIdentity(SafeFileHandle file)
        {
            var identity = ProtectedHexFile.Identity(file);
            if (identity.VolumeSerial == 0 || identity.FileId.All(digit => digit == '0'))
                throw new IOException("Windows did not provide a usable copy output identity.");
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
