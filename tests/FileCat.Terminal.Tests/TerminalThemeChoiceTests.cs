using System.Text.Json;
using FileCat.Core.Localization;
using FileCat.Themes;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Theme choice and persistence (spec §3.7 and §3.10, M-39 acceptance items 6 to 9): precedence, names and aliases, unknown
/// names, followDesktop, the theme file and user themes under the same gates.
/// </summary>
[Collection(nameof(TerminalLookHostCollection))]
public sealed class TerminalThemeChoiceTests
{
    private static Func<string, string?> Env(params (string Key, string Value)[] pairs) =>
        name => pairs.FirstOrDefault(pair => pair.Key == name).Value;

    [Fact]
    public void An_unknown_themes_warning_shows_its_name_escaped_once_in_every_place()
    {
        // FILECAT_THEME=x\y: Key capture, the status and stderr show the warning as it is, with the name in it escaped once
        // (core review round 2, #6). It was escaped where it was made and again where it was shown, and read x\\\\y.
        var choice = TerminalThemes.Choose(null, Env(("FILECAT_THEME", @"x\y")), new TerminalThemeState(), () => "Classic");
        Assert.StartsWith(@"Theme “x\\y” (FILECAT_THEME)", choice.Warning!.ToString(), StringComparison.Ordinal);
        Assert.Equal(choice.Warning, TerminalText.Evidence(choice.Warning));
    }

    [Fact]
    public void The_option_wins_then_the_variable_then_the_file_then_ANSI()
    {
        var file = new TerminalThemeState { Theme = "Steampunk" };
        Assert.Equal("Cyberpunk", TerminalThemes.Choose("cyberpunk", Env(("FILECAT_THEME", "Terminal")), file, () => "Classic").Id);
        Assert.Equal("Terminal", TerminalThemes.Choose(null, Env(("FILECAT_THEME", "Terminal")), file, () => "Classic").Id);
        Assert.Equal("Steampunk", TerminalThemes.Choose(null, Env(), file, () => "Classic").Id);
        Assert.Equal(TerminalThemes.AnsiId, TerminalThemes.Choose(null, Env(), new TerminalThemeState(), () => "Classic").Id);
        // followDesktop wins over the file's own choice and reads the desktop's theme.
        var follow = new TerminalThemeState { Theme = "Steampunk", FollowDesktop = true };
        Assert.Equal("Classic", TerminalThemes.Choose(null, Env(), follow, () => "Classic").Id);
        Assert.Equal(TerminalThemes.SystemId, TerminalThemes.Choose(null, Env(), follow, () => "System").Id);
        Assert.Equal(TerminalThemes.AnsiId, TerminalThemes.Choose(null, Env(), follow, () => null).Id);
    }

    [Theory]
    [InlineData("ansi", "ANSI")]
    [InlineData("SYSTEM", "System")]
    [InlineData("classicdark", "ClassicDark")]
    [InlineData("Classic Dark", "ClassicDark")]
    [InlineData("DOS Commander", "DosCommander")]
    [InlineData("high contrast", "HighContrast")]
    [InlineData("HighContrast", "HighContrast")]
    public void IDs_and_display_names_match_without_case(string name, string id) =>
        Assert.Equal(id, TerminalThemes.Named(name, new TerminalThemeState(), TerminalText.Code("test")).Id);

    [Fact]
    public void An_unknown_name_falls_back_to_ANSI_with_a_warning()
    {
        var choice = TerminalThemes.Choose("Solarized", Env(), new TerminalThemeState(), () => null);
        Assert.Equal(TerminalThemes.AnsiId, choice.Id);
        Assert.Contains("Solarized", choice.Warning, StringComparison.Ordinal);
        Assert.Contains("ANSI is used", choice.Warning, StringComparison.Ordinal);
        Assert.Contains(choice.Warning!, TerminalLook.Build(new LookInputs { Theme = choice }).Notes);
    }

    [Fact]
    public void The_theme_file_round_trips_and_never_names_the_desktop_settings()
    {
        string folder = Path.Join(Path.GetTempPath(), "filecat-theme-" + Guid.NewGuid().ToString("N"));
        // The shared writer claim needs a private, owned settings folder, as the installed ones are.
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string path = Path.Join(folder, TerminalThemes.FileName);
            var state = new TerminalThemeState { Theme = "Terminal", FollowDesktop = false, LsColors = "off" };
            // An elevated or root session saves no settings: the theme is kept until FileCat exits.
            if (FileCat.Core.State.ProcessAuthority.IsElevatedOrRoot)
            {
                Assert.False(TerminalThemes.Save(path, state, out LocalizedText? refused));
                Assert.Contains("elevated or root session", refused, StringComparison.Ordinal);
                Assert.False(File.Exists(path));
                return;
            }
            Assert.True(TerminalThemes.Save(path, state, out LocalizedText? problem), problem);
            string json = File.ReadAllText(path);
            Assert.Contains("\"theme\": \"Terminal\"", json, StringComparison.Ordinal);
            Assert.Contains("\"followDesktop\": false", json, StringComparison.Ordinal);
            Assert.Contains("\"lsColors\": \"off\"", json, StringComparison.Ordinal);
            var loaded = TerminalThemes.Load(path, out problem);
            Assert.Null(problem);
            Assert.Equal("Terminal", loaded.Theme);
            Assert.Equal("off", loaded.LsColors);
            Assert.False(File.Exists(Path.Join(folder, "settings.json")));
            Assert.Equal(TerminalThemes.FileName, Path.GetFileName(TerminalThemes.PathBeside(Path.Join(folder, "terminal-keys.json"))));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void The_desktop_theme_is_read_from_its_settings_file()
    {
        string folder = Path.Join(Path.GetTempPath(), "filecat-desktop-theme-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Join(folder, "settings.json"), "{ \"SchemaVersion\": 1, \"Theme\": \"Cyberpunk\" }");
            Assert.Equal("Cyberpunk", TerminalThemes.DesktopTheme(folder));
            File.WriteAllText(Path.Join(folder, "settings.json"), "{ \"SchemaVersion\": 1 }");
            Assert.Equal("System", TerminalThemes.DesktopTheme(folder));
            Assert.Null(TerminalThemes.DesktopTheme(Path.Join(folder, "missing")));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static Dictionary<string, JsonElement> Theme(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    [Fact]
    public void A_user_theme_passes_the_same_gates_and_reports_what_it_cannot_use()
    {
        // Solarized Dark as a user theme: its body text reaches 4.75:1, so it is used as it is.
        var solarized = TerminalThemes.UserTheme("Solarized", Theme("""
            { "base": "ClassicDark", "Window": "#002B36", "Panel": "#002B36", "PanelInactive": "#002B36", "Text": "#839496",
              "TextMuted": "#93A1A1", "Warning": "#B58900", "Error": "#DC322F", "Nope": "#000000", "Success": "red" }
            """), TerminalText.Code("test"));
        Assert.Equal("Solarized", solarized.Id);
        Assert.NotNull(solarized.Tokens);
        Assert.Equal("#839496", solarized.Tokens!.Text);
        Assert.Contains("“Nope” is not a theme token", solarized.Warning, StringComparison.Ordinal);
        Assert.Contains("Success is not #RRGGBB", solarized.Warning, StringComparison.Ordinal);
        // Its roles resolve under the gates; a role that fails falls back to the theme's own Text, and Key capture lists it.
        var painted = new PaintedTheme(solarized.Tokens);
        Assert.Equal(TermColor.From(ThemeColor.ParseArgb("#839496").Color), painted.Style(TerminalRole.Body).Foreground);
        var look = TerminalLook.Build(new LookInputs { Theme = solarized, Depth = new ColorDepthDetection(TerminalColorDepth.TrueColor, 4, TerminalText.Code("COLORTERM")) });
        Assert.Contains(look.Notes, note => note.ToString().StartsWith("Fallbacks: ", StringComparison.Ordinal));
        Assert.Contains(solarized.Warning!, look.Notes);
        // The built-in themes' own fallbacks are the spec's design, not listed as problems.
        var builtIn = TerminalLook.Build(new LookInputs
        {
            Theme = new ThemeChoice("Classic", ThemeTokens.Classic.DisplayName, ThemeTokens.Classic, TerminalText.Code("test")),
            Depth = new ColorDepthDetection(TerminalColorDepth.TrueColor, 4, TerminalText.Code("COLORTERM")),
        });
        Assert.DoesNotContain(builtIn.Notes, note => note.ToString().StartsWith("Fallbacks: ", StringComparison.Ordinal));
    }

    [Fact]
    public void A_user_theme_below_three_to_one_is_refused_and_one_below_four_and_a_half_warns()
    {
        var refused = TerminalThemes.UserTheme("Murky", Theme("""{ "Panel": "#202020", "Window": "#202020", "Text": "#404040" }"""), TerminalText.Code("test"));
        Assert.Equal(TerminalThemes.AnsiId, refused.Id);
        Assert.Contains("refused", refused.Warning, StringComparison.Ordinal);
        // Solarized Light's #657B83 on #FDF6E3 is 4.13:1: used, with a warning (spec §3.10).
        var light = TerminalThemes.UserTheme("SolarizedLight", Theme("""
            { "base": "Classic", "isDark": false, "Window": "#FDF6E3", "Panel": "#FDF6E3", "PanelInactive": "#FDF6E3", "Text": "#657B83" }
            """), TerminalText.Code("test"));
        Assert.Equal("SolarizedLight", light.Id);
        Assert.False(light.Tokens!.IsDark);
        Assert.Contains("below 4.5:1", light.Warning, StringComparison.Ordinal);
        // User themes are chosen by name through the file.
        var file = new TerminalThemeState { Theme = "SolarizedLight" };
        file.Themes["solarizedlight"] = Theme("""{ "Window": "#FDF6E3", "Panel": "#FDF6E3", "Text": "#586E75" }""");
        Assert.Equal("SolarizedLight", TerminalThemes.Choose(null, Env(), file, () => null).Id);
    }

    [Fact]
    public void Picker_order_lists_ANSI_the_eight_themes_and_System()
    {
        Assert.Equal(["ANSI", "Classic", "ClassicDark", "HighContrast", "Cyberpunk", "Psychedelic", "Steampunk", "DosCommander", "Terminal", "System"],
            TerminalThemes.Ids);
        Assert.All(TerminalThemes.Ids, id => Assert.NotEmpty(TerminalThemes.Description(id).ToString()));
    }

    [Fact]
    public void Look_options_are_taken_from_the_arguments_in_either_form()
    {
        try
        {
            string[] rest = TerminalLookHost.TakeOptions(["--human-check", "--theme", "Terminal", "--left", "/a", "--colors=256"]);
            Assert.Equal(["--human-check", "--left", "/a"], rest);
            Assert.Equal("Terminal", TerminalLookHost.ThemeOption);
            Assert.Equal("256", TerminalLookHost.ColorsOption);
            // An option without its value stays for the entry's parser to refuse.
            Assert.Equal(["--theme"], TerminalLookHost.TakeOptions(["--theme"]));
            Assert.Equal(["--left", "/b"], TerminalLookHost.TakeOptions(["--theme=Classic", "--left", "/b"]));
            Assert.Equal("Classic", TerminalLookHost.ThemeOption);
        }
        finally { TerminalLookHost.ResetForTests(); }
    }
}
