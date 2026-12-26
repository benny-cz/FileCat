using System.ComponentModel;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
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
            return new BoundMove(false, true, WindowsMsg.DestinationSourceInsideItNothingMovedText);
        if (Path.GetDirectoryName(from) is not { } fromDirectory || Path.GetDirectoryName(to) is not { } toDirectory)
            return new BoundMove(false, true, WindowsMsg.DriveRootCannotMovedText);

        using var sourceParent = LocalIconFileLease.TryOpenDirectory(fromDirectory, LeaseLinks.Refuse, removable: true);
        if (sourceParent is null)
            return new BoundMove(false, true, WindowsMsg.SourceFolderNowReachedThroughLinkText);
        using var targetParent = LocalIconFileLease.TryOpenDirectoryForMove(toDirectory);
        if (targetParent is null)
            return new BoundMove(false, true, WindowsMsg.DestinationFolderNowReachedThroughLinkText);
        try
        {
            ct.ThrowIfCancellationRequested();
            var sourceFolderIdentity = ProtectedHexFile.Identity(sourceParent.LastHandle);
            var targetFolderIdentity = ProtectedHexFile.Identity(targetParent.LastHandle);
            if (!string.Equals(sourceFolderIdentity.ToString(), expectedSourceParent, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(targetFolderIdentity.ToString(), expectedDestinationParent, StringComparison.OrdinalIgnoreCase))
                return new BoundMove(false, true, WindowsMsg.ReviewedSourceDestinationFolderChangedNothingText);
            if (sourceFolderIdentity.VolumeSerial != targetFolderIdentity.VolumeSerial)
                return new BoundMove(false, true, WindowsMsg.DestinationAnotherFileSystemNothingMovedText);
            using var item = OpenOrThrow(sourceParent.LastHandle, Path.GetFileName(from),
                Delete | ReadAttributes | Synchronize | (content?.Sha256?.Length == 64 ? ReadData : 0),
                ShareRead, Open, OpenReparsePoint, WindowsMsg.OpenReviewedMoveSourceText);
            if (!string.Equals(ProtectedHexFile.Identity(item).ToString(), expectedIdentity, StringComparison.OrdinalIgnoreCase))
                return new BoundMove(false, true, WindowsMsg.AnotherObjectNowHasSourceNameText);
            if (content is { } reviewed &&
                (IsLink(item) || RandomAccess.GetLength(item) != reviewed.Length ||
                 (reviewed.Sha256?.Length == 64
                     ? !DigestMatches(item, reviewed.Sha256, reviewed.Length, ct)
                     : DateTime.FromFileTimeUtc(GetBasic(item).LastWriteTime) != reviewed.ModifiedUtc.ToUniversalTime())))
                return new BoundMove(false, true, WindowsMsg.ReviewedFilesBytesMetadataChangedNothingText);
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
            return new BoundMove(false, true, WindowsMsg.SourceDisappearedBeforeItCouldMovedText);
        }
        catch (DirectoryNotFoundException)
        {
            return new BoundMove(false, true, WindowsMsg.SourceDisappearedBeforeItCouldMovedText);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return new BoundMove(false, false, WindowsMsg.WindowsRefusedReviewedMoveText(ErrorText.ForPeople(ex)));
        }
    }
}
