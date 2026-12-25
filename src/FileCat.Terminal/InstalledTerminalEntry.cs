using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

/// <summary>Paired Linux and macOS command path. Every state or user-file write follows the installed launch admission.</summary>
internal static class InstalledTerminalEntry
{
    internal static readonly TimeSpan OwnerWait = TimeSpan.FromSeconds(30);

    /// <summary>How the program is started: command-line syntax, the same in every language.</summary>
    [Technical]
    internal static readonly string[] UsageLines =
    [
        "filecat-tui [--ui-language ID] [--left DIR] [--right DIR] [--profile NAME]",
        "                   [--data PRIVATE_DIR] [--theme NAME]",
        "                   [--colors none|16|256|truecolor] [--choosedir FILE]",
        "                   [--charset utf-8|ascii] [--elevated]",
    ];

    [Technical]
    private const string OtherUsageLine = "       filecat-tui --version | --help";

    [Technical]
    internal const string Elevated = "--elevated", LeftOption = "--left", RightOption = "--right", Profile = "--profile", Data = "--data";

    [Technical]
    private const string Launcher = "filecat-tui-admin", GuardSetup = "sudo ./install-launch-guard.sh", Manual = "man filecat-tui";

    /// <summary>The answer to --help: how the program is started, and what a person has to know before the first panel.</summary>
    internal static LocalizedText Help => Fmt.Lines([.. UsageLines.Append(OtherUsageLine).Select(TerminalText.Code), .. HelpLines()]);

    private static IEnumerable<LocalizedText> HelpLines()
    {
        yield return EntryMsg.HelpPanelsText(Loc.Host);
        if (OperatingSystem.IsWindows())
        {
            yield return EntryMsg.HelpAdministratorInspectionText(WindowsTerminalEntry.Launcher);
            yield return EntryMsg.HelpPortableZipText;
        }
        else yield return EntryMsg.HelpRootInspectionText(Launcher, Elevated);
        yield return EntryMsg.HelpElevatedModeText;
        yield return EntryMsg.HelpDataFolderText(Loc.Host, Data);
        if (OperatingSystem.IsMacOS()) yield return EntryMsg.HelpLaunchGuardText(GuardSetup, "filecat-tui");
        yield return EntryMsg.HelpUiLanguageText(LanguageArguments.Option + " ID", LanguageRegistry.English.Id);
        yield return Fmt.Sentences(EntryMsg.HelpKeysText(), OperatingSystem.IsWindows() ? EntryMsg.HelpReadmeText("README.txt", "filecat-tui.exe")
            : OperatingSystem.IsLinux() ? EntryMsg.HelpManualPageText(Manual) : null);
    }

    /// <summary>What a refused command line prints: why, and how the program is started.</summary>
    internal static LocalizedText ArgumentsRefused(string[] args) => Fmt.Lines(
        [EntryMsg.ConsoleLineText(ParseProblem(args)), EntryMsg.UsageLineText(UsageLines[0]), .. UsageLines.Skip(1).Select(TerminalText.Code)]);

    /// <summary>What an elevated session does not take: it has no profile and writes to no folder that a person names.</summary>
    internal static LocalizedText ElevatedTakesDefaults =>
        EntryMsg.ElevatedStartsWithDefaultsText(Elevated, Profile, Data, TerminalShellIntegration.ChooseDirOption, TerminalLookHost.ThemeArgument);

    internal static void Refuse(LocalizedText problem) => ConsoleText.WriteLine(ConsoleText.Target.Error, EntryMsg.ConsoleLineText(problem));

    /// <summary>Said once where another session's work on files holds the start.</summary>
    internal static void WaitForOtherSession() => Refuse(EntryMsg.WaitingForAnotherSessionText((long)OwnerWait.TotalSeconds));

    internal static int Run(string[] args, Action<ITerminalSessionPaths> run)
    {
        if (!TryParse(args, out var options))
        {
            ConsoleText.WriteLine(ConsoleText.Target.Error, ArgumentsRefused(args));
            return 2;
        }
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        { Refuse(EntryMsg.ThisBuildSupportsLinuxMacOSText); return 65; }
        if (options.Elevated && !ProcessAuthority.IsElevatedOrRoot)
        { Refuse(EntryMsg.ElevatedNeedsRootText(Elevated)); return 65; }
        if (!options.Elevated && ProcessAuthority.IsElevatedOrRoot)
        { Refuse(EntryMsg.RootRequiresLauncherText(Launcher)); return 65; }
        if (options.Elevated && Environment.GetEnvironmentVariable("FILECAT_TUI_ELEVATED_BOOTSTRAP") != "1")
        { Refuse(EntryMsg.StartElevatedThroughText(Launcher)); return 65; }
        if (options.Elevated && (options.Profile is not null || options.Data is not null ||
            TerminalShellIntegration.ChooseDirPath is not null || TerminalLookHost.ThemeOption is not null))
        { Refuse(ElevatedTakesDefaults); return 2; }
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            ConsoleText.WriteLine(ConsoleText.Target.Error, EntryMsg.RequiresInteractiveTerminalText("ssh -tt"));
            return 2;
        }
        if (Environment.GetEnvironmentVariable("TERM") is null or "" or "dumb")
        {
            Refuse(EntryMsg.TerminalTypeNotSetText("TERM", "TERM=xterm-256color"));
            return 2;
        }
        string left = options.Left ?? Environment.CurrentDirectory;
        string home = options.Elevated ? string.Empty : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string right = options.Right ?? (options.Elevated || string.IsNullOrEmpty(home) ? left : home);
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                if (options.Elevated)
                {
                    if (UnixPermissions.CurrentUserId != 0)
                        throw Fault.New<IOException>(EntryMsg.RootIdentitiesDifferText);
                    using var elevatedMac = ElevatedReadOnlyPaths.Open(LaunchAdmission.OpenInstalledMac(OwnerWait, WaitForOtherSession), left, right);
                    run(elevatedMac);
                    return TerminalEntry.SessionExitCode;
                }
                using var macPaths = MacTerminalPaths.Open(LaunchAdmission.OpenInstalledMac(OwnerWait, WaitForOtherSession), options.Data,
                    left, right, options.Profile, null);
                run(macPaths);
                return TerminalEntry.SessionExitCode;
            }
            if (options.Elevated)
            {
                // Root has no verified ordinary requester. Hold machine admission exclusively for this read-only session;
                // no worker or ordinary account lease can be inferred from SUDO_USER or HOME.
                using var elevatedLinux = ElevatedReadOnlyPaths.Open(
                    LaunchAdmission.OpenInstalledLinuxSingleHost(OwnerWait, WaitForOtherSession), left, right);
                run(elevatedLinux);
                return TerminalEntry.SessionExitCode;
            }
            var admission = Environment.GetEnvironmentVariable("FILECAT_TUI_SINGLE_HOST") == "1"
                ? LaunchAdmission.OpenInstalledLinuxSingleHost(OwnerWait, WaitForOtherSession)
                : LaunchAdmission.OpenInstalledLinux(OwnerWait, WaitForOtherSession);
            // Admitted (machine permit, legacy census, account owner on /run/user), before the first profile write.
            Core.Diagnostics.TraceCheckpoints.Pass("startup-before-write");
            using var paths = InstalledTerminalPaths.Open(admission, options.Data, left, right, options.Profile);
            run(paths);
            return TerminalEntry.SessionExitCode;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Core.Diagnostics.TraceCheckpoints.Record("startup refused: " + Fault.English(ex));
            Refuse(RefusalText(ex));
            return 65;
        }
    }

    /// <summary>Why a start was refused: what to close or wait for when another FileCat holds the guard.</summary>
    internal static LocalizedText RefusalText(Exception refusal) => LaunchGuardSetup.Explain(refusal);

    /// <summary>Why the arguments were refused: an unknown or repeated option, or one without its value.</summary>
    internal static LocalizedText ParseProblem(string[] args)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length;)
        {
            if (args[i] == Elevated)
            {
                if (!seen.Add(args[i])) return EntryMsg.OptionGivenTwiceText(Elevated);
                i++;
                continue;
            }
            if (args[i] == LanguageArguments.Option || args[i].StartsWith(LanguageArguments.Option + "=", StringComparison.Ordinal))
                return EntryMsg.OptionTakesLanguageText(LanguageArguments.Option);
            if (args[i] is not (LeftOption or RightOption or Profile or Data))
                return EntryMsg.UnknownOptionText(TerminalEvidence.OutsideText(args[i]));
            if (!seen.Add(args[i])) return EntryMsg.OptionGivenTwiceText(args[i]);
            if (i + 1 >= args.Length || string.IsNullOrEmpty(args[i + 1])) return EntryMsg.OptionNeedsValueText(args[i]);
            i += 2;
        }
        return EntryMsg.ArgumentsNotUnderstoodText;
    }

    internal static bool TryParse(string[] args, out (string? Left, string? Right, string? Profile, string? Data, bool Elevated) options)
    {
        string? left = null, right = null, profile = null, data = null;
        bool elevated = false;
        for (int i = 0; i < args.Length;)
        {
            if (args[i] == Elevated)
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
                case LeftOption when left is null: left = value; break;
                case RightOption when right is null: right = value; break;
                case Profile when profile is null: profile = value; break;
                case Data when data is null: data = value; break;
                default: options = default; return false;
            }
            i += 2;
        }
        options = (left, right, profile, data, elevated);
        return true;
    }
}
