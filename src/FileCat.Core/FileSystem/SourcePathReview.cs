using FileCat.Core.Compare;
using FileCat.Core.Resources;

namespace FileCat.Core.FileSystem;

/// <summary>
/// The root item's metadata and, where available, native identity, parent identity and resolved path at review time.
/// This does not hash file content, enumerate a directory's descendants, or make a later path-based mutation atomic.
/// </summary>
public sealed record SourcePathReview(FileSystemItemInfo Info, string? Identity, string? FinalPath)
{
    public ulong? MountId { get; init; }
    public string? ParentIdentity { get; init; }

    /// <summary>
    /// A result row describes the item found or last listed, not whichever item later occupies its path.
    /// This inexpensive check catches ordinary changes before a review and again when a queued job starts;
    /// it is not an object-bound or content-hash guarantee against a same-metadata substitution.
    /// </summary>
    public static bool MatchesSelectionMetadata(ItemRef item, IFileSystemOperations files)
    {
        if (item.FileSystemPath is not { } path) return false;
        try
        {
            var current = files.TryGetInfo(path);
            if (current is null || current.IsDirectory != item.IsContainer || !current.IsDirectory && current.Size != item.Size)
                return false;
            if (current.ModifiedUtc.Ticks == item.Modified) return true;
            // NTFS keeps a copy of a folder's times in its parent's directory entry and refreshes it lazily, and a listing
            // reads that copy: just after a folder's contents change it can be older than the folder's own record. That
            // refused a folder which had not changed since it was listed (the reviewed F6). Compare it as it was listed;
            // a replaced folder has a new entry, so it still fails. Only a local NTFS or ReFS folder's own entry counts.
            return current.IsDirectory && OperatingSystem.IsWindows() && ListedDirectoryEntry.ModifiedTicks(path) == item.Modified;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    public static SourcePathReview? Capture(string path, IFileSystemOperations files, Action? check = null)
    {
        check?.Invoke(); var info = files.TryGetInfo(path); check?.Invoke();
        if (info is null) return null;
        var identity = files.GetFileIdentity(path); check?.Invoke();
        var parentIdentity = OperatingSystem.IsWindows() && Path.GetDirectoryName(Path.GetFullPath(path)) is { } parent
            ? files.GetFileIdentity(parent) : null;
        check?.Invoke();
        var finalPath = files.GetFinalPath(path); check?.Invoke();
        var mountId = OperatingSystem.IsLinux() ? UnixFiles.LinuxMountId(path) : null;
        check?.Invoke();
        // Reject metadata that moved while the separate identity/path calls were in progress.
        var after = files.TryGetInfo(path); check?.Invoke();
        if (info != after || OperatingSystem.IsLinux() && UnixFiles.LinuxMountId(path) != mountId)
            throw new IOException("The source changed while its path was being reviewed; select it again.");
        if (OperatingSystem.IsWindows() && Path.GetDirectoryName(Path.GetFullPath(path)) is { } checkedParent &&
            files.GetFileIdentity(checkedParent) != parentIdentity)
            throw new IOException("The source folder changed while its path was being reviewed; select it again.");
        return new(info, identity, finalPath) { MountId = mountId, ParentIdentity = parentIdentity };
    }

    public bool Matches(string path, IFileSystemOperations files, Action? check = null) =>
        Capture(path, files, check) == this;
}

/// <summary>The times a directory listing reads for one folder on Windows: its entry in the parent folder.</summary>
internal static unsafe partial class ListedDirectoryEntry
{
    private const uint DirectoryAttribute = 0x10;
    private const int FindExInfoBasic = 1, CaseSensitiveSearch = 1; // FIND_FIRST_EX_CASE_SENSITIVE

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct FindData
    {
        public uint Attributes, CreatedLow, CreatedHigh, AccessedLow, AccessedHigh, ModifiedLow, ModifiedHigh;
        public uint SizeHigh, SizeLow, Reserved0, Reserved1;
        public fixed char Name[260];
        public fixed char Alternate[14];
    }

    /// <summary>
    /// The last-write time of the folder at <paramref name="path"/> as its parent's entry holds it (UTC ticks), or null.
    /// Only a folder's entry with exactly this name counts, and only on a local NTFS or ReFS volume: a lookup that ignores
    /// case finds another name's entry ("Item" after a case-only rename of "item"), and a share's redirector can answer
    /// from the directory cache that the listing itself filled.
    /// </summary>
    internal static long? ModifiedTicks(string path)
    {
        if (!OperatingSystem.IsWindows() || path.IndexOfAny(['*', '?', '<', '>', '"']) >= 0) return null;
        string leaf = Path.GetFileName(path);
        if (leaf.Length == 0 || Path.GetDirectoryName(path) is not { Length: > 0 } parent) return null;
        FolderFacts facts;
        try { facts = LocalFolderNameFacts.Instance.Describe(Location.FileSystem(parent), CancellationToken.None); }
        catch (ArgumentException) { return null; }
        if (facts.Network || facts.Class != FolderClass.Windows) return null;
        FindData data;
        nint cursor = FindFirstFileExW(LocalFolderNameFacts.Extended(path), FindExInfoBasic, &data, 0, 0, CaseSensitiveSearch);
        if (cursor == -1) return null;
        try
        {
            do
            {
                if ((data.Attributes & DirectoryAttribute) == 0 ||
                    !System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpanFromNullTerminated(data.Name).SequenceEqual(leaf))
                    continue;
                try { return DateTime.FromFileTimeUtc((long)(((ulong)data.ModifiedHigh << 32) | data.ModifiedLow)).Ticks; }
                catch (ArgumentOutOfRangeException) { return null; }
            }
            while (FindNextFileW(cursor, &data));
            return null;
        }
        finally
        {
            FindClose(cursor);
        }
    }

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll", StringMarshalling = System.Runtime.InteropServices.StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint FindFirstFileExW(string name, int infoLevel, FindData* data, int searchOp, nint filter, uint flags);

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool FindNextFileW(nint cursor, FindData* data);

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool FindClose(nint cursor);
}
