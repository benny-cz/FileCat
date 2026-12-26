namespace FileCat.Core.Jobs;

/// <summary>How a row of an undo's report begins for a step that was not taken: the selector of its text.</summary>
internal enum UndoLineKind { NotAttempted, Failed, NotUndone, Kept }
