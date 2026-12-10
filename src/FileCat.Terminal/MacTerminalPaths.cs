using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.State;

namespace FileCat.Terminal;

/// <summary>
/// Local panels and per-session scratch for the macOS terminal. Construction takes ownership of an admitted launch: the
/// macOS machine marker, the paired census and the account owner (<see cref="MacLaunchGuard"/>), whose first claim
/// covers startup writes. Journals use the ordinary state folder (held journal descriptors are a Linux route).
/// </summary>
internal sealed class MacTerminalPaths : ITerminalSessionPaths
{
    private readonly LaunchAdmission _launch;
    private bool _disposed;

    private MacTerminalPaths(LaunchAdmission launch, string left, string right, string journals, string scratch, string? notice)
    {
        _launch = launch;
        Left = left;
        Right = right;
        Journals = journals;
        Scratch = scratch;
        StartupNotice = notice;
    }

    public string Left { get; }
    public string Right { get; }
    public string Journals { get; }
    public LinuxHeldJournalDirectory? HeldJournals => null;
    public string Scratch { get; }
    public string ListingScratch => Scratch;
    public string HexRecoveryDirectory { get; private init; } = "";
    public AccountMutationCoordinator MutationOwner => _launch.MutationOwner;
    public string? StartupNotice { get; }

    public string? KeyOverridesPath { get; private init; }
    public string? WorkingSetsFile { get; private init; }
    public string? PromptHistoryPath { get; private init; }

    public void CompleteStartup() => _launch.ReleaseStartupClaim();

    /// <summary>Open after machine, census and account admission; an explicit data root must already be private.</summary>
    internal static MacTerminalPaths Open(LaunchAdmission launch, string? dataRoot, string left, string right,
        string? profile, string? notice)
    {
        ArgumentNullException.ThrowIfNull(launch);
        try
        {
            if (!OperatingSystem.IsMacOS() || ProcessAuthority.IsElevatedOrRoot)
                throw new IOException("The macOS terminal requires an ordinary macOS account, not root.");
            launch.VerifyStartupClaim();
            string source = RequireDirectory(left);
            string target = RequireDirectory(right);
            AppPaths state;
            if (dataRoot is null) state = AppPaths.Resolve(profile: profile);
            else
            {
                string root = UnixFiles.RealPath(Path.GetFullPath(dataRoot)) ??
                    throw new IOException("The terminal data root does not exist.");
                if (UnixFiles.Stat(root) is not { IsDirectory: true, IsLink: false } facts ||
                    facts.Owner != UnixPermissions.CurrentUserId || (facts.Mode & 0x3f) != 0)
                    throw new IOException("The terminal data root must already be an owned mode-0700 directory.");
                state = AppPaths.Resolve(profile: profile, dataRoot: root);
            }
            launch.VerifyStartupClaim();
            string scratch = Path.Join(state.ListingScratchDirectory, "terminal-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return new MacTerminalPaths(launch, source, target, state.JournalDirectory, scratch, notice)
            {
                KeyOverridesPath = Path.Join(state.SettingsDirectory, TerminalKeyOverrides.FileName),
                WorkingSetsFile = state.WorkingSetsFile,
                PromptHistoryPath = Path.Join(state.SettingsDirectory, TerminalPromptHistory.FileName),
                HexRecoveryDirectory = state.HexRecoveryDirectory,
            };
        }
        catch
        {
            launch.Dispose();
            throw;
        }
    }

    private static string RequireDirectory(string path)
    {
        // macOS reaches /tmp and /var through links; panels start from the resolved real folder.
        string full = UnixFiles.RealPath(Path.GetFullPath(path)) ?? throw new IOException("Choose an existing local directory for each panel.");
        if (RefusePath(full) is { } problem) throw new IOException(problem);
        if (UnixFiles.Stat(full) is not { IsDirectory: true, IsLink: false })
            throw new IOException("Choose an existing ordinary local directory for each panel.");
        return full;
    }

    public string? Refusal(string path) => RefusePath(path);

    public string? RefusalShown(string path) => RefuseShown(path);

    /// <summary>The refusal shown once, naming the link (review round 3, pages #10).</summary>
    internal static string? RefuseShown(string path) =>
        RefusePath(path, out string? shown) is { } words ? shown ?? TerminalText.Evidence(words) : null;

    private static string? RefusePath(string path) => RefusePath(path, out _);

    private static string? RefusePath(string path, out string? shown)
    {
        shown = null;
        if (!Path.IsPathFullyQualified(path) || PathUtil.HasAmbiguousUnixName(path))
            return "Use an absolute local path with unambiguous UTF-8 names.";
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return "The local path is invalid."; }
        // From the root towards the path: each folder is looked at once every folder above it is known not to be a link, so
        // no stat resolves a link. From the path upwards, the first stat resolved every link above it into the mount it
        // points to, which may have stopped answering while the check ran on the lane of the path's own (review round 4, #4).
        foreach (string part in TerminalLocalFacts.AncestorsFromRoot(full))
            if (UnixFiles.Stat(part) is { IsLink: true })
            {
                // Plain words, no path: a refusal is shown, and thrown, by callers that escape it again (H-17). Shown once,
                // it names the link as evidence, built here.
                shown = TerminalText.PathEvidence(part) + " is a symbolic link; panels open real folders only.";
                return "A folder on this path is a symbolic link; panels open real folders only.";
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
                Directory.Delete(Scratch);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
        finally
        {
            CompleteStartup();
            _launch.Dispose();
        }
    }
}
