namespace FileCat.Core.Jobs;

/// <summary>
/// What a message names as the place that cannot store something: a server names whatever file system it likes (Samba says
/// NTFS by default), and that is not what cannot store the metadata (release issue I34).
/// </summary>
internal enum DestinationHolder
{
    /// <summary>A share on another computer, whatever file system it reports.</summary>
    NetworkShare,

    /// <summary>A local volume, by the name of its file system.</summary>
    FileSystem,

    /// <summary>A local volume whose file system is not known.</summary>
    Destination,
}
