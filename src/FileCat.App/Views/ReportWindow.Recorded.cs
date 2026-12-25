using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class ReportWindow
{
    /// <summary>A document as it was recorded. It is English in every language, so a line above it says so.</summary>
    /// <param name="recordedUtc">When the document was captured.</param>
    [return: Technical]
    internal static string Recorded([Technical] string document, DateTime recordedUtc) =>
        Loc.Current.IsEnglish ? document : ReportsMsg.RecordedInEnglish(recordedUtc.ToLocalTime()) + "\n\n" + document;
}
