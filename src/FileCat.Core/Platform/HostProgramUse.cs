namespace FileCat.Core.Platform;

/// <summary>What needs a program of the system, which FileCat's Flatpak cannot start (<see cref="FlatpakSandbox.NoHostPrograms"/>).</summary>
public enum HostProgramUse
{
    Terminals,
    CommandLine,
    /// <summary>A command line run on the marked items.</summary>
    MarkedItemCommands,
    /// <summary>The tools of the user menu.</summary>
    OwnTools,
    Editors,
    EditorsAndTools,
}
