namespace FileCat.Core.State;

/// <summary>
/// What a refused start says when the machine launch guard has not been set up on this computer. The guards report a
/// missing endpoint in their own words ("The pre-provisioned machine guard endpoint … is missing or inaccessible."), which
/// does not say what to do; the desktop app and filecat-tui add the one-time step, on Linux and macOS alike. The guards
/// themselves are unchanged.
/// </summary>
public static class LaunchGuardSetup
{
    /// <summary>How <see cref="MachineLaunchGuard"/> and <see cref="MacLaunchGuard"/> begin a missing-endpoint message.</summary>
    internal const string MissingEndpoint = "The pre-provisioned machine guard endpoint";

    /// <summary>Where the download page explains the first-start step for each package.</summary>
    public const string DownloadPage = "https://www.filecat.eu/download/";

    /// <summary>
    /// A refused start in the words filecat-tui prints: what to close or wait for when another FileCat holds what the
    /// start needs, otherwise <see cref="Explain(string)"/> of its message.
    /// </summary>
    public static string Explain(Exception refusal) =>
        LaunchRefusal.BusyAdvice(LaunchRefusal.CauseOf(refusal)) ?? Explain(refusal.Message);

    /// <summary>
    /// <paramref name="refusal"/> with the setup step added when it says the guard is missing on Linux or macOS; any
    /// other refusal, and every refusal on Windows, unchanged.
    /// </summary>
    public static string Explain(string refusal)
    {
        if (!refusal.StartsWith(MissingEndpoint, StringComparison.Ordinal)) return refusal;
        if (OperatingSystem.IsLinux())
            return refusal + " The launch guard is not set up on this computer. Install FileCat's .deb package, which " +
                   "sets it up, or run sudo ./install-launch-guard.sh once from the FileCat tar.gz you unpacked; for the " +
                   "AppImage, see " + DownloadPage + ".";
        if (OperatingSystem.IsMacOS())
            return refusal + " The launch guard is not set up on this computer. Run FileCat's install-launch-guard.sh " +
                   "with sudo once: it is in FileCat.app/Contents/Resources, and beside filecat-tui; see " + DownloadPage + ".";
        return refusal;
    }
}
