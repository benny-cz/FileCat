using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Edit;

/// <summary>
/// Why a copy of an edited file was not saved where the person chose, when that is for the person to change. The exception
/// carries it (<see cref="Fault.Reason{TReason}"/>), and its message is the whole explanation.
/// </summary>
public enum EditSaveProblem
{
    None,
    /// <summary>Another file has the name.</summary>
    NewNameNeeded,
    /// <summary>The place cannot create a file without risking to replace one.</summary>
    OtherLocationNeeded,
}

/// <summary>The two refusals, which more than one system's file operations raise.</summary>
internal static class EditSaveRefusal
{
    public static IOException NewNameNeeded(Exception? inner = null)
    {
        var error = Fault.New<IOException>(
            EditMsg.ChooseNewFileNameEditedCopyText, inner);
        Fault.SetReason(error, EditSaveProblem.NewNameNeeded);
        return error;
    }

    public static NotSupportedException OtherLocationNeeded()
    {
        var error = Fault.New<NotSupportedException>(
            EditMsg.ThisLocationCannotSaveEditedCopyText);
        Fault.SetReason(error, EditSaveProblem.OtherLocationNeeded);
        return error;
    }
}
