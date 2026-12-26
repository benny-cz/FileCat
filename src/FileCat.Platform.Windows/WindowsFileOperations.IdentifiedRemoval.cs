using System.ComponentModel;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using FileCat.Platform.Windows.Shell;
using Microsoft.Win32.SafeHandles;
using static FileCat.Platform.Windows.Elevation.NtFile;

namespace FileCat.Platform.Windows;

/// <summary>
/// The removals of an explicitly reviewed deletion (the terminal's delete review), bound to the identity the review
/// recorded: each acts only while the reviewed name still holds the reviewed object, through folders held from the
/// volume root on a local fixed or removable drive, and never through a link. Elsewhere (a network location) they return
/// null, and the job refuses before any change.
/// </summary>
public partial class WindowsFileOperations
{
    private const uint IdentifiedRemoveAccess = Delete | ReadAttributes | WriteAttributes | Synchronize;

    /// <summary>Test seam: runs after the reviewed item was checked and before the Shell moves it to the Recycle Bin.</summary>
    internal static readonly AsyncLocal<Action<string>?> BeforeIdentifiedRecycle = new();

    public override BoundDeletion? DeleteIdentifiedFile(string path, string expectedIdentity, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(expectedIdentity) || !IsReplaceVolume(path)) return null;
        string full = Path.GetFullPath(path);
        if (Path.GetDirectoryName(full) is not { } folder) return null;
        using var parent = LocalIconFileLease.TryOpenDirectory(folder, LeaseLinks.Refuse, removable: true);
        if (parent is null) return new BoundDeletion(false, true, WindowsMsg.ItsFolderNowReachedThroughLinkText);
        try
        {
            ct.ThrowIfCancellationRequested();
            using var item = OpenOrThrow(parent.LastHandle, Path.GetFileName(full), IdentifiedRemoveAccess, ShareRead, Open,
                OpenReparsePoint, WindowsMsg.OpenReviewedItemDeletionText);
            if (IsDirectory(GetBasic(item).FileAttributes) && !IsLink(item))
                return new BoundDeletion(false, true, WindowsMsg.ThisNameNowHoldsFolderText);
            if (!string.Equals(ProtectedHexFile.Identity(item).ToString(), expectedIdentity, StringComparison.OrdinalIgnoreCase))
                return new BoundDeletion(false, true, WindowsMsg.AnotherObjectNowHasThisNameText);
            ct.ThrowIfCancellationRequested();
            DeleteOpen(item);
            return new BoundDeletion(true, false);
        }
        catch (FileNotFoundException) { return new BoundDeletion(false, true, WindowsMsg.ItemNoLongerThereText); }
        catch (DirectoryNotFoundException) { return new BoundDeletion(false, true, WindowsMsg.ItemNoLongerThereText); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return new BoundDeletion(false, false, WindowsMsg.WindowsRefusedDeletionText(ErrorText.ForPeople(ex)));
        }
    }

    /// <summary>
    /// The folder is opened from its volume root without passing a link and must still be the reviewed folder; what is
    /// inside it is then removed through held handles. A link or junction inside, a volume mount point included, is
    /// removed as a link and never entered; an item another program holds open for writing is kept and reported.
    /// </summary>
    public override BoundTreeDeletion? DeleteIdentifiedTree(string path, string expectedIdentity, Action checkpoint,
        Func<string, bool>? deleteReadOnly, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(expectedIdentity) || !IsReplaceVolume(path)) return null;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string volumeRoot;
        try { volumeRoot = ElevationPaths.ToVolumePathWithoutFollowing(root); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or NotSupportedException)
        {
            return new BoundTreeDeletion(0, 1, [WindowsMsg.FoldersLocationCouldNotResolvedWithoutText(ErrorText.ForPeople(ex))]);
        }

        bool Approve(SafeFileHandle handle, string volumePath)
        {
            checkpoint();
            ct.ThrowIfCancellationRequested();
            // Only the root carries the review; what is inside is bound by SecureFileOps to the object it listed.
            if (!string.Equals(volumePath, volumeRoot, StringComparison.OrdinalIgnoreCase)) return true;
            return !IsLink(handle) && IsDirectory(GetBasic(handle).FileAttributes) &&
                string.Equals(ProtectedHexFile.Identity(handle).ToString(), expectedIdentity, StringComparison.OrdinalIgnoreCase);
        }

        try
        {
            var report = new SecureFileOps(checkpoint, ElevationPaths.ToDisplayPath)
                .DeleteTree(volumeRoot, Approve, deleteReadOnly: deleteReadOnly);
            return new BoundTreeDeletion(report.Done, report.Failed, report.Problems)
                { ReadOnlyKept = report.ReadOnlyKept, InUse = report.InUse };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException)
        {
            return new BoundTreeDeletion(0, 1, [WindowsMsg.FolderCouldNotDeletedThroughHeldText(ErrorText.ForPeople(ex))]);
        }
    }

    /// <summary>
    /// Each reviewed item is checked by handle right before the Shell moves it to the Recycle Bin by name; the item the
    /// Recycle Bin then holds must have the reviewed identity. Another object that took the name in between is restored
    /// to its place and reported, and nothing of the reviewed item moved.
    /// </summary>
    public override IReadOnlyList<RecycleResult>? RecycleIdentified(IReadOnlyList<(string Path, string Identity)> items,
        Action<string>? itemStarted, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || items.Any(item => string.IsNullOrEmpty(item.Identity) || !IsReplaceVolume(item.Path)))
            return null;
        IReadOnlyList<RecycleResult>? result = null;
        Exception? failure = null;
        var before = BeforeIdentifiedRecycle.Value;
        // IFileOperation requires a single-threaded apartment.
        var thread = new Thread(() =>
        {
            try { result = RecycleIdentifiedSta(items, itemStarted, before, ct); }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true, Name = "FileCat identified recycle" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
        return result!;
    }

    private RecycleResult[] RecycleIdentifiedSta(IReadOnlyList<(string Path, string Identity)> items,
        Action<string>? itemStarted, Action<string>? before, CancellationToken ct)
    {
        var results = new RecycleResult[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            var (path, identity) = items[i];
            if (ct.IsCancellationRequested)
            {
                results[i] = new RecycleResult(path, RecycleOutcome.NotAttempted);
                continue;
            }
            itemStarted?.Invoke(path);
            results[i] = RecycleIdentifiedOne(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), identity, before);
        }
        return results;
    }

    private RecycleResult RecycleIdentifiedOne(string path, string identity, Action<string>? before)
    {
        if (Path.GetDirectoryName(path) is not { } folder)
            return new RecycleResult(path, RecycleOutcome.Aborted, null, WindowsMsg.DriveRootCannotMovedToRecycleText);
        using (var parent = LocalIconFileLease.TryOpenDirectory(folder, LeaseLinks.Refuse, removable: true))
        {
            if (parent is null)
                return new RecycleResult(path, RecycleOutcome.Aborted, null, WindowsMsg.ItsFolderNowReachedThroughLinkCannotText);
            try
            {
                using var item = OpenOrThrow(parent.LastHandle, Path.GetFileName(path), ReadAttributes | Synchronize, ShareAll, Open,
                    OpenReparsePoint, WindowsMsg.CheckReviewedItemText);
                if (!string.Equals(ProtectedHexFile.Identity(item).ToString(), identity, StringComparison.OrdinalIgnoreCase))
                    return new RecycleResult(path, RecycleOutcome.Aborted, null, WindowsMsg.AnotherObjectNowHasThisNameNothingText);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
            {
                return new RecycleResult(path, RecycleOutcome.Aborted, null, WindowsMsg.ItemNotCheckedText(ErrorText.ForPeople(ex)));
            }
        }
        before?.Invoke(path);
        var moved = RecycleOne(path);
        if (moved.Outcome != RecycleOutcome.Recycled || moved.RecycledId is null) return moved;
        string? binIdentity;
        try { binIdentity = GetFileIdentity(moved.RecycledId); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { binIdentity = null; }
        if (string.Equals(binIdentity, identity, StringComparison.OrdinalIgnoreCase)) return moved;
        // Not the reviewed object: whatever took the name in between goes back where it was.
        return TryRestoreRecycled(moved.RecycledId, path, out _)
            ? new RecycleResult(path, RecycleOutcome.Aborted, null, WindowsMsg.AnotherObjectTookThisNameDuringText)
            : new RecycleResult(path, RecycleOutcome.Failed, null,
                WindowsMsg.AnotherObjectTookThisNameDuringMoveText(Path.GetFileName(moved.RecycledId)));
    }
}
