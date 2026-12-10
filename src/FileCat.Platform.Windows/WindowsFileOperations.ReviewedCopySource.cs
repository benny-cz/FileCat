using System.ComponentModel;
using FileCat.Core.FileSystem;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Shell;
using Microsoft.Win32.SafeHandles;
using static FileCat.Platform.Windows.Elevation.NtFile;

namespace FileCat.Platform.Windows;

public partial class WindowsFileOperations
{
    /// <summary>
    /// Pins the reviewed source name and its parent while CopyFile2 uses a pathname. Each stream-start callback then
    /// compares CopyFile2's actual source handle with the held object before the first byte of that stream is copied.
    /// This is only the input half of a reviewed copy; output ownership and publication need their own binding.
    /// </summary>
    private sealed class ReviewedCopySource : IDisposable
    {
        private readonly LocalIconFileLease _parent;
        private readonly SafeFileHandle _file;
        private readonly SourcePathReview _review;

        internal ReviewedCopySource(string path, SourcePathReview review, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!OperatingSystem.IsWindows() || !IsReplaceVolume(path) || review.Identity is null ||
                review.ParentIdentity is null || review.Info.IsDirectory || review.Info.IsLink)
                throw new IOException("The reviewed copy source has no qualified local file and parent identities.");
            string full = Path.GetFullPath(path);
            _parent = LocalIconFileLease.TryOpenDirectory(Path.GetDirectoryName(full)!, LeaseLinks.Refuse, removable: true)
                ?? throw new IOException("The reviewed copy source folder is linked or cannot be held.");
            try
            {
                _file = OpenOrThrow(_parent.LastHandle, Path.GetFileName(full),
                    ReadData | ReadAttributes | Synchronize, ShareRead, Open, NonDirectoryFile | OpenReparsePoint,
                    "Open reviewed copy source");
                _review = review;
                Verify();
                ct.ThrowIfCancellationRequested();
            }
            catch
            {
                _file?.Dispose();
                _parent.Dispose();
                throw;
            }
        }

        internal void CheckStream(nint sourceHandle)
        {
            using var actual = new SafeFileHandle(sourceHandle, ownsHandle: false);
            try
            {
                Verify();
                if (IsLink(actual) ||
                    !string.Equals(RequireIdentity(actual), _review.Identity,
                        StringComparison.OrdinalIgnoreCase))
                    throw new IOException("CopyFile2 opened a different source from the reviewed file.");
            }
            catch (Win32Exception ex) { throw new IOException("The opened copy source could not be verified.", ex); }
        }

        internal void Verify()
        {
            try
            {
                if (!string.Equals(RequireIdentity(_parent.LastHandle),
                        _review.ParentIdentity, StringComparison.OrdinalIgnoreCase) ||
                    IsLink(_file) ||
                    !string.Equals(RequireIdentity(_file), _review.Identity,
                        StringComparison.OrdinalIgnoreCase) ||
                    RandomAccess.GetLength(_file) != _review.Info.Size ||
                    DateTime.FromFileTimeUtc(GetBasic(_file).LastWriteTime) != _review.Info.ModifiedUtc.ToUniversalTime())
                    throw new IOException("The reviewed copy source or its folder changed before or during copying.");
            }
            catch (Win32Exception ex) { throw new IOException("The held copy source could not be verified.", ex); }
        }

        private static string RequireIdentity(SafeFileHandle file)
        {
            var identity = ProtectedHexFile.Identity(file);
            if (identity.VolumeSerial == 0 || identity.FileId.All(digit => digit == '0'))
                throw new IOException("Windows did not provide a usable copy source identity.");
            return identity.ToString();
        }

        public void Dispose()
        {
            try { _file.Dispose(); } finally { _parent.Dispose(); }
        }
    }
}
