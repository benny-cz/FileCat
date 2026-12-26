namespace FileCat.Core.Edit;

/// <summary>What an exact removal is asked to remove, as its refusal names it.</summary>
internal enum RemovalKind
{
    /// <summary>A file of an edit, by its name.</summary>
    File,
    /// <summary>A copy that FileCat made for one commit, by its name.</summary>
    TemporaryCopy,
    OldWorkingCopy, OldEditRecord,
    ReviewedEditFolder, OldWorkingFolder, OldEditFolder, ListingScratch,
}

/// <param name="Name">The name of a file or of a temporary copy; everything else is known by its kind.</param>
internal readonly record struct RemovalSubject(RemovalKind Kind, string Name = "");
