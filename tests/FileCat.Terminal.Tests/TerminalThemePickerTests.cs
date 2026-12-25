namespace FileCat.Terminal.Tests;

/// <summary>
/// The theme picker and Key capture's color report (M-39 acceptance item 6, M-40's report): reached from Help (T) and the
/// Actions menu, it previews the highlighted theme on the whole screen, Enter applies it and saves it (here, without a
/// settings folder, it says it applies until FileCat exits), Esc restores the look it opened on, and it says when --theme
/// decides the theme.
/// </summary>
[Collection(nameof(TerminalLookHostCollection))]
public sealed class TerminalThemePickerTests
{
    [Fact]
    public void Help_T_opens_the_picker_which_previews_applies_and_restores()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        TerminalLookHost.ResetForTests();
        try
        {
            using var fixture = new TerminalSessionFixture("theme-picker");
            File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
            fixture.Start();
            Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
            fixture.Key("F1");
            fixture.Key("T");
            string picker = fixture.Frame();
            Assert.Contains("=^.^=  THEME", picker, StringComparison.Ordinal);
            Assert.Contains("> ANSI (the terminal's own colors)  (current)", picker, StringComparison.Ordinal);
            Assert.Contains("Classic Dark", picker, StringComparison.Ordinal);
            Assert.Contains("System (light or dark)", picker, StringComparison.Ordinal);
            // At 16 colors (the fixture's default look) every theme uses the ANSI table, and the picker says so.
            Assert.Contains("every theme uses the ANSI table", picker, StringComparison.Ordinal);
            // Down previews Classic on the whole screen; Esc goes back to the look the picker opened on.
            fixture.Key("Down");
            Assert.Equal("Classic", TerminalLookHost.Inputs.Theme.Id);
            Assert.Contains("> Classic", fixture.Frame(), StringComparison.Ordinal);
            fixture.Key("Escape");
            Assert.Equal(TerminalThemes.AnsiId, TerminalLookHost.Inputs.Theme.Id);
            Assert.Contains("KEY ATLAS", fixture.Frame(), StringComparison.Ordinal);
            // Enter keeps a theme; without a settings folder it says the choice lasts until FileCat exits.
            fixture.Key("T");
            fixture.Key("Down");
            fixture.Key("Down");
            fixture.Key("Enter");
            Assert.Equal("ClassicDark", TerminalLookHost.Inputs.Theme.Id);
            Assert.False(TerminalLookHost.ThemeFile.FollowDesktop);
            Assert.Equal("ClassicDark", TerminalLookHost.ThemeFile.Theme);
            Assert.Contains("Theme Classic Dark applies until FileCat exits", fixture.Session!.StatusForTests, StringComparison.Ordinal);
        }
        finally { TerminalLookHost.ResetForTests(); }
    }

    [Fact]
    public void Behind_the_resize_notice_the_picker_and_key_capture_take_only_esc()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        TerminalLookHost.ResetForTests();
        try
        {
            using var fixture = new TerminalSessionFixture("theme-picker-small");
            File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
            fixture.Start();
            Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
            fixture.Key("F1");
            fixture.Key("T");
            Assert.Contains("=^.^=  THEME", fixture.Frame(), StringComparison.Ordinal);
            // Too small: the picker waits behind the resize notice, and Down and Enter neither preview nor save a theme.
            Assert.Contains("Resize to at least", fixture.Frame(50, 15), StringComparison.Ordinal);
            fixture.Key("Down");
            fixture.Key("Enter");
            Assert.Equal(TerminalThemes.AnsiId, TerminalLookHost.Inputs.Theme.Id);
            Assert.Equal("Panels > Help > ThemePicker", fixture.Stack);
            Assert.DoesNotContain("Theme ", fixture.Session!.StatusForTests, StringComparison.Ordinal);
            // Esc still leaves it.
            fixture.Key("Escape");
            Assert.Equal("Panels > Help", fixture.Stack);
            // Key capture records nothing it cannot show.
            fixture.Frame(80, 24);
            fixture.Key("K");
            Assert.Contains("KEY CAPTURE", fixture.Frame(), StringComparison.Ordinal);
            fixture.Frame(50, 15);
            fixture.Key("X");
            Assert.DoesNotContain("panel: ", fixture.Frame(80, 24), StringComparison.Ordinal);
        }
        finally { TerminalLookHost.ResetForTests(); }
    }

    [Fact]
    public void The_picker_says_when_the_theme_option_decides()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        TerminalLookHost.ResetForTests();
        try
        {
            TerminalLookHost.ThemeOption = "Terminal";
            using var fixture = new TerminalSessionFixture("theme-option");
            fixture.Start();
            fixture.Frame();
            fixture.Key("C");
            int theme = fixture.Session!.ActionsForTests.ToList().FindIndex(action => action.Title == "Theme…");
            fixture.Key("Home");
            for (int i = 0; i < theme; i++) fixture.Key("Down");
            fixture.Key("Enter");
            string picker = fixture.Frame();
            Assert.Contains("=^.^=  THEME", picker, StringComparison.Ordinal);
            Assert.Contains("--theme decides the theme now", picker, StringComparison.Ordinal);
        }
        finally { TerminalLookHost.ResetForTests(); }
    }

    [Fact]
    public void Key_capture_reports_the_color_depth_the_step_that_decided_it_and_the_theme()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("key-capture-colors");
        fixture.Start();
        fixture.Frame();
        fixture.Key("F1");
        fixture.Key("K");
        string capture = fixture.Frame(100, 30);
        Assert.Contains("Colors: 16 (step 11: no signal)", capture, StringComparison.Ordinal);
        Assert.Contains("Theme: ANSI (the default), ANSI dark table.", capture, StringComparison.Ordinal);
        Assert.Contains("Background: dark", capture, StringComparison.Ordinal);
    }
}

/// <summary>Tests that change the process's look host run one at a time.</summary>
[CollectionDefinition(nameof(TerminalLookHostCollection), DisableParallelization = true)]
public sealed class TerminalLookHostCollection;
