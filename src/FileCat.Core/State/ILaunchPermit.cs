namespace FileCat.Core.State;

/// <summary>
/// A machine-wide launch permit that a host holds from before its first FileCat-controlled write until it exits:
/// Linux's installed lock endpoints (<see cref="MachineLaunchGuard"/>) or Windows' named kernel objects
/// (<see cref="WindowsLaunchGuard"/>). The account mutation owner keeps one ordinary-work lease per operation, so the
/// same process cannot turn its permit into an exclusive scan while a file change it admitted is still running.
/// </summary>
internal interface ILaunchPermit
{
    /// <summary>Run a startup action under the shared permit; it fails if the permit is exclusive or lost.</summary>
    T WithOrdinaryStartupPermit<T>(Func<T> action);

    /// <summary>
    /// Keep the permit through one queued or running file change and its worker retirement. Outstanding work refuses this
    /// process's own scan; work admitted during that scan is the scan owner's, which keeps it off the scanned disk.
    /// </summary>
    ILaunchWorkLease HoldOrdinaryWork();
}

/// <summary>What holds an account mutation owner: a locked file on Linux and macOS, a named kernel object on Windows.</summary>
internal interface IAccountOwnerHold : IDisposable
{
    /// <summary>Throws when the hold no longer names what it was taken on.</summary>
    void Verify();
}

/// <summary>One file change's hold on the shared launch permit.</summary>
internal interface ILaunchWorkLease : IDisposable
{
    /// <summary>Throws when the permit no longer covers ordinary file changes.</summary>
    void Verify();
}
