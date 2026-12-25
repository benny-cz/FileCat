namespace FileCat.Localization.Tool;

/// <summary>A text of the product, as the reports of <c>inventory</c> show it.</summary>
/// <param name="Class">The rule that counts it, or the technical position or the kind of marker that does not.</param>
/// <param name="Form">How it is written: <c>literal</c>, <c>interpolated</c>, <c>concatenation</c> or <c>builder</c>.</param>
/// <param name="Sink">What takes it.</param>
/// <param name="Text">The text with <c>{0}</c>, <c>{1}</c>, … for its values.</param>
/// <param name="Role">The role that its sink gives it.</param>
internal sealed record ProductText(string File, int Line, int Column, string Class, string Form, string Sink, string Text, bool IsProse, string? Role)
{
    public const string Counted = "A-01";

    public bool IsCounted => Class is Counted or OtherText.InAxaml or OtherText.InOtherFiles;
}

/// <summary>The rules for texts in files that are not C#.</summary>
internal static class OtherText
{
    public const string InAxaml = "A-10";
    public const string InOtherFiles = "A-11";
}

/// <summary>What the analyzer has found in one file of the product.</summary>
internal sealed class FileReport(string path, string project)
{
    public string Path { get; } = path;

    /// <summary>The project, or the component of a file that belongs to no .NET project.</summary>
    public string Project { get; } = project;

    public Findings Findings { get; } = new();
    public List<ProductText> Texts { get; } = [];
    public IReadOnlyList<Marker> Markers { get; set; } = [];

    /// <summary>The uses of the attributes that declare a string technical.</summary>
    public int ExemptingAttributes { get; set; }

    public int Exemptions => Markers.Count + ExemptingAttributes;
}
