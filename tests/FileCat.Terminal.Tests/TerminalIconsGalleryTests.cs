using System.Text.Json;

namespace FileCat.Terminal.Tests;

/// <summary>
/// I-15: Nerd Font icons before the panels' names, only with FILECAT_ICONS=nerd; and the theme picker lists the theme
/// file's user themes (a gallery of what the person defined) before System, previewed and checked as user themes.
/// </summary>
[Collection(nameof(TerminalLookHostCollection))]
public sealed class TerminalIconsGalleryTests
{
    private static string[] Rows(string frame) => frame.Split('\n');

    [Fact]
    public void Only_FILECAT_ICONS_nerd_turns_the_icons_on()
    {
        Assert.True(TerminalIcons.Wanted(name => name == "FILECAT_ICONS" ? "nerd" : null));
        Assert.True(TerminalIcons.Wanted(name => name == "FILECAT_ICONS" ? " NERD " : null));
        Assert.False(TerminalIcons.Wanted(name => name == "FILECAT_ICONS" ? "1" : null));
        Assert.False(TerminalIcons.Wanted(_ => null));
    }

    [Fact]
    public void With_icons_each_name_gets_its_kinds_icon_and_a_space_and_without_them_rows_stay_as_they_were()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        bool before = TerminalIcons.Enabled;
        try
        {
            using var fixture = new TerminalSessionFixture("icons");
            Directory.CreateDirectory(Path.Join(fixture.Source, "docs"));
            File.WriteAllText(Path.Join(fixture.Source, "photo.png"), "p");
            File.WriteAllText(Path.Join(fixture.Source, "main.rs"), "fn main() {}");
            File.WriteAllText(Path.Join(fixture.Source, "plain"), "x");
            File.CreateSymbolicLink(Path.Join(fixture.Source, "link"), "plain");
            var session = fixture.Start();
            Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("photo.png", StringComparison.Ordinal)),
                fixture.Frame());
            TerminalIcons.Enabled = false;
            string plain = fixture.Frame();
            Assert.Contains(Rows(plain), row => row.StartsWith("   docs/", StringComparison.Ordinal));
            TerminalIcons.Enabled = true;
            string[] rows = Rows(fixture.Frame());
            string Icon(char icon, string name) => "   " + icon + " " + name;
            Assert.Contains(rows, row => row.StartsWith(Icon(TerminalIcons.Parent, "../"), StringComparison.Ordinal) ||
                row.StartsWith(">  " + TerminalIcons.Parent + " ../", StringComparison.Ordinal));
            Assert.Contains(rows, row => row.StartsWith(Icon(TerminalIcons.Folder, "docs/"), StringComparison.Ordinal));
            Assert.Contains(rows, row => row.StartsWith(Icon(TerminalIcons.Image, "photo.png"), StringComparison.Ordinal));
            Assert.Contains(rows, row => row.StartsWith(Icon(TerminalIcons.Code, "main.rs"), StringComparison.Ordinal));
            Assert.Contains(rows, row => row.StartsWith(Icon(TerminalIcons.File, "plain"), StringComparison.Ordinal));
            Assert.True(fixture.WaitFor(frame => Rows(frame).Any(row => row.StartsWith(Icon(TerminalIcons.Link, "link"), StringComparison.Ordinal))),
                fixture.Frame());
            // The size and time columns keep their place: the icon takes room from the name, not from the columns.
            string Columns(string frame) => Rows(frame).First(row => row.Contains("photo.png", StringComparison.Ordinal))[..39][^12..];
            string withIcons = Columns(fixture.Frame());
            TerminalIcons.Enabled = false;
            Assert.Equal(Columns(fixture.Frame()), withIcons);
        }
        finally { TerminalIcons.Enabled = before; }
    }

    [Fact]
    public void The_picker_lists_the_theme_files_user_themes_before_System_and_previews_them()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var file = new TerminalThemeState();
        file.Themes["Nord"] = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            """{ "base": "ClassicDark", "Window": "#2E3440", "Panel": "#2E3440", "PanelInactive": "#3B4252", "Text": "#ECEFF4" }""")!;
        file.Themes["Murky"] = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            """{ "base": "Classic", "Window": "#FFFFFF", "Panel": "#FFFFFF", "Text": "#F4F4F4" }""")!;
        file.Themes["classic"] = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{ "Text": "#000000" }""")!;
        Assert.Equal(["ANSI", "Classic", "ClassicDark", "HighContrast", "Cyberpunk", "Psychedelic", "Steampunk", "DosCommander",
            "Terminal", "Murky", "Nord", "System"], TerminalThemes.PickerIds(file));
        TerminalLookHost.ResetForTests(themeFile: file);
        try
        {
            using var fixture = new TerminalSessionFixture("theme-gallery");
            File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
            fixture.Start();
            Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
            fixture.Key("F1");
            fixture.Key("T");
            string picker = fixture.Frame(80, 30);
            Assert.Contains("  Nord  (user theme)", picker, StringComparison.Ordinal);
            // A user theme its check refuses says so in the list.
            Assert.Contains("  Murky  (user theme, refused)", picker, StringComparison.Ordinal);
            fixture.Key("End");
            fixture.Key("Up");
            Assert.Equal("Nord", TerminalLookHost.Inputs.Theme.Id);
            Assert.Contains("A user theme from terminal-theme.json.", fixture.Frame(80, 30), StringComparison.Ordinal);
            fixture.Key("Enter");
            Assert.Equal("Nord", TerminalLookHost.ThemeFile.Theme);
            Assert.Contains("Theme Nord applies until FileCat exits", fixture.Session!.StatusForTests, StringComparison.Ordinal);
        }
        finally { TerminalLookHost.ResetForTests(); }
    }
}
