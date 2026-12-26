using System.Text.RegularExpressions;
using FileCat.Localization.Tests.Support;
using FileCat.Tests;

namespace FileCat.Localization.Tests;

/// <summary><c>docs/design/cab/UI_TEXT.md</c>, the accepted wording of the cabinet texts, against the source catalogs.</summary>
public sealed partial class CabDocumentTableTests
{
    private const string Document = "docs/design/cab/UI_TEXT.md";

    /// <summary>The rows whose text is no message under their ID. An ID leaves this list when its text gets a message.</summary>
    private static readonly string[] s_withoutMessage =
    [
        // Whole texts that consist of the messages of their parts: CAB-S-08a, CAB-T-20a and so on.
        "CAB-S-08", "CAB-T-20",
        // Values of the information view; their labels are messages of the cabinet inspector.
        "CAB-D-06", "CAB-D-08", "CAB-D-13",
        // A text of the program inspector, for which the document has only a reading of its own.
        "CAB-S-35",
        // The lists of choices of the Pack dialog, whose words are messages of their own.
        "CAB-P-08", "CAB-P-09", "CAB-P-10",
        // Texts of a release's documents.
        "CAB-REL-01e", "CAB-REL-01r", "CAB-REL-01s", "CAB-REL-01w", "CAB-REL-02", "CAB-REL-03",
        // The names of the format that stand inside other texts.
        "CAB-D-20", "CAB-D-23",
    ];

    /// <summary>The first cell of a table's row that begins with an ID. A tool's row has the key of a form after it.</summary>
    [GeneratedRegex(@"^\s*\| (CAB-(?:[A-Z0-9]+-)+[A-Z0-9]+[a-z]*)", RegexOptions.Multiline)]
    private static partial Regex IdOfRow { get; }

    /// <summary>What follows an ID in <c>ref</c> when the document has a column for each part of a question.</summary>
    private static readonly string[] s_columns = ["/Title", "/Proceed label", "/Text"];

    [Fact]
    public void Every_CAB_ID_has_at_least_one_message()
    {
        string text = File.ReadAllText(Path.Combine(CatalogForTests.Root, Document));
        string[] ids = [.. IdOfRow.Matches(text).Select(row => row.Groups[1].Value).Distinct().Order(StringComparer.Ordinal)];
        // Several messages can share an ID: the sentences and the variants of one accepted text.
        Assert.Equal(s_withoutMessage.Order(StringComparer.Ordinal), ids.Where(id => CatalogForTests.ByRef(id).Count == 0 && !s_columns.Any(column => CatalogForTests.ByRef(id + column).Count > 0)));
    }

    [Fact]
    public void Document_tables_are_current()
    {
        var run = FixtureRepository.Run(["docs", "--check", "--root", CatalogForTests.Root]);
        Assert.True(run.ExitCode == 0, string.Join('\n', run.Output) + run.Error);
    }
}
