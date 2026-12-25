extern alias tool;

using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary><c>docs</c>: the tables of documents that show texts of the catalogs (<c>CONVERSION_RULES.md</c> §8.6).</summary>
public sealed class DocsTests : IDisposable
{
    private const string Document = "docs/TEXTS.md";
    private readonly FixtureRepository _files = new();

    public DocsTests()
    {
        _files.RemoveCatalogs();
        _files.WriteMessages("""
            "Refused": { "text": "This cabinet is read-only.", "role": "error", "ref": "CAB-RO-02" },
            "Damaged": { "text": "The cabinet | is damaged:\n{reason}", "args": { "reason": "msg" }, "role": "error", "ref": "CAB-RO-01", "note": "The reason ends with a full stop." },
            "AskTitle": { "text": "_Remove the signature?", "role": "title", "note": "A question.", "ref": "CAB-RV-01/Title" },
            "AskText": { "text": "Changing the cabinet removes its signature.", "role": "dialogBody", "ref": "CAB-RV-01/Text" },
            "FoldersFirst": { "text": "A cabinet stores files only.", "role": "dialogBody", "ref": "CAB-RV-02/Text" },
            "FoldersTitle": { "text": "Leave out the folders?", "role": "title", "note": "A question.", "ref": "CAB-RV-02/Title" },
            "FoldersSecond": { "text": { "one": "{count} folder has none.", "other": "{count} folders have none." }, "args": { "count": "count" }, "plural": "count", "role": "dialogBody", "note": "After another sentence.", "ref": "CAB-RV-02/Text" },
            "Place": { "text": { "windows": "It is in the Recycle Bin.", "linux": "It is in the trash folder." }, "args": { "system": { "type": "enum", "of": "FileCat.Core.Localization.HostSystem", "members": ["windows", "linux"] } }, "select": "system", "role": "status", "ref": "PLACE-1" }
            """);
        _files.WriteMessages("""
            "Stopped": { "text": "The program stopped here.", "role": "status" },
            "Ended": { "text": "The program has ended.", "role": "status", "note": "Shown for a moment." }
            """, area: "Other");
    }

    public void Dispose() => _files.Dispose();

    private void WriteList(params string[] tables) => _files.Write("eng/localization/docs.json", $$"""{ "version": 1, "tables": [{{string.Join(",\n", tables)}}] }""");

    private static string Generated(string marker, string prefix) => $$"""{ "file": "{{Document}}", "marker": "{{marker}}", "refPrefix": "{{prefix}}" }""";

    private static string Owned(string marker, string columns, string more = "") => $$"""{ "file": "{{Document}}", "marker": "{{marker}}", "idColumn": "ID", "textColumns": [{{columns}}]{{more}} }""";

    private string Text() => File.ReadAllText(_files.Full(Document));

    private ToolRun Docs(params string[] options) => FixtureRepository.Run(["docs", "--root", _files.Root, .. options]);

    [Fact]
    public void Rewrites_only_between_markers()
    {
        WriteList(Generated("read-only", "CAB-RO-"), $$"""{ "file": "{{Document}}", "marker": "other", "component": "FileCat.Core", "area": "Other" }""");
        _files.Write(Document, """
            # Texts

            <!-- l10n:begin read-only -->
            | an old table |
            <!-- l10n:end -->
            Between: | CAB-RO-01 | stays |
              <!-- l10n:begin other -->
              <!-- l10n:end -->
            Last line
            """);
        Assert.Equal(["written: docs/TEXTS.md", "0 errors, 0 warnings, 0 notes"], Docs().Output);
        Assert.Equal("""
            # Texts

            <!-- l10n:begin read-only -->

            | ID | Text | Notes |
            |---|---|---|
            | CAB-RO-01 | The cabinet \| is damaged:<br>{reason} | The reason ends with a full stop. |
            | CAB-RO-02 | This cabinet is read-only. |  |

            <!-- l10n:end -->
            Between: | CAB-RO-01 | stays |
              <!-- l10n:begin other -->

            | ID | Text | Notes |
            |---|---|---|
            | Ended | The program has ended. | Shown for a moment. |
            | Stopped | The program stopped here. |  |

              <!-- l10n:end -->
            Last line
            """.ReplaceLineEndings("\n"), Text().ReplaceLineEndings("\n"));
        Assert.Equal("0 errors, 0 warnings, 0 notes", Assert.Single(Docs().Output)); // nothing more to write
    }

    [Fact]
    public void Generated_table_has_a_row_for_each_variant()
    {
        WriteList(Generated("places", "PLACE-"), Generated("reviews", "CAB-RV-02/T"));
        _files.Write(Document, "<!-- l10n:begin places -->\n<!-- l10n:end -->\n<!-- l10n:begin reviews -->\n<!-- l10n:end -->\n");
        Assert.Equal(0, Docs().ExitCode);
        Assert.Equal(
            [
                "| PLACE-1[linux] | It is in the trash folder. |  |",
                "| PLACE-1[windows] | It is in the Recycle Bin. |  |",
                "| CAB-RV-02/Text | A cabinet stores files only. |  |",
                "| CAB-RV-02/Text#one | {count} folder has none. | After another sentence. |",
                "| CAB-RV-02/Text#other | {count} folders have none. | After another sentence. |",
                "| CAB-RV-02/Title | Leave out the folders? | A question. |",
            ],
            Text().Split('\n').Where(l => l.StartsWith('|') && !l.StartsWith("| ID", StringComparison.Ordinal) && !l.StartsWith("|---", StringComparison.Ordinal)));
    }

    /// <summary>The form of the CAB document: its own rows, order and other columns.</summary>
    private const string OwnTables = """
        <!-- l10n:begin refusals -->
        | ID | Text | Max |
        |---|---|---|
        | CAB-RO-02 | an old text | 135 |
        | CAB-RO-01 | a \| b |— |
        <!-- l10n:end -->

        <!-- l10n:begin reviews -->
        | ID | Title | Text | Max |
        |---|---|---|---|
        | CAB-RV-01 | | |  12 |
        | CAB-RV-02 | x | x | 1 \| 2 |
        <!-- l10n:end -->

          <!-- l10n:begin for-one -->
          | ID | Text when the number is 1 |
          |---|---|
          | CAB-RV-02 (`{count}` is 1) | x |
          <!-- l10n:end -->
        """;

    private static readonly string[] s_ownTables = [Owned("refusals", "\"Text\""), Owned("reviews", "\"Title\", \"Text\""), Owned("for-one", "\"Text when the number is 1\"", ", \"form\": \"one\"")];

    [Fact]
    public void Documents_own_table_gets_its_text_cells_only()
    {
        WriteList(s_ownTables);
        _files.Write(Document, OwnTables.Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Equal(["written: docs/TEXTS.md", "0 errors, 0 warnings, 0 notes"], Docs().Output);
        Assert.Equal("""
            <!-- l10n:begin refusals -->
            | ID | Text | Max |
            |---|---|---|
            | CAB-RO-02 | This cabinet is read-only. | 135 |
            | CAB-RO-01 | The cabinet \| is damaged:<br>{reason} |— |
            <!-- l10n:end -->

            <!-- l10n:begin reviews -->
            | ID | Title | Text | Max |
            |---|---|---|---|
            | CAB-RV-01 | _Remove the signature? | Changing the cabinet removes its signature. |  12 |
            | CAB-RV-02 | Leave out the folders? | A cabinet stores files only. {count} folders have none. | 1 \| 2 |
            <!-- l10n:end -->

              <!-- l10n:begin for-one -->
              | ID | Text when the number is 1 |
              |---|---|
              | CAB-RV-02 (`{count}` is 1) | A cabinet stores files only. {count} folder has none. |
              <!-- l10n:end -->
            """.ReplaceLineEndings("\n"), Text());
        Assert.Equal(0, Docs("--check").ExitCode);

        // A document with the line ends of Windows keeps them.
        File.WriteAllText(_files.Full(Document), OwnTables.ReplaceLineEndings("\r\n"));
        Assert.Equal(0, Docs().ExitCode);
        Assert.Equal(Text().Count(c => c == '\n'), Text().Count(c => c == '\r'));
        Assert.Equal(0, Docs("--check").ExitCode);
    }

    [Fact]
    public void Check_mode_fails_on_a_stale_table()
    {
        WriteList(s_ownTables);
        _files.Write(Document, OwnTables.ReplaceLineEndings("\n"));
        Assert.Equal(0, Docs().ExitCode);
        string old = Text();
        _files.Change("src/FileCat.Core/Messages/Sample.messages.json", "Leave out the folders?", "Leave out these folders?");
        var run = Docs("--check");
        Assert.Equal((1, "docs/TEXTS.md(12,1): error L10N-DOCS: the table is not what the catalogs say; run filecat-l10n docs"), (run.ExitCode, run.Output[0]));
        Assert.Equal(old, Text());
        Assert.Equal(0, Docs().ExitCode);
        Assert.Contains("| Leave out these folders? |", Text(), StringComparison.Ordinal);
    }

    [Fact]
    public void Row_without_a_message_and_message_without_a_row_are_errors()
    {
        WriteList(s_ownTables);
        _files.Write(Document, OwnTables.ReplaceLineEndings("\n").Replace("CAB-RO-02 | an old text", "CAB-RO-09 | an old text", StringComparison.Ordinal));
        var run = Docs();
        Assert.Equal(1, run.ExitCode);
        Assert.Equal(["docs/TEXTS.md: no message has the reference CAB-RO-09", "src/FileCat.Core/Messages/Sample.messages.json: Core.Sample.Refused: no table of docs/TEXTS.md has a cell for CAB-RO-02"],
            run.Findings.Select(f => $"{f.File}: {f.Message}"));
        Assert.Contains("an old text", Text(), StringComparison.Ordinal); // and nothing is written

        // One column without a message is a description of the document's own.
        _files.Change("src/FileCat.Core/Messages/Sample.messages.json", ", \"ref\": \"CAB-RV-01/Text\"", "");
        _files.Write(Document, OwnTables.ReplaceLineEndings("\n").Replace("| CAB-RV-01 | | |", "| CAB-RV-01 | | The lines below |", StringComparison.Ordinal));
        Assert.Equal("docs/TEXTS.md(11,1): note L10N-DOCS: no message has the reference CAB-RV-01/Text, so the cell stays as it is", Docs().Output[1]);
        Assert.Contains("| CAB-RV-01 | _Remove the signature? | The lines below |", Text(), StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_marker_is_an_error()
    {
        const string Good = "<!-- l10n:begin a -->\n<!-- l10n:end -->\n";
        WriteList(Generated("a", "CAB-RO-"));
        Fails("<!-- l10n:begin b -->\n<!-- l10n:end -->\n" + Good, 1, "eng/localization/docs.json does not know the marker b");
        Fails("Text\n", 1, "the document has no marker a, which eng/localization/docs.json names");
        Fails(Good + "x\n" + Good, 4, "the marker a stands twice in the document");
        Fails(Good + "<!-- l10n:end -->\n", 3, "the end of a marker without its beginning");
        Fails("\n<!-- l10n:begin a -->\n", 2, "the marker a has no end");
        WriteList(Generated("a", "CAB-XX-"));
        Fails(Good, 1, "no message belongs to the table a");
        WriteList(Owned("a", "\"Text\""));
        Fails(Good, 1, "there is no table inside the marker a");
        Fails("<!-- l10n:begin a -->\n| ID | Words |\n|---|---|\n<!-- l10n:end -->\n", 2, "the table a has no column “Text”");
        Fails("<!-- l10n:begin a -->\n| ID | Text |\n|---|---|\n| PLACE-1 |\n<!-- l10n:end -->\n", 4, "the row has 1 cells and the table 2 columns");

        void Fails(string document, int line, string problem)
        {
            _files.Write(Document, document);
            var run = Docs("--check");
            Assert.Equal(1, run.ExitCode);
            Assert.Contains(run.Findings, f => (f.File, f.Line, f.Rule, f.Message) == (Document, line, "L10N-DOCS", problem));
            Docs();
            Assert.Equal(document, Text());
        }
    }

    [Theory]
    [InlineData("""{ "file": "docs/NONE.md", "marker": "a", "refPrefix": "A-" }""", "there is no document docs/NONE.md")]
    [InlineData("""{ "file": "docs/TEXTS.md", "marker": "A b", "refPrefix": "A-" }""", "“A b” is no name of a marker: lower-case letters, digits and hyphens")]
    [InlineData("""{ "file": "docs/TEXTS.md", "marker": "a", "refPrefix": "A-", "idColumn": "ID" }""", "a table has the unknown member “idColumn”")]
    [InlineData("""{ "file": "docs/TEXTS.md", "marker": "a", "component": "FileCat.Core" }""", "a table has no “area”")]
    [InlineData("""{ "file": "docs/TEXTS.md", "marker": "a", "idColumn": "ID", "textColumns": [] }""", "a table that the document owns has at least one text column")]
    [InlineData("""{ "file": "docs/TEXTS.md", "marker": "a", "refPrefix": "A-" }, { "file": "docs/TEXTS.md", "marker": "a", "refPrefix": "B-" }""", "the document has two entries for the marker a")]
    public void List_of_the_documents_is_checked(string entry, string problem)
    {
        _files.Write(Document, "");
        WriteList(entry);
        var run = Docs();
        Assert.Equal(1, run.ExitCode);
        Assert.Contains(run.Findings, f => (f.File, f.Rule, f.Message) == ("eng/localization/docs.json", "V-02", problem));
    }
}
