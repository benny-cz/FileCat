using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.State;

/// <summary>
/// Why FileCat refused to save its state, where code acts on the reason: the exception carries it
/// (<see cref="Fault.Reason{TReason}"/>), and its message is the whole explanation.
/// </summary>
public enum StateSaveProblem
{
    None,
    /// <summary>The state folder is not on a volume that FileCat can prove to be local.</summary>
    UnverifiedVolume,
}

/// <summary>The refusals that carry a reason.</summary>
internal static class StateSaveRefusal
{
    public static IOException UnverifiedVolume() => UnverifiedVolume(StateMsg.WorkspaceAutosaveNeedsVerifiedLocalStateText);

    public static IOException UnboundEcryptfs() => UnverifiedVolume(StateMsg.WorkspaceAutosaveNeedsVerifiedLocalStateVolumeText);

    private static IOException UnverifiedVolume(LocalizedText message)
    {
        var error = Fault.New<IOException>(message);
        Fault.SetReason(error, StateSaveProblem.UnverifiedVolume);
        return error;
    }
}
