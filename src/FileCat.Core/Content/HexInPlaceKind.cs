namespace FileCat.Core.Content;

/// <summary>Why the hex editor would write into a file in place, for the sentence that refuses it for protected content.</summary>
public enum HexInPlaceKind
{
    /// <summary>To save the changes.</summary>
    Saving,

    /// <summary>To finish or undo an interrupted save.</summary>
    Recovery,
}
