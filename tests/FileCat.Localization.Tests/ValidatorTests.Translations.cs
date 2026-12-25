extern alias tool;

using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary>The rules that are about translations.</summary>
public sealed partial class ValidatorTests
{
    private const string Folder = "The folder is gone now.", Plural = """
        { "text": { "one": "{count} folder is gone now.", "other": "{count} folders are gone now." }, "args": { "count": "count" }, "plural": "count", "role": "status" }
        """;

    private TranslationJudge Judge(string language, string body, string entry = "") => new(_repository, language, body, entry);

    /// <summary>A glossary with these names that stay as they are, and these terms.</summary>
    private void WriteGlossary(string[] names, params string[] terms) => _repository.WriteGlossary(names, terms);

    private static string Term(string id, string english, string forms, string fields = "") => FixtureRepository.Term(id, english, forms, fields);

    [Fact]
    public void V02_header_agrees_with_the_registration_list()
    {
        using var texts = new TranslationFixture($"\"Case\": {Text(Folder, "status")}");
        texts.Sync();
        string path = TranslationFixture.PathOf("pt-BR"), good = texts.Text(path);
        Assert.Empty(texts.Files.Validate().Findings);

        Fails("\"Language: pt_BR\\n\"", "\"Language: pt\\n\"", "“Language” of the header is “pt”, not “pt_BR”");
        Fails("nplurals=3", "nplurals=2", "“Plural-Forms” of the header is ");
        texts.Files.Write(path, good.Replace("\"Plural-Forms: nplurals=3; plural=(", "\"Plural-Forms: nplurals=3;  plural=( ", StringComparison.Ordinal)); // the same expression
        Assert.Empty(texts.Files.Validate().Findings);

        texts.Files.Write(path, good[(good.IndexOf("\n\n", StringComparison.Ordinal) + 2)..]);
        Assert.Contains(texts.Files.Validate().Findings, f => f.File == path && f is { Level: "error", Rule: "V-02" } && f.Message.Contains("header", StringComparison.Ordinal));

        void Fails(string old, string replacement, string words)
        {
            Assert.Contains(old, good, StringComparison.Ordinal);
            texts.Files.Write(path, good.Replace(old, replacement, StringComparison.Ordinal));
            var finding = Assert.Single(texts.Files.Validate().Findings);
            Assert.Equal((path, "error", "V-02"), (finding.File, finding.Level, finding.Rule));
            Assert.Contains(words, finding.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void V02_translations_stand_in_the_folder_of_a_component()
    {
        _repository.Write("lang/de/FileCat.Nothing/Sample.po", "");
        var finding = Assert.Single(_repository.Validate().Findings);
        Assert.Equal(("lang/de/FileCat.Nothing", "error", "V-02"), (finding.File, finding.Level, finding.Rule));
    }

    [Fact]
    public void V03_enabled_language_has_every_entry()
    {
        using var texts = new TranslationFixture($"\"Case\": {Text(Folder, "status")}");
        texts.Sync();
        texts.Files.Change(FixtureRepository.Languages, "\"enabled\": false, \"match\": [\"de\"]", "\"enabled\": true, \"match\": [\"de\"]");
        Assert.Empty(texts.Files.Validate().Findings);

        // A new text, a changed one and one that is gone, each without a run of sync.
        texts.SetMessages($"\"Case\": {Text("The folder has gone away.", "status")},\n\"New\": {Text(Folder, "status")},\n\"Newer\": {Text(Folder, "status")}");
        var findings = texts.Files.Validate().Findings;
        Assert.All(findings, f => Assert.Equal(("error", "V-03"), (f.Level, f.Rule)));
        Assert.Equal(
            ["2 English texts have no entry, the first is Core.Sample.New; run filecat-l10n sync", "Core.Sample.Case: the English text has changed; run filecat-l10n sync"],
            findings.Where(f => f.File == TranslationFixture.PathOf("de")).Select(f => f.Message));
        Assert.All(findings, f => Assert.StartsWith("lang/de/", f.File, StringComparison.Ordinal)); // the other languages are switched off

        texts.SetMessages($"\"New\": {Text(Folder, "status")}");
        Assert.Contains(texts.Files.Validate().Findings, f => f.Message == "no English text of the area has the ID Core.Sample.Case; run filecat-l10n sync");
        texts.Sync();
        Assert.Empty(texts.Files.Validate().Findings);

        File.Delete(texts.Files.Full(TranslationFixture.PathOf("de")));
        Assert.Equal("Core.Sample.New has no entry; run filecat-l10n sync", Assert.Single(texts.Files.Validate().Findings).Message);
    }

    [Fact]
    public void V04_placeholders_are_those_of_the_English_text()
    {
        var german = Judge("de", Text("The file {name} is in {folder}.", "status", "name: name", "folder: path"));
        german.Accepts("In {folder} ist die Datei {name}.");
        german.Accepts("{name}: Die Datei {name} ist in {folder}."); // once more than the English text
        german.Refuses("V-04", "leaves out {folder}", "Die Datei {name} ist da.");
        german.Refuses("V-04", "holds {name} 3 times, the English text 1 times", "{name}, {name}: Die Datei {name} ist in {folder}.");
        german.Refuses("V-04", "holds {file}, which the English text does not have", "Die Datei {name} ist in {folder}, sagt {file}.");
    }

    [Fact]
    public void V04_plural_placeholder_may_be_absent_only_for_a_single_integer_form()
    {
        Judge("de", Plural).Accepts("Ein Ordner ist weg.", "{count} Ordner sind weg.");
        Judge("de", Plural).Refuses("V-04", "leaves out {count}", "{count} Ordner ist weg.", "Die Ordner sind weg.");
        Judge("fr", Plural).Refuses("V-04", "leaves out {count}", "Un dossier a disparu.", "{count} de dossiers ont disparu.", "{count} dossiers ont disparu.");
        Judge("ru", Plural).Refuses("V-04", "leaves out {count}", "Одна папка исчезла.", "{count} папки исчезли.", "{count} папок исчезло.");
        Judge("he", Plural).Accepts("תיקיה אחת נעלמה.", "שתי תיקיות נעלמו.", "{count} תיקיות נעלמו.");

        Fails("V-04", "does not show the number {count}", Plural.Replace("{count} folder is", "One folder is", StringComparison.Ordinal));
    }

    [Fact]
    public void V05_directives_stand_in_the_catalogs_of_the_other_direction()
    {
        string body = Text("Look at the option here.", "status");
        Judge("he", body).Accepts("האפשרות {ltr:-a} כאן.");
        Judge("he", body).Refuses("V-05", "“{rtl:…}” stands only", "האפשרות {rtl:כאן} כאן.");
        Judge("de", body).Accepts("Die Option {{x}} ist hier.");
        Judge("de", body).Refuses("V-05", "“{ltr:…}” stands only", "Die Option {ltr:-a} ist hier.");
        Judge("de", body).Refuses("V-05", "", "Die Option { ist hier.");
    }

    [Fact]
    public void V06_entry_has_every_form_or_none()
    {
        var czech = Judge("cs", Plural);
        czech.Accepts("{count}\u00A0složka zmizela.", "{count}\u00A0složky zmizely.", "{count}\u00A0složek zmizelo.");
        czech.Accepts("", "", "");
        czech.Refuses("V-06", "for some plural forms only; the language has one, few, other", "{count} složka zmizela.", "", "{count} složek zmizelo.");
        czech.Refuses("V-06", "the entry has 2 texts; the language has the plural forms one, few, other", "{count} složka zmizela.", "{count} složek zmizelo.");
        Judge("cs", Text(Folder, "status")).Refuses("V-06", "the entry has plural forms, and the English text has none", "Složka zmizela.", "Složky zmizely.");
    }

    [Fact]
    public void V07_forbidden_character_in_a_translation_or_its_comment()
    {
        var german = Judge("de", Text(Folder, "status"));
        german.Refuses("V-07", "U+200E", $"Der Ordner{(char)0x200E} ist weg.");
        german.Refuses("V-07", "$(", "Der Ordner $(name) ist weg.");
        german.With($"Eine Notiz{(char)0x200B}").Refuses("V-07", "in a comment", "Der Ordner ist weg.");
        german.With("Eine Notiz").Accepts("Der Ordner ist weg.");
    }

    [Fact]
    public void V08_white_space_and_lines_of_a_translation()
    {
        var german = Judge("de", Text("The folder is gone.\nIt was empty.", "status"));
        german.Accepts("Der Ordner ist weg.\nEr war leer.");
        german.Refuses("V-08", "two spaces", "Der Ordner  ist weg.\nEr war leer.");
        german.Refuses("V-08", "ends with white space", "Der Ordner ist weg.\nEr war leer. ");
        german.Refuses("V-08", "the text has 0 line breaks, the English one 1", "Der Ordner ist weg. Er war leer.");
    }

    [Fact]
    public void V08_row_has_the_items_and_the_keys_of_the_English_one()
    {
        var german = Judge("de", Text("{enter}/{f3} Open it   {key:1-9} Use SHA-256  {esc} Back & close", "hint",
            """enter: { "type": "key", "chord": "Enter" }""", """f3: { "type": "key", "chord": "F3" }""", """esc: { "type": "key", "chord": "Escape" }"""));
        german.Accepts("{enter}/{f3} Öffnen   {key:1-9} SHA-256 nehmen  {esc} Zurück & schließen");
        german.Refuses("V-08", "the row has 2 items, the English one 3", "{enter}/{f3} Öffnen   {key:1-9} SHA-256 nehmen {esc} Zurück & schließen");
        german.Refuses("V-08", "2 spaces stand after item 1 of the row, in the English one 3", "{enter}/{f3} Öffnen  {key:1-9} SHA-256 nehmen  {esc} Zurück & schließen");
        german.Refuses("V-08", "item 1 of the row has {f3} / {enter} and not {enter} / {f3}", "{f3}/{enter} Öffnen   {key:1-9} SHA-256 nehmen  {esc} Zurück & schließen");
        german.Refuses("V-08", "item 3 of the row has {esc} and not {esc} &", "{enter}/{f3} Öffnen   {key:1-9} SHA-256 nehmen  {esc} Zurück, schließen");
        german.Refuses("V-08", "item 2 of the row leaves out “SHA-256”", "{enter}/{f3} Öffnen   {key:1-9} Prüfsumme nehmen  {esc} Zurück & schließen");
    }

    [Fact]
    public void V09_length_of_a_translation()
    {
        string limited = """{ "text": "Open the folder now.", "role": "label", "max": 24 }""";
        Judge("de", limited).Accepts("Ordner jetzt öffnen.");
        Judge("de", limited).Doubts("V-09", "the text has 27 characters with its placeholders at their longest; the most is 24", "Den Ordner sofort aufmachen");

        // Without a limit of its own a text may be three times as long as the English one, and 40 characters longer.
        string free = Text("Open it", "label");
        Judge("de", free).Accepts(new string('ä', 61));
        Judge("de", free).Doubts("V-09", "the most is 61", new string('ä', 62));
    }

    [Fact]
    public void V09_steps_do_not_grow_and_the_last_one_keeps_its_width()
    {
        using var texts = new TranslationFixture("""
            "Case": { "fit": ["Open the folder that has the name", "Open the folder"], "role": "hint", "note": "A row of a test.", "cells": 20 }
            """);
        texts.Sync();
        texts.Review("de", "Case@1", "Den Ordner mit dem Namen öffnen");
        texts.Review("de", "Case@2", "Den Ordner öffnen");
        Assert.Empty(texts.Files.Validate().Findings);

        // The limit is that of the last step, and full-width characters take two cells.
        texts.Review("de", "Case@2", "Den Ordner dort öffnen");
        Fails("Core.Sample.Case@2: the text takes 22 cells of a terminal with its placeholders at their longest; the most is 20", "error");
        texts.Draft("de", "Case@2", "Den Ordner dort öffnen");
        Fails("the text takes 22 cells", "warning");
        texts.Draft("de", "Case@2", "");
        texts.Review("zh-Hans", "Case@1", "打开文件夹");
        texts.Review("zh-Hans", "Case@2", "打开这个文件夹");
        Fails("Core.Sample.Case@2: the step takes 14 cells of a terminal, more than the 10 of the step before it", "error", "zh-Hans");

        void Fails(string words, string level, string language = "de")
        {
            var finding = Assert.Single(texts.Files.Validate().Findings);
            Assert.Equal((TranslationFixture.PathOf(language), level, "V-09"), (finding.File, finding.Level, finding.Rule));
            Assert.Contains(words, finding.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void V09_width_exception_comment_allows_a_reviewed_row_over_59_cells()
    {
        var german = Judge("de", """{ "fit": ["Open the folder that has the longest name", "Open the folder"], "role": "hint", "note": "A row of a test." }""", "@2");
        string wide = "Den Ordner öffnen, der den allerlängsten Namen von allen hat";
        Assert.Equal(60, wide.Length);
        german.Accepts(wide[..^1]);
        german.Doubts("V-09", "the text takes 60 cells of a terminal", wide);
        german.With("Width exception: the row stands alone").Accepts(wide);
        german.With("Width exception:").Doubts("V-09", "“# Width exception: <reason>”", wide); // a reason is needed
    }

    [Fact]
    public void V10_access_key_follows_the_convention_of_the_language()
    {
        const string body = """{ "text": "Save the _name…", "role": "button", "mnemonics": ["sample"], "note": "A button of a test." }""";
        var german = Judge("de", body);
        german.Accepts("_Namen sichern…");
        german.Refuses("V-10", "marks no access key and the English one does", "Namen sichern…");
        german.Refuses("V-10", "marks more than one access key", "_Namen _sichern…");
        german.Refuses("V-10", "“ä” is an access key only when no other letter is free, and “N” is", "Namen _ändern…");
        german.Refuses("V-10", "“…” is no letter that the language's keyboard types", "Namen sichern_…");
        Judge("ru", body).Accepts("_Сохранить имя…");
        Judge("ru", body).Refuses("V-10", "“1” is no letter", "Сохранить _1…");
        Judge("he", body).Accepts("ש_מירת השם…");

        var chinese = Judge("zh-Hans", body);
        chinese.Accepts("保存名称(_N)…");
        chinese.Refuses("V-10", "is no Latin capital in parentheses after the text", "保存_名称…");
        chinese.Refuses("V-10", "is no Latin capital in parentheses after the text", "保存(_N)名称…");
        chinese.Refuses("V-10", "is no Latin capital in parentheses after the text", "保存名称(_n)…");

        // A numbered choice keeps its digit.
        const string choice = """{ "text": "_2 columns are shown", "role": "menuItem", "mnemonics": ["sample"], "note": "A choice of a test." }""";
        Judge("de", choice).Accepts("_2 Spalten");
        Judge("de", choice).Accepts("2 _Spalten");
        Judge("de", choice).Refuses("V-10", "“3” is no letter", "_3 Spalten");
        Judge("zh-Hans", choice).Accepts("_2 列");
    }

    [Fact]
    public void V10_duplicate_access_key_in_a_group()
    {
        string Button(string text, string groups = "\"sample\"") => $$"""{ "text": "{{text}}", "role": "button", "mnemonics": [{{groups}}], "note": "A button of a test." }""";
        using var texts = new TranslationFixture($"\"Save\": {Button("_Save")},\n\"Open\": {Button("_Open")},\n\"Other\": {Button("_Other", "\"sample.other\"")}");
        texts.Sync();
        texts.Draft("de", "Save", "_Sichern");
        texts.Draft("de", "Open", "Au_fmachen");
        texts.Draft("de", "Other", "_Sonstige"); // in a group of its own
        Assert.Empty(texts.Files.Validate().Findings);

        texts.Draft("de", "Open", "Au_smachen"); // in another case
        var finding = Assert.Single(texts.Files.Validate().Findings);
        Assert.Equal((TranslationFixture.PathOf("de"), "error", "V-10"), (finding.File, finding.Level, finding.Rule));
        Assert.Equal("Core.Sample.Save: the access key “S” is that of Core.Sample.Open too, in the group sample", finding.Message);

        // A letter with a sign is an access key when another text has each of the others.
        texts.Draft("de", "Save", "_Ob");
        texts.Draft("de", "Open", "_öo");
        Assert.Empty(texts.Files.Validate().Findings);
        texts.Draft("de", "Open", "_öl");
        Assert.Contains("“ö” is an access key only when no other letter is free, and “l” is", Assert.Single(texts.Files.Validate().Findings).Message, StringComparison.Ordinal);

        // In the English texts it is a warning: the letters are those that people know.
        texts.SetMessages($"\"Save\": {Button("_Save")},\n\"Sort\": {Button("_sort")}");
        texts.Sync();
        finding = Assert.Single(texts.Files.Validate().Findings);
        Assert.Equal((FixtureRepository.Sample, 6, "warning", "V-10"), (finding.File, finding.Line, finding.Level, finding.Rule));
        Assert.Equal("Core.Sample.Sort: the access key “s” is that of Core.Sample.Save too, in the group sample", finding.Message);
    }

    [Fact]
    public void V11_quotation_marks_apostrophes_and_the_ellipsis()
    {
        string quoted = Text("Open “{name}” now, or wait…", "status", "name: name");
        Judge("de", quoted).Accepts("„{name}“ jetzt öffnen oder warten…");
        Judge("de", quoted).Doubts("V-11", "“”” is no quotation mark of the language, which writes „…“", "„{name}” jetzt öffnen oder warten…");
        Judge("de", quoted).Doubts("V-11", "{name} stands between quotation marks in the English text and needs the language's: „…“", "{name} jetzt öffnen oder warten…");
        Judge("de", quoted).Doubts("V-11", "three periods", "„{name}“ jetzt öffnen oder warten...");
        Judge("pl", quoted).Accepts("Otwórz „{name}” teraz lub czekaj…");
        Judge("uk", quoted).Accepts("Відкрийте «{name}» зараз або чекайте…");
        Judge("he", quoted).Accepts("פתיחת \"{name}\" עכשיו או המתנה…");
        Judge("he", quoted).Accepts("פתיחת ”{name}” עכשיו או המתנה…");
        Judge("fr", quoted).Accepts("Ouvrez « {name} » maintenant ou attendez…".Replace("« ", "«\u00A0", StringComparison.Ordinal).Replace(" »", "\u00A0»", StringComparison.Ordinal));

        string plain = Text(Folder, "status");
        Judge("fr", plain).Accepts("Le dossier n’est plus là.");
        Judge("fr", plain).Doubts("V-11", "the apostrophe of the language is “’”", "Le dossier n'est plus là.");
        Judge("es", plain).Accepts("La carpeta 'a' ya no está."); // no rule for a language without one
        Judge("de", plain).Doubts("V-11", "“\"” is no quotation mark", "Der \"Ordner ist weg.");
    }

    [Fact]
    public void V11_spanish_opening_marks_are_counted()
    {
        string body = Text("Is it there? Look! Yes, it is.", "dialogBody");
        Judge("es", body).Accepts("¿Está ahí? ¡Mire! Sí, está.");
        Judge("es", body).Doubts("V-11", "the text has 1 “?” and 0 “¿”", "Está ahí? ¡Mire! Sí, está.");
        Judge("es", body).Doubts("V-11", "the text has 0 “!” and 1 “¡”", "¿Está ahí? ¡Mire. Sí, está.");
        Judge("es", Text("Mask *.? or (?)", "label")).Accepts("Máscara *.? o (?)"); // marks that end no sentence
        Judge("es", Text("!Tests", "keyBar")).Accepts("!Prueba");
    }

    [Fact]
    public void V11_clause_dash_of_the_language()
    {
        string body = Text("The folder is gone — look again.", "status");
        Judge("ru", body).Accepts("Папки нет — посмотрите ещё раз.");
        Judge("ru", body).Doubts("V-11", "the dash between clauses is “—”, not “–”", "Папки нет – посмотрите ещё раз.");
        Judge("ru", body).Doubts("V-11", "the dash between clauses is “—”, not “-”", "Папки нет - посмотрите ещё раз.");
        Judge("uk", body).Accepts("Теки немає – погляньте ще раз.");
        Judge("uk", body).Doubts("V-11", "the dash between clauses is “–”, not “—”", "Теки немає — погляньте ще раз.");
        Judge("de", body).Accepts("Der Ordner ist weg – sehen Sie nach."); // no rule for the language
        Judge("ru", Text("The folder is gone - look again.", "status")).Accepts("Папки нет - посмотрите ещё раз."); // the English text's own
        Judge("ru", Text("From {a} to {b} of them", "label", "a: count", "b: count")).Accepts("Из них {a} – {b}"); // a range
    }

    [Fact]
    public void V11_percent_sign_and_points()
    {
        string body = Text("It is {done} ready.", "status", "done: percent");
        Judge("de", body).Accepts("Es ist zu {done} fertig.");
        Judge("de", body).Doubts("V-11", "“%” stands beside {done}, which shows it already", "Es ist zu {done} % fertig.");
        Judge("he", Text(Folder, "status")).Doubts("V-11", "the text has vowel points", $"התיק{(char)0x05B4}יה נעלמה.");
    }

    [Fact]
    public void V11_spaces_that_the_import_writes()
    {
        const char noBreak = (char)0xA0;
        string colon = Text("File: {name}", "label", "name: name");
        Judge("fr", colon).Accepts($"Fichier{noBreak}: {{name}}");
        Judge("fr", colon).Accepts($"Fichier{(char)0x202F}: {{name}}");
        Judge("fr", colon).Doubts("V-11", "with the spaces of the language the text is “Fichier<U+00A0>: {name}”", "Fichier : {name}");
        Judge("fr", colon).Doubts("V-11", "with the spaces of the language", "Fichier: {name}");
        Judge("fr", Text("!Tests", "keyBar")).Accepts("!Essais");

        string word = Text("In the folder and {count} of them", "status", "count: count");
        Judge("cs", word).Accepts($"V{noBreak}této složce, celkem {{count}}");
        Judge("cs", word).Doubts("V-11", "with the spaces of the language", "V této složce, celkem {count}");
        Judge("cs", word).Doubts("V-11", "with the spaces of the language", $"V{noBreak}této složce {{count}} položek");
        Judge("de", word).Accepts("In diesem Ordner {count} davon");

        string han = Text("Use NTFS here, or not.", "status");
        Judge("zh-Hans", han).Accepts("可在此使用 NTFS，也可不用。");
        Judge("zh-Hans", han).Doubts("V-11", "with the spaces of the language the text is “可在此使用 NTFS，也可不用。”", "可在此使用NTFS，也可不用。");
        Judge("zh-Hans", han).Doubts("V-11", "with the spaces of the language", "可在此使用 NTFS ，也可不用。");
        Judge("zh-Hans", Text(Folder, "status")).Doubts("V-11", "“.” stands beside a Han character; the language writes “。”", "文件夹没了.");
        Judge("zh-Hans", Text("copy;paste", "keywords")).Accepts("复制;粘贴");
    }

    [Fact]
    public void V11_space_beside_a_placeholder_with_hanSpacing()
    {
        string body = Text("Copied {size} in {folder}.", "status", "size: size", "folder: path");
        Judge("zh-Hans", body).Accepts("已在{folder}中复制{size}。");
        Judge("zh-Hans", body).Doubts("V-11", "a space stands beside a placeholder", "已在{folder}中复制 {size}。");
        Judge("zh-Hans", body).Doubts("V-11", "a space stands beside a placeholder", "已在{folder} 中复制{size}。");
        Judge("de", body).Accepts("In {folder} wurden {size} kopiert.");
    }

    [Fact]
    public void V11_arrow_against_the_direction_of_the_language()
    {
        string route = Text("{from} → {to}", "label", "from: path", "to: path");
        Judge("de", route).Accepts("{from} → {to}");
        Judge("de", route).Refuses("V-11", "the arrow “←” points against the direction of the language; write “→”", "{to} ← {from}");
        Judge("he", route).Accepts("{from} ← {to}");
        Judge("he", route).Refuses("V-11", "the arrow “→” points against the direction of the language; write “←”", "{from} → {to}");
        Judge("he", Text("Open it ▸", "label")).Refuses("V-11", "write “◂”", "פתיחה ▸");
        Judge("he", Text("The arrow {key:→} here", "label")).Accepts("החץ {key:→} כאן"); // a key's name is no direction

        Judge("de", """{ "text": "{a} ↔ {b}", "args": { "a": "path", "b": "path" }, "role": "label", "note": "Two sides.", "sides": true }""").Accepts("{a} ↔ {b}");
        Judge("de", route).Refuses("V-11", "“↔” stands only in a message with the field “sides”", "{from} ↔ {to}");
        Fails("V-11", "“↔” stands only in a message with the field “sides”", Text("{from} ↔ {to}", "label", "from: path", "to: path"));
    }

    [Fact]
    public void V11_bare_edge_sign_term_in_a_right_to_left_catalog()
    {
        WriteGlossary([".NET", "HFS+", "NTFS"]);
        var hebrew = Judge("he", Text("Needs .NET and --portable.", "status"));
        hebrew.Accepts("דרוש {ltr:.NET} וגם {ltr:--portable}.");
        hebrew.Doubts("V-11", "stands inside “{ltr:…}”", "דרוש .NET וגם {ltr:--portable}.");
        hebrew.Doubts("V-11", "“דרוש {ltr:.NET} וגם {ltr:--portable}.”", "דרוש {ltr:.NET} וגם --portable.");
        Judge("he", Text("Needs NTFS or HFS+ now.", "status")).Accepts("דרוש NTFS או {ltr:HFS+} עכשיו.");
        Judge("de", Text("Needs .NET and --portable.", "status")).Accepts("Braucht .NET und --portable.");
    }

    [Fact]
    public void V11_prefix_and_changing_word_before_a_placeholder()
    {
        string name = Text("Look in {name} for it.", "status", "name: name"), count = Text("Look at {count} now.", "status", "count: count");
        Judge("he", name).Accepts("חיפוש בתיקיה {name} עכשיו.");
        Judge("he", name).Doubts("V-11", "a prefix stands directly before {name}", "חיפוש ב{name} עכשיו.");
        Judge("he", name).Doubts("V-11", "a prefix stands directly before {name}", "חיפוש ב-{name} עכשיו.");
        Judge("he", count).Accepts("ראו ב-{count} עכשיו."); // a digit follows

        Judge("cs", count).Accepts("Nyní z\u00A0celkem {count}.");
        Judge("cs", count).Doubts("V-11", "“z” before a number changes with the number as it is spoken", "Nyní z\u00A0{count}.");
        Judge("cs", count).Accepts("Nyní i\u00A0{count}."); // a vowel does not change
        Judge("pl", count).Doubts("V-11", "“w” before a number changes", "Teraz w\u00A0{count}.");
    }

    [Fact]
    public void V11_noun_after_a_million()
    {
        var spanish = Judge("es", Plural);
        string[] texts = ["{count} carpeta ya no está.", "{count} de carpetas ya no están.", "{count} carpetas ya no están."];
        spanish.Accepts(texts);
        spanish.Doubts("V-11", "a noun after a million takes “de”", texts[0], texts[2], texts[2]);
        spanish.With("No noun after the number").Accepts(texts[0], texts[2], texts[2]);
        Judge("ru", Plural).Accepts("{count} папка исчезла.", "{count} папки исчезли.", "{count} папок исчезло.");
    }

    [Fact]
    public void V12_do_not_translate_term_changed()
    {
        WriteGlossary(["NTFS", "FileCat Terminal", "FileCat"]);
        var german = Judge("de", Text("FileCat reads the NTFS volume with --raw here.", "status"));
        german.Accepts("FileCat liest hier das NTFS-Volume mit --raw.");
        german.Refuses("V-12", "the text has “NTFS” 0 times, the English text once; it stays as it is in every language", "FileCat liest hier das Volume mit --raw.");
        german.Refuses("V-12", "the text has “NTFS” 0 times", "FileCat liest hier das ntfs-Volume mit --raw.");
        german.Refuses("V-12", "the text has “NTFS” 2 times", "FileCat liest hier NTFS, das NTFS-Volume, mit --raw.");
        german.Refuses("V-12", "the text has “FileCat” 0 times", "FileCats Leser liest hier das NTFS-Volume mit --raw.");
        german.Refuses("V-12", "the text has “--raw” 0 times", "FileCat liest hier das NTFS-Volume mit --roh.");
        Judge("he", Text("The NTFS volume here", "label")).Accepts("הכרך ב-NTFS כאן");
        Judge("zh-Hans", Text("The NTFS volume here", "label")).Accepts("此处的 NTFS 卷");
    }

    [Fact]
    public void V12_key_named_outside_a_placeholder()
    {
        var german = Judge("de", Text(Folder, "status"));
        foreach (string key in new[] { "Strg+C", "Ctrl+Alt+Entf", "F12", "Entf", "Esc", "Page Up" }) german.Refuses("V-12", $"names the key “{key}”", $"Der Ordner ist mit {key} weg.");
        german.Accepts("Ende. Der Ordner F ist weg, und ein Tab auch."); // words, and no key's place
        german.Accepts("Der Ordner F120 ist weg.");

        string row = Text("Go on with it  {esc} Back again", "hint", """esc: { "type": "key", "chord": "Escape" }""");
        Judge("de", row).Accepts("Weiter damit  {esc} Zurück");
        Judge("de", row).Warns("V-12", "names the key “Tab”", "Tab  {esc} Zurück");
        Judge("fr", row).Refuses("V-12", "names the key “Suppr”", "Suppr  {esc} Retour");

        Fails("V-12", "the text names the key “Ctrl+C”; a “key” or “command” placeholder gives it its name", Text("Copy it with Ctrl+C now.", "status"));
        Fails("V-12", "“Enter” seems to name a key", Text("Press Enter to go on.", "status"), "warning");
        Passes(Text("Enter a name for the folder.", "status"));
        Passes(Text("Copy it with {key:Ctrl} here.", "status"));

        Passes(Text("Cmd hist", "keyBar")); // the command history: a label of the key bar names no key
        Fails("V-12", "the text names the key “Cmd”", Text("Cmd hist", "status"));
        Passes(Text("Page Up", "menuItem")); // the menu of a scroll bar: the item scrolls
        Fails("V-12", "the text names the key “Page Up”", Text("Page Up", "label"));
        Fails("V-12", "the text names the key “Page Up”", Text("Page Up scrolls", "menuItem"));
        Fails("V-12", "the text names the key “Cmd+C”", Text("Cmd+C", "keyBar"));
    }

    [Fact]
    public void V12_approved_form_missing_is_a_warning()
    {
        WriteGlossary([], Term("folder", "folder", """
            "de": [{ "text": "Ordner" }], "cs": [{ "text": "složka" }, { "text": "adresář" }]
            """));
        string body = Text(Folder, "status");
        Judge("de", body).Accepts("Der Ordner ist weg.");
        Judge("de", body).Accepts("Der Zielordner ist weg."); // inside a word and in another case
        Judge("de", body).Warns("V-12", "“folder” is translated by none of its approved words: Ordner (the term folder)", "Das Verzeichnis ist weg.");
        Judge("cs", body).Accepts("Adresář zmizel.");
        Judge("cs", body).Warns("V-12", "none of its approved words: složka, adresář", "Kniha zmizela.");
        Judge("fr", body).Accepts("Le répertoire a disparu."); // no form for the language
        Judge("de", Text("It is gone now.", "status")).Accepts("Es ist weg.");
    }

    [Fact]
    public void V12_default_stem_is_computed_and_an_explicit_one_wins()
    {
        WriteGlossary([],
            Term("folder", "folder", """ "cs": [{ "text": "složka" }], "he": [{ "text": "התיקיה" }] """),
            Term("bin", "bin", """ "de": [{ "text": "Papierkorb", "stem": "Papierkorb" }] """),
            Term("basket", "basket", """ "de": [{ "text": "der Papierkorb" }] """),
            Term("disk", "disk", """ "de": [{ "text": "Datei" }], "zh-Hans": [{ "text": "磁盘" }] """));
        Judge("cs", Text(Folder, "status")).Accepts("Složek už je pryč."); // two letters less than the word
        Judge("he", Text(Folder, "status")).Accepts("בתיקיות אין."); // without the article, and one letter less
        Judge("de", Text("The basket is empty.", "status")).Accepts("Der Papierkohle fehlt.");
        Judge("de", Text("The bin is empty.", "status")).Warns("V-12", "(the term bin)", "Der Papierkohle fehlt.");
        Judge("de", Text("The disk is empty.", "status")).Accepts("Ein Datum fehlt, sagt der Datenträger, Date."); // never fewer than half of the word
        Judge("zh-Hans", Text("The disk is empty.", "status")).Warns("V-12", "(the term disk)", "磁是空的。");
    }

    [Fact]
    public void V12_regular_English_endings_count_as_the_term()
    {
        WriteGlossary([], Term("copy", "copy", """ "de": [{ "text": "kopieren" }] """), Term("move", "move", """ "de": [{ "text": "verschieben" }] """), Term("compress", "compress", """ "de": [{ "text": "packen" }] """),
            Term("choose", "choose", """ "de": [{ "text": "wählen" }] """, "\"enAlso\": [\"chose\"], "));
        foreach (string word in new[] { "Copy", "copies", "copied", "copying", "moves", "moved", "moving", "compresses", "compressed", "compressing", "choose", "chose", "choosing" })
            Judge("de", Text($"It is {word} here now.", "status")).Warns("V-12", "is translated by none of its approved words", "Es ist hier.");
        foreach (string word in new[] { "copyright", "photocopy", "mover", "chosen" }) Judge("de", Text($"It is {word} here now.", "status")).Accepts("Es ist hier.");
    }

    [Fact]
    public void V12_longer_term_takes_the_occurrence()
    {
        WriteGlossary([], Term("link", "link", """ "de": [{ "text": "Verknüpfung" }] """), Term("symbolic-link", "symbolic link", """ "de": [{ "text": "Symlink" }] """));
        Judge("de", Text("The symbolic links are here.", "status")).Accepts("Die Symlinks sind hier.");
        Judge("de", Text("The symbolic links are here.", "status")).Warns("V-12", "(the term symbolic-link)", "Die Verknüpfungen sind hier.");
        Judge("de", Text("The link and the symbolic link", "status")).Warns("V-12", "(the term link)", "Der Symlink und noch einer");
    }

    [Fact]
    public void V12_enNot_phrase_does_not_count()
    {
        WriteGlossary([], Term("back", "back", """ "de": [{ "text": "zurück" }] """, "\"enNot\": [\"back up\", \"rolled back\"], "));
        Judge("de", Text("Back up the files now.", "status")).Accepts("Sichern Sie die Dateien.");
        Judge("de", Text("It was rolled back now.", "status")).Accepts("Es ist rückgängig.");
        Judge("de", Text("Go back to the list.", "status")).Warns("V-12", "(the term back)", "Zur Liste gehen.");
        Judge("de", Text("Go back and back up now.", "status")).Warns("V-12", "(the term back)", "Gehen und sichern.");
    }

    [Fact]
    public void V12_roles_limit_an_entry()
    {
        WriteGlossary([], Term("back", "back", """ "de": [{ "text": "zurück" }] """, "\"roles\": [\"button\", \"tooltip\"], "));
        Judge("de", Text("Go back to the list.", "tooltip")).Warns("V-12", "(the term back)", "Zur Liste gehen.");
        Judge("de", Text("Go back to the list.", "status")).Accepts("Zur Liste gehen.");
    }

    [Fact]
    public void V12_platform_entry_applies_to_its_variant_and_to_a_term_of_one_system()
    {
        WriteGlossary([],
            Term("trash-macos", "Trash", """ "de": [{ "text": "Papierkorb" }] """, "\"platform\": \"macos\", "),
            Term("trash-linux", "Trash", """ "de": [{ "text": "Müll" }] """, "\"platform\": \"linux\", "),
            Term("registry-editor", "Registry Editor", """ "de": [{ "text": "Registrierungs-Editor" }] """, "\"platform\": \"windows\", "));
        const string bins = """
            { "text": { "recycleBin": "In the Recycle Bin now", "macTrash": "In the Trash now", "trash": "In the Trash now" }, "role": "status",
              "args": { "bin": { "type": "enum", "of": "FileCat.Core.BinKind", "members": ["recycleBin", "macTrash", "trash"] } }, "select": "bin" }
            """;
        Judge("de", bins, "[macTrash]").Accepts("Jetzt im Papierkorb");
        Judge("de", bins, "[macTrash]").Warns("V-12", "(the term trash-macos)", "Jetzt im Müll");
        Judge("de", bins, "[trash]").Accepts("Jetzt im Müll");
        Judge("de", bins, "[trash]").Warns("V-12", "(the term trash-linux)", "Jetzt im Papierkorb");
        Judge("de", Text("It is in the Trash.", "status")).Accepts("Es ist fort."); // it names no one system's
        Judge("de", Text("Look in the Registry Editor.", "status")).Warns("V-12", "(the term registry-editor)", "Sehen Sie dort nach.");
    }

    [Fact]
    public void V12_short_form_only_in_hint_and_keyBar()
    {
        WriteGlossary([], Term("journal", "journal", """ "fr": [{ "text": "journal des opérations", "stem": "journal des opérations" }, { "text": "Journ.", "stem": "Journ.", "short": true }] """));
        Judge("fr", Text("Show the journal", "hint")).Accepts("Afficher le Journ.");
        Judge("fr", Text("Journal", "keyBar")).Accepts("Journ.");
        Judge("fr", Text("Show the journal now.", "status")).Warns("V-12", "none of its approved words: journal des opérations (the term journal)", "Afficher le Journ.");
    }

    [Fact]
    public void V12_exception_comment_skips_the_term()
    {
        WriteGlossary([], Term("folder", "folder", """ "de": [{ "text": "Ordner" }] """));
        var german = Judge("de", Text(Folder, "status"));
        german.With("Glossary exception: folder").Accepts("Das Verzeichnis ist weg.");
        german.With("Glossary exception: folder").Doubts("V-12", "the comment “# Glossary exception: folder” is not needed", "Der Ordner ist weg.");
        german.With("Glossary exception: volume").Doubts("V-12", "the comment “# Glossary exception: volume” is not needed", "Der Ordner ist weg.");
    }

    [Fact]
    public void V12_quoted_message_has_its_present_translation()
    {
        const string english = """
            "Open": { "text": "_Open it…", "role": "button", "mnemonics": ["sample"], "note": "A button of a test." },
            "Case": { "text": "Choose “Open it” for the folder.", "role": "help", "quotes": ["Core.Sample.Open"] }
            """;
        using var texts = new TranslationFixture(english);
        texts.Sync();
        texts.Review("de", "Case", "Wählen Sie „Öffnen“ für den Ordner.");
        Assert.Empty(texts.Files.Validate().Findings); // the quoted text is English still

        texts.Draft("de", "Open", "_Aufmachen…");
        var finding = Assert.Single(texts.Files.Validate().Findings);
        Assert.Equal((TranslationFixture.PathOf("de"), "error", "V-12"), (finding.File, finding.Level, finding.Rule));
        Assert.Equal("Core.Sample.Case: the text does not contain that of Core.Sample.Open, which it quotes: “Aufmachen”", finding.Message);
        texts.Draft("de", "Case", "Wählen Sie „Öffnen“ für den Ordner.");
        Assert.Equal("warning", Assert.Single(texts.Files.Validate().Findings).Level);
        texts.Review("de", "Case", "Wählen Sie „Aufmachen“ für den Ordner.");
        Assert.Empty(texts.Files.Validate().Findings);
    }

    [Fact]
    public void V13_unfuzzied_entry_without_ledger_line_compiles_as_Draft_and_is_a_note()
    {
        using var texts = new TranslationFixture($"\"Case\": {Text("Open “{name}” now.", "status", "name: name")}");
        texts.Sync();
        texts.Draft("de", "Case", "{name} jetzt öffnen.");
        texts.Approve("de", "Case");
        var run = texts.Files.Validate();
        Assert.Equal(0, run.ExitCode);
        Assert.Equal(["note V-13", "warning V-11"], run.Findings.Select(f => $"{f.Level} {f.Rule}")); // judged as a draft
        Assert.Equal("0 errors, 1 warnings, 1 notes; 1 entries without a line of the review ledger count as drafts", run.Output[^1]);

        texts.Review("de", "Case", "{name} jetzt öffnen.");
        Assert.Equal(["error V-11"], texts.Files.Validate().Findings.Select(f => $"{f.Level} {f.Rule}"));
        texts.Review("de", "Case", "„{name}“ jetzt öffnen.");
        Assert.Empty(texts.Files.Validate().Findings);
    }

    [Fact]
    public void V15_state_rules_are_a_warning_and_an_error_with_release()
    {
        using var texts = new TranslationFixture("""
            "Ask": { "text": "Delete the folder for ever?", "role": "question", "safety": true },
            "Open": { "text": "Open the folder now", "role": "button" },
            "Gone": { "text": "The folder is gone now.", "role": "status" }
            """);
        texts.Sync();
        texts.Draft("de", "Ask", "Den Ordner für immer löschen?");
        texts.Draft("de", "Open", "Ordner jetzt öffnen");
        Assert.Empty(texts.Files.Validate("--release").Findings); // a preview owes nothing

        const string start = "nplurals=2; plural=(n != 1);\",\n      \"state\": ", end = ", \"enabled\": false, \"match\": [\"de\"]";
        texts.Files.Change(FixtureRepository.Languages, $"{start}\"preview\"{end}", $"{start}\"reviewed\"{end}");
        foreach (var (options, level, exitCode) in new[] { (new[] { "--language", "de" }, "warning", 0), (["--release"], "error", 1) })
        {
            var run = texts.Files.Validate(options);
            Assert.Equal(exitCode, run.ExitCode);
            Assert.All(run.Findings, f => Assert.Equal((level, "V-15"), (f.Level, f.Rule)));
            string[] found = [.. run.Findings.Select(f => $"{f.File}: {f.Message}")];
            Assert.Contains("lang/de/REVIEW.tsv: 1 messages (Core.Sample.Ask) are critical for safety and have no approval", found);
            Assert.Contains("lang/de/REVIEW.tsv: 1 messages (Core.Sample.Open) are of tier A and have no approval", found);
            Assert.Contains("lang/languages.json: the language de is a reviewed one and names no reviewer", found);
            Assert.Single(found, f => f.StartsWith("lang/de/REVIEW.tsv: ", StringComparison.Ordinal) && f.EndsWith(" have no text", StringComparison.Ordinal));
        }

        // Part of a language says nothing about its state, and a build is not held up by it.
        Assert.Empty(texts.Files.Validate("--component", "FileCat.Core").Findings);
        Assert.Equal(0, texts.Run("generate").ExitCode);
        Assert.Equal(0, texts.Run("compile", "--component", "FileCat.Core", "--out", texts.Files.Full("artifacts/out"), "--test-languages").ExitCode);
    }

    [Fact]
    public void Warning_that_a_reviewer_accepts_is_a_note()
    {
        using var texts = new TranslationFixture($"\"Case\": {Text("Version", "label")}");
        texts.Sync();
        texts.Draft("de", "Case", "Version");
        texts.Change("de", "Case", e => e with { Comments = ["Reviewed warning: V-16 it is the German word too"] });
        Assert.Equal(["warning"], texts.Files.Validate().Findings.Select(f => f.Level)); // only a reviewer can accept it

        texts.Review("de", ["Case"]);
        var finding = Assert.Single(texts.Files.Validate("--language", "de", "--reviewed-only").Findings);
        Assert.Equal(("note", "V-16"), (finding.Level, finding.Rule));
        Assert.EndsWith("; accepted: it is the German word too", finding.Message, StringComparison.Ordinal);
        texts.Change("de", "Case", e => e with { Comments = ["Reviewed warning: V-12 another rule"] });
        Assert.Equal(["warning"], texts.Files.Validate().Findings.Select(f => f.Level));
    }

    [Fact]
    public void V14_letters_of_another_script()
    {
        string body = Text(Folder, "status");
        Judge("ru", body).Accepts("Папка исчезла.");
        Judge("ru", body).Warns("V-14", "“Папкa” is not written in the letters of the language", "Папкa исчезла."); // a Latin a
        Judge("ru", body).Warns("V-14", "the text has no letter of the language's script", "123.");
        Judge("de", body).Warns("V-14", "“Οrdner” is not written in the letters of the language", "Der Οrdner ist weg."); // a Greek capital
        Judge("zh-Hans", body).Accepts("文件夹没了。");
        Judge("zh-Hans", """{ "text": "Save the _name…", "role": "button", "mnemonics": ["sample"], "note": "A button of a test." }""").Accepts("保存名称(_N)…");
        Judge("he", Text("The option is here now.", "status")).Accepts("האפשרות {ltr:-abc} כאן.");
        Judge("ru", Text("NTFS", "label")).Accepts("NTFS"); // English has no other word
    }

    [Fact]
    public void V14_latin_token_of_the_English_text_and_keywords_are_not_flagged()
    {
        Judge("ru", Text("The mask *.cs has 96 dpi here.", "status")).Accepts("Маска *.cs имеет 96 dpi.");
        Judge("ru", Text("The mask *.cs is here.", "status")).Warns("V-14", "“dpi”", "Маска *.cs имеет 96 dpi.");
        Judge("ru", Text("copy;paste", "keywords")).Accepts("копировать;copy;duplicate");
    }

    [Fact]
    public void V16_text_equal_to_the_English_one()
    {
        var german = Judge("de", Text("The format of it", "label"));
        german.Warns("V-16", "the text is the English one", "The format of it");
        german.With("Same as English").Accepts("The format of it");
        german.Accepts("Das Format davon");
        german.Accepts("");
        Judge("de", Text("NTFS {count}", "label", "count: count")).Accepts("NTFS {count}");

        // The symbols of units are the same in several languages, and a language can have its own.
        _repository.AddUnitsAndLists();
        Judge("de", Text("{count} KB", "label", "count: count")).Accepts("{count} KB");
        Judge("ru", Text("{count} KB", "label", "count: count")).Accepts("{count} KB");
    }

    [Fact]
    public void V18_typed_word_of_a_language()
    {
        string Word(string word) => $$"""{ "text": "{{word}}", "role": "typedWord", "note": "The word that confirms it." }""";
        void Judged(string language, string message, string english, Action<TranslationJudge> judge)
        {
            _repository.WriteMessages($"\"TypedWord{message}\": {Word(english)}", "FileCat.Terminal", "src/FileCat.Terminal/Messages", "Session");
            judge(new TranslationJudge(_repository, language, Text(Folder, "status"), id: $"Terminal.Session.TypedWord{message}"));
        }

        Judged("de", "Delete", "delete", german =>
        {
            german.Accepts("löschen");
            german.Refuses("V-18", "no word of 3 to 12 lower-case letters", "Löschen");
            german.Refuses("V-18", "no word of 3 to 12 lower-case letters", "ab");
            german.Refuses("V-18", "no word of 3 to 12 lower-case letters", "alles löschen");
            german.With("Same as English").Accepts("delete");
            german.Warns("V-16", "the text is the English one", "delete");
        });
        Judged("ru", "Delete", "delete", russian =>
        {
            russian.Accepts("удалить");
            russian.With("Same as English").Refuses("V-18", "no word of 3 to 12 lower-case letters", "delete");
        });
        Judged("de", "MoveAndReplace", "move and replace", german =>
        {
            german.Accepts("alles ersetzen");
            german.Refuses("V-18", "no word of 3 to 16", "alles  ersetzen".Replace("  ", "-", StringComparison.Ordinal));
        });
        Judged("zh-Hans", "Delete", "delete", chinese =>
        {
            chinese.Accepts("delete");
            chinese.Refuses("V-18", "so the word stays “delete”", "删除文件");
        });
    }

    [Fact]
    public void V18_capital_typed_word_must_be_equal_in_every_language()
    {
        _repository.WriteMessages("""
            "TypedWordPlain": { "text": "PLAIN", "role": "typedWord", "note": "The word that confirms it." }
            """, "FileCat.Terminal", "src/FileCat.Terminal/Messages", "Session");
        foreach (string language in new[] { "de", "ru", "zh-Hans" })
        {
            var judge = new TranslationJudge(_repository, language, Text(Folder, "status"), id: "Terminal.Session.TypedWordPlain");
            judge.Accepts("PLAIN");
            judge.Refuses("V-18", "the word is “PLAIN” in every language", "KLAR");
        }
    }

    [Fact]
    public void V18_word_of_one_language_confirms_one_action()
    {
        using var texts = new TranslationFixture();
        texts.Files.WriteMessages("""
            "TypedWordDelete": { "text": "delete", "role": "typedWord", "note": "The word that confirms it." },
            "TypedWordDiscard": { "text": "discard", "role": "typedWord", "note": "The word that confirms it." }
            """, "FileCat.Terminal", "src/FileCat.Terminal/Messages", "Session");
        texts.Sync();
        string path = TranslationFixture.PathOf("de", "FileCat.Terminal", "Session");
        Draft("löschen", "verwerfen");
        Assert.Empty(texts.Files.Validate().Findings);

        Draft("verwerfen", "verwerfen");
        Fails("Terminal.Session.TypedWordDiscard: “verwerfen” confirms Terminal.Session.TypedWordDelete too");
        Draft("löschen", "delete"); // the English word of the other one
        Fails("Terminal.Session.TypedWordDiscard: “delete” confirms Terminal.Session.TypedWordDelete too");

        void Draft(string delete, string discard)
        {
            var file = texts.Read(path);
            texts.Files.Write(path, PoWriter.Write(file with { Entries = [.. file.Entries.Select(e => e with { Texts = [e.Id.EndsWith("Delete", StringComparison.Ordinal) ? delete : discard], Flags = [PoEntry.Fuzzy] })] }));
        }

        void Fails(string words)
        {
            var finding = Assert.Single(texts.Files.Validate().Findings);
            Assert.Equal((path, "error", "V-18"), (finding.File, finding.Level, finding.Rule));
            Assert.StartsWith(words, finding.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>The compiled form of every text is read back. Only a text of absurd length can fail here.</summary>
    [Fact]
    public void V19_every_variant_formats()
    {
        using var texts = new TranslationFixture($"\"Case\": {Text("Open {name} now.", "status", "name: name")},\n\"Second\": {Plural}");
        texts.Sync();
        texts.Draft("zh-Hans", "Case", "现在打开{name}。");
        texts.Draft("zh-Hans", "Second", "{count}个文件夹没了。");
        Assert.Empty(texts.Files.Validate().Findings);

        texts.Draft("zh-Hans", "Case", new string('开', 21_830) + "{name}"); // three bytes each
        var findings = texts.Files.Validate().Findings;
        Assert.Equal(["warning V-09", "error V-19"], findings.OrderBy(f => f.Rule).Select(f => $"{f.Level} {f.Rule}"));
        Assert.Matches(@"^Core\.Sample\.Case: the compiled text \d+ of the language zh-Hans has up to \d+ bytes with its values; the most is \d+$", findings.Single(f => f.Rule == "V-19").Message);
    }

    [Fact]
    public void V20_proposed_name_of_a_translation()
    {
        string body = Text("The list {name}.txt", "proposedName", "name: name");
        Judge("de", body).Accepts("Liste {name}.txt");
        Judge("de", body).Refuses("V-20", "holds “:”", "Liste: {name}.txt");
        Judge("de", body).Refuses("V-20", "is a device name", "COM1.{name}.txt");
    }

    [Fact]
    public void Finding_points_at_the_text_of_its_plural_form()
    {
        using var texts = new TranslationFixture($"\"Case\": {Plural}");
        texts.Sync();
        texts.Draft("cs", "Case", "{count}\u00A0složka zmizela.", "{count}\u00A0složky zmizely.", "{count}\u00A0složek  zmizelo.");
        string path = TranslationFixture.PathOf("cs");
        int line = File.ReadLines(texts.Files.Full(path)).Index().First(l => l.Item.StartsWith("msgstr[2]", StringComparison.Ordinal)).Index + 1;

        var finding = Assert.Single(texts.Files.Validate().Findings);
        Assert.Equal((path, line, "error", "V-08"), (finding.File, finding.Line, finding.Level, finding.Rule));
        Assert.StartsWith("Core.Sample.Case#other: ", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Reviewed_only_prints_the_findings_of_Reviewed_entries()
    {
        using var texts = new TranslationFixture($"\"Case\": {Text(Folder, "status")},\n\"Second\": {Text(Folder, "status")},\n\"Third\": {Text("The {name} is gone.", "status", "name: name")}");
        texts.Sync();
        texts.Draft("ru", "Case", "The folder is gone now.");
        texts.Review("ru", "Second", "The folder is gone now.");
        var all = texts.Files.Validate();
        Assert.Equal(["Core.Sample.Case", "Core.Sample.Case", "Core.Sample.Second", "Core.Sample.Second"], all.Findings.Select(f => f.Message.Split(':')[0]));

        var reviewed = texts.Files.Validate("--language", "ru", "--reviewed-only");
        Assert.Equal((0, "0 errors, 2 warnings, 0 notes"), (reviewed.ExitCode, reviewed.Output[^1]));
        Assert.All(reviewed.Findings, f => Assert.StartsWith("Core.Sample.Second: ", f.Message, StringComparison.Ordinal));
        Assert.Equal("0 errors, 0 warnings, 0 notes", texts.Files.Validate("--language", "de", "--reviewed-only").Output[^1]);
    }

    [Fact]
    public void Width_exceptions_option_writes_the_list()
    {
        using var texts = new TranslationFixture("""
            "Case": { "text": "Open the folder", "role": "hint", "note": "A row of a test.", "cells": 20 },
            "Second": { "text": "Close the folder", "role": "hint", "note": "A row of a test.", "cells": 20 }
            """);
        texts.Sync();
        string list = texts.Files.Full("out/exceptions.tsv");
        Assert.Equal(0, texts.Files.Validate("--language", "de", "--width-exceptions", list).ExitCode);
        Assert.Equal("", File.ReadAllText(list));

        texts.Change("de", "Second", e => e with { Texts = ["Den Ordner dort schließen"], Comments = ["Width exception: the row stands alone"] });
        Assert.Equal(0, texts.Files.Validate("--language", "de", "--width-exceptions", list).ExitCode);
        Assert.Equal("Core.Sample.Second\t25\tthe row stands alone\n", File.ReadAllText(list));
        Assert.Equal(2, texts.Files.Validate("--width-exceptions", list).ExitCode); // one language at a time
    }

    [Fact]
    public void Options_of_validate_select_what_it_reads()
    {
        using var texts = new TranslationFixture($"\"Case\": {Text(Folder, "status")}");
        texts.Sync();
        texts.Draft("de", "Case", "Der Ordner  ist weg.");
        texts.Draft("fr", "Case", "Le dossier  a disparu.");
        Assert.Equal(["lang/de/FileCat.Core/Sample.po", "lang/fr/FileCat.Core/Sample.po"], Files());
        Assert.Equal(["lang/fr/FileCat.Core/Sample.po"], Files("--language", "fr"));
        Assert.Empty(Files("--source-only"));
        Assert.Empty(Files("--component", "FileCat.Terminal"));
        Assert.Equal(2, texts.Files.Validate("--language", "xx").ExitCode);
        Assert.Equal(2, texts.Files.Validate("--language", "en").ExitCode); // it has no translation files

        IEnumerable<string> Files(params string[] options) => texts.Files.Validate(options).Findings.Select(f => f.File);
    }

    [Fact]
    public void Compile_applies_errors_only()
    {
        using var texts = new TranslationFixture($"\"Case\": {Text("Open “{name}” now.", "status", "name: name")}");
        texts.Sync();
        FixtureRepository.Run("generate", "--root", texts.Files.Root);
        texts.Draft("de", "Case", "{name} jetzt öffnen."); // a warning in a draft
        var run = Compile();
        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.Findings);

        texts.Review("de", "Case", "{name} jetzt öffnen.");
        run = Compile();
        Assert.Equal(1, run.ExitCode);
        Assert.Equal(["error V-11"], run.Findings.Select(f => $"{f.Level} {f.Rule}"));
        Assert.Equal(0, Compile("FileCat.Terminal").ExitCode); // another component's files are not its business

        ToolRun Compile(string component = "FileCat.Core") => texts.Run("compile", "--component", component, "--out", texts.Files.Full("out"), "--test-languages");
    }
}
