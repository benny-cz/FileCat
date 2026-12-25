extern alias tool;

using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary><c>sync</c> gives every language an entry for every English text, and says which translations no longer fit (<c>CATALOG_FORMAT.md</c> §6.5).</summary>
public sealed class SyncTests : IDisposable
{
    private const string Contract = "Source contract: ";
    private const string Deleted = """
        "Deleted": { "text": "Deleted {name} from the folder.", "args": { "name": "name" }, "role": "status", "note": "After one file was deleted." }
        """;
    private const string Files = """
        "Files": {
          "text": { "one": "{count} file is in the folder.", "other": "{count} files are in the folder." },
          "args": { "count": "count" }, "plural": "count", "role": "status"
        }
        """;

    private readonly TranslationFixture _translations = new($"{Deleted},\n{Files}");
    private readonly string _path = TranslationFixture.PathOf("de");

    public void Dispose() => _translations.Dispose();

    private PoEntry Entry(string name) => _translations.Entry("de", name);

    private static string ContractOf(PoEntry entry) => Assert.Single(entry.Extracted, c => c.StartsWith(Contract, StringComparison.Ordinal));

    [Fact]
    public void New_message_adds_an_empty_entry()
    {
        _translations.Sync();
        var before = Entry("Deleted");
        _translations.Draft("de", "Deleted", "{name} wurde gelöscht.");
        _translations.SetMessages($$"""
            {{Deleted}},
            {{Files}},
            "New": { "text": { "windows": "Open the {name} folder", "linux": "Open {name}" }, "args": { "name": "name", "system": { "type": "enum", "of": "FileCat.Core.Localization.HostSystem", "members": ["windows", "linux"] } }, "select": "system", "role": "button", "note": "Opens a folder." }
            """);

        var written = _translations.Sync();

        Assert.Equal(["{name} wurde gelöscht."], Entry("Deleted").Texts);
        Assert.Equal(before.Extracted, Entry("Deleted").Extracted);
        var entry = Entry("New[linux]");
        Assert.Equal(["Open {name}"], entry.English);
        Assert.Equal([""], entry.Texts);
        Assert.Equal(["python-brace-format"], entry.Flags);
        Assert.Equal(["Core.Sample.Deleted", "Core.Sample.Files", "Core.Sample.New[linux]", "Core.Sample.New[windows]"], _translations.Read(_path).Entries.Select(e => e.Id));
        // Every registered language that people read has the entry, also one that is switched off. The tool makes the texts of a test language.
        string[] languages = ["cs", "de", "es", "fr", "he", "pl", "pt-BR", "ru", "sk", "uk", "zh-Hans"];
        Assert.Equal(languages.Select(l => $"written: {TranslationFixture.PathOf(l)}").Order(StringComparer.Ordinal), written.Order(StringComparer.Ordinal));
        Assert.Equal(["cs", "de", "es", "fr", "he", "inno", "pl", "pt-BR", "ru", "sk", "uk", "zh-Hans"],
            Directory.EnumerateDirectories(_translations.Files.Full("lang"), "*", SearchOption.AllDirectories).Select(d => Path.GetFileName(d)).Where(n => !n.StartsWith("FileCat.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Entry_tells_the_translator_about_the_text()
    {
        _translations.SetMessages("""
            "Every": {
              "text": "{name} {path} {count} {number} {size} {code} {items} {again} {back} {copy}", "role": "status", "note": "Every kind of comment.", "max": 700, "safety": true,
              "args": { "name": "name", "path": "path", "count": "count", "number": { "type": "number", "example": "0.5" }, "size": { "type": "size", "example": "12 bytes" }, "code": "code", "items": "msg",
                        "again": "key", "back": { "type": "key", "chords": ["Escape", "Ctrl+Delete"] }, "copy": { "type": "command", "id": "file.copy" } }
            },
            "Files": { "text": { "one": "{count} file is there now.", "other": "{count} files are there now." }, "args": { "count": "count" }, "plural": "count", "role": "status" },
            "Replace": { "text": "_Replace it", "role": "button", "mnemonics": ["dialog.One", "dialog.Two"], "note": "The button." },
            "Row": { "fit": ["{esc} Back to where it was", "{esc} Back again", "{esc} Back"], "args": { "esc": { "type": "key", "chord": "Escape" } }, "role": "hint", "note": "A row.", "cells": 40 },
            "RowWithoutLimit": { "fit": ["A sentence that is a good deal longer than the other one is", "A short sentence"], "role": "status", "note": "Two widths." },
            "Wide": { "text": "A row of words here", "role": "hint", "cells": 30 }
            """);
        _translations.Sync();

        Assert.Equal(
        [
            "Every kind of comment.",
            "{name}: a file or folder name, for example \"report.pdf\".",
            "{path}: a path, for example \"C:\\Work\\report.pdf\".",
            "{count}: a count, for example 3.",
            "{number}: a number, for example 0.5.",
            "{size}: a size with its unit, for example \"12 bytes\".",
            "{code}: a technical identifier, the same in every language, for example \"0x80070005\".",
            "{items}: another text of FileCat, complete in itself.",
            "{again}: a key or a key combination, for example \"Strg+C\".",
            "{back}: a key or a key combination, here \"Esc\" or \"Strg+Entf\".",
            "{copy}: the key of a command, or the command's name when it has none, here file.copy.",
            "Role: status", "Maximum length: 700 characters", "Safety-critical: review first",
        ], Comments("Every"));
        Assert.Equal(["max-length:700", "python-brace-format"], Entry("Every").Flags);
        Assert.Equal(["{count}: a count, for example 3; selects the plural form.", "Role: status"], Comments("Files"));
        Assert.Equal(["The button.", "Role: button", "Access keys must be unique in group dialog.One", "Access keys must be unique in group dialog.Two"], Comments("Replace"));
        Assert.Empty(Entry("Replace").Flags);
        const string key = "{esc}: a key or a key combination, here \"Esc\".";
        Assert.Equal(["A row.", key, "Role: hint"], Comments("Row@1"));
        Assert.Equal(["A row.", key, "Role: hint", "Not wider than step 1", "Shorter text for a narrow row (step 2 of 3)"], Comments("Row@2"));
        Assert.Equal(["A row.", key, "Role: hint", "Maximum width: 40 cells", "Shorter text for a narrow row (step 3 of 3)"], Comments("Row@3"));
        Assert.Contains("Maximum width: 59 cells", Comments("RowWithoutLimit@2"));
        Assert.Contains("Maximum width: 30 cells", Comments("Wide"));

        // All but the last, which is the contract.
        IEnumerable<string> Comments(string name) => Entry(name) is var entry && ContractOf(entry) == entry.Extracted[^1] ? entry.Extracted.SkipLast(1) : [];
    }

    [Fact]
    public void Removed_message_becomes_obsolete()
    {
        _translations.Sync();
        _translations.Draft("de", "Deleted", "{name} wurde gelöscht.");
        _translations.Change("de", "Deleted", e => e with { Comments = ["Draft note: something"] });
        string contract = ContractOf(Entry("Deleted"));
        _translations.SetMessages(Files);
        _translations.Sync();

        var entries = _translations.Read(_path).Entries;
        Assert.Equal(["Core.Sample.Files", "Core.Sample.Deleted"], entries.Select(e => e.Id));
        var gone = entries[1];
        Assert.True(gone is { IsObsolete: true, IsFuzzy: true });
        Assert.Equal((IEnumerable<string>)["{name} wurde gelöscht."], gone.Texts);
        Assert.Equal((IEnumerable<string>)["Draft note: something"], gone.Comments);
        // The comments for translators go; the one that says what the entry was made for stays, so that it can come back.
        Assert.Equal((IEnumerable<string>)[contract], gone.Extracted);
        Assert.Contains("#~ msgctxt \"Core.Sample.Deleted\"\n#~ msgid \"Deleted {name} from the folder.\"\n#~ msgstr \"{name} wurde gelöscht.\"\n", _translations.Text(_path), StringComparison.Ordinal);
        Assert.Empty(_translations.Sync());

        // An area that is gone leaves its translations behind too, and a file goes with its last entry.
        File.Delete(_translations.Files.Full("src/FileCat.Core/Messages/Sample.messages.json"));
        _translations.Sync();
        Assert.All(_translations.Read(_path).Entries, e => Assert.True(e.IsObsolete));
        Assert.Contains("removed: " + _path, _translations.Sync("--drop-obsolete"));
        Assert.False(File.Exists(_translations.Files.Full(_path)));
    }

    [Fact]
    public void Changed_English_marks_fuzzy_and_keeps_the_previous_text()
    {
        _translations.Sync();
        _translations.Change("de", "Deleted", e => e with { Texts = ["{name} wurde gelöscht."] });
        _translations.Change("de", "Files", e => e with { Texts = ["{count} Datei ist im Ordner.", "{count} Dateien sind im Ordner."] });
        _translations.SetMessages($"{Deleted.Replace("from the folder", "from its folder")},\n{Files.Replace("files are in the", "files are now in the")}");
        _translations.Sync();

        var entry = Entry("Deleted");
        Assert.Equal((IEnumerable<string>)["Deleted {name} from its folder."], entry.English);
        Assert.Equal((IEnumerable<string>)["Deleted {name} from the folder."], entry.Previous!);
        Assert.Equal((IEnumerable<string>)["{name} wurde gelöscht."], entry.Texts);
        Assert.Equal((IEnumerable<string>)["fuzzy", "python-brace-format"], entry.Flags);
        var plural = Entry("Files");
        Assert.Equal((IEnumerable<string>)["{count} file is in the folder.", "{count} files are in the folder."], plural.Previous!);
        Assert.True(plural is { IsFuzzy: true, HasText: true });
        // A second change puts the text before it in the place of the first one, and an entry without a text has nothing to mark.
        _translations.SetMessages(Deleted.Replace("from the folder", "out of its folder"));
        _translations.Sync();
        Assert.Equal((IEnumerable<string>)["Deleted {name} from its folder."], Entry("Deleted").Previous!);
        Assert.True(_translations.Entry("fr", "Deleted") is { Previous: null, IsFuzzy: false });
    }

    [Fact]
    public void Changed_placeholders_empty_the_translation()
    {
        _translations.Sync();
        _translations.Draft("de", "Deleted", "{name} wurde gelöscht.");
        _translations.Draft("de", "Files", "Eine Datei ist im Ordner.", "{count} Dateien sind im Ordner.");
        _translations.Change("de", "Deleted", e => e with { Comments = ["A translator's remark"] });
        _translations.SetMessages("""
            "Deleted": { "text": "Deleted {name} from {folder}.", "args": { "name": "name", "folder": "path" }, "role": "status", "note": "After one file was deleted." },
            "Files": {
              "text": { "one": "{total} file is in {folder}.", "other": "{total} files are in {folder}." },
              "args": { "total": "count", "folder": "path" }, "plural": "total", "role": "status", "note": "What a folder holds."
            }
            """);
        _translations.Sync();

        var entry = Entry("Deleted");
        Assert.True(entry is { HasText: false, IsFuzzy: false, Previous: null });
        Assert.Equal((IEnumerable<string>)["A translator's remark"], entry.Comments);
        Assert.Equal((IEnumerable<string>)["", ""], Entry("Files").Texts);
    }

    /// <summary>What a translation showed is right as long as it shows the same values, so it stays for the person who looks at it again.</summary>
    [Fact]
    public void Message_that_gets_or_loses_its_plural_keeps_its_text()
    {
        _translations.SetMessages("""
            "Deleted": { "text": "Deleted files so far: {count}", "args": { "count": "count" }, "role": "status" },
            "Files": { "text": { "one": "{count} file is in the folder.", "other": "{count} files are in the folder." }, "args": { "count": "count" }, "plural": "count", "role": "status" }
            """);
        _translations.Sync();
        _translations.Draft("cs", "Deleted", "Smazané soubory: {count}");
        _translations.Draft("cs", "Files", "{count} soubor", "{count} soubory", "{count} souborů");
        _translations.SetMessages("""
            "Deleted": { "text": { "one": "Deleted {count} file so far", "other": "Deleted {count} files so far" }, "args": { "count": "count" }, "plural": "count", "role": "status" },
            "Files": { "text": "Files in the folder: {count}", "args": { "count": "count" }, "role": "status" }
            """);
        _translations.Sync();

        var (gets, loses) = (_translations.Entry("cs", "Deleted"), _translations.Entry("cs", "Files"));
        Assert.Equal(Enumerable.Repeat("Smazané soubory: {count}", 3), gets.Texts);
        Assert.Equal((IEnumerable<string>)["Deleted files so far: {count}"], gets.Previous!);
        Assert.Equal((IEnumerable<string>)["{count} souborů"], loses.Texts);
        Assert.Equal(2, loses.Previous!.Count);
        Assert.True(gets.IsFuzzy && loses.IsFuzzy);
    }

    [Theory]
    [InlineData("\"note\": \"After one file was deleted.\"", "\"note\": \"After one file or folder was deleted.\"")]
    [InlineData("\"role\": \"status\"", "\"role\": \"notification\"")]
    [InlineData("\"role\": \"status\"", "\"role\": \"status\", \"max\": 200")]
    [InlineData("\"role\": \"status\"", "\"role\": \"status\", \"cells\": 200")]
    [InlineData("\"role\": \"status\"", "\"role\": \"status\", \"safety\": true")]
    [InlineData("{ \"name\": \"name\" }", "{ \"name\": \"text\" }")]
    public void Changed_source_contract_without_wording_change_marks_needs_review(string old, string replacement)
    {
        _translations.Sync();
        _translations.Change("de", "Deleted", e => e with { Texts = ["{name} wurde gelöscht."] });
        string contract = ContractOf(Entry("Deleted"));
        _translations.SetMessages(Deleted.Replace(old, replacement, StringComparison.Ordinal));
        _translations.Sync();

        var entry = Entry("Deleted");
        Assert.NotEqual(contract, ContractOf(entry));
        Assert.True(entry.IsFuzzy);
        // The mark of a text that needs review is the English that it was made for, which here is the present one.
        Assert.Equal(entry.English, entry.Previous!);
        Assert.Equal((IEnumerable<string>)["{name} wurde gelöscht."], entry.Texts);
        Assert.False(_translations.Entry("fr", "Deleted").IsFuzzy);
    }

    [Theory]
    [InlineData("\"role\": \"status\"", "\"role\": \"status\", \"deferred\": true")]
    [InlineData("\"role\": \"status\"", "\"role\": \"status\", \"ref\": \"CAB-RO-01\"")]
    [InlineData("{ \"name\": \"name\" }", "{ \"name\": { \"type\": \"name\", \"max\": 80 } }")] // the type's own limit, written out
    public void What_only_the_build_reads_changes_no_translation(string old, string replacement)
    {
        _translations.Sync();
        _translations.Change("de", "Deleted", e => e with { Texts = ["{name} wurde gelöscht."] });
        _translations.SetMessages($"{Deleted.Replace(old, replacement, StringComparison.Ordinal)},\n{Files}");

        Assert.Empty(_translations.Sync());
    }

    [Fact]
    public void Text_without_a_contract_needs_review()
    {
        _translations.Sync();
        _translations.Change("de", "Deleted", e => e with { Texts = ["{name} wurde gelöscht."], Extracted = [] });
        _translations.Change("de", "Files", e => e with { Extracted = [] });
        _translations.Sync();

        Assert.True(Entry("Deleted") is { IsFuzzy: true, Previous: not null });
        Assert.True(Entry("Files") is { IsFuzzy: false, Previous: null });
        ContractOf(Entry("Deleted"));
    }

    [Fact]
    public void Check_mode_fails_when_files_would_change()
    {
        var run = _translations.Run("sync", "--check");
        Assert.Equal(1, run.ExitCode);
        Assert.Contains(run.Findings, f => f.File == _path && f.Rule == "L10N-SYNC" && f.Level == "error");
        Assert.False(File.Exists(_translations.Files.Full(_path)));

        _translations.Sync();
        Assert.Equal(0, _translations.Run("sync", "--check").ExitCode);
        _translations.Files.Change(_path, "#. After one file was deleted.\n", "#. After a file was deleted.\n");
        string changed = _translations.Text(_path);
        Assert.Equal(_path, Assert.Single(_translations.Run("sync", "--check").Findings).File);
        Assert.Equal(changed, _translations.Text(_path));
    }

    [Fact]
    public void File_that_cannot_be_read_stops_all_of_them()
    {
        _translations.Sync();
        _translations.Files.Change(_path, "msgid \"Deleted {name} from the folder.\"", "msgid \"Deleted {name} from the folder.");
        _translations.SetMessages(Deleted.Replace("from the folder", "from its folder"));
        var run = _translations.Run("sync");

        Assert.Equal(1, run.ExitCode);
        Assert.Equal(("V-01", _path), Assert.Single(run.Findings) is var finding ? (finding.Rule, finding.File) : default);
        Assert.Contains("from the folder", _translations.Text(TranslationFixture.PathOf("fr")), StringComparison.Ordinal);

        _translations.Files.Write(TranslationFixture.PathOf("fr"), [0xC3, 0x28]);
        Assert.Contains(_translations.Run("sync").Findings, f => f.Message.Contains("not UTF-8", StringComparison.Ordinal));
    }

    [Fact]
    public void Sync_twice_changes_nothing()
    {
        Assert.NotEmpty(_translations.Sync());
        Assert.Empty(_translations.Sync());
        _translations.Draft("de", "Deleted", "{name} wurde gelöscht.");
        _translations.SetMessages(Deleted.Replace("from the folder", "from its folder"));
        Assert.NotEmpty(_translations.Sync());
        Assert.Empty(_translations.Sync());
    }

    [Fact]
    public void Returned_message_revives_its_obsolete_entry()
    {
        _translations.Sync();
        _translations.Change("de", "Deleted", e => e with { Texts = ["{name} wurde gelöscht."], Comments = ["Same as before"] });
        _translations.Draft("fr", "Deleted", "{name} a été supprimé.");
        string german = _translations.Text(_path), french = _translations.Text(TranslationFixture.PathOf("fr"));
        _translations.SetMessages(Files);
        _translations.Sync();
        Assert.NotEqual(german, _translations.Text(_path));

        // With another text it is a new message, and the old translation waits.
        _translations.SetMessages($"{Deleted.Replace("from the folder", "from its folder")},\n{Files}");
        _translations.Sync();
        Assert.False(Entry("Deleted").HasText);
        Assert.Single(_translations.Read(_path).Entries, e => e.IsObsolete);

        // With the same text it has its translation back, and the state that it had.
        _translations.SetMessages(Files);
        _translations.Sync();
        _translations.SetMessages($"{Deleted},\n{Files}");
        _translations.Sync();
        Assert.True(Entry("Deleted") is { IsFuzzy: false, HasText: true });
        _translations.Sync("--drop-obsolete");
        Assert.Equal(german, _translations.Text(_path));
        Assert.Equal(french, _translations.Text(TranslationFixture.PathOf("fr")));
    }

    [Fact]
    public void Drop_obsolete_removes_every_obsolete_entry()
    {
        _translations.Sync();
        _translations.SetMessages(Files);
        _translations.Sync();
        Assert.Contains(_translations.Read(_path).Entries, e => e.IsObsolete);

        _translations.Sync("--drop-obsolete");
        Assert.Equal(["Core.Sample.Files"], _translations.Read(_path).Entries.Select(e => e.Id));
    }

    [Fact]
    public void Message_that_stays_in_English_has_no_entry()
    {
        _translations.SetMessages($$"""
            {{Deleted}},
            "InEnglish": { "text": "A line for reports", "role": "report", "english": true }
            """);
        _translations.Sync();

        Assert.Equal(["Core.Sample.Deleted"], _translations.Read(_path).Entries.Select(e => e.Id));
        _translations.SetMessages("\"InEnglish\": { \"text\": \"A line for reports\", \"role\": \"report\", \"english\": true }");
        _translations.Sync("--drop-obsolete");
        Assert.False(File.Exists(_translations.Files.Full(_path)));
    }
}
