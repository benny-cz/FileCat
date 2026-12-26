using FileCat.Core.FileSystem;
using FileCat.Core.Edit;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

/// <summary>
/// Real local panels and per-session scratch for the Windows console terminal. Construction takes ownership of an
/// admitted launch (the Windows marker, census and account owner); its first account claim covers startup writes.
/// Panels open ordinary folders on local drives; a junction or symbolic link in a path needs a reviewed route.
/// </summary>
internal sealed class WindowsTerminalPaths : ITerminalSessionPaths
{
    private readonly LaunchAdmission _launch;
    private readonly WindowsTerminalServices _services;
    private bool _disposed;

    private WindowsTerminalPaths(LaunchAdmission launch, WindowsTerminalServices services, string left, string right,
        string journals, string scratch)
    {
        _launch = launch;
        _services = services;
        Left = left;
        Right = right;
        Journals = journals;
        Scratch = scratch;
    }

    public string Left { get; }
    public string Right { get; }
    public string Journals { get; }
    public LinuxHeldJournalDirectory? HeldJournals => null;
    public string Scratch { get; }
    public string ListingScratch => Scratch;
    public string HexRecoveryDirectory { get; private init; } = "";
    private string EditSessionsDirectory { get; init; } = "";
    private string NativeEditSessionsDirectory { get; init; } = "";
    public AccountMutationCoordinator MutationOwner => _launch.MutationOwner;
    public LocalizedText? StartupNotice { get; private init; }
    public string? KeyOverridesPath { get; private init; }
    public string? WorkingSetsFile { get; private init; }
    public string? PromptHistoryPath { get; private init; }
    public IFileSystemOperations FileOperations => _services.FileOperations();
    public LocalFileSystemProvider LocalProvider => _services.LocalProvider();
    public Func<string, FileCat.Core.Analysis.IAnalysisBackend> AnalysisBackend => _services.AnalysisBackend;
    internal JobManager CreateJobs(IFileSystemOperations files, ProviderRegistry providers) =>
        _services.ArchiveJobs(files, providers, Journals, MutationOwner);
    internal EditSessionStore CreateEditStore(IFileSystemOperations files) =>
        _services.EditSessions(EditSessionsDirectory, NativeEditSessionsDirectory, files);

    public void CompleteStartup() => _launch.ReleaseStartupClaim();

    /// <summary>Open after machine and census admission; an explicit data root must already be an ordinary local folder.</summary>
    internal static WindowsTerminalPaths Open(LaunchAdmission launch, WindowsTerminalServices services, string? dataRoot,
        string left, string right, string? profile, LocalizedText? notice = null)
    {
        ArgumentNullException.ThrowIfNull(launch);
        try
        {
            launch.VerifyStartupClaim();
            string source = RequireDirectory(left, InstalledTerminalEntry.LeftOption);
            string target = RequireDirectory(right, InstalledTerminalEntry.RightOption);
            AppPaths state;
            if (dataRoot is null) state = AppPaths.Resolve(profile: profile);
            else
            {
                string root = Path.GetFullPath(dataRoot);
                if (RefusePath(root) is { } problem)
                    throw Fault.New<IOException>(EntryMsg.OptionPathProblemText(InstalledTerminalEntry.Data, PathValue.Local(root), problem));
                if (!Directory.Exists(root))
                    throw Fault.New<IOException>(EntryMsg.OptionPathMissingCreateItText(InstalledTerminalEntry.Data, PathValue.Local(root)));
                state = AppPaths.Resolve(profile: profile, dataRoot: root);
            }
            launch.VerifyStartupClaim();
            string scratch = Path.Join(state.ListingScratchDirectory, InstalledTerminalPaths.ScratchPrefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            launch.VerifyStartupClaim();
            return new WindowsTerminalPaths(launch, services, source, target, state.JournalDirectory, scratch)
            {
                StartupNotice = notice,
                KeyOverridesPath = Path.Join(state.SettingsDirectory, TerminalKeyOverrides.FileName),
                WorkingSetsFile = state.WorkingSetsFile,
                PromptHistoryPath = Path.Join(state.SettingsDirectory, TerminalPromptHistory.FileName),
                HexRecoveryDirectory = state.HexRecoveryDirectory,
                EditSessionsDirectory = state.EditSessionsDirectory,
                NativeEditSessionsDirectory = state.NativeEditSessionsDirectory,
            };
        }
        catch
        {
            launch.Dispose();
            throw;
        }
    }

    private static string RequireDirectory(string path, string option)
    {
        string full = Path.GetFullPath(path);
        if (RefusePath(full) is { } problem) throw Fault.New<IOException>(EntryMsg.OptionPathProblemText(option, PathValue.Local(full), problem));
        if (!Directory.Exists(full)) throw Fault.New<IOException>(EntryMsg.OptionPathMissingText(option, PathValue.Local(full)));
        return full;
    }

    public LocalizedText? Refusal(string path) => RefusePath(path);

    public LocalizedText? RefusalShown(string path) => RefuseShown(path);

    /// <summary>The refusal for the screen, naming the junction or the folder that cannot be read (review round 3, L12, #10).</summary>
    internal static LocalizedText? RefuseShown(string path) => RefusePath(path, out var shown) is { } words ? shown ?? words : null;

    /// <summary>An absolute path on a local fixed or removable drive with no junction or link in it; otherwise why not.</summary>
    internal static LocalizedText? RefusePath(string path) => RefusePath(path, out _);

    private static LocalizedText? RefusePath(string path, out LocalizedText? shown)
    {
        shown = null;
        if (!Path.IsPathFullyQualified(path) || PathUtil.IsUncPath(path))
            return EntryMsg.UseAbsolutePathOnLocalDriveText;
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return EntryMsg.GivenPathInvalidText; }
        string? drive = Path.GetPathRoot(full);
        try
        {
            if (drive is null || new DriveInfo(drive).DriveType is not (DriveType.Fixed or DriveType.Removable))
                return EntryMsg.PathNotOnLocalDriveText;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        { return EntryMsg.DriveCannotBeReadText; }
        // From the drive's root towards the path: a reparse point in a folder above would be followed by every look below
        // it (review round 4, #4).
        foreach (string part in TerminalLocalFacts.AncestorsFromRoot(full).Where(part => part.Length > drive.Length))
        {
            try
            {
                if (File.Exists(part) || Directory.Exists(part))
                    if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                        // Without the path: a refusal is thrown too, and an exception's text is no text of the screen. In
                        // lower case as its siblings here, which follow "--left C:\x: " (review round 2, #10).
                    {
                        shown = EntryMsg.PathIsJunctionOrLinkText(TerminalEvidence.Path(part));
                        return EntryMsg.FolderOnPathIsJunctionOrLinkText;
                    }
            }
            // The folder is named on the screen alone (review round 3, L12).
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                shown = EntryMsg.PathCannotBeReadText(TerminalEvidence.Path(part));
                return EntryMsg.FolderOnPathCannotBeReadText;
            }
        }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            using var lease = MutationOwner.TryAcquire();
            if (lease is not null && Directory.Exists(Scratch) && !Directory.EnumerateFileSystemEntries(Scratch).Any())
            {
                lease.Verify();
                Directory.Delete(Scratch);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
        finally { _launch.Dispose(); }
    }
}
