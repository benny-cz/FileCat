using FileCat.Core.FileSystem;
using FileCat.Core.State;

namespace FileCat.Terminal;

/// <summary>Paired Linux and macOS command path. Every state or user-file write follows the installed launch admission.</summary>
internal static class InstalledTerminalEntry
{
    private static readonly TimeSpan OwnerWait = TimeSpan.FromSeconds(30);
    internal const string Usage = "filecat-tui [--left DIR] [--right DIR] [--profile NAME] [--data PRIVATE_DIR]\n" +
        "                   [--theme NAME] [--colors none|16|256|truecolor] [--choosedir FILE]\n" +
        "                   [--charset utf-8|ascii] [--elevated]";

    internal static string Help => OperatingSystem.IsMacOS()
        ? Usage + "\n" +
          "       filecat-tui --version | --help\n" +
          "Open two local panels in an interactive macOS terminal (Terminal.app, iTerm2). Defaults: current folder and home.\n" +
          "For root inspection run filecat-tui-admin from a protected installation; it starts --elevated.\n" +
          "Elevated mode has no file changes, worker, opener, shell, editor, saved profile or update check.\n" +
          "An explicit --data folder must already exist, be owned by this account and have mode 0700.\n" +
          "The machine launch guard is installed once with: sudo ./install-launch-guard.sh (beside filecat-tui).\n" +
          "In the panels F1 lists every key and F10 quits."
        : OperatingSystem.IsWindows()
        ? Usage + "\n" +
          "       filecat-tui --version | --help\n" +
          "Open two local panels in the Windows console (Windows Terminal or another console with virtual-terminal\n" +
          "support), as your ordinary account. Defaults: the current folder and your profile folder.\n" +
          "For read-only administrator inspection use the per-machine TUI Setup's filecat-tui-admin.exe.\n" +
          "The portable ZIP has no elevation entry; installed admin inspection uses private session state.\n" +
          "Elevated mode has no file changes, worker, opener, shell, editor, saved profile or update check.\n" +
          "An explicit --data folder must already exist on a local drive.\n" +
          "In the panels F1 lists every key and F10 quits. README.txt beside filecat-tui.exe says more."
        : Usage + "\n" +
          "       filecat-tui --version | --help\n" +
          "Open two local panels in an interactive Linux terminal. Defaults: current directory and home.\n" +
          "For root inspection run filecat-tui-admin from a protected installation; it starts --elevated.\n" +
          "Elevated mode has no file changes, worker, opener, shell, editor, saved profile or update check.\n" +
          "An explicit --data directory must already exist, be owned by this account and have mode 0700.\n" +
          "In the panels F1 lists every key and F10 quits. The packages install the manual page: man filecat-tui.";

    internal static int Run(string[] args, Action<ITerminalSessionPaths> run)
    {
        if (!TryParse(args, out var options))
        {
            Console.Error.WriteLine("filecat-tui: " + ParseProblem(args));
            Console.Error.WriteLine("usage: " + Usage);
            return 2;
        }
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        { Console.Error.WriteLine("filecat-tui: this paired local build supports Linux and macOS."); return 65; }
        if (options.Elevated && !ProcessAuthority.IsElevatedOrRoot)
        { Console.Error.WriteLine("filecat-tui: --elevated needs root; start it with sudo or a root shell."); return 65; }
        if (!options.Elevated && ProcessAuthority.IsElevatedOrRoot)
        { Console.Error.WriteLine("filecat-tui: root requires the explicit filecat-tui-admin launcher."); return 65; }
        if (options.Elevated && Environment.GetEnvironmentVariable("FILECAT_TUI_ELEVATED_BOOTSTRAP") != "1")
        { Console.Error.WriteLine("filecat-tui: start elevated inspection through filecat-tui-admin."); return 65; }
        if (options.Elevated && (options.Profile is not null || options.Data is not null ||
            TerminalShellIntegration.ChooseDirPath is not null || TerminalLookHost.ThemeOption is not null))
        { Console.Error.WriteLine("filecat-tui: --elevated starts with defaults and refuses --profile, --data, --choosedir and --theme."); return 2; }
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("filecat-tui requires an interactive terminal. For SSH, allocate a PTY with ssh -tt.");
            return 2;
        }
        if (Environment.GetEnvironmentVariable("TERM") is null or "" or "dumb")
        {
            Console.Error.WriteLine("filecat-tui: TERM is not set to a usable terminal type; set it for your terminal " +
                "(for example TERM=xterm-256color) and start again.");
            return 2;
        }
        string left = options.Left ?? Environment.CurrentDirectory;
        string home = options.Elevated ? string.Empty : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string right = options.Right ?? (options.Elevated || string.IsNullOrEmpty(home) ? left : home);
        try
        {
            Action waiting = () => Console.Error.WriteLine(
                "filecat-tui: another FileCat session is changing files for this account; waiting up to 30 seconds (Ctrl+C cancels).");
            if (OperatingSystem.IsMacOS())
            {
                if (options.Elevated)
                {
                    if (UnixPermissions.CurrentUserId != 0)
                        throw new IOException("Root's real and effective identities differ; the ordinary requester is not verified.");
                    using var elevatedMac = ElevatedReadOnlyPaths.Open(LaunchAdmission.OpenInstalledMac(OwnerWait, waiting), left, right);
                    run(elevatedMac);
                    return TerminalEntry.SessionExitCode;
                }
                using var macPaths = MacTerminalPaths.Open(LaunchAdmission.OpenInstalledMac(OwnerWait, waiting), options.Data,
                    left, right, options.Profile, null);
                run(macPaths);
                return TerminalEntry.SessionExitCode;
            }
            if (options.Elevated)
            {
                // Root has no verified ordinary requester. Hold machine admission exclusively for this read-only session;
                // no worker or ordinary account lease can be inferred from SUDO_USER or HOME.
                using var elevatedLinux = ElevatedReadOnlyPaths.Open(
                    LaunchAdmission.OpenInstalledLinuxSingleHost(OwnerWait, waiting), left, right);
                run(elevatedLinux);
                return TerminalEntry.SessionExitCode;
            }
            var admission = Environment.GetEnvironmentVariable("FILECAT_TUI_SINGLE_HOST") == "1"
                ? LaunchAdmission.OpenInstalledLinuxSingleHost(OwnerWait, waiting)
                : LaunchAdmission.OpenInstalledLinux(OwnerWait, waiting);
            // Admitted (machine permit, legacy census, account owner on /run/user), before the first profile write.
            Core.Diagnostics.TraceCheckpoints.Pass("startup-before-write");
            using var paths = InstalledTerminalPaths.Open(admission, options.Data, left, right, options.Profile);
            run(paths);
            return TerminalEntry.SessionExitCode;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Core.Diagnostics.TraceCheckpoints.Record("startup refused: " + ex.Message);
            Console.Error.WriteLine(RefusalLine(ex));
            return 65;
        }
    }

    /// <summary>A refused start as printed: what to close or wait for when another FileCat holds the guard.</summary>
    internal static string RefusalLine(Exception refusal) => "filecat-tui: " + TerminalText.Evidence(LaunchGuardSetup.Explain(refusal));

    /// <summary>Why the arguments were refused: an unknown or repeated option, or one without its value.</summary>
    internal static string ParseProblem(string[] args)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length;)
        {
            if (args[i] == "--elevated")
            {
                if (!seen.Add(args[i])) return "--elevated is given twice";
                i++;
                continue;
            }
            if (args[i] is not ("--left" or "--right" or "--profile" or "--data"))
                return $"unknown option {TerminalText.Evidence(args[i])}";
            if (!seen.Add(args[i])) return $"{args[i]} is given twice";
            if (i + 1 >= args.Length || string.IsNullOrEmpty(args[i + 1])) return $"{args[i]} needs a value";
            i += 2;
        }
        return "the arguments were not understood";
    }

    internal static bool TryParse(string[] args, out (string? Left, string? Right, string? Profile, string? Data, bool Elevated) options)
    {
        string? left = null, right = null, profile = null, data = null;
        bool elevated = false;
        for (int i = 0; i < args.Length;)
        {
            if (args[i] == "--elevated")
            {
                if (elevated) { options = default; return false; }
                elevated = true;
                i++;
                continue;
            }
            if (i + 1 >= args.Length || string.IsNullOrEmpty(args[i + 1]))
            { options = default; return false; }
            string value = args[i + 1];
            switch (args[i])
            {
                case "--left" when left is null: left = value; break;
                case "--right" when right is null: right = value; break;
                case "--profile" when profile is null: profile = value; break;
                case "--data" when data is null: data = value; break;
                default: options = default; return false;
            }
            i += 2;
        }
        options = (left, right, profile, data, elevated);
        return true;
    }
}
