using System.ComponentModel;
using FileCat.Core.FileSystem;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Shell;
using static FileCat.Platform.Windows.Elevation.NtFile;

namespace FileCat.Platform.Windows;

public partial class WindowsFileOperations
{
    /// <summary>Test seam after all three identities are pinned, before the no-replace rename.</summary>
    internal static readonly AsyncLocal<Action<string>?> BeforeIdentifiedMove = new();

    public override bool SupportsReviewedMoveWithParents => OperatingSystem.IsWindows();

    /// <summary>
    /// Rename only the reviewed entry between two reviewed local directories. The directory leases hold every
    /// component without delete sharing; the item and target directory are passed to the kernel by handle.
    /// </summary>
    public override BoundMove? MoveIdentifiedReviewed(string source, string destination, string expectedIdentity,
        string expectedSourceParent, string expectedDestinationParent, CancellationToken ct,
        ReviewedMoveContent? content = null)
    {
        if (!OperatingSystem.IsWindows() || !IsReplaceVolume(source) || !IsReplaceVolume(destination) ||
            string.IsNullOrEmpty(expectedIdentity) || string.IsNullOrEmpty(expectedSourceParent) ||
            string.IsNullOrEmpty(expectedDestinationParent)) return null;

        string from = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        string to = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (string.Equals(from, to, StringComparison.Ordinal) ||
            !string.Equals(from, to, StringComparison.OrdinalIgnoreCase) && PathUtil.IsSameOrUnder(to, from))
            return new BoundMove(false, true, "The destination is the source or inside it; nothing was moved.");
        if (Path.GetDirectoryName(from) is not { } fromDirectory || Path.GetDirectoryName(to) is not { } toDirectory)
            return new BoundMove(false, true, "A drive root cannot be moved.");

        using var sourceParent = LocalIconFileLease.TryOpenDirectory(fromDirectory, LeaseLinks.Refuse, removable: true);
        if (sourceParent is null)
            return new BoundMove(false, true, "The source folder is now reached through a link or cannot be held.");
        using var targetParent = LocalIconFileLease.TryOpenDirectoryForMove(toDirectory);
        if (targetParent is null)
            return new BoundMove(false, true, "The destination folder is now reached through a link or cannot be held.");
        try
        {
            ct.ThrowIfCancellationRequested();
            var sourceFolderIdentity = ProtectedHexFile.Identity(sourceParent.LastHandle);
            var targetFolderIdentity = ProtectedHexFile.Identity(targetParent.LastHandle);
            if (!string.Equals(sourceFolderIdentity.ToString(), expectedSourceParent, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(targetFolderIdentity.ToString(), expectedDestinationParent, StringComparison.OrdinalIgnoreCase))
                return new BoundMove(false, true, "A reviewed source or destination folder changed; nothing was moved.");
            if (sourceFolderIdentity.VolumeSerial != targetFolderIdentity.VolumeSerial)
                return new BoundMove(false, true, "The destination is on another file system; nothing was moved.");
            using var item = OpenOrThrow(sourceParent.LastHandle, Path.GetFileName(from),
                Delete | ReadAttributes | Synchronize | (content?.Sha256?.Length == 64 ? ReadData : 0),
                ShareRead, Open, OpenReparsePoint, "Open the reviewed move source");
            if (!string.Equals(ProtectedHexFile.Identity(item).ToString(), expectedIdentity, StringComparison.OrdinalIgnoreCase))
                return new BoundMove(false, true, "Another object now has the source name; nothing was moved.");
            if (content is { } reviewed &&
                (IsLink(item) || RandomAccess.GetLength(item) != reviewed.Length ||
                 (reviewed.Sha256?.Length == 64
                     ? !DigestMatches(item, reviewed.Sha256, reviewed.Length, ct)
                     : DateTime.FromFileTimeUtc(GetBasic(item).LastWriteTime) != reviewed.ModifiedUtc.ToUniversalTime())))
                return new BoundMove(false, true, "The reviewed file's bytes or metadata changed; nothing was moved.");
            ct.ThrowIfCancellationRequested();
            BeforeIdentifiedMove.Value?.Invoke(from);
            ct.ThrowIfCancellationRequested();
            NtFile.Rename(item, targetParent.LastHandle, Path.GetFileName(to), replace: false);
            // Offer both changed directory entries for durable publication before a completed journal step.
            WriteThrough(toDirectory);
            if (!PathUtil.SafetyComparer.Equals(fromDirectory, toDirectory)) WriteThrough(fromDirectory);
            return new BoundMove(true, false);
        }
        catch (FileNotFoundException)
        {
            return new BoundMove(false, true, "The source disappeared before it could be moved.");
        }
        catch (DirectoryNotFoundException)
        {
            return new BoundMove(false, true, "The source disappeared before it could be moved.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return new BoundMove(false, false, "Windows refused the reviewed move: " + ex.Message);
        }
    }
}
