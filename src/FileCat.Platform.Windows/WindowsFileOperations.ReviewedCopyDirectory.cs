using System.ComponentModel;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using FileCat.Platform.Windows.Shell;
using Microsoft.Win32.SafeHandles;
using static FileCat.Platform.Windows.Elevation.NtFile;

namespace FileCat.Platform.Windows;

public partial class WindowsFileOperations
{
    private static string CopyDirectoryIdentity(SafeFileHandle handle)
    {
        var identity = ProtectedHexFile.Identity(handle);
        if (identity.VolumeSerial == 0 || identity.FileId.All(digit => digit == '0'))
            throw Fault.New<IOException>(WindowsMsg.WindowsDidNotProvideUsableCopyFolderText);
        return identity.ToString();
    }

    IDisposable IReviewedCopyDestinationProvider.HoldReviewedCopySourceDirectory(
        string path, SourcePathReview source, CancellationToken ct) => new ReviewedCopySourceDirectory(path, source, ct);

    IReviewedCopyDirectoryLease IReviewedCopyDestinationProvider.HoldReviewedCopyDirectory(
        DestinationPathReview review, string path, string expectedIdentity, string expectedParentIdentity,
        CancellationToken ct) => new ReviewedCopyDirectory(review, path, expectedIdentity, expectedParentIdentity, ct);

    /// <summary>Deny delete sharing on every component while pathname enumeration and CopyFile2 read this tree.</summary>
    private sealed class ReviewedCopySourceDirectory : IDisposable
    {
        private readonly LocalIconFileLease _parent;
        private readonly LocalIconFileLease _directory;
        private readonly SourcePathReview _source;

        internal ReviewedCopySourceDirectory(string path, SourcePathReview source, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string full = Path.GetFullPath(path);
            if (!OperatingSystem.IsWindows() || !IsReplaceVolume(full) || source.Identity is null ||
                source.ParentIdentity is null || !source.Info.IsDirectory || source.Info.IsLink)
                throw Fault.New<IOException>(WindowsMsg.ReviewedSourceFolderHasNoQualifiedText);
            _parent = LocalIconFileLease.TryOpenDirectory(Path.GetDirectoryName(full)!, LeaseLinks.Refuse, removable: true)
                ?? throw Fault.New<IOException>(WindowsMsg.ReviewedSourceParentLinkedCannotHeldText);
            try
            {
                _directory = LocalIconFileLease.TryOpenDirectory(full, LeaseLinks.Refuse, removable: true)
                    ?? throw Fault.New<IOException>(WindowsMsg.ReviewedSourceFolderLinkedCannotHeldText);
                _source = source;
                Verify();
                ct.ThrowIfCancellationRequested();
            }
            catch
            {
                _directory?.Dispose();
                _parent.Dispose();
                throw;
            }
        }

        private void Verify()
        {
            try
            {
                if (IsLink(_parent.LastHandle) || IsLink(_directory.LastHandle) ||
                    !string.Equals(CopyDirectoryIdentity(_parent.LastHandle), _source.ParentIdentity,
                        StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(CopyDirectoryIdentity(_directory.LastHandle), _source.Identity,
                        StringComparison.OrdinalIgnoreCase) ||
                    DateTime.FromFileTimeUtc(GetBasic(_directory.LastHandle).LastWriteTime) !=
                        _source.Info.ModifiedUtc.ToUniversalTime())
                    throw Fault.New<IOException>(WindowsMsg.ReviewedSourceFolderChangedBeforeItsText);
            }
            catch (Win32Exception ex) { throw Fault.New<IOException>(WindowsMsg.ReviewedSourceFolderCouldNotVerifiedText, ex); }
        }

        public void Dispose()
        {
            try { _directory.Dispose(); }
            finally { _parent.Dispose(); }
        }
    }

    /// <summary>Retain the actual new folder and its reviewed ancestor while child copies and metadata writes finish.</summary>
    private sealed class ReviewedCopyDirectory : IReviewedCopyDirectoryLease
    {
        private readonly LocalIconFileLease _root;
        private readonly LocalIconFileLease _parent;
        private readonly LocalIconFileLease _leaf;
        private readonly SafeFileHandle _directory;
        private readonly string _path;
        private readonly string _name;
        private readonly string _rootIdentity;
        private readonly string _parentIdentity;
        private readonly string _identity;

        internal ReviewedCopyDirectory(DestinationPathReview review, string path, string expectedIdentity,
            string expectedParentIdentity, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            _path = Path.GetFullPath(path);
            string parentPath = Path.GetDirectoryName(_path) ?? throw Fault.New<IOException>(WindowsMsg.ReviewedCopyFolderHasNoParentText);
            _name = Path.GetFileName(_path);
            if (!OperatingSystem.IsWindows() || !IsReplaceVolume(_path) || review.CreatesDirectory ||
                review.Identity is null || !PathUtil.IsSameOrUnder(parentPath, review.Directory) ||
                string.IsNullOrEmpty(expectedIdentity) || string.IsNullOrEmpty(expectedParentIdentity))
                throw Fault.New<IOException>(WindowsMsg.CopyFolderOutsideItsReviewedNativeText);
            _rootIdentity = review.Identity;
            _parentIdentity = expectedParentIdentity;
            _identity = expectedIdentity;
            _root = LocalIconFileLease.TryOpenDirectory(review.Directory, LeaseLinks.Refuse, removable: true)
                ?? throw Fault.New<IOException>(WindowsMsg.ReviewedCopyDestinationLinkedCannotHeldText);
            try
            {
                _parent = LocalIconFileLease.TryOpenDirectory(parentPath, LeaseLinks.Refuse, removable: true)
                    ?? throw Fault.New<IOException>(WindowsMsg.CopyFolderParentLinkedCannotHeldText);
                _directory = OpenOrThrow(_parent.LastHandle, _name,
                    ReadAttributes | WriteAttributes | Synchronize, ShareRead | ShareWrite, Open,
                    DirectoryFile | OpenReparsePoint, WindowsMsg.HoldReviewedCopyFolderText);
                _leaf = LocalIconFileLease.TryOpenDirectory(_path, LeaseLinks.Refuse, removable: true)
                    ?? throw Fault.New<IOException>(WindowsMsg.CopyFolderLinkedCannotPinnedTraversalText);
                Verify();
                ct.ThrowIfCancellationRequested();
            }
            catch
            {
                _leaf?.Dispose();
                _directory?.Dispose();
                _parent?.Dispose();
                _root.Dispose();
                throw;
            }
        }

        private void Verify()
        {
            try
            {
                if (IsLink(_root.LastHandle) || IsLink(_parent.LastHandle) || IsLink(_directory) || IsLink(_leaf.LastHandle) ||
                    !string.Equals(CopyDirectoryIdentity(_root.LastHandle), _rootIdentity,
                        StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(CopyDirectoryIdentity(_parent.LastHandle), _parentIdentity,
                        StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(CopyDirectoryIdentity(_directory), _identity,
                        StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(CopyDirectoryIdentity(_leaf.LastHandle), _identity,
                        StringComparison.OrdinalIgnoreCase))
                    throw Fault.New<IOException>(WindowsMsg.ReviewedCopyFolderChangedWhileItText);
                using var named = OpenOrThrow(_parent.LastHandle, _name, ReadAttributes | Synchronize,
                    ShareAll, Open, DirectoryFile | OpenReparsePoint, WindowsMsg.ReopenReviewedCopyFolderText);
                if (IsLink(named) || !string.Equals(CopyDirectoryIdentity(named), _identity,
                        StringComparison.OrdinalIgnoreCase))
                    throw Fault.New<IOException>(WindowsMsg.AnotherFolderNowHasReviewedCopyText);
            }
            catch (Win32Exception ex) { throw Fault.New<IOException>(WindowsMsg.ReviewedCopyFolderCouldNotVerifiedText, ex); }
        }

        public bool IsNamedAt(string path)
        {
            if (!PathUtil.SafetyComparer.Equals(_path, Path.GetFullPath(path))) return false;
            try { Verify(); return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { return false; }
        }

        public void ApplyMetadata(DateTime? createdUtc, DateTime? modifiedUtc, FileAttributes? attributes)
        {
            Verify();
            if (createdUtc is null && modifiedUtc is null && attributes is null) return;
            try
            {
                var basic = GetBasic(_directory);
                if (createdUtc is { } created) basic.CreationTime = created.ToFileTimeUtc();
                if (modifiedUtc is { } modified) basic.LastWriteTime = modified.ToFileTimeUtc();
                if (attributes is { } requested) basic.FileAttributes = (uint)requested;
                SetBasic(_directory, basic);
                Verify();
            }
            catch (Win32Exception ex) { throw Fault.New<IOException>(WindowsMsg.ReviewedCopyFolderMetadataCouldNotText, ex); }
        }

        public void Dispose()
        {
            try { _leaf.Dispose(); }
            finally { try { _directory.Dispose(); } finally { try { _parent.Dispose(); } finally { _root.Dispose(); } } }
        }
    }
}
