using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using Microsoft.Win32.SafeHandles;
using static FileCat.Platform.Windows.Native.NativeMethods;

namespace FileCat.Platform.Windows;

/// <summary>
/// Windows file mutations: native volume profiles, Recycle Bin classification, and Mark-of-the-Web
/// (<c>Zone.Identifier</c>) handling. Native copy and Shell recycle are layered on in WindowsFileOperations.Native.cs.
/// </summary>
public partial class WindowsFileOperations : PortableFileOperations
{
    public override bool SupportsReviewedDirectoryCopy => true;
    private const string ZoneStream = ":Zone.Identifier";
    private const int MaxOriginMarkBytes = 64 * 1024;

    public override IDisposable HoldRegularFile(string path, string? root = null)
    {
        if (!WindowsIcons.IsLocal(path)) return base.HoldRegularFile(path, root);
        return Shell.LocalIconFileLease.TryOpen(path, Shell.LocalIconFileLease.ForTransfers, root)
            ?? throw new IOException("The source path contains a link or cannot be held; it was not added to the archive.");
    }

    public override IDisposable HoldDirectory(string path, string? root = null)
    {
        if (!WindowsIcons.IsLocal(path)) return base.HoldDirectory(path, root);
        return Shell.LocalIconFileLease.TryOpenDirectory(path, Shell.LocalIconFileLease.ForTransfers, chosen: root)
            ?? throw new IOException("The destination folder path contains a link or cannot be held; nothing was written there.");
    }

    public override bool HeldDirectoryRedirected(IDisposable lease)
    {
        if (lease is not Shell.LocalIconFileLease held) return false;
        try { return Elevation.NtFile.IsLink(held.LastHandle); }
        catch (System.ComponentModel.Win32Exception) { return true; }
    }

    public override BoundTreeDeletion? DeleteTreeBound(string path, Action checkpoint, Func<string, bool>? deleteReadOnly = null)
    {
        if (!WindowsIcons.IsLocal(path)) return null;
        try
        {
            var report = new Elevation.SecureFileOps(checkpoint, Elevation.ElevationPaths.ToDisplayPath)
                .DeleteTree(Elevation.ElevationPaths.ToVolumePathForBoundOperation(path), deleteReadOnly: deleteReadOnly);
            return new BoundTreeDeletion(report.Done, report.Failed, report.Problems)
                { ReadOnlyKept = report.ReadOnlyKept, InUse = report.InUse };
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            // The folder itself could not be read: an I/O error the job retries or skips as any other (finding F-M4 of
            // f134ba37), never one that ends it.
            throw new IOException(ex.Message, ex) { HResult = unchecked((int)0x80070000) | ex.NativeErrorCode };
        }
    }

    public override unsafe VolumeInfo GetVolumeInfo(string path)
    {
        try
        {
            var root = VolumeRootOf(path);
            uint type = GetDriveType(root);
            var fsName = stackalloc char[64];
            if (!GetVolumeInformation(root, null, 0, out _, out _, out uint flags, fsName, 64))
                return VolumeInfo.Unknown(path) with { IsRemote = type == DRIVE_REMOTE || PathUtil.IsUncPath(path) };
            var fs = new string(fsName);
            bool fat = fs.StartsWith("FAT", StringComparison.OrdinalIgnoreCase) || fs.Equals("exFAT", StringComparison.OrdinalIgnoreCase);
            long free = GetDiskFreeSpaceEx(root, out var avail, out _, out _) ? (long)Math.Min(avail, long.MaxValue) : -1;
            bool remote = type == DRIVE_REMOTE || PathUtil.IsUncPath(path);
            return new VolumeInfo(
                PathUtil.GetDeviceKey(path),
                fs,
                SupportsNamedStreams: (flags & FILE_NAMED_STREAMS) != 0,
                CaseSensitive: (flags & FILE_CASE_SENSITIVE_SEARCH) != 0 && false, // per-directory case sensitivity is checked separately
                TimestampPrecision: fs.Equals("FAT", StringComparison.OrdinalIgnoreCase) || fs.Equals("FAT32", StringComparison.OrdinalIgnoreCase) ? TimeSpan.FromSeconds(2)
                    : fs.Equals("exFAT", StringComparison.OrdinalIgnoreCase) ? TimeSpan.FromMilliseconds(10)
                    : remote ? TimeSpan.FromSeconds(2) : TimeSpan.FromTicks(1),
                SupportsHardLinks: (flags & FILE_SUPPORTS_HARD_LINKS) != 0,
                SupportsSymbolicLinks: (flags & FILE_SUPPORTS_REPARSE_POINTS) != 0 && !fat,
                IsRemote: remote,
                IsRemovable: type is DRIVE_REMOVABLE or DRIVE_CDROM,
                SupportsRecycle: RecycleBinExists(path),
                FreeBytes: free);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return VolumeInfo.Unknown(path);
        }
    }

    public override string GetVolumeRoot(string path) => VolumeRootOf(path);

    /// <summary>CopyFile2 keeps attributes, the modification time, and alternate data streams itself.</summary>
    public override bool CopyPreservesMetadata => true;

    internal static unsafe string VolumeRootOf(string path)
    {
        var buf = stackalloc char[1024];
        if (GetVolumePathName(path, buf, 1024)) return new string(buf);
        return Path.GetPathRoot(path) ?? path;
    }

    /// <summary>Recycle Bin availability: fixed local volumes only (UNC and most removable media have none).</summary>
    public static bool RecycleBinExists(string path)
    {
        if (PathUtil.IsUncPath(path)) return false;
        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root)) return false;
            return GetDriveType(root) == DRIVE_FIXED;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public override RecycleClassification ClassifyRecycle(string path, long size)
    {
        var volume = RecycleVolume(path);
        if (!volume.HasBin) return RecycleClassification.NoRecycleBin;
        // The bin stores items under "$Recycle.Bin\<SID>\$R……": names that are already near MAX_PATH do not fit.
        if (path.Length > 240 && !path.StartsWith(@"\\?\", StringComparison.Ordinal)) return RecycleClassification.NameTooLong;
        // The default quota is a share of the volume; items larger than a conservative 5% are deleted permanently by the Shell.
        if (size > 0 && volume.FreeBytes > 0 && size > Math.Max(1L << 30, volume.TotalBytes / 20)) return RecycleClassification.TooLarge;
        return RecycleClassification.Recyclable;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Stamp, bool HasBin, long FreeBytes, long TotalBytes)> _recycleVolumes =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Per-volume facts cached briefly, so classifying a million items does not cost millions of volume queries.</summary>
    private (bool HasBin, long FreeBytes, long TotalBytes) RecycleVolume(string path)
    {
        var root = Path.GetPathRoot(path) ?? path;
        long now = Environment.TickCount64;
        if (_recycleVolumes.TryGetValue(root, out var cached) && now - cached.Stamp < 10_000) return (cached.HasBin, cached.FreeBytes, cached.TotalBytes);
        bool bin = RecycleBinExists(path);
        long free = -1, total = long.MaxValue;
        if (bin && GetDiskFreeSpaceEx(root, out var available, out var totalBytes, out _))
        {
            free = (long)Math.Min(available, long.MaxValue);
            total = (long)Math.Min(totalBytes, long.MaxValue);
        }
        _recycleVolumes[root] = (now, bin, free, total);
        return (bin, free, total);
    }

    public override string? ReadOriginMark(string path) => ReadOriginMark(path, verify: null, CancellationToken.None);

    public override IDisposable? HoldArchivePackingInput(SafeFileHandle source) => HoldClearFileInput(source, ArchiveOuterEfs.PackUnavailable);

    public override string? ReadArchiveSourceOriginMark(string path, string? identity, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var file = CreateFileForIdentity(Long(path), 0x80 /* FILE_READ_ATTRIBUTES */, 7 /* ShareAll */, 0, 3 /* OPEN_EXISTING */,
            0x02200000 /* BACKUP_SEMANTICS | OPEN_REPARSE_POINT */, 0);
        int error = file.IsInvalid ? System.Runtime.InteropServices.Marshal.GetLastPInvokeError() : 0;
        ct.ThrowIfCancellationRequested();
        if (file.IsInvalid) throw new IOException("The archive source could not be held to check its download mark.", new System.ComponentModel.Win32Exception(error));
        var bound = ProtectedHexFile.Identity(file);
        if (identity is not null && bound.ToString() != identity)
            throw new IOException("The archive source changed before its download mark could be checked.");
        ArchiveOuterEfs.RequireClear(file, ArchiveOuterEfs.PackUnavailable);
        using var protection = (File.GetAttributes(file) & FileAttributes.Directory) == 0
            ? HoldArchivePackingInput(file) : null;
        string? mark = ReadOriginMark(path, stream =>
        {
            if (ProtectedHexFile.Identity(stream) != bound)
                throw new IOException("The download mark does not belong to the captured archive source.");
            ArchiveOuterEfs.RequireClear(file, ArchiveOuterEfs.PackUnavailable);
            ArchiveOuterEfs.RequireClear(stream, ArchiveOuterEfs.PackUnavailable);
        }, ct);
        ArchiveOuterEfs.RequireClear(file, ArchiveOuterEfs.PackUnavailable);
        ct.ThrowIfCancellationRequested();
        return mark;
    }

    private static string? ReadOriginMark(string path, Action<SafeFileHandle>? verify, CancellationToken ct)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(path + ZoneStream, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
        catch (FileNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new IOException("The file's download mark could not be read; it cannot be treated as absent.", ex);
        }
        using (stream)
        {
            verify?.Invoke(stream.SafeFileHandle);
            if (stream.Length > MaxOriginMarkBytes)
                throw new InvalidDataException("The file's download mark exceeds the supported 64 KiB limit.");
            var bytes = new byte[MaxOriginMarkBytes + 1];
            int read = 0;
            while (read < bytes.Length)
            {
                ct.ThrowIfCancellationRequested();
                verify?.Invoke(stream.SafeFileHandle);
                int count = stream.Read(bytes, read, bytes.Length - read);
                verify?.Invoke(stream.SafeFileHandle);
                if (count == 0) break;
                read += count;
            }
            if (read > MaxOriginMarkBytes)
                throw new InvalidDataException("The file's download mark grew beyond the supported 64 KiB limit.");
            using var reader = new StreamReader(new MemoryStream(bytes, 0, read, writable: false),
                System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
    }

    public override bool WriteOriginMark(string path, string mark)
    {
        try
        {
            // A mark we cannot read back is not a preserved security attribute. Refuse it before
            // FileMode.Create can replace an existing, readable Zone.Identifier stream.
            if (mark.Length > MaxOriginMarkBytes) return false;
            var bytes = System.Text.Encoding.UTF8.GetBytes(mark);
            if (bytes.Length > MaxOriginMarkBytes) return false;
            // Writing a stream makes NTFS stamp the file as modified now. The file's own time is put back through the same
            // handle, so marking an extracted or downloaded file never loses the time it came with.
            var modified = File.GetLastWriteTimeUtc(path);
            using var stream = new FileStream(path + ZoneStream, FileMode.Create, FileAccess.Write, FileShare.None);
            stream.Write(bytes);
            File.SetLastWriteTimeUtc(stream.SafeFileHandle, modified);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
