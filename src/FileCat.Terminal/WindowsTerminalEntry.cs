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
        if (ProcessAuthority.IsElevatedOrRoot)
        {
            Console.Error.WriteLine("filecat-tui: run it as your ordinary account, not as an administrator; " +
                "elevated sessions keep separate state and are not supported in the terminal yet.");
            return 65;
        }
        string left = options.Left ?? Environment.CurrentDirectory;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string right = options.Right ?? (string.IsNullOrEmpty(home) ? left : home);
        try
        {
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
