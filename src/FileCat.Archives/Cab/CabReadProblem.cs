using FileCat.Core.Archives.Cab;
using FileCat.Core.Localization;

namespace FileCat.Archives.Cab;

/// <summary>Why a cabinet file's data cannot be read, where that is no damage of the cabinet it stands in.</summary>
internal enum CabReadProblem
{
    None,
    /// <summary>The data begins or continues in a cabinet of the set that is missing or does not fit the set.</summary>
    SetPartMissing,
}

internal static class CabReadErrors
{
    internal static InvalidDataException SetPartMissing()
    {
        var error = Fault.New<InvalidDataException>(CabTexts.SetError);
        Fault.SetReason(error, CabReadProblem.SetPartMissing);
        return error;
    }
}
