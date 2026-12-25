using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>
/// What a saved comparison calls its previous side: the name of a saved analysis or of a file, or one of two fixed words,
/// which stay as they are in every language.
/// </summary>
[Tokens]
public static class AnalysisPreviousLabel
{
    public const string Observations = "Previous observations", Inventory = "captured inventory";

    /// <summary>The label as people see it, a name with at most <paramref name="maximum"/> characters.</summary>
    public static LocalizedText DisplayName(string label, int maximum) => label switch
    {
        Observations => AnalysisMsg.PreviousObservationsText,
        Inventory => AnalysisMsg.CapturedInventoryText,
        _ => AnalysisNames.Value(AnalysisNames.Display(label, maximum)),
    };
}
