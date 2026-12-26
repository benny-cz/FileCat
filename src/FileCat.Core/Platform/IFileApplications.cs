using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.State;

namespace FileCat.Core.Platform;

public sealed record FileApplication(string Id, string Name, bool IsDefault = false);

public sealed record FileApplicationChoices(FileIdentity File, IReadOnlyList<FileApplication> Recommended,
    IReadOnlyList<FileApplication> Other);

/// <summary>Desktop application discovery and launch. Both operations can block and belong on a worker.</summary>
public interface IFileApplications
{
    FileApplicationChoices Find(string path);
    void Launch(string path, FileIdentity expectedFile, string applicationId);
}

internal abstract class UnixFileApplications : IFileApplications
{
    public FileApplicationChoices Find(string path)
    {
        var file = ReadFileIdentity(path);
        var (recommended, other) = FindApplications(path);
        return new FileApplicationChoices(file, recommended, other);
    }

    public void Launch(string path, FileIdentity expectedFile, string applicationId)
    {
        if (ReadFileIdentity(path) != expectedFile)
            throw Fault.New<IOException>(PlatformMsg.FileReplacedOpenMenuAgainCurrentText);
        LaunchApplication(path, applicationId);
    }

    protected abstract (IReadOnlyList<FileApplication> Recommended, IReadOnlyList<FileApplication> Other) FindApplications(string path);
    protected abstract void LaunchApplication(string path, string applicationId);

    private static FileIdentity ReadFileIdentity(string path)
    {
        if (ProcessAuthority.IsElevatedOrRoot)
            throw Fault.New<IOException>(PlatformMsg.ApplicationSelectionUnavailableWhileFileCatRunsText(ProcessAuthority.Account));
        if (Path.IsPathFullyQualified(path) && UnixFiles.Stat(path, followLinks: true) is { IsRegular: true } file)
            return file.Identity;
        throw Fault.New<IOException>(PlatformMsg.SelectedPathNoLongerAvailableAsText);
    }
}
