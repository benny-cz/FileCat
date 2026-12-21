using System.Diagnostics;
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

    /// <summary>Optional one-time selection of an application registered with the desktop.</summary>
    IFileApplications? FileApplications => null;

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
    string? ConnectNetworkDrive(nint owner);

    /// <summary>Shows the OS "disconnect network drive" dialog; returns an error or null.</summary>
    string? DisconnectNetworkDrive(nint owner);

    /// <summary>Prompts for credentials for a server through the OS networking UI; returns an error or null.</summary>
    string? SignIn(string server, nint owner);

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
    public virtual IFileApplications? FileApplications { get; } = OperatingSystem.IsLinux() ? new LinuxFileApplications()
        : OperatingSystem.IsMacOS() ? new MacFileApplications() : null;

    public virtual void Open(string path)
    {
        RefuseElevated("System file associations");
        var opener = OperatingSystem.IsMacOS() ? "open" : "xdg-open";
        StartSystem(opener, path);
    }

    public virtual void Reveal(string path)
    {
        if (OperatingSystem.IsMacOS()) StartSystem("open", "-R", path);
        else
        {
            // xdg-open picks the file manager from the user's associations, as it picks any program.
            RefuseElevated("System file associations");
            StartSystem("xdg-open", Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path);
        }
    }

    /// <summary>
    /// Root starts no program that per-user configuration chooses (I655), as an administrator window does not (Windows'
    /// shell services): xdg-open's and open's associations, $TERMINAL and the shell's start-up files are found through
    /// HOME and XDG_CONFIG_HOME, which sudo -E (and sudo where its configuration keeps HOME) leaves as the caller's.
    /// </summary>
    private void RefuseElevated(string what)
    {
        if (IsElevated)
            throw new IOException($"{what} are unavailable while FileCat runs {ProcessAuthority.RunningAs}. {ProcessAuthority.UsualProcessAdvice}.");
    }

    public virtual bool ShowProperties(string path, nint owner = 0) => false;

    public virtual bool TryGetTypeIcon(string name, bool isDirectory, int size, out int width, out int height, out byte[] bgra)
    {
        width = height = 0;
        bgra = [];
        return false;
    }

    public virtual string? GetTypeName(string name, bool isDirectory) =>
        isDirectory ? "Folder" : NameParts.GetExtension(name) is { Length: > 0 } ext ? ext.ToUpperInvariant() + " file" : "File";

    /// <summary>
    /// Linux terminals FileCat knows, in the order it tries them: $TERMINAL first; then the system's default terminal
    /// (Debian's x-terminal-emulator) through the program behind it with that program's own folder option, when FileCat
    /// knows the program, because a single-instance terminal opens in the home folder whatever folder it was started in
    /// (Ptyxis on Ubuntu 26.04); then x-terminal-emulator itself and the common desktops' own terminals, GNOME Console
    /// among them (Arch and NixOS have no x-terminal-emulator). Each knows how to start in a folder and run a command.
    /// </summary>
    internal static IEnumerable<(string Exe, string[] Open, string[] Run, bool System)> LinuxTerminals(
        string directory, string script, string? preferred, string? defaultTerminal)
    {
        // The terminal resolves -e's program itself. Keep the implicit command shell out of a writable PATH.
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
    private static bool StartLinuxTerminal(string directory, string? script)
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
        RefuseElevated("Terminals");
        if (OperatingSystem.IsMacOS()) StartSystem("open", "-a", "Terminal", directory);
        else if (!StartLinuxTerminal(directory, null))
            throw new FileNotFoundException("No terminal was found. Set the TERMINAL environment variable to your terminal program.");
    }

    public virtual void RunInTerminal(string directory, string command, string shell)
    {
        RefuseElevated("Terminals");
        // A relative inherited SHELL would be another implicit PATH lookup after the command finishes.
        var script = command + "; case \"${SHELL:-}\" in /*) exec \"$SHELL\";; *) exec /bin/sh;; esac";
        if (OperatingSystem.IsMacOS())
        {
            var escaped = ("cd " + Tools.ShellQuoting.QuotePosix(directory) + " && " + command).Replace("\\", "\\\\").Replace("\"", "\\\"");
            StartSystem("osascript", "-e", $"tell application \"Terminal\" to do script \"{escaped}\"");
            return;
        }
        if (!StartLinuxTerminal(directory, script))
            throw new FileNotFoundException("No terminal was found. Set the TERMINAL environment variable to your terminal program.");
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
            static string? SystemTool(string name) => new[] { "/usr/bin", "/bin" }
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

    public virtual void OpenRecycleBin() => throw new PlatformNotSupportedException("This system has no recycle bin window FileCat can open.");

    public virtual string? ConnectNetworkDrive(nint owner) => "Mount network shares with your desktop's tools; they then appear under Computer.";

    public virtual string? DisconnectNetworkDrive(nint owner) => "Unmount network shares with your desktop's tools.";

    public virtual string? SignIn(string server, nint owner) => "Direct sign-in to servers is not available on this platform; mount the share first.";

    protected static void Start(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(Resolve(exe)) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process.Start(psi)?.Dispose();
    }

    private static void StartSystem(string exe, params string[] args)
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
        : Network.SmbTools.Find(exe) ?? throw new System.ComponentModel.Win32Exception(2, $"The program \"{exe}\" was not found.");

    /// <summary>Where implicit desktop helpers come from: <see cref="SystemPrograms.Directories"/>.</summary>
    internal static IReadOnlyList<string> SystemToolDirectories => SystemPrograms.Directories;

    /// <summary>Implicit desktop helpers must come from OS tool directories, not an absolute but writable PATH entry.</summary>
    internal static string ResolveSystemTool(string exe) =>
        !Path.IsPathFullyQualified(exe) && SystemPrograms.Find(exe) is { } found
            ? found
            : throw new System.ComponentModel.Win32Exception(2, $"The system program \"{exe}\" was not found.");
}
