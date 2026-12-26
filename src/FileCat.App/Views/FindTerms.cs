namespace FileCat.App.Views;

/// <summary>What the panel showed when Find was opened from a place that Find cannot search.</summary>
internal enum FindOrigin
{
    SftpFolder,
    FtpFolder,
    ArchiveFolder,
    Computer,
    NetworkShares,
    PortableDevice,
}

/// <summary>What the title of a search names: the text that was looked for, or the names.</summary>
internal enum FindSubject
{
    Text,
    Names,
}

/// <summary>What is the same in the files of a group of duplicates (equal content includes the size).</summary>
internal enum DuplicateBasis
{
    Name,
    Size,
    Content,
    NameAndSize,
    NameAndContent,
}

/// <summary>Which of a file's times a criterion of Find's dialog is about.</summary>
internal enum SearchedTime
{
    Modified,
    Created,
}
