using FileCat.Core.State;

namespace FileCat.Terminal;

/// <summary>
/// The Windows console command: the Windows launch marker and paired-deployment census, then this account's mutation owner,
/// before any FileCat-controlled write; an ordinary (not elevated) account in a console that shows VT sequences.
/// </summary>
internal static class WindowsTerminalEntry
{
    private static readonly TimeSpan OwnerWait = TimeSpan.FromSeconds(30);

    internal static int Run(string[] args, WindowsTerminalServices services, Action<ITerminalSessionPaths> run)
    {
        if (!InstalledTerminalEntry.TryParse(args, out var options))
        {
            Console.Error.WriteLine("filecat-tui: " + InstalledTerminalEntry.ParseProblem(args));
            Console.Error.WriteLine("usage: " + InstalledTerminalEntry.Usage);
            return 2;
        }
        if (!OperatingSystem.IsWindows())
        { Console.Error.WriteLine("filecat-tui: this is the Windows console build."); return 65; }
        if (options.Elevated && !ProcessAuthority.IsElevatedOrRoot)
        { Console.Error.WriteLine("filecat-tui: --elevated needs an elevated administrator token; use filecat-tui-admin.exe."); return 65; }
        if (!options.Elevated && ProcessAuthority.IsElevatedOrRoot)
        { Console.Error.WriteLine("filecat-tui: an administrator token requires the explicit read-only launcher filecat-tui-admin.exe."); return 65; }
        if (options.Elevated && Environment.GetEnvironmentVariable("FILECAT_TUI_ELEVATED_BOOTSTRAP") != "1")
        { Console.Error.WriteLine("filecat-tui: start elevated inspection through filecat-tui-admin.exe."); return 65; }
        if (options.Elevated && (options.Profile is not null || options.Data is not null ||
            TerminalShellIntegration.ChooseDirPath is not null || TerminalLookHost.ThemeOption is not null))
        { Console.Error.WriteLine("filecat-tui: --elevated starts with defaults and refuses --profile, --data, --choosedir and --theme."); return 2; }
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("filecat-tui requires an interactive console. For SSH, allocate a terminal with ssh -t.");
            return 2;
        }
        if (!WindowsConsole.SupportsVirtualTerminal(out string? console))
        {
            Console.Error.WriteLine(console);
            return 2;
        }
        string left = options.Left ?? Environment.CurrentDirectory;
        string home = options.Elevated ? string.Empty : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string right = options.Right ?? (options.Elevated || string.IsNullOrEmpty(home) ? left : home);
        try
        {
            if (options.Elevated)
            {
                using var elevated = ElevatedReadOnlyPaths.Open(LaunchAdmission.OpenInstalledWindows(services.Census, OwnerWait),
                    left, right, services);
                using var elevatedUtf8 = WindowsConsole.UseUtf8();
                run(elevated);
                return TerminalEntry.SessionExitCode;
            }
            var admission = LaunchAdmission.OpenInstalledWindows(services.Census, OwnerWait, () => Console.Error.WriteLine(
                "filecat-tui: another FileCat session is changing files for this account; waiting up to 30 seconds (Ctrl+C cancels)."));
            using var paths = WindowsTerminalPaths.Open(admission, services, options.Data, left, right, options.Profile);
            using var utf8 = WindowsConsole.UseUtf8();
            run(paths);
            return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine("filecat-tui: " + TerminalText.Evidence(ex.Message));
            return 65;
        }
    }
}
