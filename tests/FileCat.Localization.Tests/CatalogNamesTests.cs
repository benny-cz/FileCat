using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>Names of FileCat's that a person types, such as that of a place (<c>docs/design/localization/CONVERSION_RULES.md</c> §5).</summary>
public sealed class CatalogNamesTests
{
    private static readonly SampleMessages Sample = new("""
        "Bin": { "text": "Recycle Bin", "deferred": true, "role": "label", "note": "The place of the deleted files" }
        """, ("cs", "Bin", "Koš"), ("de", "Bin", "Papierkorb"));

    [Fact]
    public void Matches_the_rendering_and_the_English_text_without_regard_to_case()
    {
        using (Loc.UseForTest(Sample.Language("cs")))
            Assert.All(["Koš", "koš", "KOŠ", "Recycle Bin", "recycle bin", "RECYCLE BIN"], Matches);
        using (Loc.UseForTest(Sample.Language("de")))
            Assert.All(["Papierkorb", "PAPIERKORB", "Recycle bin"], Matches);
        using (Loc.UseForTest("en"))
        {
            Assert.All(["Recycle Bin", "recycle bin"], Matches);
            Refuses("Koš");
        }
    }

    [Fact]
    public void Trims_and_normalizes_the_input()
    {
        using var scope = Loc.UseForTest(Sample.Language("cs"));

        // The same letter written as two characters, as macOS writes it.
        string inTwo = "Kos" + (char)0x030C;
        Assert.All([" Koš ", "\tkoš", inTwo, " " + inTwo.ToUpperInvariant(), "  recycle bin "], Matches);
    }

    [Fact]
    public void Does_not_match_another_word()
    {
        using var scope = Loc.UseForTest(Sample.Language("cs"));

        Assert.All(["Kos", "Koše", "Papierkorb", "Bin", "Recycle", "RecycleBin", "Recycle  Bin", "", " ", null, "Ko" + (char)0xD800], Refuses);
        Assert.False(CatalogNames.Matches("", LocalizedText.Empty));
        Assert.False(CatalogNames.Matches(null, LocalizedText.Empty));
    }

    private static void Matches(string typed) => Assert.True(CatalogNames.Matches(typed, Sample.Text("Bin")), $"“{typed}” is not the name.");

    private static void Refuses(string? typed) => Assert.False(CatalogNames.Matches(typed, Sample.Text("Bin")), $"“{typed}” is the name.");
}
