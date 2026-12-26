extern alias tool;

using System.Text;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary>The files that translators edit, in the one form that the repository has them in (<c>CATALOG_FORMAT.md</c> §6).</summary>
public sealed class PoFileTests
{
    /// <summary>Every construct, written as the tool writes it.</summary>
    private const string Whole = """
        # The first translators of these texts.
        #
        msgid ""
        msgstr ""
        "Project-Id-Version: FileCat\n"
        "Last-Translator: a translator\n"
        "Language: de\n"
        "Plural-Forms: nplurals=2; plural=(n != 1);\n"

        # Machine draft: a-model, 2026-12-01, glossary 0123456789ab
        # Draft note: the English text can mean two things
        #. Shown in the status line.
        #. {name}: a file or folder name, for example "report.pdf".
        #. Role: status
        #, fuzzy, max-length:80, python-brace-format
        #| msgid "Removed “{name}”."
        msgctxt "Core.Jobs.DeletedItem"
        msgid "Deleted “{name}”."
        msgstr "„{name}“ wurde gelöscht."

        #. Role: status
        #, python-brace-format
        #| msgid "{count} item"
        #| msgid_plural "{count} items"
        msgctxt "Core.Jobs.Items[trash]@2"
        msgid "{count} file"
        msgid_plural "{count} files"
        msgstr[0] "{count} Datei"
        msgstr[1] "{count} Dateien"

        msgctxt "Core.Jobs.Lines"
        msgid ""
        "First line\n"
        "\n"
        "Third \"line\", C:\\Work\tand a tab"
        msgstr ""

        # Kept for a message that may come back.
        #. Source contract: 0123
        #, fuzzy
        #~| msgid "Older"
        #~ msgctxt "Core.Jobs.Gone"
        #~ msgid "Old"
        #~ msgstr ""
        #~ "Alt\n"
        #~ "und weg"

        #~ msgctxt "Core.Jobs.GoneToo"
        #~ msgid "{count} old one"
        #~ msgid_plural "{count} old ones"
        #~ msgstr[0] "{count} alte"
        #~ msgstr[1] "{count} alte"

        """;

    private static readonly PoFile File = Read(Whole);

    private static PoFile Read(string text)
    {
        var findings = new Findings();
        var file = PoReader.Read(Source(text, findings), findings);
        Assert.Empty(findings.All);
        return file!;
    }

    private static SourceText Source(string text, Findings findings) => SourceText.Of("lang/de/FileCat.Core/Jobs.po", Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n")), findings)!;

    private static PoEntry Entry(string id) => Assert.Single(File.Entries, e => e.Id == id);

    [Fact]
    public void Header_fields()
    {
        var header = File.Header!;

        Assert.Equal(["Project-Id-Version", "Last-Translator", "Language", "Plural-Forms"], header.Fields.Select(f => f.Key));
        Assert.Equal("nplurals=2; plural=(n != 1);", header["Plural-Forms"]);
        Assert.Equal("de", header["language"]);
        Assert.Null(header["X-Generator"]);
        Assert.Equal(["The first translators of these texts.", ""], header.Comments);
        Assert.DoesNotContain(File.Entries, e => e.Id.Length == 0);
    }

    [Fact]
    public void Header_has_the_fields_of_the_format_and_keeps_the_translators()
    {
        using var translations = new TranslationFixture("\"Done\": { \"text\": \"Everything is done now.\", \"role\": \"status\" }");
        translations.Sync();
        string path = TranslationFixture.PathOf("pt-BR");

        string[] fields =
        [
            "Project-Id-Version: FileCat", "Language: pt_BR", "MIME-Version: 1.0", "Content-Type: text/plain; charset=UTF-8", "Content-Transfer-Encoding: 8bit",
            "Plural-Forms: nplurals=3; plural=(n == 0 || n == 1) ? 0 : (n != 0 && n % 1000000 == 0) ? 1 : 2;",
            "X-FileCat-Component: FileCat.Core", "X-FileCat-Area: Sample", "X-Generator: filecat-l10n 1",
        ];
        Assert.StartsWith("msgid \"\"\nmsgstr \"\"\n" + string.Concat(fields.Select(f => $"\"{f}\\n\"\n")) + "\n", translations.Text(path), StringComparison.Ordinal);

        // An editor adds its own fields. Those that name people stay; the others would make each change noisy.
        translations.Files.Change(path, "\"Language: pt_BR\\n\"\n", "\"PO-Revision-Date: 2026-12-01 10:00+0100\\n\"\n\"X-Poedit-Bookmarks: 1\\n\"\n\"Language: pt_BR\\n\"\n\"Language-Team: a team\\n\"\n\"Last-Translator: a translator\\n\"\n");
        translations.Files.Change(path, "msgid \"\"\nmsgstr \"\"\n\"Project", "# Thanks to all.\n#, fuzzy\nmsgid \"\"\nmsgstr \"\"\n\"Project");
        translations.Sync();
        Assert.StartsWith("# Thanks to all.\nmsgid \"\"\nmsgstr \"\"\n\"Project-Id-Version: FileCat\\n\"\n\"Last-Translator: a translator\\n\"\n\"Language-Team: a team\\n\"\n\"Language: pt_BR\\n\"\n\"MIME",
            translations.Text(path), StringComparison.Ordinal);
        Assert.DoesNotContain("Poedit", translations.Text(path), StringComparison.Ordinal);
        Assert.DoesNotContain("Revision", translations.Text(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Entry_with_context_comments_and_flags()
    {
        var entry = Entry("Core.Jobs.DeletedItem");

        Assert.Equal(["Deleted “{name}”."], entry.English);
        Assert.Equal(["„{name}“ wurde gelöscht."], entry.Texts);
        Assert.Equal(["Shown in the status line.", "{name}: a file or folder name, for example \"report.pdf\".", "Role: status"], entry.Extracted);
        Assert.Equal(["fuzzy", "max-length:80", "python-brace-format"], entry.Flags);
        Assert.True(entry is { IsFuzzy: true, HasText: true, IsPlural: false, IsObsolete: false });
    }

    [Fact]
    public void Plural_entry()
    {
        var entry = Entry("Core.Jobs.Items[trash]@2");

        Assert.True(entry.IsPlural);
        Assert.Equal(["{count} file", "{count} files"], entry.English);
        Assert.Equal(["{count} Datei", "{count} Dateien"], entry.Texts);
        Assert.Equal(["{count} item", "{count} items"], entry.Previous!);
        Assert.Equal(2, entry.TextLines.Count);
        Assert.Equal(entry.TextLines[0] + 1, entry.TextLines[1]);
    }

    [Fact]
    public void Fuzzy_and_previous_msgid()
    {
        Assert.Equal(["Removed “{name}”."], Entry("Core.Jobs.DeletedItem").Previous!);
        Assert.Null(Entry("Core.Jobs.Lines").Previous);
        Assert.False(Entry("Core.Jobs.Items[trash]@2").IsFuzzy);
    }

    [Fact]
    public void Obsolete_entry()
    {
        var (entry, plural) = (Entry("Core.Jobs.Gone"), Entry("Core.Jobs.GoneToo"));

        Assert.True(entry is { IsObsolete: true, IsFuzzy: true });
        Assert.Equal(["Old"], entry.English);
        Assert.Equal(["Alt\nund weg"], entry.Texts);
        Assert.Equal(["Older"], entry.Previous!);
        Assert.Equal(["Kept for a message that may come back."], entry.Comments);
        Assert.Equal(["Source contract: 0123"], entry.Extracted);
        Assert.True(plural is { IsObsolete: true, IsPlural: true });
        Assert.Equal(2, File.Entries.Count(e => e.IsObsolete));
    }

    [Fact]
    public void Translator_comments_are_kept()
    {
        var entry = Entry("Core.Jobs.DeletedItem");
        Assert.Equal(["Machine draft: a-model, 2026-12-01, glossary 0123456789ab", "Draft note: the English text can mean two things"], entry.Comments);
        Assert.Equal(["the English text can mean two things"], entry.CommentsWith("Draft note:"));

        // Also by sync, when it writes the entry anew.
        using var translations = new TranslationFixture("\"Done\": { \"text\": \"Everything is done now.\", \"role\": \"status\" }");
        translations.Sync();
        translations.Change("de", "Done", e => e with { Comments = ["Same as English", "", "  two spaces before"], Texts = ["Everything is done now."] });
        translations.SetMessages("\"Done\": { \"text\": \"Everything is done by now.\", \"role\": \"status\" }");
        translations.Sync();
        Assert.Equal(["Same as English", "", "  two spaces before"], translations.Entry("de", "Done").Comments);
    }

    [Fact]
    public void Lines_are_never_wrapped_and_break_only_after_a_newline_escape()
    {
        string words = string.Join(' ', Enumerable.Repeat("a long text", 40));
        var entry = new PoEntry { Id = "Core.Jobs.Long", English = [words], Texts = [$"{words}\n{words}\n"] };

        Assert.Equal($"""
            msgctxt "Core.Jobs.Long"
            msgid "{words}"
            msgstr ""
            "{words}\n"
            "{words}\n"

            """.ReplaceLineEndings("\n"), PoWriter.Write(new PoFile { Entries = [entry] }));
    }

    [Fact]
    public void A_wrapped_file_is_normalized_by_sync()
    {
        using var translations = new TranslationFixture("""
            "Done": { "text": "Everything is done now, and nothing is left.", "role": "status" },
            "Lines": { "text": "One line.\nAnother line.", "role": "dialogBody", "note": "Two lines." }
            """);
        translations.Sync();
        translations.Draft("de", "Done", "Jetzt ist alles getan, und nichts bleibt übrig.");
        translations.Draft("de", "Lines", "Eine Zeile.\nNoch eine Zeile.");
        string path = TranslationFixture.PathOf("de"), right = translations.Text(path);

        // An editor's form: strings over several lines, references, other line ends, a mark at the start, other flags and
        // letters written as two characters.
        string wrapped = right
            .Replace("msgstr \"Jetzt ist alles getan, und nichts bleibt übrig.\"", "msgstr \"\"\n\"Jetzt ist alles getan, \"\n\"und nichts bleibt u\u0308brig.\"", StringComparison.Ordinal)
            .Replace("msgstr \"\"\n\"Eine Zeile.\\n\"\n\"Noch eine Zeile.\"", "msgstr \"Eine Zeile.\\n\" \"Noch eine Zeile.\"", StringComparison.Ordinal)
            .Replace("#, fuzzy\nmsgctxt \"Core.Sample.Done\"", "#: src/Some.cs:12\n#, no-wrap,fuzzy\nmsgctxt  \"Core.Sample.Done\"", StringComparison.Ordinal);
        Assert.NotEqual(right, wrapped);
        translations.Files.Write(path, [.. "\uFEFF"u8, .. Encoding.UTF8.GetBytes(wrapped.Replace("\n", "\r\n", StringComparison.Ordinal))]);

        Assert.Equal(["written: " + path], translations.Sync());
        Assert.Equal(Encoding.UTF8.GetBytes(right), System.IO.File.ReadAllBytes(translations.Files.Full(path)));
    }

    [Fact]
    public void Round_trip_is_byte_identical()
    {
        Assert.Equal(Whole.ReplaceLineEndings("\n"), PoWriter.Write(File));

        using var translations = new TranslationFixture();
        var written = translations.Sync();
        Assert.True(written.Count > 11, "sync wrote no files");
        Assert.All(written, line =>
        {
            string path = line["written: ".Length..];
            Assert.Equal(translations.Text(path), PoWriter.Write(translations.Read(path)));
        });
    }

    /// <summary>A new name changes nothing that a person has approved, so the approval goes with the message.</summary>
    [Theory]
    [InlineData("App.Sample.CopyStarted", "App.Sample.TheCopyRuns", "App.Sample.TheCopyRuns", "Sample")]
    [InlineData("App.Sample.CopyStarted", "App.Window.CopyStarted", "App.Window.CopyStarted", "Window")]
    [InlineData("App.Sample", "App.Window", "App.Window.CopyStarted", "Window")]
    public void Rename_moves_the_entry_and_its_ledger_lines(string from, string to, string id, string area)
    {
        const string Messages = "src/FileCat.App/Messages/Sample.messages.json", Second = "lang/de/SECOND_PASS.tsv", Drawn = "lang/de/SAMPLE-B.population.tsv";
        using var product = new ProductFixture();
        var texts = new TranslationFixture(files: product.Files);
        // A message that quotes the one with the new name, and one whose note names it: both have it in their contracts.
        texts.Files.Change(Messages, "\"The copy has stopped.\", \"role\": \"notification\"", "\"The copy has stopped.\", \"role\": \"notification\", \"note\": \"Follows App.Sample.CopyStarted.\"");
        texts.Files.Change(Messages, "\"CopyStopped\"", "\"LookFor\": { \"text\": \"Look for “The copy has started.” in the list\", \"role\": \"help\", \"quotes\": [\"App.Sample.CopyStarted\"] },\n    \"CopyStopped\"");
        Assert.Equal(0, product.Run("generate").ExitCode);
        texts.Sync();

        string old = TranslationFixture.PathOf("de", "FileCat.App", "Sample");
        var drafts = new Dictionary<string, string> { ["App.Sample.CopyStarted"] = "Der Kopiervorgang läuft.", ["App.Sample.CopyStopped"] = "Der Kopiervorgang wurde beendet.", ["App.Sample.LookFor"] = "Suchen Sie „Der Kopiervorgang läuft.“ in der Liste" };
        var file = texts.Read(old);
        file = file with { Entries = [.. file.Entries.Select(e => drafts.TryGetValue(e.Id, out string? text) ? e with { Texts = [text], Comments = [$"Draft note: for {text}"] } : e)] };
        texts.Files.Write(old, PoWriter.Write(file));
        var approved = file.Entries.Where(e => drafts.ContainsKey(e.Id)).ToList();
        texts.Files.Write(ReviewLedger.PathOf("de"), TsvFile.Text(approved.Select(e => new[] { e.Id, EntryNotes.ContractOf(e)!, Fingerprint.Of(e.Texts), "a-reviewer", "2027-01-31", "!1", "" })
            .Append(["App.Sample.TheCopyRuns", new string('0', 64), new string('1', 64), "a-reviewer", "2027-01-30", "!0", ""]))); // of a message that is gone
        texts.Files.Write(Second, TsvFile.Text(approved.Select(e => new[] { e.Id, EntryNotes.ContractOf(e)!, Fingerprint.Of(e.Texts), "pass", "2027-01-31", "one-model", "another-model" })));
        texts.Files.Write(Drawn, $"# version 1, drawn at {new string('a', 40)}, tier B, size 0, seed x\n{TsvFile.Text(approved.Select(e => new[] { e.Id, EntryNotes.ContractOf(e)!, Fingerprint.Of(e.Texts) }))}");
        string drawn = texts.Text(Drawn);
        Assert.Empty(texts.Run("validate").Findings);

        var run = product.Run("rename", "--from", from, "--to", to);
        Assert.True(run.ExitCode == 0, string.Join('\n', run.Output) + run.Error);

        // Nothing is left to do for sync, and every text is approved as before.
        Assert.Equal(0, texts.Run("sync", "--check").ExitCode);
        Assert.Empty(texts.Run("validate").Findings);
        var renamed = texts.Read(TranslationFixture.PathOf("de", "FileCat.App", area)).Entries;
        Assert.Equal(["Der Kopiervorgang läuft."], Assert.Single(renamed, e => e.Id == id).Texts);
        Assert.Equal(["Draft note: for Der Kopiervorgang läuft."], Assert.Single(renamed, e => e.Id == id).Comments);
        Assert.Equal(from != "App.Sample", Path.Exists(texts.Files.Full(old)));
        Assert.Contains(texts.Run("stats", "--language", "de").Output, l => l.StartsWith("| de | tier B |", StringComparison.Ordinal) && l.Contains(" | 3 (", StringComparison.Ordinal));
        foreach (string ledger in new[] { ReviewLedger.PathOf("de"), Second })
        {
            string[] ids = [.. texts.Text(ledger).TrimEnd('\n').Split('\n').Select(l => l.Split('\t')[0])];
            Assert.Contains(id, ids);
            Assert.DoesNotContain("App.Sample.CopyStarted", ids);
            Assert.Equal(ids.Distinct().Order(StringComparer.Ordinal), ids);
        }

        // The record of what a review began with proves the draw of its sample, so it stays as it is.
        Assert.Equal(drawn, texts.Text(Drawn));
        Assert.Contains(run.Findings, f => f.File == Drawn && f.Message == $"App.Sample.CopyStarted keeps its old name here, because the draw follows from the names; {id} counts as a message that was added after the review");
    }

    [Fact]
    public void Escapes()
    {
        const string text = "a \"quoted\" word, C:\\new, a\ttab and\r\ntwo lines";
        string written = PoWriter.Write(new PoFile { Entries = [new PoEntry { Id = "Core.Jobs.Escapes", English = ["x"], Texts = [text] }] });

        Assert.Contains("msgstr \"\"\n\"a \\\"quoted\\\" word, C:\\\\new, a\\ttab and\\r\\n\"\n\"two lines\"\n", written, StringComparison.Ordinal);
        Assert.Equal([text], Assert.Single(Read(written).Entries).Texts);
        // C's other letters, which gettext's tools write for control characters.
        Assert.Equal(["\a\b\f\v"], Assert.Single(Read("msgctxt \"A\"\nmsgid \"x\"\nmsgstr \"\\a\\b\\f\\v\"\n").Entries).Texts);
    }

    /// <summary>The line of each finding is that of the text, from 1.</summary>
    [Theory]
    [InlineData("msgctxt \"A\"\nmsgid \"x\"\nmsgstr \"y\n", 3, "is not closed")]
    [InlineData("msgctxt \"A\"\nmsgid \"x\"\nmsgstr \"y\\\n", 3, "is not closed")]
    [InlineData("msgctxt \"A\"\nmsgid \"x\"\nmsgstr \"\\101\"\n", 3, "no escape")]
    [InlineData("msgctxt \"A\"\nmsgid \"x\"\nmsgstr \"y\" z\n", 3, "behind the string")]
    [InlineData("msgctxt \"A\"\nmsgid \"x\"\nmsgtext \"y\"\n", 3, "“msgtext” cannot stand here")]
    [InlineData("msgctxt \"A\"\nmsgid \"x\"\n", 1, "no “msgid” or no “msgstr”")]
    [InlineData("msgctxt \"A\"\nmsgstr \"x\"\n", 2, "“msgstr” cannot stand here")]
    [InlineData("msgid \"x\"\nmsgstr \"y\"\n", 1, "no “msgctxt”")]
    [InlineData("msgctxt \"A\"\nmsgid \"x\"\nmsgid_plural \"xs\"\nmsgstr[1] \"y\"\n", 4, "“msgstr[1]” cannot stand here")]
    [InlineData("msgctxt \"A\"\nmsgid \"x\"\nmsgid_plural \"xs\"\nmsgstr \"y\"\n", 4, "“msgstr” cannot stand here")]
    [InlineData("msgctxt \"A\"\nmsgid \"x\"\nmsgstr \"y\"\n\nmsgctxt \"A\"\nmsgid \"z\"\nmsgstr \"\"\n", 5, "A stands twice")]
    [InlineData("domain \"other\"\n", 1, "“domain” cannot stand here")]
    [InlineData("\"alone\"\n", 1, "without a keyword")]
    [InlineData("words of no kind\n", 1, "no line of a translation file")]
    [InlineData("msgctxt \"A\"\nmsgid \"x\"\n#~ msgstr \"y\"\n", 3, "partly obsolete")]
    public void A_broken_file_is_a_finding_at_its_line(string text, int line, string words)
    {
        var findings = new Findings();

        Assert.Null(PoReader.Read(Source(text, findings), findings));
        Assert.Contains(findings.All, f => f.Line == line && f is { Rule: "V-01", Level: FindingLevel.Error } && f.Message.Contains(words, StringComparison.Ordinal));
    }
}
