using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>The reports of <c>inventory</c> (<c>CONVERSION_RULES.md</c> §8.6) for a small product.</summary>
public sealed class InventoryTests : IDisposable
{
    private const string Folder = "artifacts/l10n/inventory";

    private readonly ProductFixture _product = new();

    public InventoryTests() => _product.Write("Jobs.cs", """
        enum JobKind { Copy, Move }
        class Jobs
        {
            static string Verb(JobKind kind) => kind == JobKind.Copy ? "Copy" : "Move";
            static string Plural(int count, string one, string many) => count == 1 ? one : many;
            static void Show(TextBlock block, JobKind kind, int count)
            {
                block.Text = "Copying was stopped.";
                block.Text = $"{Verb(kind)} {count} {Plural(count, "file", "files")} now";
                block.Text = "Press Enter to continue.";
                if (Verb(kind) == "Copy") block.Text = Verb(kind).ToLowerInvariant();
                block.Text = "Copied " + count + (count == 1 ? " item" : " items") + ".";
                block.Text = "a\tb";
                File.Delete("read me.txt");
            }
        }
        """);

    public void Dispose() => _product.Dispose();

    [Theory]
    [InlineData("units", "file line column class kind sink text")]
    [InlineData("sinks", "sink literals prose role")]
    [InlineData("text-flow", "file line operation member expression")]
    [InlineData("plural-nouns", "file line helper nouns")]
    [InlineData("keys", "file line token decision")]
    [InlineData("tests", "text file line")]
    public void Each_report_has_its_file_and_columns(string report, string columns)
    {
        var run = _product.Run("inventory", "--" + report);

        Assert.Equal(0, run.ExitCode);
        Assert.StartsWith($"written: {Folder}/{report}.tsv, ", run.Output[0], StringComparison.Ordinal);
        Assert.Equal(columns.Split(' '), Rows(report)[0]);
        Assert.All(Rows(report), row => Assert.Equal(columns.Split(' ').Length, row.Length));
    }

    [Fact]
    public void Counts_a_fixture_project()
    {
        Assert.Equal(0, _product.Run("inventory", "--units", "--summary").ExitCode);

        Assert.Equal(
        [
            ["src/FileCat.App/Jobs.cs", "5", "64", "A-01", "literal", "FileCat.App.Jobs.Verb#return", "Copy"],
            ["src/FileCat.App/Jobs.cs", "5", "73", "A-01", "literal", "FileCat.App.Jobs.Verb#return", "Move"],
            ["src/FileCat.App/Jobs.cs", "9", "22", "A-01", "literal", "Avalonia.Controls.TextBlock.Text", "Copying was stopped."],
            ["src/FileCat.App/Jobs.cs", "10", "22", "A-01", "interpolated", "Avalonia.Controls.TextBlock.Text", "{0} {1} {2} now"],
            ["src/FileCat.App/Jobs.cs", "11", "22", "A-01", "literal", "Avalonia.Controls.TextBlock.Text", "Press Enter to continue."],
            ["src/FileCat.App/Jobs.cs", "12", "27", "P-04", "literal", "a comparison", "Copy"],
            ["src/FileCat.App/Jobs.cs", "13", "22", "A-01", "concatenation", "Avalonia.Controls.TextBlock.Text", "Copied {0}{1}."],
            ["src/FileCat.App/Jobs.cs", "14", "22", "P-10", "literal", "Avalonia.Controls.TextBlock.Text", @"a\tb"],
            ["src/FileCat.App/Jobs.cs", "15", "21", "P-06", "literal", "System.IO.File.Delete#path", "read me.txt"],
        ], Rows("units").Skip(1).Where(r => r[0].EndsWith("/Jobs.cs", StringComparison.Ordinal)));
        string summary = File.ReadAllText(_product.Files.Full($"{Folder}/summary.md"));
        Assert.Contains("\n| FileCat.App | 6 | ", summary, StringComparison.Ordinal);
        Assert.Contains("\n| L-T1 | 6 | ", summary, StringComparison.Ordinal);
        Assert.Contains("\n| Plural helper call in a placeholder | 1 | 0 | C-05 |\n", summary, StringComparison.Ordinal);
        Assert.Contains("\n| Key name inside the text | 1 | 0 | C-08 |\n", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Summary_names_each_place_that_wraps_a_text_without_a_mark()
    {
        _product.Write("Wrapped.cs", """
            class Wrapped
            {
                [DisplayText] static string Marked() => "";
                static string Unmarked() => "";
                static void Show()
                {
                    MainViewModel.Notify(LocalizedText.Rendered(Marked()));
                    MainViewModel.Notify(LocalizedText.Rendered(Unmarked()));
                    MainViewModel.Notify(LocalizedText.Rendered(SampleMsg.CopyStoppedText));
                }
            }
            """);

        Assert.Equal(0, _product.Run("inventory", "--summary").ExitCode);

        string summary = File.ReadAllText(_product.Files.Full($"{Folder}/summary.md"));
        Assert.EndsWith("| The result of a member marked `[DisplayText]` | 1 |\n| Anything else | 2 |\n| **Total** | **3** |\n\n" +
            "- src/FileCat.App/Wrapped.cs:0009 `(Unmarked())`\n- src/FileCat.App/Wrapped.cs:0010 `(SampleMsg.CopyStoppedText)`\n",
            summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_flow_follows_a_text_producing_member()
    {
        _product.Run("inventory", "--text-flow");

        Assert.Equal(
        [
            ["10", "join", "FileCat.App.Jobs.Verb"],
            ["12", "compare", "FileCat.App.Jobs.Verb"],
            ["12", "case", "FileCat.App.Jobs.Verb"],
        ], Rows("text-flow").Skip(1).Select(r => (string[])[r[1], r[2], r[3]]));
    }

    [Fact]
    public void Plural_noun_report()
    {
        _product.Run("inventory", "--plural-nouns");

        Assert.Equal(
        [
            ["src/FileCat.App/Jobs.cs", "10", "FileCat.App.Jobs.Plural", "file | files"],
            ["src/FileCat.App/Jobs.cs", "13", "ternary", " item |  items"],
        ], Rows("plural-nouns").Skip(1));
    }

    [Fact]
    public void Key_report_has_the_decision_for_each_token()
    {
        _product.Write("Keys.cs", """
            class Keys
            {
                static void Show(TextBlock block)
                {
                    block.Text = "Enter a name for the folder.";
                    block.Text = "Ctrl+F5 or Enter copies it.";
                }
            }
            """);

        _product.Run("inventory", "--keys", "--files", "src/FileCat.App/Keys.cs");

        Assert.Equal([["6", "Enter", "word"], ["7", "Ctrl+F5", "key"], ["7", "Enter", "key"]], Rows("keys").Skip(1).Select(r => r[1..]));
    }

    [Fact]
    public void Test_report_names_the_tests_that_hold_a_text()
    {
        _product.Files.Write("tests/FileCat.App.Tests/JobsTests.cs", "class JobsTests\n{\n    string Text => \"Copying was stopped.\";\n}\n");

        _product.Run("inventory", "--tests");

        Assert.Equal([["Copying was stopped.", "tests/FileCat.App.Tests/JobsTests.cs", "3"]], Rows("tests").Skip(1));
    }

    [Fact]
    public void Sinks_report_applies_the_learning_rule()
    {
        // Three literals with two words or more, and at least a fifth of all.
        const string calls = "class Calls { static void Few(string title) { } static void Rare(string title) { } static void Shown(string title) { } static void Run() { ";
        _product.Write("Calls.cs", calls + "Few(\"First text\"); Few(\"Second text\"); "
            + string.Concat(Enumerable.Range(0, 3).Select(i => $"Rare(\"Text number {i}\"); Shown(\"Text number {i}\"); "))
            + string.Concat(Enumerable.Range(0, 13).Select(i => $"Rare(\"text{i}\"); ")) + "Shown(\"One\"); } }");

        _product.Run("inventory", "--sinks", "--files", "src/FileCat.App/Calls.cs");

        Assert.Equal([["FileCat.App.Calls.Shown#title", "4", "3", ""]], Rows("sinks").Skip(1));

        // One that positions.json knows is shown with its role.
        _product.Write("Blocks.cs", "class Blocks { static void Show(TextBlock block) { block.Text = \"First text\"; block.Text = \"Second text\"; block.Text = \"Third text\"; } }");
        _product.Run("inventory", "--sinks", "--files", "src/FileCat.App/Blocks.cs");
        Assert.Equal([["Avalonia.Controls.TextBlock.Text", "3", "3", "label"]], Rows("sinks").Skip(1));
    }

    [Fact]
    public void Part_has_a_folder_of_its_own()
    {
        _product.Run("inventory", "--units", "--package", "L-T2");

        Assert.Single(Rows("units", $"{Folder}/L-T2"));
        Assert.Equal(2, _product.Run("inventory", "--units", "--package", "L-T9").ExitCode);
        Assert.Equal(2, _product.Run("inventory").ExitCode);
    }

    [Fact]
    public void Large_area_is_divided_by_files()
    {
        _product.Files.Change(ProductFixture.Parts, "\"area\": \"Sample\", ", "\"area\": \"Sample\", \"split\": 6, ");
        for (int file = 0; file < 3; file++)
            _product.Write($"More{file}.cs", $"class More{file} {{ static string[] Texts => [{string.Join(", ", Enumerable.Range(0, 4).Select(i => $"\"Text {i} of {file}\""))}]; }}");

        Assert.Equal(0, _product.Run("inventory", "--areas").ExitCode);

        string parts = File.ReadAllText(_product.Files.Full(ProductFixture.Parts));
        Assert.Contains("\"area\": \"Sample2\"", parts, StringComparison.Ordinal);
        Assert.Contains("\"Sample\", \"Sample2\"", parts, StringComparison.Ordinal);
        // A second run finds the same division.
        Assert.Equal(["0 errors, 0 warnings, 0 notes"], _product.Run("inventory", "--areas").Output);
        Assert.Equal(parts, File.ReadAllText(_product.Files.Full(ProductFixture.Parts)));
    }

    private string[][] Rows(string report, string folder = Folder) =>
        [.. File.ReadAllLines(_product.Files.Full($"{folder}/{report}.tsv")).Select(l => l.Split('\t'))];
}
