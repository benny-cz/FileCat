using System.Text.Json.Nodes;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary><c>rename</c> gives a message or an area another name wherever something names it.</summary>
public sealed class RenameTests : IDisposable
{
    private const string Sample = "src/FileCat.App/Messages/Sample.messages.json", Viewer = "src/FileCat.App/Messages/Viewer.messages.json";
    private const string SampleAccessors = "src/FileCat.App/Messages/Sample.g.cs", ViewerAccessors = "src/FileCat.App/Messages/Viewer.g.cs";

    private readonly ProductFixture _product = new();

    public void Dispose() => _product.Dispose();

    [Fact]
    public void Message_gets_its_new_name_in_catalogs_accessors_code_and_tests()
    {
        _product.Files.Change(Sample, "{answer}: what another program wrote.", "{answer}: what another program wrote after App.Sample.CopyStarted, not App.Sample.CopyStartedAgain.");
        _product.BuildAll();
        string code = _product.Write("Open.cs", """
            /// <summary>Shows <see cref="SampleMsg.CopyStarted"/>.</summary>
            static class Open
            {
                static void Show(TextBlock block)
                {
                    block.Text = SampleMsg.CopyStarted;
                    block.Text = FileCat.App.Messages.SampleMsg.CopyStarted + Other.CopyStarted;
                }
            }
            static class Other { public const string CopyStarted = ""; }
            """);
        string view = "src/FileCat.App/Open.axaml", test = "tests/FileCat.App.Tests/OpenTests.cs";
        _product.Files.Write(view, "<TextBlock Text=\"{x:Static m:SampleMsg.CopyStarted}\" />\n");
        _product.Files.Write(test, "class OpenTests { string Text = SampleMsg.CopyStarted, Id = \"App.Sample.CopyStarted\", Another = Other.CopyStarted; }\n");

        AssertDone(Rename("App.Sample.CopyStarted", "App.Sample.CopyBegan"));
        _product.HasCode(code, """
            /// <summary>Shows <see cref="SampleMsg.CopyBegan"/>.</summary>
            static class Open
            {
                static void Show(TextBlock block)
                {
                    block.Text = SampleMsg.CopyBegan;
                    block.Text = FileCat.App.Messages.SampleMsg.CopyBegan + Other.CopyStarted;
                }
            }
            static class Other { public const string CopyStarted = ""; }
            """);
        Assert.Equal("<TextBlock Text=\"{x:Static m:SampleMsg.CopyBegan}\" />\n", Text(view));
        Assert.Equal("class OpenTests { string Text = SampleMsg.CopyBegan, Id = \"App.Sample.CopyBegan\", Another = Other.CopyStarted; }\n", Text(test));
        // The message keeps its place in the catalog, and a note that names it follows.
        Assert.Equal(["CopyBegan", "CopyStopped", "NameWasCopied", "FileIsAt", "ProgramAnswered", "VersionIs"], _product.MessagesOf("Sample").Keys);
        Assert.Contains("after App.Sample.CopyBegan, not App.Sample.CopyStartedAgain.", Text(Sample));
        AssertCompiles();
    }

    [Fact]
    public void Message_moves_to_another_area()
    {
        _product.Write("Viewer.cs", "static class Viewer { static void Show(TextBlock block) => block.Text = SampleMsg.CopyStarted; }");
        AssertDone(Rename("App.Sample.CopyStarted", "App.Viewer.CopyStarted"));
        _product.HasCode("src/FileCat.App/Viewer.cs", "static class Viewer { static void Show(TextBlock block) => block.Text = ViewerMsg.CopyStarted; }");
        Assert.Equal("""{"text":"The copy has started.","role":"status"}""", _product.MessagesOf("Viewer")["CopyStarted"]);
        Assert.DoesNotContain("CopyStarted", _product.MessagesOf("Sample").Keys);
        Assert.Contains("internal static partial class ViewerMsg", Text(ViewerAccessors));
        AssertCompiles();
    }

    [Fact]
    public void Area_gets_its_new_name_with_its_files_and_parts()
    {
        string code = _product.Write("Open.cs", "static class Open { static void Show(TextBlock block) => block.Text = SampleMsg.CopyStarted; }");
        AssertDone(Rename("App.Sample", "App.Window"));
        _product.HasCode(code, "static class Open { static void Show(TextBlock block) => block.Text = WindowMsg.CopyStarted; }");
        Assert.False(File.Exists(_product.Files.Full(Sample)) || File.Exists(_product.Files.Full(SampleAccessors)));
        Assert.Contains("CopyStarted", _product.MessagesOf("Window").Keys);
        var parts = JsonNode.Parse(Text(ProductFixture.Parts))!;
        Assert.Contains("Window", parts["areas"]!.AsArray().Select(a => (string?)a!["area"]));
        Assert.DoesNotContain("Sample", parts["areas"]!.AsArray().Select(a => (string?)a!["area"]));
        Assert.Equal(["Window", "Viewer"], parts["parts"]![0]!["areas"]!.AsArray().Select(a => (string?)a));
        AssertCompiles();
    }

    /// <summary>What a person accepted before is found again under the new names.</summary>
    [Fact]
    public void Accepted_conversions_follow()
    {
        const string before = """
            static class Open
            {
                static void Show(TextBlock block, bool isLong)
                {
                    block.Text = "The file is open." + (isLong ? " It has many lines." : "");
                }
            }
            """;
        string code = _product.Write("Open.cs", before);
        _product.Files.Commit();
        _product.Rewrite(code);
        Assert.Equal(0, _product.Accept("1").ExitCode);
        _product.BuildAll();
        AssertDone(Rename("App.Sample.FileOpen", "App.Sample.FileIsOpen"));
        _product.BuildAll();
        _product.Write("Open.cs", before);
        Assert.Contains(" 1 statements converted as before", _product.Rewrite(code).Counts);
        _product.HasCode(code, """
            static class Open
            {
                static void Show(TextBlock block, bool isLong)
                {
                    block.Text = Fmt.Sentences(SampleMsg.FileIsOpenText, isLong ? SampleMsg.ItHasManyLinesText : null);
                }
            }
            """);
    }

    [Theory]
    [InlineData("App.Sample.CopyStarted", "App.Sample.CopyStopped", "App.Sample has a message already whose accessor CopyStopped would hide")]
    [InlineData("App.Sample.CopyStarted", "Terminal.Session.CopyStarted", "Terminal.Session.CopyStarted is no other ID of a message of App")]
    [InlineData("App.Sample.CopyStarted", "App.Sample.CopyStarted", "App.Sample.CopyStarted is no other ID of a message of App")]
    [InlineData("App.Sample.NoSuchMessage", "App.Sample.CopyBegan", "there is no message App.Sample.NoSuchMessage")]
    [InlineData("App.NoSuchArea", "App.Window", "there is no area App.NoSuchArea")]
    [InlineData("App.Sample", "App.lowerCase", "App.lowerCase is no other area of App")]
    [InlineData("Sample", "App.Window", "Sample is neither the ID of a message nor an area")]
    [InlineData("Core.Units.Byte", "Core.Units.Octet", "the formatting engine and this tool know the messages of the areas Units and Lists by their names; they are renamed by hand")]
    public void Names_that_cannot_be_given_are_refused(string from, string to, string reason)
    {
        var before = Directory.EnumerateFiles(_product.Files.Full("src"), "*.messages.json", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllText);
        var run = Rename(from, to);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains(reason, run.Error);
        Assert.All(before, f => Assert.Equal(f.Value, File.ReadAllText(f.Key)));
    }

    private ToolRun Rename(string from, string to) => _product.Run("rename", "--from", from, "--to", to);

    private string Text(string path) => File.ReadAllText(_product.Files.Full(path)).ReplaceLineEndings("\n");

    private static void AssertDone(ToolRun run) => Assert.True(run.ExitCode == 0 && run.Findings.Count == 0, string.Join('\n', run.Output) + run.Error);

    /// <summary>The accessors are those of the catalogs, and no name in the code is unknown: <c>check</c> stops at one.</summary>
    private void AssertCompiles()
    {
        AssertDone(_product.Run("generate", "--check"));
        _product.BuildAll();
        var run = _product.Run("check");
        Assert.True(run.ExitCode == 0, string.Join('\n', run.Output) + run.Error);
    }
}
