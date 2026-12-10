using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.Platform;
using FileCat.Core.Tools;
using FileCat.Core.State;
using static FileCat.Platform.Windows.Native.NativeMethods;

namespace FileCat.Platform.Windows;

/// <summary>
/// Windows Shell integration without running third-party handlers on file content (AI-14): icons and
/// type names come from the extension only (SHGFI_USEFILEATTRIBUTES), and nothing here parses files.
/// </summary>
public sealed unsafe class WindowsShellServices : PortableShellServices
{
    public override void Open(string path)
    {
        if (ProcessAuthority.IsElevatedOrRoot)
            throw new IOException("System file associations are unavailable while FileCat runs as administrator. Reopen it without elevation.");
        // The OS applies its normal security prompts (e.g. Mark-of-the-Web warnings) when opening.
        var psi = new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty };
        Process.Start(psi)?.Dispose();
    }

    public override void Reveal(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        if (SHParseDisplayName(trimmed, 0, out var pidl, 0, out _) == 0 && pidl != 0)
        {
            try
            {
                if (SHOpenFolderAndSelectItems(pidl, 0, null, 0) == 0) return;
            }
            finally
            {
                CoTaskMemFree(pidl);
            }
        }
        var psi = RevealStartInfo(path);
        Process.Start(psi)?.Dispose();
    }

    internal static ProcessStartInfo RevealStartInfo(string path)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            UseShellExecute = false,
        };
        start.ArgumentList.Add("/select," + Path.TrimEndingDirectorySeparator(path));
        return start;
    }

    public override bool ShowProperties(string path, nint owner = 0)
    {
        var verb = Marshal.StringToHGlobalUni("properties");
        var file = Marshal.StringToHGlobalUni(path);
        try
        {
            var info = new SHELLEXECUTEINFOW
            {
                cbSize = sizeof(SHELLEXECUTEINFOW),
                fMask = SEE_MASK_INVOKEIDLIST | SEE_MASK_FLAG_NO_UI,
                hwnd = owner,
                lpVerb = verb,
                lpFile = file,
                nShow = 1,
            };
            return ShellExecuteEx(ref info);
        }
        finally
        {
            Marshal.FreeHGlobal(verb);
            Marshal.FreeHGlobal(file);
        }
    }

    public override bool TryGetTypeIcon(string name, bool isDirectory, int size, out int width, out int height, out byte[] bgra)
    {
        width = height = 0;
        bgra = [];
        var info = new SHFILEINFOW();
        uint attrs = isDirectory ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
        var r = SHGetFileInfo(WindowsIcons.TypeProbe(name), attrs, ref info, (uint)sizeof(SHFILEINFOW), SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES);
        if (r == 0 || info.hIcon == 0) return false;
        try
        {
            return IconToBgra(info.hIcon, out width, out height, out bgra);
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    }

    private static bool IconToBgra(nint hIcon, out int width, out int height, out byte[] bgra)
    {
        width = height = 0;
        bgra = [];
        if (!GetIconInfo(hIcon, out var ii)) return false;
        try
        {
            if (ii.hbmColor == 0) return false;
            BITMAP bm;
            if (GetObject(ii.hbmColor, sizeof(BITMAP), &bm) == 0) return false;
            int w = bm.bmWidth, h = bm.bmHeight;
            var pixels = new byte[w * h * 4];
            var header = new BITMAPINFOHEADER { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            var hdc = GetDC(0);
            try
            {
                fixed (byte* p = pixels)
                {
                    if (GetDIBits(hdc, ii.hbmColor, 0, (uint)h, p, &header, 0) == 0) return false;
                }
                bool hasAlpha = false;
                for (int i = 3; i < pixels.Length; i += 4)
                {
                    if (pixels[i] != 0) { hasAlpha = true; break; }
                }
                if (!hasAlpha && ii.hbmMask != 0)
                {
                    var mask = new byte[w * h * 4];
                    var mh = new BITMAPINFOHEADER { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
                    fixed (byte* m = mask)
                    {
                        GetDIBits(hdc, ii.hbmMask, 0, (uint)h, m, &mh, 0);
                    }
                    for (int i = 0; i < w * h; i++) pixels[i * 4 + 3] = mask[i * 4] == 0 ? (byte)255 : (byte)0;
                }
            }
            finally
            {
                ReleaseDC(0, hdc);
            }
            width = w;
            height = h;
            bgra = pixels;
            return true;
        }
        finally
        {
            if (ii.hbmColor != 0) DeleteObject(ii.hbmColor);
            if (ii.hbmMask != 0) DeleteObject(ii.hbmMask);
        }
    }

    public override string? GetTypeName(string name, bool isDirectory)
    {
        var info = new SHFILEINFOW();
        uint attrs = isDirectory ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
        if (SHGetFileInfo(WindowsIcons.TypeProbe(name), attrs, ref info, (uint)sizeof(SHFILEINFOW), SHGFI_TYPENAME | SHGFI_USEFILEATTRIBUTES) == 0) return base.GetTypeName(name, isDirectory);
        return new string(info.szTypeName);
    }

    /// <summary>
    /// "auto" as it stands on this computer, for Open terminal: Windows Terminal when installed (it opens the user's
    /// default profile, PowerShell unless they chose otherwise), else PowerShell 7, else Windows PowerShell.
    /// </summary>
    public static string ResolveShell(string shell) => ResolveShell(shell, TerminalPrograms.Current);

    internal static string ResolveShell(string shell, TerminalPrograms programs) => shell != "auto" ? shell
        : programs.RegisteredTerminal is not null ? "wt"
        : programs.SystemPowerShell7 is not null ? "pwsh"
        : "powershell";

    /// <summary>The terminal programs on this computer, as the terminal commands find them; tests stand in their own.</summary>
    internal sealed record TerminalPrograms(string? RegisteredTerminal, string? SystemPowerShell7, Func<string, string, string> Installed)
    {
        internal static TerminalPrograms Current => new(AutomaticWindowsTerminal, WindowsShellServices.SystemPowerShell7, WindowsShellServices.Installed);
    }

    /// <summary>System32's command processor, by full path (a bare name would be looked for in the current directory first, I16).</summary>
    internal static string SystemCommandProcessor => Path.Combine(Environment.SystemDirectory, "cmd.exe");

    /// <summary>
    /// cmd.exe's command line for the desktop command line (H-19), on every route: no AutoRun commands (/D); no delayed
    /// expansion whatever the Registry says, also for what the user types next in that window (/V:OFF); and /S, so cmd.exe
    /// removes only the quotes added around the line, never its old rule's first and last quote of a line that holds more.
    /// </summary>
    internal static string CommandProcessorArguments(string command) => "/D /V:OFF /S /K \"" + command + "\"";

    /// <summary>
    /// cmd.exe refuses a network (UNC) or \\?\ current directory and runs in C:\Windows instead, where a typed relative
    /// command such as <c>del *.tmp</c> would act (H-19): such a folder is refused wherever cmd.exe would start in it.
    /// </summary>
    private static void RefuseCommandProcessorFolder(string directory)
    {
        if (directory.StartsWith(@"\\", StringComparison.Ordinal) || directory.StartsWith("//", StringComparison.Ordinal))
            throw new IOException($"cmd.exe does not run in a network (UNC) or \\\\?\\ folder such as \"{directory}\": it would run in C:\\Windows instead. " +
                "Use a mapped network drive, or choose powershell or pwsh as the terminal in Settings.");
    }

    /// <summary>Windows PowerShell where Windows keeps it: started by bare name it would be looked for in the current directory first (I16).</summary>
    internal static string WindowsPowerShell => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    /// <summary>The conventional protected PowerShell 7 installation used only for automatic selection.</summary>
    internal static string? SystemPowerShell7
    {
        get
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");
            return File.Exists(path) ? path : null;
        }
    }

    /// <summary>Automatic terminal choice uses a registered package, not an executable from PATH.</summary>
    internal static string? AutomaticWindowsTerminal => WindowsTerminalPackages.FindExecutable();

    /// <summary>
    /// wt.exe's arguments for the command line under the "wt" setting: the folder, then System32's command processor (even
    /// when the working folder is writable) with <see cref="CommandProcessorArguments"/>. Windows Terminal quotes an
    /// argument again only where it holds a space, so a line without one goes in its own quotes; whether Windows Terminal
    /// gives back exactly this is <see cref="WindowsTerminalCommandLine.CommandProblem"/>'s question.
    /// </summary>
    internal static string WindowsTerminalCommandArguments(string directory, string command) =>
        "-d " + WindowsTerminalCommandLine.QuoteArgument(directory) + " " + WindowsTerminalCommandLine.QuoteArgument(SystemCommandProcessor) +
        " /D /V:OFF /S /K " + WindowsTerminalCommandLine.QuoteArgument(command.Contains(' ', StringComparison.Ordinal) ? command : "\"" + command + "\"");

    /// <summary>A program found by full path, or the error starting a missing one would give (never a bare name, I16).</summary>
    private static string Installed(string exe, string what) =>
        FindOnPath(exe) ?? throw new System.ComponentModel.Win32Exception(2, $"{what} ({exe}) was not found on this computer.");

    private IReadOnlyList<Core.FileSystem.CloudSyncRoot>? _cloudSyncRoots;

    /// <summary>
    /// The Cloud Files sync roots registered for this user (HKLM\…\Explorer\SyncRootManager\{id}\UserSyncRoots\{SID}),
    /// with the name their provider shows: OneDrive, Dropbox, iCloud Drive and the rest, read from the registry alone.
    /// </summary>
    public override IReadOnlyList<Core.FileSystem.CloudSyncRoot> CloudSyncRoots => _cloudSyncRoots ??= ReadCloudSyncRoots();

    private static List<Core.FileSystem.CloudSyncRoot> ReadCloudSyncRoots()
    {
        var roots = new List<Core.FileSystem.CloudSyncRoot>();
        try
        {
            string? sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
            using var manager = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");
            if (sid is null || manager is null) return roots;
            foreach (string id in manager.GetSubKeyNames())
            {
                using var root = manager.OpenSubKey(id);
                using var users = root?.OpenSubKey("UserSyncRoots");
                if (users?.GetValue(sid) is not string path || !Path.IsPathFullyQualified(path)) continue;
                // "OneDrive - Personal"; else the provider's id up to its first '!' ("Dropbox!S-1-…!dbid:…").
                string name = root!.GetValue("DisplayNameResource") as string is { Length: > 0 } shown && !shown.StartsWith('@') ? shown : id.Split('!')[0];
                roots.Add(new(name, path.TrimEnd('\\')));
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return roots;
    }

    public override bool CanOpenRecycleBin => true;

    /// <summary>Each fixed drive's bin, as the Shell counts it: removable and network drives are not asked, so nothing spins up or connects.</summary>
    public override bool? RecycleBinHasItems()
    {
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed) continue;
                if (QueryRecycleBin(drive.RootDirectory.FullName, out long items) == 0 && items > 0) return true;
            }
            return false;
        }
        catch (IOException) { return null; }
    }

    /// <summary>One drive's bin as the Shell counts it: its HRESULT, and the items in it.</summary>
    internal static int QueryRecycleBin(string root, out long items)
    {
        var info = new SHQUERYRBINFO { cbSize = sizeof(SHQUERYRBINFO) };
        int hr = SHQueryRecycleBinW(root, ref info);
        items = info.i64NumItems;
        return hr;
    }

    /// <summary>Explorer's Recycle Bin, Explorer started by its full path (never a bare name, I16).</summary>
    public override void OpenRecycleBin()
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            UseShellExecute = false,
            Arguments = "shell:RecycleBinFolder",
        };
        Process.Start(psi)?.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string rootPath, ref SHQUERYRBINFO info);

    public override void OpenTerminal(string directory, string shell)
    {
        RefuseElevatedTerminal();
        Process.Start(OpenTerminalStartInfo(directory, shell, TerminalPrograms.Current))?.Dispose();
    }

    /// <summary>How Open terminal starts in <paramref name="directory"/>, or an <see cref="IOException"/> saying why it does not (H-19).</summary>
    internal static ProcessStartInfo OpenTerminalStartInfo(string directory, string shell, TerminalPrograms programs)
    {
        ProcessStartInfo psi;
        switch (ResolveShell(shell, programs))
        {
            case "powershell":
                psi = new ProcessStartInfo(WindowsPowerShell) { ArgumentList = { "-NoExit", "-NoLogo", "-NoProfile" } };
                break;
            case "pwsh":
                psi = new ProcessStartInfo(shell == "auto"
                    ? programs.SystemPowerShell7 ?? throw new System.ComponentModel.Win32Exception(2, "The system PowerShell 7 installation disappeared.")
                    : programs.Installed("pwsh.exe", "PowerShell 7")) { ArgumentList = { "-NoExit", "-NoLogo", "-NoProfile" } };
                break;
            case "wt":
                // Windows Terminal parses its command line again: a ';' in the folder would start another command there.
                string arguments = "-d " + WindowsTerminalCommandLine.QuoteArgument(directory);
                if (WindowsTerminalCommandLine.FolderProblem(directory, arguments) is { } problem)
                    throw new IOException(problem + ". Choose cmd, powershell or pwsh as the terminal in Settings to open it.");
                psi = new ProcessStartInfo(shell == "auto"
                    ? programs.RegisteredTerminal ?? throw new System.ComponentModel.Win32Exception(2, "The registered Windows Terminal package disappeared.")
                    : programs.Installed("wt.exe", "Windows Terminal")) { Arguments = arguments };
                break;
            default:
                RefuseCommandProcessorFolder(directory);
                psi = new ProcessStartInfo(SystemCommandProcessor) { ArgumentList = { "/D" } };
                break;
        }
        psi.WorkingDirectory = directory;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = false;
        return psi;
    }

    public override void RunInTerminal(string directory, string command, string shell)
    {
        RefuseElevatedTerminal();
        Process.Start(CommandLineStartInfo(directory, command, shell, TerminalPrograms.Current))?.Dispose();
    }

    /// <summary>
    /// How the desktop command line starts <paramref name="command"/> in <paramref name="directory"/>, or an
    /// <see cref="IOException"/> saying why it does not (H-19). A typed line is cmd.exe's language: "auto" and "cmd"
    /// start System32's cmd.exe directly, which Windows' default-terminal setting hosts in Windows Terminal where the user
    /// chose that; "wt" passes the line through wt.exe only where Windows Terminal's parsing gives it back unchanged;
    /// "powershell" and "pwsh" run it in PowerShell.
    /// </summary>
    internal static ProcessStartInfo CommandLineStartInfo(string directory, string command, string shell, TerminalPrograms programs)
    {
        ProcessStartInfo psi;
        switch (shell)
        {
            case "powershell":
            case "pwsh":
                // -EncodedCommand avoids every layer of command-line quoting for the user's text.
                var exe = shell == "pwsh" ? programs.Installed("pwsh.exe", "PowerShell 7") : WindowsPowerShell;
                var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
                psi = new ProcessStartInfo(exe) { Arguments = "-NoExit -NoLogo -NoProfile -EncodedCommand " + encoded };
                break;
            case "wt":
                RefuseCommandProcessorFolder(directory);
                string arguments = WindowsTerminalCommandArguments(directory, command);
                if (WindowsTerminalCommandLine.CommandProblem(directory, arguments, SystemCommandProcessor, CommandProcessorArguments(command)) is { } problem)
                    throw new IOException(problem + ". Choose \"auto\" or \"cmd\" as the terminal in Settings to run the line in cmd.exe directly.");
                psi = new ProcessStartInfo(programs.Installed("wt.exe", "Windows Terminal")) { Arguments = arguments };
                break;
            default:
                RefuseCommandProcessorFolder(directory);
                psi = new ProcessStartInfo(SystemCommandProcessor) { Arguments = CommandProcessorArguments(command) };
                break;
        }
        psi.WorkingDirectory = directory;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = false;
        return psi;
    }

    private static void RefuseElevatedTerminal()
    {
        if (ProcessAuthority.IsElevatedOrRoot)
            throw new IOException("Terminals are unavailable while FileCat runs as administrator. Reopen it without elevation.");
    }

    public override void SetKeepAwake(bool keepAwake) =>
        SetThreadExecutionState(keepAwake ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED : ES_CONTINUOUS);

    public override void SetShutdownBlock(nint owner, string? reason)
    {
        if (owner == 0) return;
        if (reason is null) ShutdownBlockReasonDestroy(owner);
        else ShutdownBlockReasonCreate(owner, reason);
    }

    /// <summary>
    /// A high-integrity token, as every other refusal of the security plan decides it (review finding R-M12): an elevated
    /// Backup Operators member has one without Administrators membership, and a user-configured tool must not run there
    /// either. The one decision of <see cref="ProcessAuthority.IsElevatedOrRoot"/> (I655).
    /// </summary>
    public override bool IsElevated => ProcessAuthority.IsElevatedOrRoot;

    private ProcessAccount? _account;

    /// <summary>
    /// The process token's account and rights: elevated (UAC's full token, the built-in Administrator, SYSTEM), an
    /// administrator's filtered token (UAC's "limited" elevation type: not elevated), or a standard user. A local
    /// account is named alone; a domain account, or NT AUTHORITY's, with its domain.
    /// </summary>
    public override ProcessAccount Account => _account ??= ReadAccount();

    private static ProcessAccount ReadAccount()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        string name = identity.Name;
        int slash = name.IndexOf('\\');
        if (slash > 0 && string.Equals(name[..slash], Environment.MachineName, StringComparison.OrdinalIgnoreCase)) name = name[(slash + 1)..];
        int type = 0;
        bool limited = GetTokenInformation(identity.Token, 18 /* TokenElevationType */, &type, sizeof(int), out _) && type == 3 /* TokenElevationTypeLimited */;
        var rights = Environment.IsPrivilegedProcess ? AccountRights.Elevated : limited ? AccountRights.AdministratorNotElevated : AccountRights.Standard;
        return new ProcessAccount(name, rights);
    }

    public override string ToUncPath(string path)
    {
        if (path.Length >= 2 && path[1] == ':' && WindowsNetwork.GetRemoteName(path[..2]) is { } unc)
            return unc.TrimEnd('\\') + path[2..];
        return path;
    }

    public override string? ConnectNetworkDrive(nint owner) => WindowsNetwork.ShowConnectDriveDialog(owner);

    public override string? DisconnectNetworkDrive(nint owner) => WindowsNetwork.ShowDisconnectDriveDialog(owner);

    public override string? SignIn(string server, nint owner) => WindowsNetwork.ConnectInteractive(server, owner);

    /// <summary>A program by full path from PATH's absolute entries (a relative one would follow the current directory, I16).</summary>
    internal static string? FindOnPath(string exe, string? pathVariable = null)
    {
        var path = pathVariable ?? Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var entry in path.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string dir = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(dir)) continue;
            try
            {
                var candidate = Path.Combine(dir, exe);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", exe);
        return File.Exists(local) ? local : null;
    }

    internal static string QuoteForDisplay(string s) => ShellQuoting.QuoteCmd(s);
}
