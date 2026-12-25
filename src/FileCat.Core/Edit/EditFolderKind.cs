namespace FileCat.Core.Edit;

/// <summary>Which folder of an edit a message about its content means. A named one goes by its own name.</summary>
internal enum EditFolderKind
{
    ThisFolder, UnfinishedCopyFiles,
    EditFolder, WorkingFolder,
    RetainedCopy, RetainedCopyFiles,
    /// <summary>The "files" folder of the retained copy with a name.</summary>
    NamedCopyFiles,
    /// <summary>A folder by its name.</summary>
    NamedFolder,
}
