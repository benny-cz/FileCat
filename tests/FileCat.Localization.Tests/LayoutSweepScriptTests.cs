using FileCat.Localization.Tests.Support;
using FileCat.Tests;

namespace FileCat.Localization.Tests;

/// <summary>
/// The check that ends the conversion of a part, <c>eng/validation/Invoke-LayoutSweep.ps1 -Check Unconverted</c>, over the
/// files in Fixtures/sweep (docs/design/localization/TESTS.md §5.1).
/// </summary>
public sealed class LayoutSweepScriptTests : IDisposable
{
    private readonly string _out = Directory.CreateTempSubdirectory("filecat-sweep-check-").FullName;

    public void Dispose() => Directory.Delete(_out, recursive: true);

    [Fact]
    public void Unconverted_lists_a_literal_and_a_fitting_interpolation()
    {
        var (exit, said) = Check("texts.tsv", "units.tsv");

        string[] expected =
        [
            "Unconverted\tcmd-file.copy\t1280x720\t0a1b2c01\tliteral\tCopy files\tsrc/FileCat.App/Views/CopyDialog.cs:10",
            "Unconverted\tcmd-file.copy\t1280x720\t0a1b2c03\tCopied {0} of {1} files\tCopied 1,024 of 2 files\tsrc/FileCat.App/Views/CopyDialog.cs:14",
            // The terminal's texts, which are data until their page is converted, and which are filled up with spaces.
            "Unconverted\tpanels\t80x24\t22,0\tCopied {0} of {1} files\tCopied 3 of 12 files   \tsrc/FileCat.App/Views/CopyDialog.cs:14",
            "Unconverted\tpanels\t80x24\t3,0\tliteral\t   Padded title   \tsrc/FileCat.App/Views/CopyDialog.cs:22",
            "Unconverted\tcmd-file.copy\t1280x720\t0a1b2c04\tliteral\tFirst line\\nSecond\\tline with a \\\tsrc/FileCat.App/Views/CopyDialog.cs:20",
        ];
        Assert.Equal(expected, File.ReadAllLines(Path.Combine(_out, "findings.tsv")).Skip(1));
        Assert.Equal("check\tpicture\tsize\tplace\twhat\ttext\tsource", File.ReadLines(Path.Combine(_out, "findings.tsv")).First());
        Assert.Contains("findings: 5", said, StringComparison.Ordinal);
        Assert.Equal(1, exit);
    }

    [Fact]
    public void Data_and_other_parts_are_not_listed()
    {
        // Names and values; a literal at a technical position; too few letters around the holes; a text of another part.
        var (exit, said) = Check("texts-without-findings.tsv", "units.tsv");
        Assert.Contains("findings: 0", said, StringComparison.Ordinal);
        Assert.Single(File.ReadAllLines(Path.Combine(_out, "findings.tsv")));
        Assert.Equal(0, exit);
    }

    [Fact]
    public void Texts_file_has_six_columns_with_escapes()
    {
        Assert.Equal("cmd-a\t1280x720\t0a1b2c3d\t0\tmessage\tOne\\ttwo\\nthree\\nfour", ShownTexts.Line("cmd-a", "1280x720", "0a1b2c3d", true, "One\ttwo\r\nthree\nfour"));
        Assert.Equal("panels\t80x24\t0,3\t1\tdata\t[Name]", ShownTexts.Line("panels", "80x24", "0,3", false, "[Name]"));
        Assert.Equal("texts: 3, interface texts without brackets: 1", ShownTexts.Totals(
            [ShownTexts.Line("a", "s", "p", true, "bare"), ShownTexts.Line("a", "s", "p", false, "name.txt"), ShownTexts.Line("a", "s", "p", true, "[ok]")]));

        // A line of another form ends the check: it could hide a text.
        string file = Path.Combine(_out, "five.tsv");
        File.WriteAllText(file, "cmd-a\t1280x720\t0a1b2c3d\t0\tCopy files\n");
        var (exit, said) = Check(file, "units.tsv");
        Assert.Contains("a line has 5 columns, not 6", said, StringComparison.Ordinal);
        Assert.Equal(2, exit);
        Assert.False(File.Exists(Path.Combine(_out, "findings.tsv")));
    }

    [Theory]
    [InlineData("=Copy files")]
    [InlineData("~Cop(?:y|ied) \\w+")]
    [InlineData("=Padded title")]
    public void An_entry_of_the_data_file_that_is_a_text_in_the_code_is_refused(string entry)
    {
        // The names and values before it are no texts of class A-01: "Documents" is a key there, and "Copied 3 of 12 files" is what a
        // text with values can look like, as the name of a version does.
        string data = Path.Combine(_out, "data.txt");
        File.WriteAllLines(data, ["# Names", "=Documents", "=Copied 3 of 12 files", @"~\d+", ""]);
        Assert.Equal(1, Check("texts.tsv", "units.tsv", "-Data", data).Exit);
        File.Delete(Path.Combine(_out, "findings.tsv"));

        File.AppendAllLines(data, [entry]);
        var (exit, said) = Check("texts.tsv", "units.tsv", "-Data", data);

        Assert.Contains($"the entry \"{entry}\" would hide the text \"{(entry == "=Padded title" ? entry[1..] : "Copy files")}\" of src/FileCat.App/Views/CopyDialog.cs:", said, StringComparison.Ordinal);
        Assert.Equal(2, exit);
        Assert.False(File.Exists(Path.Combine(_out, "findings.tsv")));
    }

    [Theory]
    [InlineData("[Copy]", true)]
    [InlineData("［Copy］", true)]
    [InlineData("_[Copy]", true)]
    [InlineData("[Copy](_C)", true)]
    [InlineData("［Copy］（C）", true)]
    [InlineData("[Copy]…", true)]
    [InlineData("[Copy]: ", true)]
    [InlineData("Copy", false)]
    [InlineData("[Copy] files", false)]
    [InlineData("Copy (C)", false)]
    [InlineData("", false)]
    public void Brackets_count_with_what_stands_around_a_message(string text, bool expected) => Assert.Equal(expected, ShownTexts.HasBrackets(text));

    private (int Exit, string Said) Check(string texts, string units, params string[] more)
    {
        string fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "sweep");
        return PowerShellScript.Run("eng/validation/Invoke-LayoutSweep.ps1",
            ["-Check", "Unconverted", "-Texts", Path.Combine(fixtures, texts), "-Units", Path.Combine(fixtures, units), "-Out", _out, .. more]);
    }
}
