using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.State;

internal enum LaunchRefusalCause
{
    Unclassified,
    MissingEndpoint,
    MissingOrInaccessibleEndpoint,
    UnverifiableEndpoint,
    LegacyPeer,
    CensusIncomplete,
    ScanBusy,
    /// <summary>Another session is still changing files for this account (the account owner's startup lease).</summary>
    SessionBusy,
    /// <summary>An ordinary start met a session that holds the Linux machine guard alone: elevated filecat-tui or its Snap.</summary>
    SoleSessionRunning,
    /// <summary>A session that must hold the Linux machine guard alone met other FileCat sessions on it.</summary>
    OtherSessionsRunning,
    /// <summary>FileCat's Flatpak cannot reach its host service: not installed, not running or not granted.</summary>
    HostServiceMissing,
    /// <summary>The host service speaks only an older protocol than this Flatpak.</summary>
    HostServiceOutdated,
    /// <summary>The host service no longer speaks this Flatpak's protocol.</summary>
    FlatpakOutdated,
    /// <summary>The host's kernel lacks what the host service needs (Linux 6.5).</summary>
    HostKernelOutdated,
    /// <summary>The host service failed, or its own refusal says no more.</summary>
    HostServiceFailed,
    /// <summary>The host service answers too many other starts at this moment.</summary>
    HostServiceCrowded,
}

/// <summary>Whether a refused start needs the machine launch guard set up first.</summary>
internal enum LaunchSetupProblem
{
    None,
    /// <summary>One of the guard's own files is missing or cannot be opened.</summary>
    EndpointUnavailable,
}

/// <summary>Structured startup causes without changing existing callers' IOException contract.</summary>
internal static class LaunchRefusal
{
    internal static IOException Error(LaunchRefusalCause cause, LocalizedText message, Exception? inner = null) =>
        Record(Fault.New<IOException>(message, inner), cause);

    internal static IOException Record(IOException error, LaunchRefusalCause cause)
    {
        error.Data[typeof(LaunchRefusalCause)] = cause;
        return error;
    }

    /// <summary>
    /// A guard endpoint that is not there or cannot be opened: the one-time setup step is what helps
    /// (<see cref="LaunchGuardSetup"/>). The other refusals with the same cause already name their own step.
    /// </summary>
    internal static IOException NotSetUp(LaunchRefusalCause cause, IOException error)
    {
        Fault.SetReason(error, LaunchSetupProblem.EndpointUnavailable);
        return Record(error, cause);
    }

    internal static LaunchRefusalCause CauseOf(Exception error) => error.Data[typeof(LaunchRefusalCause)] is LaunchRefusalCause cause
        ? cause : LaunchRefusalCause.Unclassified;

    /// <summary>
    /// What to do when another FileCat holds what this start needs, as the desktop alert and filecat-tui say it; null for
    /// every other cause. The guards' own messages name their locks, which told users neither who held them nor what to
    /// close ("…using the startup or mutation lease", "…owns the machine guard", RC test 18 December 2026).
    /// </summary>
    internal static LocalizedText? BusyAdvice(LaunchRefusalCause cause) => cause switch
    {
        LaunchRefusalCause.ScanBusy => StateMsg.LiveDeviceScanHoldsMachineLaunchText,
        LaunchRefusalCause.SessionBusy =>
            StateMsg.AnotherFileCatSessionStillChangingFilesThisText,
        LaunchRefusalCause.SoleSessionRunning =>
            StateMsg.ElevatedFilecatTuiSessionFilecatTuiText,
        LaunchRefusalCause.OtherSessionsRunning =>
            StateMsg.ThisSessionRunsAloneThisComputerText,
        _ => null,
    };
}
