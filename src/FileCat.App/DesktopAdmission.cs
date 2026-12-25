using System.Runtime.InteropServices;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App;

/// <summary>
/// Holds desktop startup under the installed machine permit (Linux's /run/lock endpoints, Windows' Global named objects,
/// or macOS's root-owned launch endpoints) and one account-wide mutation owner. The paired-deployment census precedes
/// creation of the account coordination root. A live-device scan enters the exclusive scan through <see cref="TryEnterScan"/>.
/// </summary>
internal sealed partial class DesktopAdmission : IDisposable
{
    private readonly LaunchAdmission _launch;

    private DesktopAdmission(LaunchAdmission launch) => _launch = launch;

    internal AccountMutationCoordinator MutationOwner => _launch.MutationOwner;

    /// <summary>
    /// The installed admission for this host, null on an unsupported OS. A refusal leaves the reason and returns null;
    /// nothing FileCat controls has been written then.
    /// </summary>
    internal static DesktopAdmission? TryOpenInstalled(out LocalizedText? refusal)
    {
        refusal = null;
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return null;
        if (DesktopReleaseFeatures.FlatpakRoute) Core.Platform.FlatpakSandbox.Activate();
        try
        {
            // A terminal session that is starting or running a short job releases the account owner soon.
            return new DesktopAdmission(OperatingSystem.IsLinux()
                ? DesktopReleaseFeatures.FlatpakRoute
                    ? LaunchAdmission.OpenInstalledFlatpak()
                    : LaunchAdmission.OpenInstalledLinux(TimeSpan.FromSeconds(10))
                : OperatingSystem.IsWindows()
                    ? LaunchAdmission.OpenInstalledWindows(Platform.Windows.WindowsLegacyProcessCensus.LegacyFileCatRunning,
                        TimeSpan.FromSeconds(10))
                    : LaunchAdmission.OpenInstalledMac(TimeSpan.FromSeconds(10)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            refusal = OperatingSystem.IsWindows() ? StartupMsg.FileCatDidNotStartWroteNothingText(ErrorText.ForPeople(ex))
                : DesktopReleaseFeatures.UnixStartupAlert ? StartupRefusalAlert.Format(ex, StartupRefusalAlert.PackageForThisProcess())
                : StartupMsg.StartupRefusedBeforeWritesText(OperatingSystem.IsLinux() ? HostSystem.Linux : HostSystem.MacOS, LaunchGuardSetup.Explain(ex));
            return null;
        }
    }

    /// <summary>A private fixture can exercise the ordering without changing the installed /run endpoints.</summary>
    internal static DesktopAdmission OpenFixture(MachineLaunchGuard machine, Func<bool?> peers, string accountRoot) =>
        new(LaunchAdmission.OpenFixture(machine, peers, accountRoot));

    /// <summary>A private Windows fixture: a session-local guard scope and a session-local owner name.</summary>
    internal static DesktopAdmission OpenWindowsFixture(WindowsLaunchGuard machine, Func<bool?> peers, string ownerName,
        Func<IEnumerable<int>> scanInventory)
    {
        var launch = LaunchAdmission.OpenWindowsFixture(machine, peers, ownerName);
        launch.ScanInventory = scanInventory;
        return new(launch);
    }

    /// <summary>A private macOS fixture with an owned guard directory, without touching installed endpoints.</summary>
    internal static DesktopAdmission OpenMacFixture(MacLaunchGuard machine, Func<bool?> peers,
        TimeSpan censusGrace = default) =>
        new(LaunchAdmission.OpenMacFixture(machine, peers, censusGrace: censusGrace));

    internal void VerifyStartupClaim() => _launch.VerifyStartupClaim();

    internal void ReleaseStartupClaim() => _launch.ReleaseStartupClaim();

    /// <summary>
    /// The exclusive machine scan for a live device: while the hold is open no other cooperating FileCat runs or starts,
    /// and the census found no FileCat that does not take part. Null, with the reason, when that cannot be had now.
    /// </summary>
    internal IDisposable? TryEnterScan(out LocalizedText? refusal)
    {
        try { return _launch.TryEnterScan(out refusal); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            refusal = ErrorText.ForPeople(ex);
            return null;
        }
    }

    /// <summary>
    /// Windows: a GUI program has no console, so the refusal is also shown in a message box. Not when its error output is
    /// redirected (a test or script reads it there instead, and nobody would close the box).
    /// </summary>
    internal static int ShowRefusal(LocalizedText refusal)
    {
        if (!OperatingSystem.IsWindows() && DesktopReleaseFeatures.UnixStartupAlert)
            return StartupRefusalAlert.Refuse(refusal, text => ConsoleText.WriteLine(ConsoleText.Target.Error, text), StartupRefusalAlert.CanPresent, StartupRefusalAlert.Show);
        ConsoleText.WriteLine(ConsoleText.Target.Error, refusal);
        if (!OperatingSystem.IsWindows() || IsErrorOutputRead(Console.IsErrorRedirected, Console.OpenStandardError())) return 1;
        try { _ = MessageBox(0, refusal, "FileCat", 0x30 /* MB_ICONWARNING */ | 0x10000 /* MB_SETFOREGROUND */); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
        return 1;
    }

    /// <summary>
    /// Something takes what the program writes to its error output. A program with windows that was started from the desktop
    /// has no such output at all, and .NET calls that redirected as well.
    /// </summary>
    internal static bool IsErrorOutputRead(bool isRedirected, Stream error) => isRedirected && error != Stream.Null;

    public void Dispose() => _launch.Dispose();

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint owner, string text, [Technical] string caption, uint type);
}
