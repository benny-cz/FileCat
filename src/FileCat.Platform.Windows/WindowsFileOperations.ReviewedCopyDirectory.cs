using System.ComponentModel;
using FileCat.Core.FileSystem;
using FileCat.Platform.Windows.Elevation;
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
            throw new IOException("Windows did not provide a usable copy folder identity.");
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
                throw new IOException("The reviewed source folder has no qualified native identity.");
            _parent = LocalIconFileLease.TryOpenDirectory(Path.GetDirectoryName(full)!, LeaseLinks.Refuse, removable: true)
                ?? throw new IOException("The reviewed source parent is linked or cannot be held.");
            try
            {
                _directory = LocalIconFileLease.TryOpenDirectory(full, LeaseLinks.Refuse, removable: true)
                    ?? throw new IOException("The reviewed source folder is linked or cannot be held.");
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
                    throw new IOException("The reviewed source folder changed before its contents were copied.");
            }
            catch (Win32Exception ex) { throw new IOException("The reviewed source folder could not be verified.", ex); }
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
            string parentPath = Path.GetDirectoryName(_path) ?? throw new IOException("The reviewed copy folder has no parent.");
            _name = Path.GetFileName(_path);
            if (!OperatingSystem.IsWindows() || !IsReplaceVolume(_path) || review.CreatesDirectory ||
                review.Identity is null || !PathUtil.IsSameOrUnder(parentPath, review.Directory) ||
                string.IsNullOrEmpty(expectedIdentity) || string.IsNullOrEmpty(expectedParentIdentity))
                throw new IOException("The copy folder is outside its reviewed native destination.");
            _rootIdentity = review.Identity;
            _parentIdentity = expectedParentIdentity;
            _identity = expectedIdentity;
            _root = LocalIconFileLease.TryOpenDirectory(review.Directory, LeaseLinks.Refuse, removable: true)
                ?? throw new IOException("The reviewed copy destination is linked or cannot be held.");
            try
            {
                _parent = LocalIconFileLease.TryOpenDirectory(parentPath, LeaseLinks.Refuse, removable: true)
                    ?? throw new IOException("The copy folder parent is linked or cannot be held.");
                _directory = OpenOrThrow(_parent.LastHandle, _name,
                    ReadAttributes | WriteAttributes | Synchronize, ShareRead | ShareWrite, Open,
                    DirectoryFile | OpenReparsePoint, "Hold reviewed copy folder");
                _leaf = LocalIconFileLease.TryOpenDirectory(_path, LeaseLinks.Refuse, removable: true)
                    ?? throw new IOException("The copy folder is linked or cannot be pinned for traversal.");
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
                    throw new IOException("The reviewed copy folder changed while it was held.");
                using var named = OpenOrThrow(_parent.LastHandle, _name, ReadAttributes | Synchronize,
                    ShareAll, Open, DirectoryFile | OpenReparsePoint, "Reopen reviewed copy folder");
                if (IsLink(named) || !string.Equals(CopyDirectoryIdentity(named), _identity,
                        StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Another folder now has the reviewed copy name.");
            }
            catch (Win32Exception ex) { throw new IOException("The reviewed copy folder could not be verified.", ex); }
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
            catch (Win32Exception ex) { throw new IOException("The reviewed copy folder metadata could not be applied.", ex); }
        }

        public void Dispose()
        {
            try { _leaf.Dispose(); }
            finally { try { _directory.Dispose(); } finally { try { _parent.Dispose(); } finally { _root.Dispose(); } } }
        }
    }
}
