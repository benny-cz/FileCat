using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.Operations;

/// <summary>How <see cref="JobKind.CreateLink"/> links are made; <see cref="RelativeTarget"/> applies to symbolic links.</summary>
public sealed record LinkOptions(LinkKind Kind, bool RelativeTarget = false);

/// <summary>One planned link: <see cref="LinkPath"/> will point to <see cref="Target"/> (stored as <see cref="TargetText"/>).</summary>
public sealed record LinkPreview(ItemRef Item, string LinkPath, string Target, string TargetText, LocalizedText? Problem);

/// <summary>
/// Link creation (FAR's Create link; plan §23.3): checks every link against what the link's drive, the target's drive,
/// and the target's type allow before anything is created, so problems are explained rather than discovered.
/// </summary>
public static class LinkPlanner
{
    /// <summary>Why this kind of link cannot be created here, or null.</summary>
    public static LocalizedText? Check(LinkKind kind, bool targetIsDirectory, VolumeInfo linkVolume, VolumeInfo targetVolume)
    {
        LocalizedText NotSupported() => linkVolume.FileSystem is { Length: > 0 } format
            ? OperationsMsg.LinkDriveFormatDoesNotSupportSymbolicLinksText(kind, format)
            : OperationsMsg.LinkDriveDoesNotSupportSymbolicLinksText(kind);
        switch (kind)
        {
            case LinkKind.Hard:
                if (targetIsDirectory) return OperationsMsg.HardLinksPointToFilesUseText;
                if (!PathUtil.SafetyComparer.Equals(linkVolume.DeviceKey, targetVolume.DeviceKey)) return OperationsMsg.HardLinkMustSameDriveAsText;
                if (!linkVolume.SupportsHardLinks) return NotSupported();
                return null;
            case LinkKind.Junction:
                if (!OperatingSystem.IsWindows()) return OperationsMsg.JunctionsExistOnlyWindowsUseSymbolicText;
                if (!targetIsDirectory) return OperationsMsg.JunctionsPointToFoldersUseSymbolicText;
                if (linkVolume.IsRemote || targetVolume.IsRemote) return OperationsMsg.JunctionsWorkOnlyBetweenLocalDrivesText;
                if (!linkVolume.SupportsSymbolicLinks) return NotSupported();
                return null;
            default:
                if (!linkVolume.SupportsSymbolicLinks) return NotSupported();
                return null;
        }
    }

    /// <summary>The target as the link stores it: relative to the link's folder when asked and possible (same root).</summary>
    public static string TargetText(LinkKind kind, string target, string linkPath, bool relative)
    {
        if (kind != LinkKind.Symbolic || !relative) return target;
        string relativePath = Path.GetRelativePath(Path.GetDirectoryName(linkPath)!, target);
        return Path.IsPathFullyQualified(relativePath) ? target : relativePath;
    }

    public static IReadOnlyList<LinkPreview> Preview(IReadOnlyList<ItemRef> items, string destinationFolder, IReadOnlyList<string>? names,
        LinkOptions options, Func<string, VolumeInfo> volumeOf, Func<string, bool> exists)
    {
        var linkVolume = volumeOf(destinationFolder);
        var volumes = new Dictionary<string, VolumeInfo>(PathUtil.SafetyComparer);
        var seen = new HashSet<string>(PathUtil.SafetyComparer);
        var rows = new List<LinkPreview>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            string name = names?[i] ?? item.Name;
            string linkPath = Path.Combine(destinationFolder, name);
            if (item.FileSystemPath is not { } target)
            {
                rows.Add(new LinkPreview(item, linkPath, item.Name, item.Name, OperationsMsg.LinksPointOnlyToFilesFoldersDiskText));
                continue;
            }
            string folder = Path.GetDirectoryName(target) ?? target;
            if (!volumes.TryGetValue(folder, out var targetVolume)) volumes[folder] = targetVolume = volumeOf(folder);
            string text = TargetText(options.Kind, target, linkPath, options.RelativeTarget);
            LocalizedText? problem = NameProblem(name)
                ?? Check(options.Kind, item.IsContainer, linkVolume, targetVolume)
                ?? (PathUtil.SafetyComparer.Equals(linkPath, target) ? OperationsMsg.LinkWouldTakePlaceItemItselfText : null)
                ?? (item.IsContainer && options.Kind != LinkKind.Hard && PathUtil.IsSameOrUnder(linkPath, target)
                    ? OperationsMsg.LinkWouldInsideFolderItPointsText : null)
                ?? (!seen.Add(linkPath) ? OperationsMsg.AnotherLinkGetsSameNameText : null)
                ?? (exists(linkPath) ? OperationsMsg.ItemWithThisNameExistsText : null);
            rows.Add(new LinkPreview(item, linkPath, target, text, problem));
        }
        return rows;
    }

    /// <summary>Why the name cannot be a new item's, or null.</summary>
    internal static LocalizedText? NameProblem(string name) =>
        PathUtil.ValidateNewName(name);
}

/// <summary>
/// Creates links: <see cref="JobRequest.Sources"/> are the targets, <see cref="JobRequest.Destination"/> the folder, and
/// <see cref="JobRequest.NewNames"/> optionally the link names. Each created link can be undone while it is unchanged.
/// </summary>
internal sealed class LinkExecutor(Job job, IFileSystemOperations fs, JobJournal journal) : ExecutorBase(job, fs, journal)
{
    public override void Execute()
    {
        var r = Job.Request;
        var options = r.Link ?? throw Fault.New<InvalidOperationException>(OperationsMsg.LinkOptionsRequiredText);
        if (r.Destination is not { IsFileSystem: true } destination) throw Fault.New<NotSupportedException>(OperationsMsg.LinksCreatedOnlyFoldersDiskText);
        if (r.NewNames is { } names && names.Count != r.Sources.Count) throw Fault.New<InvalidOperationException>(OperationsMsg.EveryLinkNeedsExactlyOneNameText);
        Job.AddTotals(r.Sources.Count, 0);
        for (int i = 0; i < r.Sources.Count; i++)
        {
            Job.Checkpoint();
            var item = r.Sources[i];
            string name = r.NewNames?[i] ?? item.Name;
            string linkPath = Path.Combine(destination.Path, name);
            Job.SetCurrent(linkPath);
            var problem = item.FileSystemPath is null ? OperationsMsg.LinksPointOnlyToFilesFoldersDiskText : LinkPlanner.NameProblem(name);
            var info = item.FileSystemPath is { } p ? Fs.TryGetInfo(p) : null;
            if (problem is null && info is null) problem = OperationsMsg.ItemNoLongerExistsText;
            if (problem is null && Fs.TryGetInfo(linkPath) is not null) problem = OperationsMsg.ItemWithThisNameExistsNowText;
            if (problem is not null)
            {
                Fail(i, linkPath, problem);
                continue;
            }
            string target = item.FileSystemPath!;
            string text = LinkPlanner.TargetText(options.Kind, target, linkPath, options.RelativeTarget);
            int step = Journal.Intent("create-link", linkPath, text);
            try
            {
                Fs.CreateLink(linkPath, text, options.Kind, info!.IsDirectory);
                Journal.Done(step, StepOutcome.Committed);
                Job.ItemDone();
                Job.RootCompleted(i);
                // A hard link is undone only where the platform proves it is still another name of the same file.
                if (options.Kind != LinkKind.Hard) Job.AddUndo(new UndoStep(UndoKind.RemoveCreatedLink, linkPath, text, info.IsDirectory ? 1 : 0, 0));
                else if (Fs.GetFileIdentity(linkPath) is { } identity) Job.AddUndo(new UndoStep(UndoKind.RemoveCreatedHardLink, linkPath, target, 0, 0, identity));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                Journal.Done(step, StepOutcome.Failed, ErrorText.ForPeople(ex).ToEnglish());
                Fail(i, linkPath, ErrorText.Describe(ex));
            }
        }
    }

    private void Fail(int index, string linkPath, LocalizedText problem)
    {
        Job.ItemFailed();
        Job.RootFailed(index);
        Issue(IssueSeverity.Error, linkPath, OperationsMsg.LinkNotCreatedProblemText(problem), StepOutcome.Failed);
    }
}
