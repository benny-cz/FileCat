using FileCat.Core.State;
using FileCat.Core.Tools;
using FileCat.Core.Selection;

namespace FileCat.Core.Tests;

public sealed class ToolAssociationTests
{
    [Fact]
    public void Association_preview_uses_the_supplied_draft_filter_for_parse_and_first_match()
    {
        string? Resolve(string name) => name == "draft" ? "secret*.txt" : null;
        Assert.True(Mask.TryParse("@draft", Resolve, out var mask, out var error), error);
        Assert.True(mask.IsMatch("secret-file.txt"));
        var definitions = Associations.Parse("@draft | view | specific.exe | {file}\n*.txt | view | broad.exe | {file}", Resolve, out var problem);
        Assert.Null(problem);
        Assert.Equal("specific.exe", Associations.Find(definitions, Associations.View, "secret-file.txt", Resolve)?.Executable);
        Assert.Equal("broad.exe", Associations.Find(definitions, Associations.View, "other.txt", Resolve)?.Executable);
    }

    [Fact]
    public void User_commands_text_round_trips_submenus_options_and_quoted_arguments()
    {
        List<ToolDefinition> tools =
        [
            new() { Name = "Notepad", Executable = @"C:\Windows\notepad.exe", Arguments = ["{file}"] },
            new()
            {
                Name = "Git",
                Children =
                [
                    new() { Name = "Status", Executable = @"C:\Program Files\Git\cmd\git.exe", Arguments = ["status", "--short"], Hotkey = "S", WorkingDirectory = "{target}" },
                    new() { Name = "Log | graph", Executable = "git.exe", Arguments = ["log", "--format=%h %s", "a|b", ""], ShellMode = true },
                ],
            },
        ];
        var text = UserCommandsText.Format(tools);
        Assert.Contains(@"Git > Status | ""C:\Program Files\Git\cmd\git.exe"" | status --short | key=S dir={target}", text);
        var parsed = UserCommandsText.Parse(text, out var error);
        Assert.Null(error);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(tools), System.Text.Json.JsonSerializer.Serialize(parsed));

        // Lines in the old three-column form still parse; mistakes are named.
        var legacy = UserCommandsText.Parse("Edit | C:\\e.exe | --wait {file}\n# note\nView | C:\\v.exe", out error);
        Assert.Null(error);
        Assert.Equal(["--wait", "{file}"], legacy[0].Arguments);
        Assert.Equal(["{file}"], legacy[1].Arguments);
        UserCommandsText.Parse("Broken line", out error);
        Assert.Contains("expected Name | program | arguments", error);
        UserCommandsText.Parse("A | b.exe | x | turbo", out error);
        Assert.Contains("unknown option", error);
    }


    [Fact]
    public void Associations_parse_validate_and_pick_the_first_match_per_intent()
    {
        var list = Associations.Parse("""
            # comment
            *.pdf | view | C:\Tools\SumatraPDF.exe | {file}
            *.log;*.txt | edit | C:\Tools\notepad++.exe
            *.* | open | C:\Tools\opener.exe | --open {file}
            """, out var error);
        Assert.Null(error);
        Assert.Equal(3, list.Count);
        Assert.Equal("SumatraPDF", Associations.Find(list, Associations.View, "Manual.PDF")!.Name);
        Assert.Null(Associations.Find(list, Associations.Edit, "Manual.pdf"));
        Assert.Equal(["{file}"], Associations.Find(list, Associations.Edit, "app.log")!.Arguments);
        Assert.Equal(["--open", "{file}"], Associations.Find(list, Associations.Open, "x.bin")!.Arguments);
        Assert.Equal(list.Count, Associations.Parse(Associations.Format(list), out _).Count);

        Associations.Parse("*.pdf | print | a.exe", out error);
        Assert.Contains("view (F3), edit (F4), or open", error);
        Associations.Parse("*.pdf | view", out error);
        Assert.NotNull(error);
        Associations.Parse("\"unclosed | view | a.exe", out error);
        Assert.Contains("unmatched double quote", error);
    }

    [Theory]
    [InlineData("0.1.0-preview", "v0.1.0", true)]
    [InlineData("0.1.0-preview", "0.1.0-preview", false)]
    [InlineData("0.1.0", "v0.2.0-beta", true)]
    [InlineData("0.2.0", "v0.1.9", false)]
    [InlineData("1.0.0+abc", "1.0.0", false)]
    [InlineData("1.0.0-alpha", "1.0.0-beta", true)]
    [InlineData("1.0.0-preview.9", "v1.0.0-preview.10", true)]
    [InlineData("1.0.0-preview.10", "v1.0.0-preview.9", false)]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta", true)]
    [InlineData("1.0.0-rc.1", "1.0.0-rc.1.1", true)]
    [InlineData("1.0.0", "garbage", false)]
    [InlineData("1.2", "1.2.1", true)]
    public void Release_versions_compare_like_semver(string current, string candidate, bool newer) =>
        Assert.Equal(newer, ReleaseVersion.IsNewer(current, candidate));

    [Theory]
    [InlineData("v1.0.0", true)]
    [InlineData("1.0", true)]
    [InlineData("1.0.0-rc.1", true)]
    [InlineData("1.2.3.4", true)]
    [InlineData("1.0.0-", false)]
    [InlineData("1.0.0-rc 1", false)]
    [InlineData("1.0.0+build", false)]
    [InlineData("v1", false)]
    [InlineData("1.0.0\n", false)]
    [InlineData("1.0.0-ñ", false)]
    public void A_release_tag_reads_as_a_version_or_not_at_all(string tag, bool release) =>
        Assert.Equal(release, ReleaseVersion.IsReleaseTag(tag));
}
