extern alias tool;

using System.Text;
using System.Text.RegularExpressions;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary><c>native</c>: the header with the texts of a native program (main plan §4.10).</summary>
public sealed partial class NativeHeaderTests(NativeHeaderTests.Programs programs) : IClassFixture<NativeHeaderTests.Programs>, IDisposable
{
    private const string Folder = "eng/localization/messages/FileCat.Native", ForWindows = "Sample", ForUnix = "SampleUnix";
    private const string Russian = "Команду нельзя запустить", English = "The command cannot run";

    private const string Messages = """
        "Order": { "text": "{second} and {first}{third}, then {{second}} and {second}", "role": "native", "note": "Three values.",
                   "args": { "first": "path", "second": "text", "third": { "type": "number", "style": "plain" } } },
        "Title": { "text": "FileCat — “administrator” window…", "role": "native", "note": "A title." },
        "TwoLines": { "text": "Nothing was \"started\".\nC:\\Program Files {{0}} holds no FileCat.", "role": "native" },
        "Every": { "text": "Every one: {a}{b}{c}{d}{e}{f}{g}{h}{i}{j}.", "role": "native", "note": "Ten values.",
                   "args": { "a": "code", "b": "code", "c": "code", "d": "code", "e": "code", "f": "code", "g": "code", "h": "code", "i": "code", "j": "code" } }
        """;

    private readonly FixtureRepository _files = RepositoryWith(Messages);

    public void Dispose() => _files.Dispose();

    private static FixtureRepository RepositoryWith(string messages)
    {
        var files = new FixtureRepository();
        files.RemoveCatalogs();
        foreach (string area in new[] { ForWindows, ForUnix }) files.WriteMessages(messages, NativeVerb.Component, Folder, area);
        return files;
    }

    private static string Header(FixtureRepository files, string area, params string[] options)
    {
        string folder = files.Full($"obj/{area}{string.Concat(options)}");
        var run = FixtureRepository.Run(["native", "--root", files.Root, "--program", area, "--out", folder, .. options]);
        Assert.True(run.ExitCode == 0, string.Join('\n', run.Output) + run.Error);
        Assert.Empty(run.Output);
        return File.ReadAllText(Path.Combine(folder, NativeHeader.FileName));
    }

    private string Header(params string[] options) => Header(_files, ForWindows, options);

    private static string[] LanguagesIn(string header) => [.. Languages.Match(header).Groups[1].Value.Split(", ").Select(l => l.Trim('"'))];

    /// <summary>The literals of a language's texts, in the order of the messages.</summary>
    private static string[] TextsIn(string header, string language)
    {
        int start = header.IndexOf($"{{ /* {language} */\n", StringComparison.Ordinal);
        Assert.True(start >= 0, $"The header has no texts in {language}.");
        string[] lines = header[start..header.IndexOf("\n    },\n", start, StringComparison.Ordinal)].Split('\n');
        return [.. lines[1..].Select(l => l.Trim().TrimEnd(','))];
    }

    [Fact]
    public void Header_holds_every_language_and_message()
    {
        string header = Header("--test-languages");

        Assert.Equal(["en", "qps-ploc", "qps-ploca", "qps-plocm"], LanguagesIn(header));
        Assert.Contains("#define FC_LANGUAGE_COUNT 4\n", header, StringComparison.Ordinal);
        Assert.Contains("{\n    FC_MSG_Order,\n    FC_MSG_Title,\n    FC_MSG_TwoLines,\n    FC_MSG_Every,\n    FC_MSG_COUNT\n} fc_message;\n", header, StringComparison.Ordinal);
        string[] english = TextsIn(header, "en");
        Assert.Equal("L\"{1} and {0}{2}, then {{second}} and {1}\"", english[0]);
        Assert.Equal(4, english.Length);
        foreach (string other in LanguagesIn(header)[1..])
        {
            string[] texts = TextsIn(header, other);
            Assert.Equal(4, texts.Length);
            Assert.All(texts, t => Assert.DoesNotContain(t, english));
        }
    }

    [Fact]
    public void Header_declares_the_interface_of_main_plan_4_10()
    {
        string wide = Header(), narrow = Header(_files, ForUnix);

        foreach (string header in new[] { wide, narrow })
        {
            Assert.Contains("} fc_message;\n", header, StringComparison.Ordinal);
            Assert.Contains("static const char *const fc_language_ids[FC_LANGUAGE_COUNT] = ", header, StringComparison.Ordinal);
            Assert.Contains("static const unsigned char fc_language_rtl[FC_LANGUAGE_COUNT] = ", header, StringComparison.Ordinal);
            Assert.Contains("static int fc_language;\n", header, StringComparison.Ordinal);
            Assert.Contains("static inline int fc_is_rtl(void)", header, StringComparison.Ordinal);
            // Every function and variable belongs to the program that includes the header.
            Assert.All(Definitions.Matches(header).Select(m => m.Value), d => Assert.StartsWith("static ", d, StringComparison.Ordinal));
            Assert.DoesNotContain("malloc", header, StringComparison.Ordinal);
        }
        string[] ofWindows =
        [
            "void fc_select_language_w(int argc, wchar_t **argv, int slot)", "const wchar_t *fc_text_w(fc_message message)",
            "size_t fc_format_w(wchar_t *buffer, size_t capacity, fc_message message, size_t count, const wchar_t *const *args)",
            "void fc_write_error_w(const wchar_t *text, const wchar_t *english)",
        ];
        string[] ofUnix =
        [
            "void fc_select_language(int argc, char **argv, int slot, const char *lang)", "const char *fc_text(fc_message message)",
            "size_t fc_format(char *buffer, size_t capacity, fc_message message, size_t count, const char *const *args)",
        ];
        Assert.All(ofWindows, f => Assert.Contains("static inline " + f, wide, StringComparison.Ordinal));
        Assert.All(ofUnix, f => Assert.Contains("static inline " + f, narrow, StringComparison.Ordinal));
        Assert.DoesNotContain("wchar_t", narrow, StringComparison.Ordinal);
        Assert.DoesNotContain("windows.h", narrow, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\bfc_(text|format|select_language)\(", wide);
    }

    [Fact]
    public void Header_holds_the_direction_of_every_language()
    {
        _files.Enable("he");
        Draft("he", "Title", "FileCat – חלון מנהל");

        Assert.Equal(["en", "he"], LanguagesIn(Header()));
        Assert.Contains("fc_language_rtl[FC_LANGUAGE_COUNT] = { 0, 1 };\n", Header(), StringComparison.Ordinal);
        Assert.Contains("fc_language_rtl[FC_LANGUAGE_COUNT] = { 0, 1, 0, 0, 1 };\n", Header("--test-languages"), StringComparison.Ordinal);
    }

    [Fact]
    public void English_only_and_test_language_options_decide_the_languages()
    {
        _files.Enable("de");
        Draft("de", "Title", "FileCat – Administratorfenster");
        Draft("cs", "Title", "FileCat – okno správce");

        // A language that is switched off is in a test build alone.
        Assert.Equal(["en", "de"], LanguagesIn(Header()));
        Assert.Equal(["en", "cs", "de", "qps-ploc", "qps-ploca", "qps-plocm"], LanguagesIn(Header("--test-languages")));
        Assert.Equal(["en"], LanguagesIn(Header("--english-only")));
        Assert.Equal(["en"], LanguagesIn(Header("--test-languages", "--english-only")));
    }

    [Fact]
    public void Windows_tables_are_UTF16_literals()
    {
        string wide = Header("--test-languages"), narrow = Header(_files, ForUnix, "--test-languages");

        Assert.All(new[] { wide, narrow }, h => Assert.True(Ascii.IsValid(h)));
        Assert.All(LanguagesIn(wide).SelectMany(l => TextsIn(wide, l)), t => Assert.StartsWith("L\"", t, StringComparison.Ordinal));
        Assert.All(LanguagesIn(narrow).SelectMany(l => TextsIn(narrow, l)), t => Assert.StartsWith("\"", t, StringComparison.Ordinal));
        Assert.Equal(@"L""FileCat \u2014 \u201Cadministrator\u201D window\u2026""", TextsIn(wide, "en")[1]);
        Assert.Equal(@"""FileCat \342\200\224 \342\200\234administrator\342\200\235 window\342\200\246""", TextsIn(narrow, "en")[1]);
        // A brace of the text itself stands twice only where fc_format reads it.
        Assert.Equal(@"L""Nothing was \""started\"".\nC:\\Program Files {0} holds no FileCat.""", TextsIn(wide, "en")[2]);
        Assert.Contains("const wchar_t *const fc_texts[", wide, StringComparison.Ordinal);
        Assert.Contains("const char *const fc_texts[", narrow, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_translation_falls_back_to_English_at_generation()
    {
        foreach (string language in new[] { "de", "cs", "fr" }) _files.Enable(language);
        Draft("de", "Title", "FileCat – Administratorfenster");
        // A placeholder that the message does not have: a text that no build may show.
        Draft("de", "Every", "Alle: {a}{b}{c}{d}{e}{f}{g}{h}{i}{k}.");
        Draft("cs", "Every", "Všechny: {a}{b}{c}{d}{e}{f}{g}{h}{i}.");
        File.Delete(_files.Full(TranslationFile.PathOf("fr", NativeVerb.Component, ForWindows)));

        string header = Header();

        // Czech has a wrong text and no other, French has none.
        Assert.Equal(["en", "de"], LanguagesIn(header));
        string[] english = TextsIn(header, "en"), german = TextsIn(header, "de");
        Assert.Equal([english[0], @"L""FileCat \u2013 Administratorfenster""", english[2], english[3]], german);
        Assert.NotEqual(0, FixtureRepository.Run("validate", "--root", _files.Root).ExitCode);
    }

    [Fact]
    public void Substitution_function_handles_every_position()
    {
        string[] arguments = ["C:\\Data {1}", "über", "7"];
        const string whole = "über and C:\\Data {1}7, then {second} and über";

        var items = Items(programs.Main, ["format", .. arguments]);

        // One buffer for each number of elements, the terminator included, up to two more than the text needs.
        int all = Units(whole);
        Assert.Equal(all + 2, items.Length / 2);
        for (int capacity = 1; capacity <= all + 2; capacity++)
        {
            string text = items[capacity * 2 - 1];
            Assert.Equal(Units(text), int.Parse(items[capacity * 2 - 2]));
            Assert.Equal(Longest(whole, capacity - 1), text);
        }

        // A character of four bytes or two halves is there whole or not at all, and an argument that is missing leaves nothing.
        items = Items(programs.Main, ["format", "a\U0001F600b", "\U0001F600"]);
        const string withPictures = "\U0001F600 and a\U0001F600b, then {second} and \U0001F600";
        for (int capacity = 1; capacity <= items.Length / 2; capacity++) Assert.Equal(Longest(withPictures, capacity - 1), items[capacity * 2 - 1]);

        // The ten positions, each filled with its number.
        Assert.Contains("Every one: 0123456789.", Items(programs.Main, ["texts", "1", "C.UTF-8", "program"]));

        static int Units(string text) => OperatingSystem.IsWindows() ? text.Length : Encoding.UTF8.GetByteCount(text);

        static string Longest(string text, int units)
        {
            var kept = new StringBuilder();
            foreach (var rune in text.EnumerateRunes())
            {
                if (Units(kept.ToString() + rune) > units) break;
                kept.Append(rune);
            }
            return kept.ToString();
        }
    }

    [Theory]
    [InlineData(1, "qps-ploc", "--ui-language", "qps-ploc")]
    [InlineData(1, "qps-ploc", "--ui-language=qps-ploc")]
    [InlineData(1, "qps-plocm", "--ui-language", "qps-plocm", "--new-instance")]
    [InlineData(1, "en", "--ui-language", "en")]
    [InlineData(1, "en")]
    // No value, or one that is another option.
    [InlineData(1, "en", "--ui-language")]
    [InlineData(1, "en", "--ui-language=")]
    [InlineData(1, "en", "--ui-language", "")]
    [InlineData(1, "en", "--ui-language", "--elevated")]
    // Twice, in either form.
    [InlineData(1, "en", "--ui-language", "qps-ploc", "--ui-language", "qps-ploc")]
    [InlineData(1, "en", "--ui-language=qps-ploc", "--ui-language=qps-plocm")]
    [InlineData(1, "en", "--ui-language", "--ui-language=qps-ploc")]
    // Languages that this build does not have, and words that only look like the option.
    [InlineData(1, "en", "--ui-language", "de")]
    [InlineData(1, "en", "--ui-language", "QPS-PLOC")]
    [InlineData(1, "en", "--ui-language", "qps-plo")]
    [InlineData(1, "en", "--ui-language", "qps-plocx")]
    [InlineData(1, "en", "--ui-languages", "qps-ploc")]
    [InlineData(1, "en", "-ui-language", "qps-ploc")]
    // An argument that holds the option's words is one argument.
    [InlineData(1, "en", "--ui-language qps-ploc")]
    [InlineData(1, "en", "C:\\--ui-language qps-ploc")]
    // Another place than the program's own.
    [InlineData(1, "en", "C:\\Some folder", "--ui-language", "qps-ploc")]
    [InlineData(5, "en", "--ui-language", "qps-ploc")]
    [InlineData(5, "en", "--ui-language", "qps-ploc", "--plan", "C:\\a plan", "--sha256", "00")]
    [InlineData(5, "qps-ploc", "--plan", "C:\\a plan", "--sha256", "00", "--ui-language", "qps-ploc")]
    [InlineData(5, "qps-ploc", "--plan", "--ui-language=de", "--sha256", "00", "--ui-language=qps-ploc")]
    [InlineData(5, "en", "--plan", "--ui-language", "qps-ploc", "00", "11")]
    public void Select_language_reads_only_the_specified_argv_slot(int slot, string language, params string[] arguments) =>
        Assert.Equal([language, language == "qps-plocm" ? "1" : "0"], Items(programs.Main, ["select", $"{slot}", "C.UTF-8", "C:\\program", .. arguments]));

    [Theory]
    [InlineData("C.UTF-8", true)]
    [InlineData("cs_CZ.UTF-8", true)]
    [InlineData("de_DE.utf8", true)]
    [InlineData("de_DE.UTF8@euro", true)]
    [InlineData("C", false)]
    [InlineData("de_DE", false)]
    [InlineData("de_DE.ISO-8859-1", false)]
    [InlineData("de_DE.UTF-16", false)]
    [InlineData("UTF", false)]
    [InlineData("", false)]
    public void Select_language_for_Unix_needs_a_UTF8_LANG(string lang, bool isUtf8)
    {
        string[] pseudo = Items(programs.Narrow, ["select", "1", lang, "program", "--ui-language", "qps-ploc"]);

        Assert.Equal([isUtf8 ? "qps-ploc" : "en", "0"], pseudo);
    }

    [Fact]
    public void Compiles_and_prints_two_languages()
    {
        using var files = RepositoryWith(Messages);
        var set = SourceSet.Read(new Repository(files.Root), c => c == NativeVerb.Component, new Findings());
        var messages = set.CatalogsOf(NativeVerb.Component).First(c => c.Area == ForWindows).Messages;
        var pseudo = new PseudoTexts(set, set.Languages!.Find("qps-ploc")!);

        foreach (var (options, textOf) in new (string[], Func<SourceMessage, MessageText>)[]
                 { ([], m => m.Variants[0].Text), (["--ui-language", "qps-ploc"], m => pseudo.Of(m, m.Variants[0].Text)) })
        {
            string[] items = Items(programs.Main, ["texts", "1", "C.UTF-8", "program", .. options]);

            // Every message as fc_text gives it, and then as fc_format fills it.
            Assert.Equal(messages.Count * 2, items.Length);
            foreach (var (i, message) in messages.Index())
                if (message.Args.Count == 0) Assert.Equal(textOf(message).Skeleton, items[i]);
                else Assert.Equal(string.Concat(textOf(message).Parts.Select(p => p.Kind == PartKind.Placeholder ? $"{message.PositionOf(message.Arg(p.Value)!)}" : p.Value)), items[messages.Count + i]);
        }
    }

    [Theory]
    [InlineData(0, Russian, English)]
    [InlineData(65001, Russian, English)]
    [InlineData(866, Russian, English)]
    [InlineData(437, Russian, English)]
    [InlineData(1252, Russian, "“Café” – it’s…")]
    [InlineData(437, Russian, "“Café” – it’s 文…")]
    [InlineData(852, "Čtu „a“…", "Reading “a”…")]
    [InlineData(852, "1\u202F234\u00A0kB\nДва", "1 234 kB\nTwo")]
    [InlineData(65001, "A \u2068path\u2069 – 😀\nДва", "A path\nTwo")]
    public void Line_for_standard_error_is_written_as_the_managed_programs_write_it(int codePage, string text, string english)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only the programs of Windows have the function.");

        var run = NativeCompiler.Run(programs.Main, ["write", $"{codePage}", text, english]);

        Assert.True(run.ExitCode == 0, $"The program ended with {run.ExitCode}.");
        var state = new ConsoleState(Windows: true, IsConsole: false, ConsoleOutputCodePage: codePage == 0 ? null : codePage, UnixUtf8: false, RightToLeft: false);
        Assert.Equal(ConsoleText.Encode(LocalizedText.Renamed(text + "\n", LocalizedText.Rendered(english + "\n")), state, out bool wide), run.Error);
        Assert.False(wide);
        Assert.Empty(run.Output);
    }

    [Theory]
    [InlineData("native")]
    [InlineData("native", "--program", "Sample")]
    [InlineData("native", "--out", "obj")]
    [InlineData("native", "--program", "Nonsense", "--out", "obj")]
    [InlineData("native", "--program", "Sample", "--out", "obj", "stray")]
    public void A_missing_or_unknown_program_is_wrong_usage(params string[] arguments) =>
        Assert.Equal(2, FixtureRepository.Run([.. arguments, "--root", _files.Root]).ExitCode);

    [Fact]
    public void A_wrong_English_text_writes_no_header()
    {
        _files.WriteMessages("""
            "Doubled": { "text": "Nothing  was started here.", "role": "native" }
            """, NativeVerb.Component, Folder, ForWindows);

        var run = FixtureRepository.Run("native", "--root", _files.Root, "--program", ForWindows, "--out", _files.Full("obj"));

        Assert.Equal(1, run.ExitCode);
        Assert.Equal("V-08", Assert.Single(run.Findings).Rule);
        Assert.False(Directory.Exists(_files.Full("obj")));
    }

    [Fact]
    public void A_header_that_stays_the_same_is_not_written_again()
    {
        Header();
        string path = _files.Full($"obj/{ForWindows}/{NativeHeader.FileName}");
        var before = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, before);

        Header();

        Assert.Equal(before, File.GetLastWriteTimeUtc(path));
    }

    /// <summary>Gives a message of the area for Windows a draft in a language.</summary>
    private void Draft(string language, string name, string text) => _files.Draft(language, $"Native.{ForWindows}.{name}", text);

    private static string[] Items(string program, string[] arguments)
    {
        var run = NativeCompiler.Run(program, arguments);
        Assert.True(run.ExitCode == 0, $"The program ended with {run.ExitCode}: {run.ErrorText}");
        return run.Text.Split('\0')[..^1];
    }

    /// <summary>The test program, compiled once for all tests: with the wide functions on Windows, and with the narrow ones on every system.</summary>
    public sealed class Programs : IDisposable
    {
        private readonly FixtureRepository _files = RepositoryWith(Messages);
        private readonly Lazy<string> _main, _narrow;

        public Programs()
        {
            _narrow = new(() => Build(ForUnix));
            _main = OperatingSystem.IsWindows() ? new(() => Build(ForWindows, "WIDE")) : _narrow;
        }

        /// <summary>With the functions that the programs of this system use.</summary>
        internal string Main => _main.Value;

        internal string Narrow => _narrow.Value;

        public void Dispose() => _files.Dispose();

        private string Build(string area, params string[] definitions)
        {
            Header(_files, area, "--test-languages");
            return NativeCompiler.Build(Path.Combine(AppContext.BaseDirectory, "Fixtures", "native", "print.c"), _files.Full($"obj/{area}--test-languages"), "print", definitions);
        }
    }

    [GeneratedRegex(@"fc_language_ids\[FC_LANGUAGE_COUNT\] = \{ (.*) \};")]
    private static partial Regex Languages { get; }

    /// <summary>The lines that begin a function or a variable.</summary>
    [GeneratedRegex(@"^[a-z][^#\n]*\bfc_\w+(?:\(|\[|;)[^\n]*", RegexOptions.Multiline)]
    private static partial Regex Definitions { get; }
}
