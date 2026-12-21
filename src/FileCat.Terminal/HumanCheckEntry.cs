#if FILECAT_HUMAN_CHECK
using System.Globalization;
using FileCat.Core.FileSystem;
using FileCat.Core.State;

namespace FileCat.Terminal;

/// <summary>
/// A separately compiled build for a person's hands-on check on an ordinary Linux account, such as WSL. It is never
/// a release. The machine guard lives in this account's private home folder instead of the installed /run/lock
/// endpoints, so it coordinates only this account's FileCat processes, and the legacy process census is shown as
/// advice instead of refusing (an ordinary account cannot inspect other accounts' process images). After that
/// admission it is the installed local session: real panels, the guarded profile, the account mutation owner,
/// held journals and the reviewed job routes.
/// </summary>
internal static class HumanCheckEntry
{
    private const string Usage = "filecat-tui [--left DIR] [--right DIR] [--profile NAME] [--data PRIVATE_DIR]";
    private const string WindowsUsage = "filecat-tui --data PRIVATE_DIR [--left DIR] [--right DIR] [--profile NAME]";

    internal static string Help => (OperatingSystem.IsWindows() ? WindowsUsage : Usage) + "\n" +
        "This is a human-check build, not a release package. Run filecat-tui directly as an ordinary user.\n" +
        "It uses a private per-account launch guard; no installed machine guard is needed.\n" +
        (OperatingSystem.IsWindows()
            ? "--data must name an existing private local folder. Defaults: current folder in both panels.\n"
            : "Defaults: current folder and home. An explicit --data folder must exist, be owned by you and have mode 0700.\n") +
        "In the panels F1 lists every key and F10 quits. --human-check is accepted as an alias.";

    internal static int Run(string[] args, Action<ITerminalSessionPaths> run)
    {
        if (!InstalledTerminalEntry.TryParse(args, out var options))
        {
            Console.Error.WriteLine("filecat-tui: " + InstalledTerminalEntry.ParseProblem(args));
            Console.Error.WriteLine("usage: " + Usage);
            return 2;
        }
        if (options.Elevated)
        { Console.Error.WriteLine("filecat-tui: the human-check build has no elevated route."); return 65; }
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        { Console.Error.WriteLine("filecat-tui: the human-check build supports Linux and macOS only."); return 65; }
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
        if (ProcessAuthority.IsElevatedOrRoot)
        { Console.Error.WriteLine("filecat-tui: run the human check as your ordinary account, not root."); return 65; }
        string left = options.Left ?? Environment.CurrentDirectory;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string right = options.Right ?? (string.IsNullOrEmpty(home) ? left : home);
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                // A private guard in this account's temporary folder stands in for the installed, root-owned one.
                var macGuard = MacLaunchGuard.OpenFixture(PrepareMacGuard(), UnixPermissions.CurrentUserId, Environment.ProcessId);
                string macCensus;
                try { macCensus = DescribeMacCensus(macGuard); }
                catch { macGuard.Dispose(); throw; }
                using var macPaths = MacTerminalPaths.Open(LaunchAdmission.OpenMacFixture(macGuard, () => false), options.Data,
                    left, right, options.Profile, "HUMAN-CHECK BUILD, not a release. " + macCensus);
                run(macPaths);
                return TerminalEntry.SessionExitCode;
            }
            if (!OperatingSystem.IsLinux()) return 65;
            string guard = PrepareGuard();
            var machine = MachineLaunchGuard.OpenFixture(guard, UnixPermissions.CurrentUserId);
            string census;
            try { census = DescribeCensus(machine); }
            catch { machine.Dispose(); throw; }
            // The check build coordinates mutations in the same private scope as its guard. A non-login WSL
            // shell has no /run/user directory, and this separate payload must not claim the installed owner.
            var admission = LaunchAdmission.OpenFixture(machine, () => false, Path.Join(guard, "filecat-mutation-v1"));
            using var paths = InstalledTerminalPaths.Open(admission, options.Data, left, right, options.Profile,
                "HUMAN-CHECK BUILD, not a release. " + census);
            run(paths);
            return TerminalEntry.SessionExitCode;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine("filecat-tui: " + TerminalText.Evidence(ex.Message));
            return 65;
        }
    }

    /// <summary>
    /// The check build's macOS guard: two endpoint files in a folder of this account's private temporary folder, standing in
    /// for the installed root-owned ones (it coordinates this account's check sessions only).
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static string PrepareMacGuard()
    {
        string temp = UnixFiles.RealPath(Path.GetFullPath(Path.GetTempPath())) ??
            throw new IOException("The per-user temporary folder is unavailable.");
        if (UnixFiles.Stat(temp) is not { IsDirectory: true, IsLink: false } facts ||
            facts.Owner != UnixPermissions.CurrentUserId || (facts.Mode & 0x3f) != 0)
            throw new IOException(temp + " is not this account's private temporary folder.");
        string guard = Path.Join(temp, "filecat-human-check-guard");
        if (UnixFiles.Stat(guard) is null)
            Directory.CreateDirectory(guard, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (string leaf in new[] { MacLaunchGuard.AdmissionName, MacLaunchGuard.PeersName })
        {
            string endpoint = Path.Join(guard, leaf);
            if (UnixFiles.Stat(endpoint) is not null) continue;
            try
            {
                using var created = new FileStream(endpoint, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew, Access = FileAccess.Write,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                });
            }
            catch (IOException) when (UnixFiles.Stat(endpoint) is not null) { /* another check session made it */ }
        }
        return guard;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static string DescribeMacCensus(MacLaunchGuard machine)
    {
        var matches = new List<string>();
        int peers = 0;
        bool? result = MacLegacyProcessCensus.LegacyFileCatRunning(machine, (pid, name, reason) =>
        {
            if (reason == "match") matches.Add(name + " (PID " + pid.ToString(CultureInfo.InvariantCulture) + ")");
            else if (reason == "cooperating peer") peers++;
        });
        return CensusNotice(result, matches, peers);
    }

    /// <summary>A private directory in this account's home holds the check guard across WSL login and non-login shells.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static string PrepareGuard()
    {
        string? home = UnixFiles.RealPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (home is null || UnixFiles.Stat(home) is not { IsDirectory: true, IsLink: false } parent ||
            parent.Owner != UnixPermissions.CurrentUserId || (parent.Mode & 0x12) != 0)
            throw new IOException("The account home is unavailable, owned by someone else, or writable by another account.");
        string guard = Path.Join(home, ".filecat-human-check");
        if (UnixFiles.Stat(guard) is null)
            Directory.CreateDirectory(guard, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (UnixFiles.Stat(guard) is not { IsDirectory: true, IsLink: false } facts ||
            facts.Owner != UnixPermissions.CurrentUserId || (facts.Mode & 0x3f) != 0 ||
            (facts.Mode & 0x1c0) != 0x1c0)
            throw new IOException("The account's .filecat-human-check directory is not private; make it owned by you with mode 0700.");
        foreach (string leaf in new[] { "filecat-launch-v1.admission", "filecat-launch-v1.active" })
        {
            string endpoint = Path.Join(guard, leaf);
            if (UnixFiles.Stat(endpoint) is not null) continue;
            try
            {
                using var created = new FileStream(endpoint, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew, Access = FileAccess.Write,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                });
            }
            catch (IOException) when (UnixFiles.Stat(endpoint) is not null) { /* another check session made it */ }
        }
        return guard;
    }

    /// <summary>
    /// Windows: a private guard scope (session-local names derived from the data folder) and a private account root inside
    /// the required --data folder, so nothing outside that folder is written; the census is shown as advice.
    /// </summary>
    internal static int RunWindows(string[] args, WindowsTerminalServices services, Action<ITerminalSessionPaths> run)
    {
        if (!InstalledTerminalEntry.TryParse(args, out var options) || options.Data is null || options.Elevated)
        {
            Console.Error.WriteLine("usage: " + WindowsUsage);
            return 2;
        }
        if (Console.IsInputRedirected || Console.IsOutputRedirected || !WindowsConsole.SupportsVirtualTerminal(out _))
        {
            Console.Error.WriteLine("filecat-tui requires an interactive console.");
            return 2;
        }
        string data = Path.GetFullPath(options.Data);
        if (!Directory.Exists(data)) { Console.Error.WriteLine($"--data {data}: no such folder; create it first."); return 65; }
        string left = options.Left ?? Environment.CurrentDirectory;
        string right = options.Right ?? left;
        try
        {
            string scope = "hc" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(data.ToUpperInvariant())))[..16];
            var machine = WindowsLaunchGuard.OpenFixture(scope, Environment.ProcessId);
            string census;
            try
            {
                var matches = new List<string>();
                int peers = 0;
                bool? found = services.Census(machine, (pid, name, reason) =>
                {
                    if (reason == "match") matches.Add(name + " (PID " + pid.ToString(CultureInfo.InvariantCulture) + ")");
                    else if (reason == "cooperating peer") peers++;
                });
                census = CensusNotice(found, matches, peers);
            }
            catch { machine.Dispose(); throw; }
            var admission = LaunchAdmission.OpenWindowsFixture(machine, () => false, AccountMutationCoordinator.FixtureWindowsOwnerName(scope));
            using var paths = WindowsTerminalPaths.Open(admission, services, data, left, right, options.Profile,
                "HUMAN-CHECK BUILD, not a release. " + census);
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

    private static string DescribeCensus(MachineLaunchGuard machine)
    {
        var matches = new List<string>();
        int peers = 0;
        bool? result = LinuxLegacyProcessCensus.LegacyFileCatRunning(machine, (pid, name, reason) =>
        {
            if (reason == "match") matches.Add(name + " (PID " + pid.ToString(CultureInfo.InvariantCulture) + ")");
            else if (reason == "cooperating peer") peers++;
        });
        return CensusNotice(result, matches, peers);
    }

    /// <summary>
    /// What the first screen says about other FileCat processes: those outside the launch guard (an installed build would
    /// refuse), and those that cooperate, whose file changes take turns with this session's (the third review's N8: a
    /// second session was told no other FileCat was running).
    /// </summary>
    internal static string CensusNotice(bool? outside, IReadOnlyList<string> matches, int peers)
    {
        string others = peers == 0 ? "" : $" {peers.ToString("N0", CultureInfo.InvariantCulture)} other FileCat process{(peers == 1 ? " shares" : "es share")} this " +
            "machine: file changes take turns, so one may wait for another session's job.";
        return outside switch
        {
            false => (peers == 0 ? "No other FileCat is running." : "No FileCat outside the launch guard is running.") + others,
            true => "Another FileCat is running outside the launch guard: " + string.Join(", ", matches.Take(3)) +
                "; an installed build would refuse." + others,
            _ => "The list of processes could not be read; an installed build would refuse.",
        };
    }
}
#endif
