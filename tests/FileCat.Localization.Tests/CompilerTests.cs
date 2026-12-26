extern alias tool;

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;
using CompiledFlags = tool::FileCat.Core.Localization.MessageFlags;
using CompiledState = tool::FileCat.Core.Localization.SlotState;

namespace FileCat.Localization.Tests;

/// <summary>The verb <c>compile</c> and what it writes (<c>docs/design/localization/CATALOG_FORMAT.md</c> §10).</summary>
public sealed class CompilerTests : IDisposable
{
    private const string Core = "FileCat.Core";

    /// <summary>A selector, plural forms and width steps in one message.</summary>
    private const string Combined = """
        "Combined": {
          "fit": { "recycleBin": { "one": ["{count} item in the Recycle Bin", "{count} in the bin"], "other": ["{count} items in the Recycle Bin", "{count} in the Bin"] },
                   "trash": { "one": ["{count} item in the Trash", "{count} in the trash"], "other": ["{count} items in the Trash", "{count} in Trash"] } },
          "args": { "bin": { "type": "enum", "of": "FileCat.Core.Jobs.BinKind", "members": ["recycleBin", "trash"] }, "count": "count" },
          "select": "bin", "plural": "count", "role": "status"
        }
        """;

    private static readonly string[] SixCategories = ["zero", "one", "two", "few", "many", "other"];
    private readonly FixtureRepository _repository = new();
    private readonly string _out;

    public CompilerTests() => _out = _repository.Full("out");

    public void Dispose() => _repository.Dispose();

    [Fact]
    public void Output_is_deterministic()
    {
        Generate();
        Assert.Equal(0, Compile(Core, "--test-languages").ExitCode);
        var first = Written();
        using var second = new FixtureRepository();
        FixtureRepository.Run("generate", "--root", second.Root);
        Assert.Equal(0, FixtureRepository.Run("compile", "--root", second.Root, "--component", Core, "--out", second.Full("another/folder"), "--test-languages").ExitCode);

        Assert.Equal(17, first.Count); // the index, the registry and fifteen languages
        Assert.All(first, file => Assert.Equal(file.Value, File.ReadAllBytes(second.Full("another/folder/" + file.Key))));
    }

    [Theory]
    [InlineData("--test-languages", new[] { "cs", "de", "en", "es", "fr", "he", "pl", "pt-BR", "qps-ploc", "qps-ploca", "qps-plocm", "ru", "sk", "uk", "zh-Hans" })]
    [InlineData(null, new[] { "de", "en" })]
    [InlineData("--english-only", new[] { "en", "EnglishOnly" })] // the second is the marker of such an assembly
    public void Flavor_decides_which_languages_have_a_catalog(string? option, string[] languages)
    {
        _repository.Change(FixtureRepository.Languages, "\"enabled\": false, \"match\": [\"de\"]", "\"enabled\": true, \"match\": [\"de\"]");
        Generate();
        FixtureRepository.Run("sync", "--root", _repository.Root);

        Assert.Equal(0, Compile(Core, option is null ? [] : [option]).ExitCode);

        Assert.Equal([.. languages.Select(l => l + ".fcat").Append("FileCat.Languages.bin").Append("MessageIndex.g.cs").Order(StringComparer.Ordinal)],
            Written().Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Slots_follow_the_formula()
    {
        _repository.AddWelsh();
        _repository.WriteMessages(Combined);
        var catalogs = new FixtureCatalogs(_repository, translations: language => language == "cy" ? Named : None);
        int message = catalogs.Message("Combined");

        Assert.True(catalogs.TryOpen("cy", catalogs.Catalogs["cy"], out var welsh, out string? problem), problem);
        Assert.Equal(2 * 6 * 2, welsh!.FirstSlot(message + 1) - welsh.FirstSlot(message));
        foreach (var (v, member) in new[] { "recycleBin", "trash" }.Index())
            foreach (var (c, category) in SixCategories.Index())
                for (int k = 0; k < 2; k++)
                    Assert.Equal($"{member} {category} {k + 1}", welsh.Text(welsh.FirstSlot(message) + (v * 6 + c) * 2 + k));

        Assert.True(catalogs.TryOpen("en", catalogs.Catalogs["en"], out var english, out problem), problem);
        int first = english!.FirstSlot(message);
        Assert.Equal(2 * 2 * 2, english.FirstSlot(message + 1) - first);
        Assert.Equal(
            [" item in the Recycle Bin", " in the bin", " items in the Recycle Bin", " in the Bin", " item in the Trash", " in the trash", " items in the Trash", " in Trash"],
            Enumerable.Range(first, 8).Select(slot => english.Text(slot)[2..]));

        // The runtime finds the same texts: Welsh counts 3 as "few", which is its fourth category.
        using var scope = Loc.UseForTest(catalogs.Language("cy"));
        Assert.Equal("trash few 1", Loc.Format(catalogs.Table(), message, 1, 3, true, MessageArg.None, MessageArg.Count(3)));

        static (MessageText, CompiledState)? Named(SourceMessage message, string? member, string? category, int? step) =>
            message.Name == "Combined" ? (MessageText.Parse($"{member} {category} {step}"), CompiledState.Reviewed) : null;
    }

    [Fact]
    public void Index_is_equal_for_registries_with_other_plural_categories()
    {
        _repository.WriteMessages(Combined);
        byte[] before = new FixtureCatalogs(_repository).File("MessageIndex.g.cs");
        _repository.AddWelsh();
        var after = new FixtureCatalogs(_repository);

        Assert.True(after.Catalogs.ContainsKey("cy"));
        Assert.Equal(before, after.File("MessageIndex.g.cs"));
        Assert.Equal(before, new FixtureCatalogs(_repository, flavor: BuildFlavor.English).File("MessageIndex.g.cs"));
    }

    [Fact]
    public void Stale_accessor_file_fails()
    {
        const string accessors = "src/FileCat.Core/Messages/Every.g.cs";
        string[] expected = [$"{accessors}(1,1): error L10N-GEN: the file is not what its catalog gives; run filecat-l10n generate"];
        Assert.Equal(expected, Compile(Core).Output); // no file yet

        Generate();
        Assert.Equal(0, Compile(Core).ExitCode);
        Directory.Delete(_out, recursive: true);

        _repository.Change(FixtureRepository.Every, "Asked before", "Shown before"); // a note is in no accessor
        Assert.Equal(0, Compile(Core).ExitCode);
        Directory.Delete(_out, recursive: true);

        _repository.Change(FixtureRepository.Every, "Finished: {items}.", "Ready: {items}.");
        var run = Compile(Core);
        Assert.Equal(1, run.ExitCode);
        Assert.Equal(expected, run.Output);
        Assert.False(Directory.Exists(_out));
    }

    [Fact]
    public void Broken_catalog_writes_nothing()
    {
        _repository.WriteMessages("""
            "Doubled": { "text": "The folder  is gone and stays gone.", "role": "status" },
            "Warned": { "text": "the folder is gone and stays gone", "role": "status", "note": "A warning, which a build does not show." }
            """);
        Generate();

        var run = Compile(Core);

        Assert.Equal((1, "error"), (run.ExitCode, Assert.Single(run.Findings).Level));
        Assert.False(Directory.Exists(_out));
    }

    [Fact]
    public void Placeholders_become_markers()
    {
        _repository.WriteMessages("""
            "Two": { "text": "{{{target}}} from {source}", "args": { "source": "name", "target": "name" }, "role": "status", "note": "In braces." }
            """);

        Assert.Equal($"{{{Marker(1)}}} from {Marker(0)}", English("Two"));
    }

    [Fact]
    public void Directives_become_isolates()
    {
        _repository.WriteMessages("""
            "Command": { "text": "Run {ltr:git status} or {rtl:שלום} and press {key:Ctrl+C}.", "role": "help" }
            """);

        Assert.Equal($"Run {(char)0x2066}git status{(char)0x2069} or {(char)0x2067}שלום{(char)0x2069} and press {(char)0xE001}Ctrl+C{(char)0xE002}.", English("Command"));
    }

    [Fact]
    public void Missing_entry_is_compiled_as_English_with_state_3()
    {
        _repository.WriteMessages(Combined);
        var catalogs = new FixtureCatalogs(_repository, translations: _ => (message, member, category, step) =>
            message.Name == "Combined" && (member, category, step) == ("trash", "few", 2) ? (MessageText.Parse("koš"), CompiledState.Draft) : null);
        Assert.True(catalogs.TryOpen("cs", catalogs.Catalogs["cs"], out var czech, out string? problem), problem);
        int first = czech!.FirstSlot(catalogs.Message("Combined"));

        // Two members, the categories one, few and other, two steps.
        Assert.Equal([3, 3, 3, 3, 3, 3, 3, 3, 3, 1, 3, 3], Enumerable.Range(first, 12).Select(slot => (int)czech.State(slot)));
        Assert.Equal([" item in the Trash", " in the trash", " items in the Trash", "š", " items in the Trash", " in Trash"],
            Enumerable.Range(first + 6, 6).Select(slot => czech.Text(slot)[2..]));
    }

    [Fact]
    public void Slot_layout_holds_the_flags_sides_english_and_spoken_keys()
    {
        _repository.WriteMessages($$"""
            "Plain": { "text": "Nothing to show", "role": "status" },
            "Compared": { "text": "{left} and {right}", "args": { "left": "name", "right": "name" }, "role": "status", "sides": true },
            "Log": { "text": "Opened by a script", "role": "status", "english": true, "note": "A script reads it." },
            "Name": { "text": "Panel on the left", "role": "accessibleName", "sides": true },
            "Help": { "text": "Opens the menu.", "role": "accessibleHelp" },
            "Said": { "text": "The menu is open.", "role": "announcement" },
            "Close": { "text": "_Close", "role": "button", "mnemonics": ["dialog.Sample"] },
            {{Combined}}
            """);
        var index = new FixtureCatalogs(_repository).Index;

        Assert.Equal(
            [
                (1, false, 1, CompiledFlags.None), (1, false, 1, CompiledFlags.Sides), (1, false, 1, CompiledFlags.English),
                (1, false, 1, CompiledFlags.Sides | CompiledFlags.Spoken), (1, false, 1, CompiledFlags.Spoken), (1, false, 1, CompiledFlags.Spoken),
                (1, false, 1, CompiledFlags.Mnemonics), (2, true, 2, CompiledFlags.None),
            ],
            index.Messages.Index().Where(m => m.Item.Catalog.Area == "Sample").Select(m => index.Layout(m.Index)).Select(l => (l.Members, l.IsPlural, l.Steps, l.Flags)));
        Assert.Equal([2, 1, 2, 0], index.Layouts[^4..]);
        Assert.Equal([1, 0, 1, 1 | 4], index.Layouts[^20..^16]);
    }

    [Fact]
    public void Descriptor_table_follows_the_layout()
    {
        File.Delete(_repository.Full(FixtureRepository.Every));
        _repository.WriteMessages("""
            "Zipped": { "text": { "recycleBin": { "one": "{delay} {size} {count} {name}", "other": "{delay} {size} {count} {name}s" },
                                  "trash": { "one": "{delay} {size} {count} {name}", "other": "{delay} {size} {count} {name}s" } },
                        "args": { "bin": { "type": "enum", "of": "FileCat.Core.Jobs.BinKind", "members": ["recycleBin", "trash"] },
                                  "name": { "type": "name", "max": 300 }, "count": "count", "size": { "type": "size", "style": "exact" }, "delay": "duration" },
                        "select": "bin", "plural": "count", "role": "error", "note": "Every kind of field." },
            "Plain": { "text": "Nothing to show", "role": "status" },
            "Keys": { "fit": ["{back} Back  {copy} Copy  {typed} Typed  {command} Command", "{back} {copy} {typed} {command}"],
                      "args": { "back": { "type": "key", "chord": "Ctrl+F7" }, "copy": { "type": "key", "chords": ["F5", "Ctrl+C"] }, "typed": { "type": "key", "example": "F1" },
                                "command": { "type": "command", "id": "file.copy" } }, "role": "hint", "note": "A row of keys." }
            """);
        var expected = new MemoryStream();
        using var table = new BinaryWriter(expected);
        table.Write(2);

        Begin("Core.Sample.Keys", message: 2, plural: 255, steps: 2, arguments: 4, """
            [1,[["back","key",{"chords":["Ctrl+F7"]}],["copy","key",{"chords":["F5","Ctrl+C"]}],["typed","key",{"chords":[]}],["command","command",{"id":"file.copy"}]],null,null]
            """);
        Argument(16);
        List("Ctrl+F7");
        Argument(16);
        List("F5", "Ctrl+C");
        Argument(16);
        List();
        Argument(17);
        Text("file.copy");

        // A default that the catalog leaves out is in the fingerprint; a style that is set or not is null when it is not.
        Begin("Core.Sample.Zipped", message: 0, plural: 2, steps: 0, arguments: 5, """
            [1,[["bin","enum",{"members":["recycleBin","trash"],"type":"FileCat.Core.Jobs.BinKind"}],["name","name",{"max":300}],["count","count",{"style":null}],["size","size",{"style":"exact"}],["delay","duration",{"style":"default"}]],"count",["FileCat.Core.Jobs.BinKind",["recycleBin","trash"]]]
            """);
        Argument(18);
        List("recycleBin", "trash");
        Argument(0, max: 300);
        Argument(5);
        Argument(8, style: 2);
        Argument(11);

        Assert.Equal(expected.ToArray(), new FixtureCatalogs(_repository).Index.Descriptors);

        void Begin(string id, int message, byte plural, byte steps, byte arguments, string signed)
        {
            Text(id);
            table.Write(message);
            table.Write(plural);
            table.Write(steps);
            table.Write(SHA256.HashData(Encoding.UTF8.GetBytes(signed)));
            table.Write(arguments);
        }

        void Argument(byte type, byte style = 0, ushort max = 0)
        {
            table.Write(type);
            table.Write(style);
            table.Write(max);
        }

        void List(params string[] texts)
        {
            table.Write((byte)texts.Length);
            foreach (string text in texts) Text(text);
        }

        void Text(string text)
        {
            table.Write((ushort)Encoding.UTF8.GetByteCount(text));
            table.Write(Encoding.UTF8.GetBytes(text));
        }
    }

    [Fact]
    public void Component_without_an_area_file_gets_an_empty_catalog_and_its_Catalog_class()
    {
        Assert.Equal(0, Compile("FileCat.Platform.Windows").ExitCode);

        var files = Written();
        Assert.Equal(["MessageIndex.g.cs", "en.fcat"], files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal((0, 0), (BinaryPrimitives.ReadInt32LittleEndian(files["en.fcat"].AsSpan(40)), BinaryPrimitives.ReadInt32LittleEndian(files["en.fcat"].AsSpan(44))));
        string index = Encoding.UTF8.GetString(files["MessageIndex.g.cs"]);
        Assert.Contains("namespace FileCat.Platform.Windows.Messages;", index, StringComparison.Ordinal);
        Assert.Contains("public static class PlatformWindowsCatalog\n", index, StringComparison.Ordinal);
    }

    [Fact]
    public void Project_can_take_one_area_and_name_its_Catalog_class()
    {
        const string folder = "src/FileCat.Archives/Messages";
        _repository.WriteMessages("""
            "Shared": { "text": "The archive is open", "role": "status" }
            """, "FileCat.Archives", folder, "Reading");
        _repository.WriteMessages("""
            "Written": { "text": "The archive is written", "role": "status" }
            """, "FileCat.Archives", folder, "Writing");
        Generate();

        string[] options = ["--messages", _repository.Full(folder), "--area", "Writing", "--catalog-class", "ArchivesWritingCatalog", "--english-only"];
        Assert.Equal(0, Compile("FileCat.Archives", options).ExitCode);

        string index = Encoding.UTF8.GetString(Written()["MessageIndex.g.cs"]);
        Assert.Contains("internal const int Writing_Written = 0;", index, StringComparison.Ordinal);
        Assert.DoesNotContain("Shared", index, StringComparison.Ordinal);
        Assert.Contains("public static class ArchivesWritingCatalog\n", index, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("the --component is missing", "--out", "out")]
    [InlineData("the --out is missing", "--component", Core)]
    [InlineData("an unknown component", "--component", "FileCat.Nonsense", "--out", "out")]
    [InlineData("a component without C# code", "--component", "FileCat.Native", "--out", "out")]
    [InlineData("another folder of catalogs", "--component", Core, "--out", "out", "--messages", "src/FileCat.App/Messages")]
    [InlineData("a class name that is none", "--component", Core, "--out", "out", "--catalog-class", "Core Catalog")]
    [InlineData("an argument without an option", "--component", Core, "--out", "out", "stray")]
    public void Wrong_options_are_a_usage_error(string what, params string[] options)
    {
        var run = FixtureRepository.Run(["compile", "--root", _repository.Root, .. options]);

        Assert.True(run.ExitCode == 2, what);
        Assert.Contains("usage: filecat-l10n <verb>", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void V19_marker_beyond_the_arguments_fails()
    {
        _repository.WriteMessages("""
            "Two": { "text": "From {source} to {target}", "args": { "source": "name", "target": "name" }, "role": "status" }
            """);
        var catalogs = new FixtureCatalogs(_repository);
        var english = LanguageOf("en");
        byte[] catalog = catalogs.Catalogs["en"];
        Assert.Empty(Problems(catalog));

        int position = catalog.AsSpan().LastIndexOf(Encoding.UTF8.GetBytes(Marker(1)));
        byte[] changed = FixtureCatalogs.With(catalog, position, Encoding.UTF8.GetBytes(Marker(2)));

        string problem = Assert.Single(Problems(changed));
        Assert.Contains("error V-19: Core.Sample.Two: the compiled text", problem, StringComparison.Ordinal);
        Assert.Contains("of the language en names the placeholder 3 of 2", problem, StringComparison.Ordinal);
        Assert.Contains("V-19: the compiled catalog FileCat.Core/en cannot be read back: its texts do not end where the file does", Assert.Single(Problems(catalog[..^1])), StringComparison.Ordinal);

        IReadOnlyList<string> Problems(byte[] bytes)
        {
            var findings = new Findings();
            ComponentCompiler.Check(catalogs.Index, english, bytes, new Samples(catalogs.Set, english), findings);
            var output = new StringWriter { NewLine = "\n" };
            findings.WriteErrorsTo(output);
            return output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }
    }

    private static string Marker(int position) => $"{(char)0xE000}{(char)(0xE100 + position)}";

    private static (MessageText, CompiledState)? None(SourceMessage message, string? member, string? category, int? step) => null;

    private Language LanguageOf(string id) => SourceSet.Read(new Repository(_repository.Root), _ => true, new Findings()).Languages!.Find(id)!;

    /// <summary>The only text of a message, as the English catalog holds it.</summary>
    private string English(string name)
    {
        var catalogs = new FixtureCatalogs(_repository);
        Assert.True(catalogs.TryOpen("en", catalogs.Catalogs["en"], out var english, out string? problem), problem);
        return english!.Text(english.FirstSlot(catalogs.Message(name)));
    }

    private void Generate() => FixtureRepository.Run("generate", "--root", _repository.Root);

    private ToolRun Compile(string component, params string[] options) =>
        FixtureRepository.Run(["compile", "--root", _repository.Root, "--component", component, "--out", _out, .. options]);

    private Dictionary<string, byte[]> Written() => Directory.EnumerateFiles(_out).ToDictionary(f => Path.GetFileName(f), File.ReadAllBytes);
}
