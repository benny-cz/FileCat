namespace FileCat.Platform.Windows.Archives;

/// <summary>What is wrong with a file that should be an archive, where the caller words it for the person.</summary>
internal enum ArchiveFileProblem
{
    None,
    /// <summary>A folder, a link, a cloud file, or a file that is being removed.</summary>
    NotRegular,
}
