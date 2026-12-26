using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.State;

/// <summary>
/// What a refused start says when the machine launch guard has not been set up on this computer. The guards report a
/// missing endpoint in their own words ("The pre-provisioned machine guard endpoint … is missing or inaccessible.") with
/// <see cref="LaunchSetupProblem.EndpointUnavailable"/>; the words do not say what to do, so the desktop app and filecat-tui
/// add the one-time step, on Linux and macOS alike.
/// </summary>
public static class LaunchGuardSetup
{
    /// <summary>The system package with the Flatpak's host service (eng/flatpak-bridge).</summary>
    [Technical]
    internal const string FlatpakHostPackage = "filecat-flatpak-bridge";

    /// <summary>Where the download page explains the first-start step for each package.</summary>
    [Technical]
    public const string DownloadPage = "https://www.filecat.eu/download/";

    /// <summary>
    /// A refused start in the words filecat-tui prints: what to close or wait for when another FileCat holds what the
    /// start needs, otherwise its message, with the setup step added when the guard is missing on Linux or macOS. Every other
    /// refusal, and every refusal on Windows, keeps its message.
    /// </summary>
    public static LocalizedText Explain(Exception refusal)
    {
        if (LaunchRefusal.BusyAdvice(LaunchRefusal.CauseOf(refusal)) is { } advice) return advice;
        if (Fault.Reason<LaunchSetupProblem>(refusal) != LaunchSetupProblem.EndpointUnavailable) return ErrorText.ForPeople(refusal);
        if (OperatingSystem.IsLinux())
            return StateMsg.DetailLaunchGuardNotSetUpText(ErrorText.ForPeople(refusal), DownloadPage);
        if (OperatingSystem.IsMacOS())
            return StateMsg.DetailLaunchGuardNotSetUpThisText(ErrorText.ForPeople(refusal), DownloadPage);
        return ErrorText.ForPeople(refusal);
    }
}
