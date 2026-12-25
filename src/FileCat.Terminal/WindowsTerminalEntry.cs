using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

/// <summary>
/// The Windows console command: the Windows launch marker and paired-deployment census, then this account's mutation owner,
/// before any FileCat-controlled write; an ordinary (not elevated) account in a console that shows VT sequences.
/// </summary>
internal static class WindowsTerminalEntry
{
    [Technical]
    internal const string Launcher = "filecat-tui-admin.exe";

    internal static int Run(string[] args, WindowsTerminalServices services, Action<ITerminalSessionPaths> run)
    {
        if (!InstalledTerminalEntry.TryParse(args, out var options))
        {
            ConsoleText.WriteLine(ConsoleText.Target.Error, InstalledTerminalEntry.ArgumentsRefused(args));
            return 2;
        }
        if (!OperatingSystem.IsWindows())
        { InstalledTerminalEntry.Refuse(EntryMsg.ThisIsWindowsConsoleBuildText); return 65; }
        if (options.Elevated && !ProcessAuthority.IsElevatedOrRoot)
        { InstalledTerminalEntry.Refuse(EntryMsg.ElevatedNeedsAdministratorTokenText(InstalledTerminalEntry.Elevated, Launcher)); return 65; }
        if (!options.Elevated && ProcessAuthority.IsElevatedOrRoot)
        { InstalledTerminalEntry.Refuse(EntryMsg.AdministratorTokenRequiresLauncherText(Launcher)); return 65; }
        if (options.Elevated && Environment.GetEnvironmentVariable("FILECAT_TUI_ELEVATED_BOOTSTRAP") != "1")
        { InstalledTerminalEntry.Refuse(EntryMsg.StartElevatedThroughText(Launcher)); return 65; }
        if (options.Elevated && (options.Profile is not null || options.Data is not null ||
            TerminalShellIntegration.ChooseDirPath is not null || TerminalLookHost.ThemeOption is not null))
        { InstalledTerminalEntry.Refuse(InstalledTerminalEntry.ElevatedTakesDefaults); return 2; }
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            ConsoleText.WriteLine(ConsoleText.Target.Error, EntryMsg.RequiresInteractiveConsoleText("ssh -t"));
            return 2;
        }
        if (!WindowsConsole.SupportsVirtualTerminal(out var console))
        {
            ConsoleText.WriteLine(ConsoleText.Target.Error, console);
            return 2;
        }
        string left = options.Left ?? Environment.CurrentDirectory;
        string home = options.Elevated ? string.Empty : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string right = options.Right ?? (options.Elevated || string.IsNullOrEmpty(home) ? left : home);
        try
        {
            if (options.Elevated)
            {
                using var elevated = ElevatedReadOnlyPaths.Open(LaunchAdmission.OpenInstalledWindows(services.Census, InstalledTerminalEntry.OwnerWait),
                    left, right, services);
                using var elevatedUtf8 = WindowsConsole.UseUtf8();
                run(elevated);
                return TerminalEntry.SessionExitCode;
            }
            var admission = LaunchAdmission.OpenInstalledWindows(services.Census, InstalledTerminalEntry.OwnerWait,
                InstalledTerminalEntry.WaitForOtherSession);
            using var paths = WindowsTerminalPaths.Open(admission, services, options.Data, left, right, options.Profile);
            using var utf8 = WindowsConsole.UseUtf8();
            run(paths);
            return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            InstalledTerminalEntry.Refuse(ErrorText.ForPeople(ex));
            return 65;
        }
    }
}
