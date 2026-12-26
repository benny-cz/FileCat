using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Which languages a terminal can show, and what a start says where it cannot show the chosen one
/// (<c>docs/design/localization/UI_AND_PLATFORMS.md</c> §5.5 and §5.9).
/// </summary>
[Collection(TerminalTextPolicy.Collection)]
public sealed class TerminalLanguageTests : IDisposable
{
    private const RightToLeftTerminals Both = RightToLeftTerminals.WindowsTerminal | RightToLeftTerminals.Vte;

    private static readonly UiLanguage Czech = LanguageSession.Make("cs", "Czech", "Čeština", LanguageState.Reviewed);
    private static readonly UiLanguage Russian = LanguageSession.Make("ru", "Russian", "Русский", LanguageState.Reviewed, script: "Cyrl");
    private static readonly UiLanguage French = LanguageSession.Make("fr", "French", "Français", LanguageState.Reviewed, isEnabled: false);
    private static readonly IReadOnlyList<UiLanguage> Languages = [LanguageRegistry.English, Czech, Russian, French, HebrewLanguage.Language];

    public TerminalLanguageTests() => Reset();

    public void Dispose() => Reset();

    private static void Reset()
    {
        TerminalText.AsciiOnly = false;
        TerminalTextPolicy.Reset();
    }

    /// <summary>Why a terminal with these variables cannot show Hebrew.</summary>
    private static CannotShowReason? Hebrew(RightToLeftTerminals checkedTerminals, bool elevated, params (string Name, string Value)[] variables)
    {
        string? Env(string name) => variables.Where(variable => variable.Name == name).Select(variable => variable.Value).LastOrDefault();
        return TerminalLanguage.Reason(HebrewLanguage.Language, asciiOnly: false, TerminalModes.DetectRightToLeft(Env, elevated).Names, Env, elevated, checkedTerminals);
    }

    [Fact]
    public void Non_UTF8_terminal_shows_English_with_the_notice()
    {
        foreach (var language in Languages)
            Assert.Equal(language == LanguageRegistry.English ? null : CannotShowReason.NotUtf8,
                TerminalLanguage.Reason(language, asciiOnly: true, RightToLeftNames.Reorder, _ => null, elevatedOrRoot: false, Both));
        TerminalText.AsciiOnly = true;
        using var session = new LanguageSession(stored: "cs", languages: Languages, cannotShow: TerminalLanguage.Reason);
        Assert.Equal("FileCat uses English here: Czech needs a UTF-8 terminal.", session.Rows()[^2]);
        Assert.Equal("FileCat uses English here because this terminal does not draw text in UTF-8, which Czech needs.", session.Rows(width: 120)[^2]);
        Assert.Equal("cs", session.Stored.Language); // Only this terminal is meant. The choice stays.
    }

    /// <summary>The tier is found by the start of the look, which happens before the language is chosen.</summary>
    [Fact]
    public void Ascii_glyph_tier_shows_English_with_the_notice()
    {
        const string Tier = "FILECAT_GLYPHS";
        string? before = Environment.GetEnvironmentVariable(Tier);
        using var panels = new TerminalPanelHarness();
        panels.Start();
        Assert.Null(TerminalLanguage.Reason(Czech));
        try
        {
            Environment.SetEnvironmentVariable(Tier, "ascii");
            TerminalLookHost.Start(panels.Paths);
        }
        finally { Environment.SetEnvironmentVariable(Tier, before); }
        Assert.Equal(CannotShowReason.NotUtf8, TerminalLanguage.Reason(Czech));
        Assert.False(TerminalLanguage.CanShow(Czech));
        Assert.True(TerminalLanguage.CanShow(LanguageRegistry.English));
        using var session = new LanguageSession(argument: "cs", languages: Languages, cannotShow: TerminalLanguage.Reason);
        Assert.Equal("FileCat uses English here: Czech needs a UTF-8 terminal.", session.Rows()[^2]);
    }

    [Theory]
    [InlineData("WT_SESSION", "0b1a5e5c", "WindowsTerminal", true)]
    [InlineData("WT_SESSION", "0b1a5e5c", "Vte", false)]
    [InlineData("WT_SESSION", "0b1a5e5c", "None", false)]
    [InlineData("VTE_VERSION", "5800", "Vte", true)]
    [InlineData("VTE_VERSION", "7603", "Vte", true)]
    [InlineData("VTE_VERSION", "7603", "WindowsTerminal", false)]
    [InlineData("VTE_VERSION", "7603", "None", false)]
    [InlineData("VTE_VERSION", "5799", "Vte", false)]
    [InlineData("VTE_VERSION", "-7603", "Vte", false)]
    [InlineData("VTE_VERSION", "new", "Vte", false)]
    [InlineData("TERM", "xterm-256color", "WindowsTerminal, Vte", false)]
    public void Right_to_left_needs_an_enabled_entry_that_is_recognized(string name, string value, string checkedTerminals, bool isShown)
    {
        var entries = Enum.Parse<RightToLeftTerminals>(checkedTerminals);
        Assert.Equal(isShown ? null : CannotShowReason.RightToLeftNotChecked, Hebrew(entries, elevated: false, (name, value)));
        Assert.Equal(isShown ? null : CannotShowReason.RightToLeftNotChecked, Hebrew(entries, elevated: true, (name, value)));
        // A language that is written from the left needs none of that.
        Assert.Null(TerminalLanguage.Reason(Czech, asciiOnly: false, RightToLeftNames.Escape, _ => null, elevatedOrRoot: false, RightToLeftTerminals.None));
    }

    [Theory]
    [InlineData("SSH_CONNECTION", "10.0.0.2 50022 10.0.0.1 22")]
    [InlineData("SSH_CLIENT", "10.0.0.2 50022 22")]
    [InlineData("SSH_TTY", "/dev/pts/1")]
    [InlineData("TMUX", "/tmp/tmux-1000/default,1,0")]
    [InlineData("STY", "1.pts-0.host")]
    [InlineData("TERM", "screen-256color")]
    [InlineData("TERM", "tmux-256color")]
    [InlineData("ZELLIJ", "0")]
    [InlineData("TERM_PROGRAM", "vscode")]
    [InlineData("KONSOLE_VERSION", "230800")]
    [InlineData("KITTY_WINDOW_ID", "1")]
    [InlineData("ALACRITTY_WINDOW_ID", "94000")]
    [InlineData("WEZTERM_EXECUTABLE", "/usr/bin/wezterm-gui")]
    [InlineData("XTERM_VERSION", "XTerm(390)")]
    public void Right_to_left_is_English_through_SSH_in_a_multiplexer_and_beside_another_terminals_variable(string name, string value)
    {
        foreach (var terminal in new[] { ("WT_SESSION", "0b1a5e5c"), ("VTE_VERSION", "7603") })
        {
            Assert.Null(Hebrew(Both, elevated: false, terminal));
            Assert.Null(Hebrew(Both, elevated: false, terminal, (name, "")));
            Assert.Equal(CannotShowReason.RightToLeftNotChecked, Hebrew(Both, elevated: false, terminal, (name, value)));
        }
    }

    [Fact]
    public void FILECAT_RTL_reorder_shows_and_escape_refuses_and_another_value_is_ignored()
    {
        const string Variable = TerminalModes.RightToLeftVariable;
        // The person's word counts through SSH and in a multiplexer too, for names and for the interface.
        Assert.Null(Hebrew(RightToLeftTerminals.None, elevated: false, (Variable, "reorder"), ("SSH_TTY", "/dev/pts/1"), ("TMUX", "x")));
        Assert.Equal(CannotShowReason.RightToLeftNotChecked, Hebrew(Both, elevated: false, (Variable, "escape"), ("WT_SESSION", "0b1a5e5c")));
        foreach (string value in new[] { "", "1", "Reorder", " reorder", "escaped" })
        {
            Assert.Null(Hebrew(Both, elevated: false, (Variable, value), ("WT_SESSION", "0b1a5e5c")));
            Assert.Equal(CannotShowReason.RightToLeftNotChecked, Hebrew(RightToLeftTerminals.None, elevated: false, (Variable, value), ("WT_SESSION", "0b1a5e5c")));
            Assert.Equal(Names(("TMUX", "x")), Names((Variable, value), ("TMUX", "x")));
        }
        Assert.Equal((RightToLeftNames.Reorder, "FILECAT_RTL=reorder"), Names((Variable, "reorder"), ("TMUX", "x")));
        Assert.Equal((RightToLeftNames.Escape, "FILECAT_RTL=escape"), Names((Variable, "escape")));

        static (RightToLeftNames, string) Names(params (string Name, string Value)[] variables)
        {
            var (names, reason) = TerminalModes.DetectRightToLeft(name => variables.Where(variable => variable.Name == name).Select(variable => variable.Value).LastOrDefault(), elevatedOrRoot: false);
            return (names, reason.ToString());
        }
    }

    [Fact]
    public void Elevated_session_does_not_read_FILECAT_RTL()
    {
        const string Variable = TerminalModes.RightToLeftVariable;
        Assert.Equal(CannotShowReason.RightToLeftNotChecked, Hebrew(RightToLeftTerminals.None, elevated: true, (Variable, "reorder")));
        Assert.Null(Hebrew(Both, elevated: true, (Variable, "escape"), ("WT_SESSION", "0b1a5e5c"))); // The list of checked terminals decides alone.
        Assert.Equal(RightToLeftNames.Escape, TerminalModes.DetectRightToLeft(name => name == Variable ? "reorder" : name == "TMUX" ? "x" : null, elevatedOrRoot: true).Names);
        // Its notice does not name a variable that would change nothing.
        using var session = new LanguageSession(argument: "he", isElevated: true, languages: Languages, cannotShow: _ => CannotShowReason.RightToLeftNotChecked);
        string notice = session.Rows(width: 200)[^2];
        Assert.Equal("FileCat uses English here because it has not been checked in this terminal for text written from right to left, which Hebrew needs.", notice);
        Assert.DoesNotContain(Variable, string.Join('\n', session.Rows()), StringComparison.Ordinal);
    }

    [Fact]
    public void Cyrillic_language_in_an_ambiguous_wide_terminal_keeps_its_language_and_shows_the_notice_once()
    {
        const string Notice = "This terminal draws Cyrillic letters at double width, so less text fits.";
        using var session = new LanguageSession(stored: "ru", languages: Languages);
        using var language = Loc.UseForTest(Russian, keyNames: KeyNameUse.Terminal);
        Assert.Equal(20, TerminalText.Width("Копировать") * 2);
        Assert.DoesNotContain(Notice, session.Harness.Frame(120), StringComparison.Ordinal);
        TerminalText.AmbiguousWide = true; // The answer arrives during the first screen.
        Assert.Equal(20, TerminalText.Width("Копировать"));
        Assert.Null(TerminalLanguage.Reason(Russian));
        Assert.Contains(Notice, session.Harness.Frame(120), StringComparison.Ordinal);
        Assert.Contains(Notice, session.Harness.Frame(120), StringComparison.Ordinal);
        session.Harness.Key("Down");
        for (int i = 0; i < 3; i++)
        {
            Assert.DoesNotContain(Notice, session.Harness.Frame(120), StringComparison.Ordinal);
            session.Harness.Key("Up");
        }
        Assert.Equal("ru", session.Stored.Language);
    }

    /// <summary>The language is fixed before the first frame, so nothing that the terminal answers after it may change the decision.</summary>
    [Fact]
    public void Decision_reads_nothing_the_terminal_answers_later()
    {
        using var languages = LanguageRegistry.UseForTest(Languages);
        var before = Languages.Select(TerminalLanguage.Reason).ToList();
        TerminalText.AmbiguousWide = TerminalText.GraphemeClusters = true;
        TerminalLookHost.BackgroundAnswered(light: true);
        TerminalLookHost.AmbiguousWideAnswered();
        Assert.Equal(before, Languages.Select(TerminalLanguage.Reason));
    }

    [Fact]
    public void OpenProfile_is_called_after_the_look_is_started()
    {
        if (TerminalNumberFormatTests.TerminalSource() is not { } source)
        {
            Assert.Skip("The FileCat sources are not beside this test build.");
            return;
        }
        string program = File.ReadAllText(Path.Join(source, "Program.cs"));
        int[] order = [.. new[] { "TerminalText.AsciiOnly = !TerminalText.LocaleIsUtf8();", "TerminalLookHost.Start(paths);",
            "Loc.OpenProfile(paths.SettingsDirectory, TerminalLanguage.CanShow);", "session = new LocalTerminalSession(" }.Select(call => program.IndexOf(call, StringComparison.Ordinal))];
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);
    }

    [Fact]
    public void Start_notice_appears_once_stays_until_a_key_and_is_English()
    {
        const string Notice = "FileCat uses English: Hebrew is unchecked here; FILECAT_RTL=reorder overrides.";
        var accented = LanguageRegistry.All.First(language => language.Id == "qps-ploc");
        using var session = new LanguageSession(stored: "he", languages: Languages, cannotShow: _ => CannotShowReason.RightToLeftNotChecked);
        Assert.Equal(Notice, session.Rows()[^2]);
        Assert.True(session.Harness.Wait(frame => frame.Contains("one.txt", StringComparison.Ordinal) && frame.Contains(Notice, StringComparison.Ordinal)));
        session.Harness.Key("Down");
        Assert.DoesNotContain("uses English", session.Harness.Frame(), StringComparison.Ordinal);
        // The next start is as unable to show it, and nothing was written that would keep the notice away.
        session.Restart();
        Assert.Equal(Notice, session.Rows()[^2]);
        Assert.Equal(("he", 0, 0), (session.Stored.Language, session.Stored.DisabledNoticeShown.Count, session.Stored.OfferedTerminal.Count));
        // The sentence says why FileCat is in English, so it is in English in every language.
        foreach (var language in new[] { HebrewLanguage.Language, accented })
            using (Loc.UseForTest(language, keyNames: KeyNameUse.Terminal))
                foreach (var reason in Enum.GetValues<CannotShowReason>())
                    Assert.All(LanguageMsg.UsesEnglishHere(reason, "Hebrew"), step => Assert.StartsWith("FileCat uses English", step.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public void At_most_one_start_notice_applies()
    {
        var preview = LanguageSession.Make("de", "German", "Deutsch", LanguageState.Preview);
        IReadOnlyList<UiLanguage> languages = [.. Languages, preview];
        string[] choices = ["System", .. languages.Select(language => language.Id), "xx"];
        int noticed = 0;
        foreach (string stored in choices)
            foreach (string? argument in (string?[])[null, .. languages.Select(language => language.Id)])
                foreach (string[] tags in new string[][] { [], ["de-DE"], ["he-IL", "de-DE"], ["fr-FR", "de-DE"], ["cs-CZ"] })
                    foreach (bool isElevated in new[] { false, true })
                    {
                        var decision = LanguageSelection.Decide(new LanguageInputs(argument, null, isElevated ? null : LanguageChoice.Default with { Language = stored }, tags, isElevated,
                            StartKind.Terminal, languages, FrontEnd.Terminal, CanShow: language => !language.IsRightToLeft));
                        int notices = new[] { decision.Suppressed, decision.DisabledChoice, decision.PreviewOffer }.Count(language => language is not null);
                        Assert.InRange(notices, 0, 1);
                        noticed += notices;
                        if (isElevated) Assert.Null(decision.DisabledChoice ?? decision.PreviewOffer);
                    }
        Assert.NotEqual(0, noticed);
    }
}
