using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class CabUiTextTests
{
    [Fact]
    public void Canonical_text_and_singular_variants_come_from_their_own_sections()
    {
        Assert.Equal("There are 2 more listing notes.", CabUiText.Fill("CAB-N-10", new Dictionary<string, object> { ["count"] = 2 }, 2));
        Assert.Equal("There is 1 more listing note.", CabUiText.Text("CAB-N-10", 1));
        Assert.Equal("Use F5 to copy any files FileCat can read.", CabUiText.Text("CAB-RO-NEXT"));
        Assert.Equal("Windows does not trust the signer for this purpose.", CabUiText.Text("CAB-S-08d"));
        Assert.Throws<KeyNotFoundException>(() => CabUiText.Text("CAB-S-08b"));
        Assert.Equal("CAB", CabUiText.Text("CAB-D-20"));
        Assert.Equal("Remove the digital signature?", CabUiText.Title("CAB-RV-01"));
        Assert.Equal("Remove signature", CabUiText.Action("CAB-RV-01"));
    }

    [Fact]
    public void Text_of_several_messages_joins_them_and_follows_each_number()
    {
        Assert.Equal("“a.cab” had 1 of 5 files pass. Its data decoded successfully and every required block had a matching checksum. " +
            "Cabinet checksums detect accidental damage.",
            CabUiText.Fill("CAB-T-01", [new("archive", "a.cab"), new("passed", 1), new("total", 5)], count: 5, choice: "one"));
        Assert.StartsWith("1 of 2 data blocks has no checksum. Files that depend on it ", CabUiText.Fill("CAB-RV-04", [new("total", 2)], count: 1), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => CabUiText.Text("CAB-T-01", choice: "several"));
        Assert.Throws<ArgumentException>(() => CabUiText.Fill("CAB-T-09", [new("files", 2)], 2));
        Assert.Throws<KeyNotFoundException>(() => CabUiText.Fill("CAB-T-09", [], 2));
    }

    /// <summary>
    /// The texts that the tests read from the document itself. Every other text comes from the catalogs, whose tables in the
    /// document the tool writes. An ID leaves this list when its row becomes one of those.
    /// </summary>
    private static readonly string[] s_ownToDocument =
    [
        // Whole texts that the program puts together from several messages.
        "CAB-RV-03", "CAB-RV-13", "CAB-S-08", "CAB-S-31", "CAB-S-37", "CAB-E-NOTCAB", "CAB-T-20",
        "CAB-D-01", "CAB-D-02", "CAB-D-03", "CAB-D-04", "CAB-D-05", "CAB-D-06", "CAB-D-07", "CAB-D-08", "CAB-D-09", "CAB-D-09a", "CAB-D-10", "CAB-D-10x",
        "CAB-D-11", "CAB-D-12", "CAB-D-13", "CAB-D-14",
        // The reasons of CAB-S-08, which stand in its prose.
        "CAB-S-08a", "CAB-S-08c", "CAB-S-08d",
        // A text of the program inspector.
        "CAB-S-35",
        // The lists of choices of the Pack dialog.
        "CAB-P-08", "CAB-P-09", "CAB-P-10",
        // The texts of a release's documents.
        "CAB-REL-01r", "CAB-REL-01e", "CAB-REL-01s", "CAB-REL-01w", "CAB-REL-02", "CAB-REL-03",
        // The names of the format that stand inside other texts.
        "CAB-D-20", "CAB-D-23",
    ];

    [Fact]
    public void Document_itself_has_only_the_listed_texts() =>
        Assert.Equal(s_ownToDocument.Order(StringComparer.Ordinal), CabUiText.OwnToDocument.Order(StringComparer.Ordinal));
}
