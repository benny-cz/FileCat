namespace FileCat.Core.HiddenData;

/// <summary>Where the header of a file that macOS compressed says its contents are.</summary>
internal enum MacCompression
{
    InAttribute,
    InResourceFork,

    /// <summary>Kept without compression, in the attribute itself.</summary>
    StoredInAttribute,
    StoredInResourceFork,
}

/// <summary>Whether a list of a Mac file's attributes holds what the system's compression keeps in them.</summary>
internal enum CompressionBacking { Included, Refused, NotRequested }
