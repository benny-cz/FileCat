using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>What people decide: proposals, conversions by hand, and how both survive a merge; and which name a message gets.</summary>
public sealed partial class RewriterTests
{
    private const string AcceptedFile = "eng/localization/accepted/L-T1.json";

    // The second sentence is there in one case only, so that a person accepts the conversion.
    private const string Before = """
        static class Open
        {
            static readonly TextBlock s_status = new();

            static void Show(bool isLong, bool isNew)
            {
                if (isNew)
                {
                    s_status.Text = "The file is open." + (isLong ? " It has many lines." : "");
                }
            }
        }
        """;

    private const string After = """
        static class Open
        {
            static readonly TextBlock s_status = new();

            static void Show(bool isLong, bool isNew)
            {
                if (isNew)
                {
                    s_status.Text = Fmt.Sentences(SampleMsg.FileOpenText, isLong ? SampleMsg.ItHasManyLinesText : null);
                }
            }
        }
        """;

    [Fact]
    public void Accepted_conversion_is_applied_again_after_the_file_is_replaced()
    {
        using var product = new ProductFixture();
        string path = AcceptOnce(product);
        product.HasCode(path, After);

        // The other side of a merge has the old statement, and a new text elsewhere.
        const string more = "\nstatic class Other { static void Show(TextBlock block) => block.Text = \"The file is closed.\"; }";
        product.Write("Open.cs", Before + more);
        Assert.StartsWith("1 files: 1 statements converted as before, 1 converted by the rules (1 texts), 0 proposals ", product.Rewrite(path).Counts);
        product.HasCode(path, After + more.Replace("\"The file is closed.\"", "SampleMsg.FileClosed"));
    }

    [Fact]
    public void Changed_statement_comes_back_as_a_proposal() =>
        AssertProposals(1, Before.Replace("The file is open.", "The file is open now."), Before.Replace("The file is open.", "The file is open now."));

    [Fact]
    public void Merge_does_not_replay_on_shifted_duplicate()
    {
        // The same statement stands in a second block with the same neighbours, and nothing says which of the two was converted.
        const string statement = """
                    s_status.Text = "The file is open." + (isLong ? " It has many lines." : "");
            """;
        string code = Before.Replace("        if (isNew)", $"        if (isLong)\n        {{\n{statement}\n        }}\n        if (isNew)");
        Assert.Equal(2, code.Split(statement).Length - 1);
        AssertProposals(2, code, code);
    }

    [Fact]
    public void Changed_symbol_binding_returns_a_proposal() =>
        AssertProposals(1, Before.Replace("TextBlock s_status", "TextBox s_status"), Before.Replace("TextBlock s_status", "TextBox s_status"));

    [Fact]
    public void Accept_refuses_a_report_whose_source_changed()
    {
        using var product = new ProductFixture();
        string path = product.Write("Open.cs", Before);
        product.Files.Commit();
        product.Rewrite(path);
        product.Write("Open.cs", Before + "\nstatic class Other;");
        var acceptance = product.Accept("1");
        Assert.Equal(1, acceptance.ExitCode);
        Assert.Equal((path, "error", "L10N-REWRITE", "the file has changed since the report was written; write a new report"), acceptance.Findings.Select(f => (f.File, f.Level, f.Rule, f.Message)).Single());
        product.HasCode(path, Before + "\nstatic class Other;");
        Assert.False(File.Exists(product.Files.Full(AcceptedFile)));
    }

    [Fact]
    public void Record_takes_the_original_statement_from_the_base()
    {
        const string original = """
            static class Open
            {
                static void Show(TextBlock block, StringBuilder text, int count)
                {
                    block.Tag = count;
                    text.Append("There are ").Append(count).Append(" open files.");
                    block.Text = text.ToString();
                }
            }
            """;
        const string byHand = """
            static class Open
            {
                static void Show(TextBlock block, StringBuilder text, int count)
                {
                    block.Tag = count;
                    text.Append(SampleMsg.OpenFiles(count));
                    block.Text = text.ToString();
                }
            }
            """;
        using var product = new ProductFixture();
        string path = product.Write("Open.cs", original);
        product.Files.Commit();
        // The calls that one statement chains make one text.
        Assert.EndsWith(", 1 by hand (1 texts)", product.Rewrite(path).Counts);

        AddMessage(product, "OpenFiles", """{ "text": { "one": "There is {count} open file.", "other": "There are {count} open files." }, "args": { "count": "count" }, "plural": "count", "role": "status" }""");
        product.Write("Open.cs", byHand);
        Assert.Equal(0, product.Run("rewrite", "--record", path, "--base", "HEAD").ExitCode);
        var recorded = JsonNode.Parse(File.ReadAllBytes(product.Files.Full(AcceptedFile)))!;
        Assert.Equal("L-T1", (string?)recorded["part"]);
        var conversion = Assert.Single(recorded["conversions"]!.AsArray())!;
        Assert.Equal(path, (string?)conversion["file"]);
        Assert.Equal("M:FileCat.App.Open.Show(Avalonia.Controls.TextBlock,System.Text.StringBuilder,System.Int32)", (string?)conversion["declaration"]);
        string[] tokens = ["text", ".", "Append", "(", "\"There are \"", ")", ".", "Append", "(", "count", ")", ".", "Append", "(", "\" open files.\"", ")", ";"];
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(tokens)))), (string?)conversion["statement"]);
        Assert.Equal(["App.Sample.OpenFiles"], conversion["messages"]!.AsArray().Select(m => (string?)m));
        Assert.Equal("text.Append(SampleMsg.OpenFiles(count));", (string?)conversion["replacement"]);

        product.Write("Open.cs", original);
        Assert.StartsWith("1 files: 1 statements converted as before, 0 converted by the rules (0 texts), 0 proposals (0 texts, 0 refused), 0 by hand (0 texts)", product.Rewrite(path).Counts);
        product.HasCode(path, byHand);
    }

    [Fact]
    public void Name_of_a_text_returning_member_is_the_members_name()
    {
        using var product = new ProductFixture();
        string path = product.Write("Open.cs", """
            static class Open
            {
                static string NotFound => "The file is gone since the folder was read.";
                static string Describe(string name) => $"The file “{name}” is open.";
                static string Blocked() { return "Another program has the file open."; }
                static string Longer(bool isLong)
                {
                    if (isLong) return "The file has many lines.";
                    return "";
                }
            }
            """);
        product.Rewrite(path);
        product.HasCode(path, """
            static class Open
            {
                static string NotFound => SampleMsg.NotFound;
                static string Describe(string name) => SampleMsg.Describe(name);
                static string Blocked() { return SampleMsg.Blocked; }
                static string Longer(bool isLong)
                {
                    if (isLong) return SampleMsg.FileHasManyLines;
                    return "";
                }
            }
            """);
    }

    [Fact]
    public void Reuse_needs_equal_text_role_and_types()
    {
        using var product = new ProductFixture();
        string path = product.Write("Open.cs", """
            static class Open
            {
                static void Show(TextBlock block, Button button, DateTime time)
                {
                    block.Text = "The folder holds no files.";
                    block.Text = "The folder holds no files.";
                    block.Text = "The folder holds no file.";
                    ToolTip.SetTip(button, "The folder holds no files.");
                    block.Text = $"The folder changed at {time:t}.";
                    block.Text = $"The folder changed at {time:g}.";
                    block.Text = $"The folder changed at {time:t}.";
                }
            }
            """);
        product.Rewrite(path);
        product.HasCode(path, """
            static class Open
            {
                static void Show(TextBlock block, Button button, DateTime time)
                {
                    block.Text = SampleMsg.FolderHoldsNoFiles;
                    block.Text = SampleMsg.FolderHoldsNoFiles;
                    block.Text = SampleMsg.FolderHoldsNoFile;
                    ToolTip.SetTip(button, SampleMsg.FolderHoldsNoFiles2);
                    block.Text = SampleMsg.FolderChangedAtTime(time);
                    block.Text = SampleMsg.FolderChangedAtTime2(time);
                    block.Text = SampleMsg.FolderChangedAtTime(time);
                }
            }
            """);
    }

    /// <summary>A message is used again only when everything in it agrees: a key, a number's style, the group of an access key, the mark for safety.</summary>
    [Fact]
    public void Same_English_with_a_different_contract_gets_another_ID()
    {
        using var product = new ProductFixture();
        AddMessage(product, "PressEnterToOpenFile", """{ "text": "Press {enter} to open the file.", "args": { "enter": { "type": "key", "chord": "Space" } }, "role": "label" }""");
        AddMessage(product, "PressEscToCloseFile", """{ "text": "Press {esc} to close the file.", "args": { "esc": { "type": "key", "chord": "Escape" } }, "role": "label" }""");
        AddMessage(product, "AllFilesInFolderGetDeleted", """{ "text": "All files in the folder get deleted.", "role": "label", "safety": true }""");
        product.BuildAll();
        string path = product.Write("Open.cs", """
            static class Open
            {
                static void Show(TextBlock block, double value)
                {
                    block.Text = "Press Enter to open the file.";
                    block.Text = "Press Esc to close the file.";
                    block.Text = "All files in the folder get deleted.";
                    block.Text = $"The value of the file is {value:0.0}.";
                    block.Text = $"The value of the file is {value:0.00}.";
                    block.Text = $"The value of the file is {value:0.0}.";
                }
            }
            class FirstWindow : Window { static void Show(Button button) => button.Content = "_Close the open file"; }
            class SecondWindow : Window { static void Show(Button button) => button.Content = "_Close the open file"; }
            """);
        product.Rewrite(path);
        product.HasCode(path, """
            static class Open
            {
                static void Show(TextBlock block, double value)
                {
                    block.Text = SampleMsg.PressEnterToOpenFile2();
                    block.Text = SampleMsg.PressEscToCloseFile();
                    block.Text = SampleMsg.AllFilesFolderGetDeleted;
                    block.Text = SampleMsg.ValueFileValue(value);
                    block.Text = SampleMsg.ValueFileValue2(value);
                    block.Text = SampleMsg.ValueFileValue(value);
                }
            }
            class FirstWindow : Window { static void Show(Button button) => button.Content = SampleMsg.CloseOpenFile; }
            class SecondWindow : Window { static void Show(Button button) => button.Content = SampleMsg.CloseOpenFile2; }
            """);
        var messages = product.MessagesOf("Sample");
        Assert.DoesNotContain("safety", messages["AllFilesFolderGetDeleted"]);
        Assert.Contains("\"mnemonics\":\"dialog.FirstWindow\"", messages["CloseOpenFile"]);
        Assert.Contains("\"mnemonics\":\"dialog.SecondWindow\"", messages["CloseOpenFile2"]);
    }

    [Fact]
    public void No_reuse_across_areas()
    {
        using var product = new ProductFixture();
        const string code = "static class {0} {{ static void Show(TextBlock block) => block.Text = \"The folder holds no files.\"; }}";
        string open = product.Write("Open.cs", string.Format(null, code, "Open")), viewer = product.Write("Viewer.cs", string.Format(null, code, "Viewer"));
        product.Rewrite(open, viewer);
        product.HasCode(open, "static class Open { static void Show(TextBlock block) => block.Text = SampleMsg.FolderHoldsNoFiles; }");
        product.HasCode(viewer, "static class Viewer { static void Show(TextBlock block) => block.Text = ViewerMsg.FolderHoldsNoFiles; }");
        Assert.Equal(product.MessagesOf("Sample")["FolderHoldsNoFiles"], product.MessagesOf("Viewer")["FolderHoldsNoFiles"]);
    }

    [Fact]
    public void Report_lists_changed_English_and_tests_that_hold_it()
    {
        using var product = new ProductFixture();
        product.Files.Write("tests/FileCat.App.Tests/OpenTests.cs", """
            class OpenTests
            {
                const string Other = "The folder is not empty.";
                const string Whole = "The folder \"Music\" is empty and can be deleted.";
            }
            """);
        string path = product.Write("Open.cs", """
            static class Open
            {
                static void Show(TextBlock block, string name) => block.Text = $"The folder \"{name}\" is empty and can be deleted.";
            }
            """);
        string[] report = product.Rewrite(path).Report.Split('\n');
        int change = Array.IndexOf(report, "- E-01, src/FileCat.App/Open.cs:4: “The folder \"{name}\" is empty and can be deleted.” → “The folder “{name}” is empty and can be deleted.”");
        Assert.True(change > 0, string.Join('\n', report.SkipWhile(l => l != "## Changed English texts").Take(8)));
        Assert.Equal(["  - in the test tests/FileCat.App.Tests/OpenTests.cs:4", ""], report[(change + 1)..(change + 3)]);
    }

    /// <summary>Texts of installers, launchers and system files are moved by hand; <c>check</c> counts them until then.</summary>
    [Fact]
    public void C18_texts_outside_CSharp_and_AXAML_are_left_to_a_person()
    {
        using var product = new ProductFixture();
        const string launcher = "src/FileCat.App/launcher.c", code = "int main(void) { MessageBoxW(NULL, L\"FileCat could not start.\", L\"FileCat\", MB_OK); return 1; }\n";
        Assert.Equal(["A-11 1 FileCat could not start."], product.TextsIn(launcher, code));
        product.Files.Write(launcher, code);
        Assert.StartsWith("0 files: ", product.Rewrite(launcher).Counts);
        Assert.Equal(code, File.ReadAllText(product.Files.Full(launcher)));
    }

    /// <summary>Converts <see cref="Before"/> and accepts its one proposal.</summary>
    private static string AcceptOnce(ProductFixture product)
    {
        string path = product.Write("Open.cs", Before);
        product.Files.Commit();
        Assert.Contains(" 1 proposals ", product.Rewrite(path).Counts);
        var acceptance = product.Accept("1");
        Assert.True(acceptance.ExitCode == 0 && acceptance.Findings.Count == 0, string.Join('\n', acceptance.Output));
        Assert.True(File.Exists(product.Files.Full(AcceptedFile)));
        product.BuildAll();
        return path;
    }

    /// <summary>Asserts that another version of the converted file is left as it is, with every text as a proposal.</summary>
    private static void AssertProposals(int count, string version, string expected)
    {
        using var product = new ProductFixture();
        string path = AcceptOnce(product);
        product.Write("Open.cs", version);
        Assert.StartsWith($"1 files: 0 statements converted as before, 0 converted by the rules (0 texts), {count} proposals ({count} texts, 0 refused)", product.Rewrite(path).Counts);
        product.HasCode(path, expected);
    }

    private static void AddMessage(ProductFixture product, string name, string entry)
    {
        const string path = $"src/{ProductFixture.App}/Messages/Sample.messages.json";
        var catalog = JsonNode.Parse(File.ReadAllBytes(product.Files.Full(path)))!;
        catalog["messages"]![name] = JsonNode.Parse(entry);
        product.Files.Write(path, catalog.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n");
        product.BuildAll();
    }
}
