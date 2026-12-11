using FileCat.Core.State;

namespace FileCat.Terminal;

/// <summary>Paired Linux and macOS command path. Every state or user-file write follows the installed launch admission.</summary>
internal static class InstalledTerminalEntry
{
    private static readonly TimeSpan OwnerWait = TimeSpan.FromSeconds(30);
    internal const string Usage = "filecat-tui [--left DIR] [--right DIR] [--profile NAME] [--data PRIVATE_DIR]\n" +
        "                   [--theme NAME] [--colors none|16|256|truecolor] [--choosedir FILE]\n" +
        "                   [--charset utf-8|ascii]";

    internal static string Help => OperatingSystem.IsMacOS()
        ? Usage + "\n" +
          "       filecat-tui --version | --help\n" +
          "Open two local panels in an interactive macOS terminal (Terminal.app, iTerm2). Defaults: current folder and home.\n" +
          "An explicit --data folder must already exist, be owned by this account and have mode 0700.\n" +
          "The machine launch guard is installed once with: sudo ./install-launch-guard.sh (beside filecat-tui).\n" +
          "In the panels F1 lists every key and F10 quits."
        : OperatingSystem.IsWindows()
        ? Usage + "\n" +
          "       filecat-tui --version | --help\n" +
          "Open two local panels in the Windows console (Windows Terminal or another console with virtual-terminal\n" +
          "support), as your ordinary account. Defaults: the current folder and your profile folder.\n" +
          "An explicit --data folder must already exist on a local drive.\n" +
          "In the panels F1 lists every key and F10 quits. README.txt beside filecat-tui.exe says more."
        : Usage + "\n" +
          "       filecat-tui --version | --help\n" +
          "Open two local panels in an interactive Linux terminal. Defaults: current directory and home.\n" +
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
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string right = options.Right ?? (string.IsNullOrEmpty(home) ? left : home);
        try
        {
            Action waiting = () => Console.Error.WriteLine(
                "filecat-tui: another FileCat session is changing files for this account; waiting up to 30 seconds (Ctrl+C cancels).");
            if (OperatingSystem.IsMacOS())
            {
                if (ProcessAuthority.IsElevatedOrRoot)
                { Console.Error.WriteLine("filecat-tui: run it as your ordinary account, not as root."); return 65; }
                using var macPaths = MacTerminalPaths.Open(LaunchAdmission.OpenInstalledMac(OwnerWait, waiting), options.Data,
                    left, right, options.Profile, null);
                run(macPaths);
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
            Console.Error.WriteLine("filecat-tui: " + TerminalText.Evidence(LaunchGuardSetup.Explain(ex.Message)));
            return 65;
        }
    }

    /// <summary>Why the arguments were refused: an unknown or repeated option, or one without its value.</summary>
    internal static string ParseProblem(string[] args)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i += 2)
        {
            if (args[i] is not ("--left" or "--right" or "--profile" or "--data"))
                return $"unknown option {TerminalText.Evidence(args[i])}";
            if (!seen.Add(args[i])) return $"{args[i]} is given twice";
            if (i + 1 >= args.Length || string.IsNullOrEmpty(args[i + 1])) return $"{args[i]} needs a value";
        }
        return "the arguments were not understood";
    }

    internal static bool TryParse(string[] args, out (string? Left, string? Right, string? Profile, string? Data) options)
    {
        string? left = null, right = null, profile = null, data = null;
        for (int i = 0; i < args.Length; i += 2)
        {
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
        }
        options = (left, right, profile, data);
        return true;
    }
}
