using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

/// <summary>
/// Real local panels and per-session scratch under a guarded profile. Construction takes ownership of an
/// admitted launch; its first account claim covers startup writes. Jobs take their own claims, while
/// this session's private listing scratch stays under the machine permit until the host exits.
/// The paired command reaches this only after machine and legacy admission.
/// </summary>
internal sealed class InstalledTerminalPaths : ITerminalSessionPaths
{
    /// <summary>The name of a session's scratch folder begins with it, on every system.</summary>
    [Technical]
    internal const string ScratchPrefix = "terminal-";

    [Technical]
    private const string MakePrivateFolder = "mkdir -m 700";

    private readonly LaunchAdmission _launch;
    private readonly LinuxPinnedScratchDirectory _pinnedScratch;
    private readonly LinuxHeldJournalDirectory _heldJournals;
    private bool _disposed;

    private InstalledTerminalPaths(LaunchAdmission launch, string left, string right,
        string journals, string scratch, LinuxPinnedScratchDirectory pinnedScratch,
        LinuxHeldJournalDirectory heldJournals)
    {
        _launch = launch;
        _pinnedScratch = pinnedScratch;
        _heldJournals = heldJournals;
        Left = left;
        Right = right;
        Journals = journals;
        Scratch = scratch;
    }

    public string Left { get; }
    public string Right { get; }
    public string Journals { get; }
    public LinuxHeldJournalDirectory HeldJournals => _heldJournals;
    public string Scratch { get; }
    public string ListingScratch => _pinnedScratch.HeldPath;
    public string HexRecoveryDirectory { get; private init; } = "";
    public AccountMutationCoordinator MutationOwner => _launch.MutationOwner;

    public void CompleteStartup() => _launch.ReleaseStartupClaim();

    /// <summary>The selected state layout's write folders, with this session's scratch: what a live-device scan checks.</summary>
    private IReadOnlyList<(LocalizedText What, string Folder)> _writeFolders = [];

    public IReadOnlyList<(LocalizedText What, string Folder)> WriteFolders => _writeFolders;

    /// <summary>The installed machine guard's exclusive scan (terminal gate 1), with the paired census it repeats.</summary>
    public DeviceScanAdmission? EnterDeviceScan => OperatingSystem.IsLinux() ? TryEnterScan : null;

    private IDisposable? TryEnterScan(out LocalizedText? refusal)
    {
        try
        {
            return _launch.TryEnterScan(out refusal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            refusal = ErrorText.ForPeople(ex);
            return null;
        }
    }

    public LocalizedText? StartupNotice { get; private init; }

    public string? KeyOverridesPath { get; private init; }
    public string? WorkingSetsFile { get; private init; }
    public string? PromptHistoryPath { get; private init; }

    /// <summary>Open only after machine and legacy admission. An explicit data root must already be private.</summary>
    internal static InstalledTerminalPaths Open(LaunchAdmission launch, string? dataRoot,
        string left, string right, string? profile = null, LocalizedText? notice = null)
    {
        ArgumentNullException.ThrowIfNull(launch);
        try
        {
            if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot)
                throw Fault.New<IOException>(EntryMsg.RequiresOrdinaryLinuxAccountText);
            launch.VerifyStartupClaim();
            var notes = new List<LocalizedText>();
            string source = RequireDirectory(left, InstalledTerminalEntry.LeftOption, notes);
            string target = RequireDirectory(right, InstalledTerminalEntry.RightOption, notes);
            if (notes.Count > 0) notice = Fmt.Sentences([notice, .. notes]);
            launch.VerifyStartupClaim();
            AppPaths statePaths;
            if (dataRoot is null)
            {
                RefusePlannedLinks(AppPaths.PlanStartup(profile: profile));
                statePaths = AppPaths.ResolveGuardedLinux(profile: profile);
            }
            else
            {
                string root = Path.GetFullPath(dataRoot);
                if (RefusePath(root) is { } rootProblem)
                    throw Fault.New<IOException>(EntryMsg.OptionPathProblemText(InstalledTerminalEntry.Data, PathValue.Local(root), rootProblem));
                if (UnixFiles.Stat(root) is not { IsDirectory: true, IsLink: false } state)
                    throw Fault.New<IOException>(UnixFiles.Stat(root) is null
                        ? EntryMsg.OptionPathMissingCreateItWithText(InstalledTerminalEntry.Data, PathValue.Local(root), MakePrivateFolder)
                        : EntryMsg.OptionPathIsFileText(InstalledTerminalEntry.Data, PathValue.Local(root), MakePrivateFolder));
                if (state.Owner != UnixPermissions.CurrentUserId || (state.Mode & 0x3f) != 0 || (state.Mode & 0x1c0) != 0x1c0)
                    throw Fault.New<IOException>(EntryMsg.OptionPathNotPrivateText(InstalledTerminalEntry.Data, PathValue.Local(root),
                        TerminalText.PadCellStart(Convert.ToString(state.Mode & 0xFFF, 8), 4, '0'), UnixPermissions.UserName(state.Owner), "chmod 700"));
                RefusePlannedLinks(AppPaths.PlanStartup(profile: profile, dataRoot: root));
                statePaths = AppPaths.ResolveGuardedLinux(profile: profile, dataRoot: root);
            }
            launch.VerifyStartupClaim();
            var heldJournals = LinuxHeldJournalDirectory.Open(statePaths.JournalDirectory);
            try
            {
                string leaf = ScratchPrefix + Guid.NewGuid().ToString("N");
                var pinnedScratch = LinuxPinnedScratchDirectory.Create(statePaths.ListingScratchDirectory, leaf);
                try
                {
                    launch.VerifyStartupClaim();
                    string scratch = Path.Join(statePaths.ListingScratchDirectory, leaf);
                    return new InstalledTerminalPaths(launch, source, target, statePaths.JournalDirectory,
                        scratch, pinnedScratch, heldJournals)
                    {
                        StartupNotice = notice,
                        KeyOverridesPath = Path.Join(statePaths.SettingsDirectory, TerminalKeyOverrides.FileName),
                        WorkingSetsFile = statePaths.WorkingSetsFile,
                        PromptHistoryPath = Path.Join(statePaths.SettingsDirectory, TerminalPromptHistory.FileName),
                        HexRecoveryDirectory = statePaths.HexRecoveryDirectory,
                        _writeFolders = [.. AppStartupWritePlan.ForSelected(statePaths).WriteFolders,
                            (TerminalMsg.WriteFolderSessionScratchText, scratch), (TerminalMsg.WriteFolderListingScratchText, pinnedScratch.HeldPath)],
                    };
                }
                catch { pinnedScratch.Dispose(); throw; }
            }
            catch { heldJournals.Dispose(); throw; }
        }
        catch
        {
            launch.Dispose();
            throw;
        }
    }

    /// <summary>A panel's starting folder; a refusal names the option, the path and what would work instead.</summary>
    private static string RequireDirectory(string path, string option, List<LocalizedText> notes)
    {
        string full = Path.GetFullPath(path);
        if (RefusePath(full) is { } problem)
        {
            // A starting folder named through a link opens the real folder it leads to, as cd would, and says so; the
            // panels themselves never follow links (the third review: a link refused the start).
            string? real = UnixFiles.RealPath(full);
            if (real is not null && real != full && RefusePath(real) is null && UnixFiles.Stat(real) is { IsDirectory: true, IsLink: false })
            {
                notes.Add(EntryMsg.OptionLeadsThroughLinkText(option, TerminalEvidence.Path(full), TerminalEvidence.Path(real)));
                return real;
            }
            throw Fault.New<IOException>(EntryMsg.OptionPathProblemText(option, PathValue.Local(full), problem));
        }
        if (UnixFiles.Stat(full) is not { } facts) throw Fault.New<IOException>(EntryMsg.OptionPathMissingText(option, PathValue.Local(full)));
        if (!facts.IsDirectory || facts.IsLink) throw Fault.New<IOException>(EntryMsg.OptionPathNotFolderText(option, PathValue.Local(full)));
        return full;
    }

    private static void RefusePlannedLinks(AppStartupWritePlan plan)
    {
        foreach (var (what, folder) in plan.WriteFolders)
            if (RefusePath(folder) is { } problem)
                throw Fault.New<IOException>(EntryMsg.PlannedPathUnsafeText(what, PathValue.Local(folder), problem));
    }

    public LocalizedText? Refusal(string path) => RefusePath(path);

    public LocalizedText? RefusalShown(string path) => RefuseShown(path);

    /// <summary>The refusal for the screen, naming the link (review round 3, pages #10).</summary>
    internal static LocalizedText? RefuseShown(string path) => RefusePath(path, out var shown) is { } words ? shown ?? words : null;

    private static LocalizedText? RefusePath(string path) => RefusePath(path, out _);

    private static LocalizedText? RefusePath(string path, out LocalizedText? shown)
    {
        shown = null;
        if (!Path.IsPathFullyQualified(path) || PathUtil.HasAmbiguousUnixName(path))
            return EntryMsg.UseAbsoluteLocalPathUnambiguousNamesText;
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return EntryMsg.LocalPathInvalidText; }
        // From the root towards the path: each folder is looked at once every folder above it is known not to be a link, so
        // no stat resolves a link. From the path upwards, the first stat resolved every link above it into the mount it
        // points to, which may have stopped answering while the check ran on the lane of the path's own (review round 4, #4).
        foreach (string part in TerminalLocalFacts.AncestorsFromRoot(full))
            if (UnixFiles.Stat(part) is { IsLink: true })
            {
                // Without the path: a refusal is thrown too, and an exception's text is no text of the screen, which names
                // the link.
                shown = EntryMsg.PathIsSymbolicLinkText(TerminalEvidence.Path(part));
                return EntryMsg.FolderOnPathIsSymbolicLinkPanelsOpenRealFoldersText;
            }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            using var owner = MutationOwner.TryAcquire();
            if (owner is not null)
            {
                owner.Verify();
                _pinnedScratch.RemoveEmptyNamed();
                owner.Verify();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
        finally { _pinnedScratch.Dispose(); _heldJournals.Dispose(); _launch.Dispose(); }
    }
}
