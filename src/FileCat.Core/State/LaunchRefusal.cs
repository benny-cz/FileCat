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
}

/// <summary>Structured startup causes without changing existing callers' IOException contract.</summary>
internal static class LaunchRefusal
{
    internal static IOException Error(LaunchRefusalCause cause, string message, Exception? inner = null) =>
        Record(new IOException(message, inner), cause);

    internal static IOException Record(IOException error, LaunchRefusalCause cause)
    {
        error.Data[typeof(LaunchRefusalCause)] = cause;
        return error;
    }

    internal static LaunchRefusalCause CauseOf(Exception error) => error.Data[typeof(LaunchRefusalCause)] is LaunchRefusalCause cause
        ? cause : LaunchRefusalCause.Unclassified;

    /// <summary>
    /// What to do when another FileCat holds what this start needs, as the desktop alert and filecat-tui say it; null for
    /// every other cause. The guards' own messages name their locks, which told users neither who held them nor what to
    /// close ("…using the startup or mutation lease", "…owns the machine guard", RC test 18 December 2026).
    /// </summary>
    internal static string? BusyAdvice(LaunchRefusalCause cause) => cause switch
    {
        LaunchRefusalCause.ScanBusy => "A live device scan holds the machine launch guard. Start again after the scan ends.",
        LaunchRefusalCause.SessionBusy =>
            "Another FileCat session is still changing files for this account. Start again when its operation has finished.",
        LaunchRefusalCause.SoleSessionRunning =>
            "An elevated filecat-tui session (filecat-tui-admin) or the filecat-tui Snap is open, and it runs alone on this " +
            "computer. Start again after it closes.",
        LaunchRefusalCause.OtherSessionsRunning =>
            "This session runs alone on this computer, and other FileCat windows or filecat-tui sessions are open. Close " +
            "them in every account, then start again.",
        _ => null,
    };
}
