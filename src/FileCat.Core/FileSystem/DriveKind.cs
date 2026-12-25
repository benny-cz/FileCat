namespace FileCat.Core.FileSystem;

/// <summary>What a drive is, or why nothing is known about it.</summary>
public enum DriveKind
{
    Unknown,
    /// <summary>It did not answer in time.</summary>
    NotResponding,
    /// <summary>Asking it failed.</summary>
    Unavailable,
    NoRootDirectory,
    Removable,
    Fixed,
    Network,
    CDRom,
    Ram,
}
