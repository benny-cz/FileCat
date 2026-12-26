using FileCat.Core.Localization;

namespace FileCat.Core.Inspect;

/// <summary>
/// One named value of a report. The name is text for people; code that looks for a field asks for its
/// <see cref="Key"/>.
/// </summary>
public readonly record struct InspectionField(LocalizedText Name, LocalizedText Value)
{
    /// <summary>One of <see cref="InspectionSection.Keys"/>, or null for a field that no code looks for.</summary>
    public string? Key { get; init; }

    public static implicit operator InspectionField((LocalizedText Name, LocalizedText Value) field) => new(field.Name, field.Value);
}
