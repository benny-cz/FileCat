using System.Diagnostics;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Core.Platform;

/// <summary>
/// Desktop integration an OS adapter provides (plan §8.2). Every method must be safe to call from the UI
/// thread only when documented as non-blocking; others are called from background threads.
/// </summary>
public interface IShellServices
{
    /// <summary>Opens a file or folder through the OS association, with its normal security prompts.</summary>
    void Open(string path);

    /// <summary>
    /// What a request that was handed to the desktop came back with after its call had returned: a sentence, raised on a
    /// worker. Only adapters whose calls do not wait for the desktop raise it (the Flatpak's portals).
    /// </summary>
    event Action<LocalizedText>? RequestFailed { add { } remove { } }

    /// <summary>Optional one-time selection of an application registered with the desktop.</summary>
    IFileApplications? FileApplications => null;

    /// <summary>Whether the desktop asks in a window of its own which program opens a file: <see cref="OpenAsking"/>.</summary>
    bool AsksForProgram => false;

    /// <summary>Opens a file with the program the person chooses in the desktop's window.</summary>
    void OpenAsking(string path) => throw new PlatformNotSupportedException();

    /// <summary>Opens the OS file manager with the item selected.</summary>
    void Reveal(string path);

    /// <summary>Shows the OS properties dialog, where one exists, owned by the invoking window.</summary>
    bool ShowProperties(string path, nint owner = 0);

    /// <summary>Extension-only icon as 32-bit BGRA pixels (never reads the file; SHGFI_USEFILEATTRIBUTES).</summary>
    bool TryGetTypeIcon(string name, bool isDirectory, int size, out int width, out int height, out byte[] bgra);

    /// <summary>Human-readable type ("Text Document") from the extension only.</summary>
    string? GetTypeName(string name, bool isDirectory);

    /// <summary>Opens a terminal window in a directory.</summary>
    void OpenTerminal(string directory, string shell);

    /// <summary>
    /// Runs a user-typed command in the configured shell in a visible terminal (plan §14.2). The command is
    /// the user's own text in explicit shell mode; FileCat never builds it from file names implicitly.
    /// </summary>
    void RunInTerminal(string directory, string command, string shell);

    /// <summary>Keeps the system awake while jobs run (optional setting).</summary>
    void SetKeepAwake(bool keepAwake);

    /// <summary>Names running work when the user signs out or shuts down (null clears it).</summary>
    void SetShutdownBlock(nint owner, string? reason);

    /// <summary>True when FileCat runs with administrator rights (worth a warning: plan §13).</summary>
    bool IsElevated { get; }

    /// <summary>The account FileCat runs as and its rights (the window title says them).</summary>
    ProcessAccount Account { get; }

    /// <summary>UNC form of a path on a mapped network drive; other paths are returned unchanged.</summary>
    string ToUncPath(string path);

    /// <summary>Shows the OS "map network drive" dialog; returns an error or null.</summary>
    LocalizedText? ConnectNetworkDrive(nint owner);

    /// <summary>Shows the OS "disconnect network drive" dialog; returns an error or null.</summary>
    LocalizedText? DisconnectNetworkDrive(nint owner);

    /// <summary>Prompts for credentials for a server through the OS networking UI; returns an error or null.</summary>
    LocalizedText? SignIn(string server, nint owner);

    /// <summary>
    /// Where cloud storage providers (OneDrive, Dropbox, iCloud Drive, …) keep their files on this computer, as the OS
    /// registers them; none where it registers none. Read once and kept: cheap to ask while drawing.
    /// </summary>
    IReadOnlyList<FileSystem.CloudSyncRoot> CloudSyncRoots { get; }

    /// <summary>
    /// Whether the system's own recycle bin window can be opened: Windows' Recycle Bin, where deleted items are restored or
    /// removed for good (only it knows how to put them back where they were).
    /// </summary>
    bool CanOpenRecycleBin { get; }

    /// <summary>Whether the recycle bin holds anything, as far as the system says without reaching removable or network drives; null where unknown.</summary>
    bool? RecycleBinHasItems();

    /// <summary>Opens the system's own recycle bin window.</summary>
    void OpenRecycleBin();
}

/// <summary>Portable fallback using xdg-open / open.</summary>
public class PortableShellServices : IShellServices
{
    public virtual event Action<LocalizedText>? RequestFailed { add { } remove { } }

    public virtual bool AsksForProgram => false;

    public virtual void OpenAsking(string path) => throw new PlatformNotSupportedException();

    public virtual IFileApplications? FileApplications { get; } = OperatingSystem.IsLinux() ? new LinuxFileApplications()
        : OperatingSystem.IsMacOS() ? new MacFileApplications() : null;

    public virtual void Open(string path)
    {
        RefuseElevated(PlatformMsg.SystemFileAssociationsUnavailableWhileFileCatText);
        // l10n: technical (the system's own opener)
        var opener = OperatingSystem.IsMacOS() ? "open" : "xdg-open";
        StartSystem(opener, path);
    }

    public virtual void Reveal(string path)
    {
        if (OperatingSystem.IsMacOS()) StartSystem("open", "-R", path);
        else
        {
            // xdg-open picks the file manager from the user's associations, as it picks any program.
            RefuseElevated(PlatformMsg.SystemFileAssociationsUnavailableWhileFileCatText);
            StartSystem("xdg-open", Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path);
        }
    }

    /// <summary>
    /// Root starts no program that per-user configuration chooses (I655), as an administrator window does not (Windows'
    /// shell services): xdg-open's and open's associations, $TERMINAL and the shell's start-up files are found through
    /// HOME and XDG_CONFIG_HOME, which sudo -E (and sudo where its configuration keeps HOME) leaves as the caller's.
    /// </summary>
    private void RefuseElevated(Func<ElevatedAccount, LocalizedText> refusal)
    {
        if (IsElevated) throw Fault.New<IOException>(refusal(ProcessAuthority.Account));
    }

    public virtual bool ShowProperties(string path, nint owner = 0) => false;

    public virtual bool TryGetTypeIcon(string name, bool isDirectory, int size, out int width, out int height, out byte[] bgra)
    {
        width = height = 0;
        bgra = [];
        return false;
    }

    public virtual string? GetTypeName(string name, bool isDirectory) =>
        isDirectory ? PlatformMsg.TypeFolder
        : NameParts.GetExtension(name) is { Length: > 0 } ext ? PlatformMsg.TypeNamedFile(ext.ToUpperInvariant()) : PlatformMsg.TypeFile;

    /// <summary>
    /// Linux terminals FileCat knows, in the order it tries them: $TERMINAL first; then the system's default terminal
    /// (Debian's x-terminal-emulator) through the program behind it with that program's own folder option, when FileCat
    /// knows the program, because a single-instance terminal opens in the home folder whatever folder it was started in
    /// (Ptyxis on Ubuntu 26.04); then x-terminal-emulator itself and the common desktops' own terminals, GNOME Console
    /// among them (Arch and NixOS have no x-terminal-emulator). Each knows how to start in a folder and run a command.
    /// </summary>
    [return: Technical]
    internal static IEnumerable<(string Exe, string[] Open, string[] Run, bool System)> LinuxTerminals(
        string directory, string script, string? preferred, string? defaultTerminal)
    {
        // The terminal resolves -e's program itself. Keep the implicit command shell out of a writable PATH.
        // l10n: technical (the system's shell and its option)
        string[] sh = ["/bin/sh", "-c", script];
        if (preferred is { Length: > 0 }) yield return (preferred, [], ["-e", .. sh], false);
        var known = KnownLinuxTerminals(directory, sh).ToList();
        int behindDefault = defaultTerminal is null ? -1 : known.FindIndex(t => t.Exe == defaultTerminal);
        if (behindDefault >= 0) yield return known[behindDefault];
        yield return ("x-terminal-emulator", [], ["-e", .. sh], true);
        foreach (var terminal in known) yield return terminal;
    }

    /// <summary>
    /// The program Debian's x-terminal-emulator stands for ("ptyxis", or "gnome-terminal" for its wrapper), from the
    /// final target of its links; null where there is none.
    /// </summary>
    internal static string? DefaultTerminalName(Func<string, string?> finalTarget)
    {
        if (finalTarget("/usr/bin/x-terminal-emulator") is not { Length: > 0 } target) return null;
        string name = Path.GetFileName(target);
        return name.EndsWith(".wrapper", StringComparison.Ordinal) ? name[..^".wrapper".Length] : name;
    }

    private static string? FinalLinkTarget(string path)
    {
        try { return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    [return: Technical]
    private static IEnumerable<(string Exe, string[] Open, string[] Run, bool System)> KnownLinuxTerminals(string directory, string[] sh)
    {
        yield return ("ptyxis", ["--new-window", "--working-directory=" + directory], ["--new-window", "--working-directory=" + directory, "--", .. sh], true);
        yield return ("kgx", ["--working-directory=" + directory], ["--working-directory=" + directory, "--", .. sh], true);
        yield return ("gnome-terminal", ["--working-directory=" + directory], ["--working-directory=" + directory, "--", .. sh], true);
        yield return ("konsole", ["--workdir", directory], ["--workdir", directory, "-e", .. sh], true);
        yield return ("xfce4-terminal", ["--working-directory=" + directory], ["--working-directory=" + directory, "-x", .. sh], true);
        yield return ("mate-terminal", ["--working-directory=" + directory], ["--working-directory=" + directory, "-x", .. sh], true);
        yield return ("kitty", ["--directory", directory], ["--directory", directory, .. sh], true);
        yield return ("alacritty", ["--working-directory", directory], ["--working-directory", directory, "-e", .. sh], true);
        yield return ("wezterm", ["start", "--cwd", directory], ["start", "--cwd", directory, "--", .. sh], true);
        yield return ("foot", ["--working-directory=" + directory], ["--working-directory=" + directory, .. sh], true);
        yield return ("xterm", [], ["-e", .. sh], true);
    }

    /// <summary>Starts the first Linux terminal that exists; false when none does.</summary>
    private static bool StartLinuxTerminal(string directory, [Technical] string? script)
    {
        foreach (var (exe, open, run, system) in LinuxTerminals(directory, script ?? string.Empty,
                     Environment.GetEnvironmentVariable("TERMINAL"), DefaultTerminalName(FinalLinkTarget)))
        {
            try
            {
                var psi = new ProcessStartInfo(system ? ResolveSystemTool(exe) : Resolve(exe)) { WorkingDirectory = directory, UseShellExecute = false };
                foreach (var a in script is null ? open : run) psi.ArgumentList.Add(a);
                Process.Start(psi)?.Dispose();
                return true;
            }
            catch (System.ComponentModel.Win32Exception) { } // not installed: try the next one
        }
        return false;
    }

    public virtual void OpenTerminal(string directory, string shell)
    {
        RefuseElevated(PlatformMsg.TerminalsUnavailableWhileFileCatRunsText);
        if (OperatingSystem.IsMacOS()) StartSystem("open", "-a", "Terminal", directory);
        else if (!StartLinuxTerminal(directory, null))
            throw Fault.New<FileNotFoundException>(PlatformMsg.NoTerminalFoundSetTerminalEnvironmentText);
    }

    public virtual void RunInTerminal(string directory, string command, string shell)
    {
        RefuseElevated(PlatformMsg.TerminalsUnavailableWhileFileCatRunsText);
        // A relative inherited SHELL would be another implicit PATH lookup after the command finishes.
        // l10n: technical (commands of the shell and of AppleScript)
        var script = command + "; case \"${SHELL:-}\" in /*) exec \"$SHELL\";; *) exec /bin/sh;; esac";
        if (OperatingSystem.IsMacOS())
        {
            // l10n: technical (commands of the shell and of AppleScript)
            var escaped = ("cd " + Tools.ShellQuoting.QuotePosix(directory) + " && " + command).Replace("\\", "\\\\").Replace("\"", "\\\"");
            StartSystem("osascript", "-e", $"tell application \"Terminal\" to do script \"{escaped}\"");
            return;
        }
        if (!StartLinuxTerminal(directory, script))
            throw Fault.New<FileNotFoundException>(PlatformMsg.NoTerminalFoundSetTerminalEnvironmentText);
    }

    private readonly object _awakeLock = new();
    private Process? _awake;

    /// <summary>macOS: caffeinate for as long as FileCat runs work; Linux: a systemd sleep inhibitor. Best effort.</summary>
    public virtual void SetKeepAwake(bool keepAwake)
    {
        lock (_awakeLock)
        {
            if (!keepAwake)
            {
                try { _awake?.Kill(); } catch (InvalidOperationException) { }
                _awake?.Dispose();
                _awake = null;
                return;
            }
            if (_awake is { HasExited: false }) return;
            // This automatic launch uses only the OS tool directories. A PATH entry can be an absolute writable
            // directory, and systemd-inhibit also resolves its child command through the inherited PATH (I16).
            // l10n: technical (the folders of the system's own tools)
            static string? SystemTool([Technical] string name) => new[] { "/usr/bin", "/bin" }
                .Select(dir => Path.Combine(dir, name)).FirstOrDefault(File.Exists);
            bool mac = OperatingSystem.IsMacOS();
            if (SystemTool(mac ? "caffeinate" : "systemd-inhibit") is not { } tool) return;
            string? sleep = mac ? null : SystemTool("sleep");
            if (!mac && sleep is null) return;
            var psi = mac
                ? new ProcessStartInfo(tool, ["-i", "-w", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)])
                : new ProcessStartInfo(tool, ["--what=idle:sleep", "--who=FileCat", "--why=File operations are running", "--mode=block", sleep!, "infinity"]);
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            try { _awake = Process.Start(psi); }
            catch (System.ComponentModel.Win32Exception) { _awake = null; }
        }
    }

    public virtual void SetShutdownBlock(nint owner, string? reason) { }

    /// <summary>
    /// Root on Linux and macOS: an effective user ID of 0, whatever the account is called (review finding R-M12). The one
    /// decision Core makes without a shell as well (<see cref="ProcessAuthority.IsElevatedOrRoot"/>, I655).
    /// </summary>
    public virtual bool IsElevated => ProcessAuthority.IsElevatedOrRoot;

    public virtual ProcessAccount Account => ProcessAccount.FromEnvironment();

    public virtual string ToUncPath(string path) => path;

    public virtual IReadOnlyList<FileSystem.CloudSyncRoot> CloudSyncRoots => [];

    public virtual bool CanOpenRecycleBin => false;

    public virtual bool? RecycleBinHasItems() => null;

    public virtual void OpenRecycleBin() => throw Fault.New<PlatformNotSupportedException>(PlatformMsg.ThisSystemHasNoRecycleBinText);

    public virtual LocalizedText? ConnectNetworkDrive(nint owner) => PlatformMsg.ConnectNetworkDriveText;

    public virtual LocalizedText? DisconnectNetworkDrive(nint owner) => PlatformMsg.DisconnectNetworkDriveText;

    public virtual LocalizedText? SignIn(string server, nint owner) => PlatformMsg.SignInText;

    protected static void Start(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(Resolve(exe)) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process.Start(psi)?.Dispose();
    }

    private static void StartSystem([Technical] string exe, [Technical] params string[] args)
    {
        var psi = new ProcessStartInfo(ResolveSystemTool(exe)) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process.Start(psi)?.Dispose();
    }

    /// <summary>
    /// An explicitly chosen program by full path, from PATH's absolute entries and the usual folders. Automatic
    /// desktop helpers use ResolveSystemTool instead; a bare name would search the current directory first (I16).
    /// </summary>
    internal static string Resolve(string exe) =>
        Path.IsPathFullyQualified(exe) ? exe
        : Network.SmbTools.Find(exe) ?? throw Fault.Attach(new System.ComponentModel.Win32Exception(2, PlatformMsg.ProgramExeNotFound(exe)), PlatformMsg.ProgramExeNotFoundText(exe));

    /// <summary>Where implicit desktop helpers come from: <see cref="SystemPrograms.Directories"/>.</summary>
    internal static IReadOnlyList<string> SystemToolDirectories => SystemPrograms.Directories;

    /// <summary>Implicit desktop helpers must come from OS tool directories, not an absolute but writable PATH entry.</summary>
    internal static string ResolveSystemTool([Technical] string exe) =>
        !Path.IsPathFullyQualified(exe) && SystemPrograms.Find(exe) is { } found
            ? found
            : throw Fault.Attach(new System.ComponentModel.Win32Exception(2, PlatformMsg.SystemProgramExeNotFound(exe)), PlatformMsg.SystemProgramExeNotFoundText(exe));
}
