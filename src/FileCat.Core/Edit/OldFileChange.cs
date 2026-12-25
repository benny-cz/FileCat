namespace FileCat.Core.Edit;

/// <summary>How a file of an old edit folder differs from what its adoption recorded.</summary>
internal enum OldFileChange
{
    Replaced, HasAnotherLink,
    /// <summary>Windows tells the two apart no further.</summary>
    LinkedOrNotRegular,
    ChangedSinceCopy,
}
