using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

namespace FileCat.Transfers;

internal sealed record LocalCopyDestination(Location Location, string? NewName, DestinationPathReview Evidence)
{
    internal string PathFor(ItemRef item, bool flatten)
    {
        string parent = !flatten && item.RelativeFolder is { Length: > 0 } relative
            ? RelativeFolders.Resolve(Location.Path, relative) : Location.Path;
        return Path.Join(parent, NewName ?? item.Name);
    }

    internal static (string Path, bool HasTrailingSeparator) Parse(Location source, LocalCopyInput input, Location? suggestion)
    {
        if (input.UsePanelSuggestion && suggestion is not { IsFileSystem: true })
            throw new IOException("The target panel no longer supplies a local folder.");
        string text = input.UsePanelSuggestion ? suggestion!.Path :
            input.ExpandPath ? PathUtil.ExpandUserInput(input.DestinationText) : input.DestinationText;
        if (text.Length == 0) throw new IOException("Enter a destination path.");
        if (!source.IsFileSystem && !Path.IsPathFullyQualified(text))
            throw new IOException("A collection has no filesystem base folder. Enter an absolute destination path.");
        string path = Path.TrimEndingDirectorySeparator(source.IsFileSystem
            ? Path.GetFullPath(text, source.Path) : Path.GetFullPath(text));
        if (OperatingSystem.IsWindows() && (PathUtil.IsUncServerRoot(path) ||
            path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal)))
            throw new IOException("Choose a local folder or a share path without a Windows device prefix.");
        var root = Path.GetPathRoot(path)!;
        foreach (var component in path[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
            if (PathUtil.ValidateNewName(component) is { } problem) throw new IOException(problem);
        return (path, input.UsePanelSuggestion || Path.EndsInDirectorySeparator(text));
    }

    internal static LocalCopyDestination Resolve(string path, bool endsInSeparator, LocalCopyDestinationMode mode,
        int count, IFileSystemOperations files, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var existing = files.TryGetInfo(path);
        string? parent = Path.GetDirectoryName(path);
        bool parentExists = parent is not null && files.TryGetInfo(parent)?.IsDirectory == true;
        if (mode == LocalCopyDestinationMode.AskIfAmbiguous)
        {
            if (endsInSeparator || existing?.IsDirectory == true || count != 1 || !parentExists)
                mode = LocalCopyDestinationMode.IntoFolder;
            else if (existing is not null)
                mode = LocalCopyDestinationMode.ExactName;
            else throw new IOException("Choose Into folder or Use exact name for this new path.");
        }
        if (mode == LocalCopyDestinationMode.ExactName)
        {
            if (count != 1 || endsInSeparator || !parentExists)
                throw new IOException("Use exact name needs one source, a name without a trailing separator and an existing parent folder.");
            return new(Location.FileSystem(parent!), Path.GetFileName(path),
                DestinationPathReview.Capture(parent!, files, cancellation.ThrowIfCancellationRequested));
        }
        if (existing is { IsDirectory: false }) throw new IOException("An existing file blocks the destination folder.");
        return new(Location.FileSystem(path), null,
            DestinationPathReview.Capture(path, files, cancellation.ThrowIfCancellationRequested));
    }

    internal static bool IsSameItem(string source, string destination, SourcePathReview evidence,
        DestinationPathReview target, IFileSystemOperations files, bool distinguishCase = false)
    {
        string? resolvedDestination = target.FinalPath is { } finalParent
            ? Path.GetFullPath(Path.Join(finalParent, Path.GetRelativePath(target.ExistingAncestor, destination))) : null;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string sourcePath = evidence.FinalPath ?? source;
        string destPath = resolvedDestination ?? destination;
        if (evidence.Info.IsDirectory && destPath.StartsWith(Path.EndsInDirectorySeparator(sourcePath)
                ? sourcePath : sourcePath + Path.DirectorySeparatorChar, comparison))
            throw new IOException("The destination is the source itself or inside it. Choose a different destination.");
        bool sameSpelling = string.Equals(sourcePath, destPath, comparison);
        if (sameSpelling && !distinguishCase) return true;
        if (evidence.Identity is { } sourceId && files.GetFileIdentity(destination) is { } destinationId)
            return sourceId == destinationId;
        return sameSpelling && (string.Equals(sourcePath, destPath, StringComparison.Ordinal) ||
            files.TryGetInfo(destination) is not null);
    }
}
