using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal.Tests;

/// <summary>The page of filecat-tui that chooses the language of FileCat, and what a start says about it.</summary>
public sealed class LanguagePageTests
{
    private static readonly UiLanguage Czech = LanguageSession.Make("cs", "Czech", "Čeština", LanguageState.Preview);
    private static readonly UiLanguage German = LanguageSession.Make("de", "German", "Deutsch", LanguageState.Reviewed);
    private static readonly UiLanguage French = LanguageSession.Make("fr", "French", "Français", LanguageState.Reviewed, isEnabled: false);

    private static readonly IReadOnlyList<UiLanguage> Languages =
        [LanguageRegistry.English, Czech, German, French, .. LanguageRegistry.All.Where(language => language.State == LanguageState.Test)];

    [Fact]
    public void Page_lists_System_default_English_and_the_enabled_languages()
    {
        using var session = new LanguageSession(languages: [LanguageRegistry.English, Czech, German, French]);
        session.OpenPage();
        Assert.Equal(["> System default (English)  (chosen)", "  English", "  Čeština (Preview)", "  Deutsch"], session.Items());
        string[] rows = session.Rows();
        Assert.Equal(("Now: English", ""), (rows[1], rows[2]));
        Assert.Equal("Up/Down Choose   Enter Use   Esc Back", rows[23]);
        // In a terminal that is too small the page waits, and a key that would change the choice does nothing.
        string small = string.Join('\n', session.Rows(50, 15));
        Assert.Contains("Resize", small, StringComparison.Ordinal);
        Assert.Contains("Esc Back", small, StringComparison.Ordinal);
        session.Harness.Key("End");
        session.Harness.Key("Enter");
        Assert.False(File.Exists(session.ChoiceFile));
    }

    [Fact]
    public void A_stored_language_without_an_item_gets_one()
    {
        using var session = new LanguageSession(stored: "fr", languages: [LanguageRegistry.English, French, German]);
        session.OpenPage();
        Assert.Equal(["  System default (English)", "  English", "  Deutsch", "> French (not included in this version)  (chosen)"], session.Items());
        using var unknown = new LanguageSession(stored: "xx", languages: [LanguageRegistry.English, German]);
        unknown.OpenPage();
        Assert.Equal("> xx (not included in this version)  (chosen)", unknown.Items()[^1]);
    }

    [Fact]
    public void Test_languages_are_listed_by_their_IDs()
    {
        using var session = new LanguageSession(languages: Languages);
        session.OpenPage();
        Assert.Equal(LanguageRegistry.All.Where(language => language.State == LanguageState.Test).Select(language => "  " + language.Id), session.Items().Skip(4));
    }

    [Fact]
    public void Action_is_absent_without_a_second_language()
    {
        foreach (var (languages, isThere) in new[] { (new[] { LanguageRegistry.English, French }, false), ([LanguageRegistry.English, German], true) })
        {
            using var session = new LanguageSession(languages: languages);
            Assert.True(session.Harness.Wait(frame => frame.Contains("one.txt", StringComparison.Ordinal)));
            session.Harness.Key("G", KeyMods.Ctrl);
            var titles = session.Harness.Session.ActionsForTests.Select(action => action.Title).ToList();
            Assert.Equal(isThere, titles.Contains("Language…"));
            if (isThere) Assert.Equal(titles.IndexOf("Theme…") + 1, titles.IndexOf("Language…"));
        }
    }

    [Fact]
    public void Enter_stores_the_focused_item_and_Escape_changes_nothing()
    {
        using var session = new LanguageSession(languages: Languages);
        session.OpenPage();
        session.Harness.Key("Down");
        session.Harness.Key("End");
        session.Harness.Key("Home");
        session.Harness.Key("Up");
        Assert.StartsWith("> System default", session.Items()[0], StringComparison.Ordinal);
        session.Harness.Key("Down");
        session.Harness.Key("Escape");
        Assert.Equal("Panels", session.Harness.Stack);
        Assert.False(File.Exists(session.ChoiceFile));

        session.OpenPage();
        for (int i = 0; i < 3; i++) session.Harness.Key("Down");
        Assert.Equal("> Deutsch", session.Items()[3]);
        session.Harness.Key("Enter");
        Assert.Equal("Panels", session.Harness.Stack);
        Assert.Equal("de", session.Stored.Language);

        session.OpenPage(); // The cursor starts on what is stored now.
        Assert.Equal("> Deutsch  (chosen)", session.Items()[3]);
    }

    [Fact]
    public void Stored_item_chosen_again_writes_nothing()
    {
        using var session = new LanguageSession(stored: "de", languages: Languages);
        byte[] before = File.ReadAllBytes(session.ChoiceFile);
        File.SetAttributes(session.ChoiceFile, FileAttributes.ReadOnly);
        try
        {
            session.OpenPage();
            session.Harness.Key("Enter");
            Assert.Equal("Panels", session.Harness.Stack);
            Assert.Equal("", session.Status);
            Assert.Equal(before, File.ReadAllBytes(session.ChoiceFile));
        }
        finally { File.SetAttributes(session.ChoiceFile, FileAttributes.Normal); }
    }

    [Fact]
    public void Shows_the_restart_sentence_with_the_quit_key()
    {
        using var session = new LanguageSession(languages: Languages);
        session.OpenPage();
        for (int i = 0; i < 3; i++) session.Harness.Key("Down");
        session.Harness.Key("Enter");
        Assert.Equal("FileCat uses Deutsch after you start it again. F10 quits.", session.Status);
        // Back to English, which this run is in: there is nothing to say.
        session.OpenPage();
        session.Harness.Key("Home");
        session.Harness.Key("Down");
        session.Harness.Key("Enter");
        Assert.Equal(("en", ""), (session.Stored.Language, session.Status));
    }

    [Theory]
    [InlineData("en", null, "Now: English  Set by --ui-language for this run.")]
    [InlineData(null, "en", "Now: English  Set by FILECAT_UI_LANGUAGE for this run.")]
    public void An_option_or_a_variable_decides_this_run_and_the_choice_counts_without_it(string? argument, string? environment, string expected)
    {
        using var session = new LanguageSession(argument: argument, environment: environment, languages: Languages);
        session.OpenPage();
        Assert.Equal(expected, session.Rows()[1]);
        session.Harness.Key("Down");
        session.Harness.Key("Enter");
        Assert.Equal("en", session.Stored.Language);
        Assert.Equal("FileCat uses English when it is started without that setting.", session.Status);
    }

    [Fact]
    public void Failed_write_shows_the_sentence_on_the_status_row()
    {
        // A file that this FileCat cannot read whole is never replaced.
        using var session = new LanguageSession(prepare: folder => File.WriteAllText(Path.Join(folder, LanguageChoiceFile.FileName), "{ \"language\": "), languages: Languages);
        session.OpenPage();
        session.Harness.Key("Down");
        session.Harness.Key("Enter");
        Assert.Contains("Language", session.Harness.Stack, StringComparison.Ordinal);
        Assert.Equal("FileCat could not save the language setting. The setting stays as it was.", session.Rows()[22]);
        session.Harness.Key("Down");
        Assert.Equal("", session.Rows()[22]);
    }

    [Fact]
    public void Elevated_session_shows_the_page_read_only_with_its_sentence()
    {
        using var session = new LanguageSession(stored: "de", systemTags: ["cs-CZ"], isElevated: true, languages: Languages);
        session.OpenPage();
        string[] rows = session.Rows();
        Assert.Equal("An elevated session uses English unless it was started with --ui-language.", rows[2]);
        Assert.Equal(["> English  (chosen)"], session.Items());
        Assert.Equal("Esc Back", rows[23]);
        session.Harness.Key("Enter");
        Assert.Contains("Language", session.Harness.Stack, StringComparison.Ordinal);
        session.Harness.Key("Escape");
        Assert.Equal("Panels", session.Harness.Stack);
    }

    [Fact]
    public void The_choice_of_a_newer_FileCat_cannot_be_changed()
    {
        const string Newer = """{ "schemaVersion": 99, "language": "de" }""";
        using var session = new LanguageSession(prepare: folder => File.WriteAllText(Path.Join(folder, LanguageChoiceFile.FileName), Newer), languages: Languages);
        session.OpenPage();
        Assert.Equal("This setting was saved by a newer FileCat. Change it there.", session.Rows()[2]);
        session.Harness.Key("Home");
        session.Harness.Key("Enter");
        Assert.Contains("Language", session.Harness.Stack, StringComparison.Ordinal);
        Assert.Equal(Newer, File.ReadAllText(session.ChoiceFile));
    }

    [Fact]
    public void Offer_row_is_shown_once_and_recorded_for_the_terminal_only()
    {
        using var session = new LanguageSession(systemTags: ["cs-CZ", "en-US"], languages: Languages);
        string[] rows = session.Rows();
        // The Czech of this build has no texts, so the first line is in English too, but with the language's own name.
        Assert.Equal(["FileCat is available in Čeština (Preview). Actions → Language…", "FileCat is available in Czech (Preview). Actions → Language…"], rows[^3..^1]);
        Assert.Equal(["Čeština (Preview): Actions → Language…", "FileCat is available in Czech (Preview). Actions → Language…"], session.Rows(width: 61)[^3..^1]);
        Assert.True(SpinWait.SpinUntil(() => session.Stored.OfferedTerminal.Count > 0, TimeSpan.FromSeconds(15)));
        Assert.Equal(("System", 0), (session.Stored.Language, session.Stored.OfferedDesktop.Count));
        Assert.Equal(["cs"], session.Stored.OfferedTerminal);
        Assert.True(session.Harness.Wait(frame => frame.Contains("is available in", StringComparison.Ordinal))); // It stays until a key is pressed.
        session.Harness.Key("Down");
        Assert.DoesNotContain("is available in", session.Harness.Frame(), StringComparison.Ordinal);
        session.Restart();
        Assert.DoesNotContain("is available in", session.Harness.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void Disabled_stored_language_gives_its_notice_once()
    {
        using var session = new LanguageSession(stored: "fr", languages: Languages);
        Assert.Equal("FileCat uses English: French is not included in this version.", session.Rows()[^2]);
        Assert.True(SpinWait.SpinUntil(() => session.Stored.DisabledNoticeShown.Count > 0, TimeSpan.FromSeconds(15)));
        Assert.Equal("fr", session.Stored.Language);
        Assert.Equal(["fr"], session.Stored.DisabledNoticeShown);
        session.Restart();
        Assert.DoesNotContain("is not included", session.Harness.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void Another_message_of_the_start_comes_first()
    {
        // The keys' file cannot be read, which the start says too. The offer waits for the key that takes that message away.
        using var session = new LanguageSession(systemTags: ["cs-CZ"], prepare: folder => File.WriteAllText(Path.Join(folder, TerminalKeyOverrides.FileName), "{"), languages: Languages);
        Assert.DoesNotContain("is available in", session.Harness.Frame(), StringComparison.Ordinal);
        Assert.Empty(session.Stored.OfferedTerminal);
        session.Harness.Key("Down");
        Assert.Contains("is available in", session.Harness.Frame(), StringComparison.Ordinal);
        Assert.True(SpinWait.SpinUntil(() => session.Stored.OfferedTerminal.Count > 0, TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public void Lists_a_language_by_its_endonym_where_the_terminal_can_show_it_and_by_its_English_name_with_the_reason_elsewhere()
    {
        IReadOnlyList<UiLanguage> languages = [LanguageRegistry.English, Czech, HebrewLanguage.Language];
        using (var session = new LanguageSession(languages: languages))
        {
            session.OpenPage();
            Assert.Equal(["  Čeština (Preview)", "  " + new string([.. "עברית".Reverse()]) + " (Preview)"], session.Items()[2..]);
            session.Harness.Key("End");
            Assert.Equal("", session.Rows()[22]);
        }
        using var limited = new LanguageSession(languages: languages, cannotShow: language => language.IsRightToLeft ? CannotShowReason.RightToLeftNotChecked : null);
        limited.OpenPage();
        string[] items = limited.Items();
        Assert.Equal("  Čeština (Preview)", items[2]);
        Assert.StartsWith("  Hebrew (Preview)  FileCat uses English: Hebrew is unchecked here", items[3], StringComparison.Ordinal);
        Assert.Contains("  Hebrew (Preview)  " + WholeReason, limited.Rows(width: 200)); // where the row has room for it
        // Under the list the sentence has a row of its own, and it is said again when the language is chosen.
        const string InOneRow = "FileCat uses English: Hebrew is unchecked here; FILECAT_RTL=reorder overrides.";
        limited.Harness.Key("End");
        Assert.Equal(InOneRow, limited.Rows()[22]);
        limited.Harness.Key("Up");
        Assert.Equal("", limited.Rows()[22]);
        limited.Harness.Key("Down");
        limited.Harness.Key("Enter");
        Assert.Equal("he", limited.Stored.Language);
        Assert.Equal(InOneRow, limited.Status);
    }

    private const string WholeReason = "FileCat uses English here because it has not been checked in this terminal for text written from right to left, " +
        "which Hebrew needs; FILECAT_RTL=reorder overrides this.";

    [Fact]
    public void No_offer_for_a_language_the_terminal_cannot_show()
    {
        IReadOnlyList<UiLanguage> languages = [LanguageRegistry.English, HebrewLanguage.Language];
        using (var session = new LanguageSession(systemTags: ["he-IL", "en-US"], languages: languages))
        {
            string frame = session.Harness.Frame();
            Assert.Contains("is available in", frame, StringComparison.Ordinal);
            // The first line is in Hebrew, which FileCat puts in order for the terminal: here with the English words of the fixture.
            Assert.True(frame.Contains("תירבע", StringComparison.Ordinal), frame);
            Assert.True(SpinWait.SpinUntil(() => session.Stored.OfferedTerminal.Count > 0, TimeSpan.FromSeconds(15)));
        }
        using var limited = new LanguageSession(systemTags: ["he-IL", "en-US"], languages: languages, cannotShow: _ => CannotShowReason.RightToLeftNotChecked);
        Assert.DoesNotContain("is available in", limited.Harness.Frame(), StringComparison.Ordinal);
        limited.Harness.Key("Down");
        Assert.DoesNotContain("Hebrew", limited.Harness.Frame(), StringComparison.Ordinal);
        Assert.False(File.Exists(limited.ChoiceFile));
    }
}
