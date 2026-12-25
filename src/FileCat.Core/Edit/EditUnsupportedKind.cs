namespace FileCat.Core.Edit;

/// <summary>Why the session list only keeps an edit's files for review instead of opening the edit.</summary>
public enum EditUnsupportedKind
{
    /// <summary>The edit can be opened.</summary>
    None,
    /// <summary>The record is too large, damaged, or belongs to another folder: <see cref="EditSessionRecord.UnsupportedReason"/> says which.</summary>
    RecordUnusable,
    /// <summary>A record of another FileCat version, or of an archive profile this one does not support.</summary>
    UnsupportedVersion,
    /// <summary>The folder holds a copy that was interrupted while FileCat made or removed it.</summary>
    InterruptedCreation,
    /// <summary>Another FileCat window or another program holds the folder.</summary>
    CopyingElsewhere,
    /// <summary>The storage or the folder was busy or could not be read: another look may decide it.</summary>
    Unchecked,
    /// <summary>The folder holds files of an edit but no record that speaks for them.</summary>
    IncompleteEdit,
}
