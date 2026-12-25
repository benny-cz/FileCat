using FileCat.Core.Inspect;
using FileCat.Core.Localization;

namespace FileCat.Tests;

/// <summary>The texts of a report as people read them, to compare with expected ones.</summary>
internal static class InspectionTexts
{
    internal static (string Name, string Value) Shown(this InspectionField field) => (field.Name.ToString(), field.Value.ToString());

    internal static (string Name, string Value)[] Shown(this IEnumerable<InspectionField> fields) => [.. fields.Select(Shown)];

    internal static string[] Shown(this IEnumerable<LocalizedText> texts) => [.. texts.Select(text => text.ToString())];

    internal static IReadOnlyList<string[]> Shown(this IEnumerable<LocalizedText[]> rows) => [.. rows.Select(row => row.Shown())];
}
