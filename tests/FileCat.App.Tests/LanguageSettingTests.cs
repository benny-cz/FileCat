using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App.Tests;

/// <summary>The Language row of Settings (<c>UI_AND_PLATFORMS.md</c> §1.1, §1.2, §1.4 and §1.6).</summary>
public sealed class LanguageSettingTests
{
    [AvaloniaFact]
    public async Task List_is_System_default_then_English_then_the_enabled_languages_in_list_order()
    {
        using var fixture = new LanguageFixture(languages: [.. LanguageFixture.Languages.Where(language => language.State != LanguageState.Test)]);
        var showing = fixture.OpenSettings();
        Assert.Equal(["System", "en", "cs", "de", "uk"], fixture.Items.Select(item => item.Choice));
        Assert.Equal(["System default (English)", "English", "Čeština (Preview)", "Deutsch", "Українська"], fixture.Items.Select(item => item.ToString()));
        Assert.True(fixture.List.IsKeyboardFocusWithin); // The command “Language…” starts here.
        Assert.Equal("System default (English)", fixture.ClosedText);
        Assert.Equal("", fixture.Note);
        // The first row of the page, with the globe before its label.
        var form = fixture.List.GetVisualAncestors().OfType<DialogForm>().First();
        var label = Assert.IsType<DockPanel>(form.Children[0]);
        Assert.Equal("Language", Assert.Single(label.Children.OfType<TextBlock>()).Text);
        Assert.NotNull(Assert.Single(label.Children.OfType<Image>()).Source);
        Assert.Same(fixture.List, form.Children[1]);
        fixture.Press("Cancel");
        await showing;
    }

    [AvaloniaTheory]
    [InlineData("de-AT", "Deutsch")] // reviewed
    [InlineData("cs-CZ", "English")] // a preview asks first
    [InlineData("nb-NO", "English")] // nothing fits
    public void System_default_names_the_language_it_would_run_in(string systemTag, string endonym)
    {
        using var fixture = new LanguageFixture(systemTags: [systemTag, "uk"]);
        string expected = systemTag == "nb-NO" ? "Українська" : endonym; // The next language of the list counts when the first is none of FileCat's.
        _ = fixture.OpenSettings();
        Assert.Equal($"System default ({expected})", fixture.Items.First().ToString());
        fixture.Press("Cancel");
    }

    [AvaloniaFact]
    public void Preview_language_carries_the_mark()
    {
        Assert.Equal("Čeština (Preview)", ItemOf(LanguageFixture.Czech).ToString());
        Assert.Equal("Deutsch", ItemOf(LanguageFixture.German).ToString());
    }

    [AvaloniaFact]
    public void Uncovered_language_is_listed_by_its_English_name()
    {
        using var fixture = new LanguageFixture(systemTags: ["uk"], covers: language => language != LanguageFixture.Ukrainian);
        _ = fixture.OpenSettings();
        Assert.Equal("System default (Ukrainian)", fixture.Items.First().ToString());
        var item = fixture.Items.Single(item => item.Choice == "uk");
        Assert.Equal("Ukrainian", item.ToString());
        Assert.Equal("Ukrainian", item.Description.ToString());
        fixture.Select("uk");
        Assert.Equal("Ukrainian (after restart)", fixture.ClosedText);
        Assert.Equal("FileCat uses Ukrainian after a restart.", fixture.Note);
        fixture.Press("Cancel");
    }

    [AvaloniaFact]
    public void Tooltip_and_accessible_name_add_the_English_name()
    {
        using var fixture = new LanguageFixture(stored: "fr");
        _ = fixture.OpenSettings();
        fixture.List.IsDropDownOpen = true;
        fixture.Layout();
        var described = new Dictionary<string, string?>();
        for (int i = 0; i < fixture.List.ItemCount; i++)
        {
            if (fixture.List.Items[i] is not LanguageItem item || fixture.List.ContainerFromIndex(i) is not { } row) continue;
            described[item.Choice] = AutomationProperties.GetName(row);
            Assert.Equal(described[item.Choice], ToolTip.GetTip(row));
        }
        Assert.Equal("System default (English)", described["System"]);
        Assert.Equal("English", described["en"]);
        Assert.Equal("Čeština, Czech, Preview", described["cs"]);
        Assert.Equal("Deutsch, German", described["de"]);
        Assert.Equal("qps-ploc, Test", described["qps-ploc"]);
        Assert.Equal("Français, French, not included in this version", described["fr"]);
        fixture.List.IsDropDownOpen = false;
        fixture.Press("Cancel");
    }

    [AvaloniaFact]
    public void Label_gets_the_English_word_in_a_language_other_than_English()
    {
        Assert.Equal("Language", MainViewModel.LanguageLabel);
        using (Loc.UseForTest("qps-ploc"))
        {
            Assert.EndsWith(" (Language)", MainViewModel.LanguageLabel, StringComparison.Ordinal);
            Assert.NotEqual("Language (Language)", MainViewModel.LanguageLabel);
        }
    }

    [AvaloniaFact]
    public void Row_and_command_are_absent_without_a_second_language()
    {
        foreach (var languages in new IReadOnlyList<UiLanguage>[] { [LanguageRegistry.English], [LanguageRegistry.English, LanguageFixture.French] })
        {
            using var fixture = new LanguageFixture(languages: languages);
            Assert.False(LanguageRegistry.HasChoice);
            _ = fixture.OpenSettings();
            Assert.DoesNotContain(fixture.Window.GetVisualDescendants().OfType<ComboBox>(), list => list.Name == "LanguageList");
            Assert.Null(fixture.Services.Commands.Get(CommandIds.Language));
            Assert.DoesNotContain(AboutDialog.Facts(fixture.Vm), fact => fact.Key == AboutFactKey.Language);
            fixture.Press("Cancel");
        }

        using var second = new LanguageFixture(languages: [LanguageRegistry.English, LanguageFixture.German]);
        Assert.True(LanguageRegistry.HasChoice);
        Assert.Equal("Language…", second.Services.Commands.Get(CommandIds.Language)?.Title.ToString());
    }

    [AvaloniaTheory]
    [InlineData("fr", "French (not included in this version)")] // disabled in this version
    [InlineData("xx", "xx (not included in this version)")] // a newer FileCat's
    public async Task Stored_value_without_an_item_gets_its_own_item_and_OK_writes_nothing(string stored, string text)
    {
        using var fixture = new LanguageFixture(stored);
        byte[] before = File.ReadAllBytes(fixture.ChoiceFile);
        var written = File.GetLastWriteTimeUtc(fixture.ChoiceFile);
        var showing = fixture.OpenSettings();
        Assert.Equal(text, fixture.Items.Last().ToString());
        Assert.Same(fixture.Items.Last(), fixture.List.SelectedItem);
        Assert.Equal(text, fixture.ClosedText);
        fixture.Press("OK");
        await showing;
        Assert.Equal(before, File.ReadAllBytes(fixture.ChoiceFile));
        Assert.Equal(written, File.GetLastWriteTimeUtc(fixture.ChoiceFile));
        Assert.False(fixture.Vm.Dialogs.IsOpen);
    }

    [AvaloniaFact]
    public void Row_is_read_only_when_elevated()
    {
        using var fixture = new LanguageFixture(stored: "de", isElevated: true);
        _ = fixture.OpenSettings();
        Assert.False(fixture.List.IsEnabled);
        Assert.Equal("English", Assert.Single(fixture.Items).ToString());
        string expected = OperatingSystem.IsWindows() ? "The administrator window uses the language of the window that opened it."
            : "FileCat run as root uses English unless it was started with --ui-language.";
        Assert.Equal(expected, fixture.Note);
        Assert.Equal(expected, AutomationProperties.GetHelpText(fixture.List));
        fixture.Press("Close"); // All of Settings is read-only there.
    }

    [AvaloniaFact]
    public async Task OK_writes_the_choice_file_and_Cancel_does_not()
    {
        using var fixture = new LanguageFixture();
        var showing = fixture.OpenSettings();
        fixture.Select("de");
        fixture.Press("Cancel");
        await showing;
        Assert.False(File.Exists(fixture.ChoiceFile));

        // Closed in another way, the dialog asks, because the choice is a change like any other.
        showing = fixture.OpenSettings();
        fixture.Select("de");
        fixture.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await fixture.CardWith("Discard draft");
        fixture.Press("Discard draft");
        await showing;
        Assert.False(File.Exists(fixture.ChoiceFile));

        showing = fixture.OpenSettings();
        fixture.Select("de");
        fixture.Press("OK");
        await fixture.CardWith("Later");
        Assert.Equal("de", fixture.Stored.Language);
        fixture.Press("Later");
        await showing;
    }

    [AvaloniaFact]
    public async Task Failed_write_gives_the_notification_and_no_prompt()
    {
        // A folder has the file's name, so nothing can be written there.
        using var fixture = new LanguageFixture(prepare: paths => Directory.CreateDirectory(Path.Combine(paths.SettingsDirectory, LanguageChoiceFile.FileName)));
        var showing = fixture.OpenSettings();
        fixture.Select("de");
        fixture.Press("OK");
        await showing;
        Assert.Equal("FileCat could not save the language setting. The setting stays as it was.", fixture.Vm.Notification);
        Assert.True(fixture.Vm.NotificationIsError);
        Assert.False(fixture.Vm.Dialogs.IsOpen);
    }

    [AvaloniaFact]
    public async Task Restart_prompt_follows_the_closed_dialog_when_the_language_differs()
    {
        using var fixture = new LanguageFixture();
        var showing = fixture.OpenSettings();
        fixture.Select("de");
        Assert.Equal("Deutsch (after restart)", fixture.ClosedText);
        Assert.Equal("FileCat uses Deutsch after a restart.", fixture.Note);
        fixture.Press("OK");
        var card = await fixture.CardWith("Restart now");
        Assert.Same(card, Assert.Single(fixture.Cards)); // Settings has closed.
        Assert.StartsWith("Language\n", LanguageFixture.TextOf(card), StringComparison.Ordinal);
        Assert.Equal(["Later", "Restart now"], LanguageFixture.ButtonsOf(card).Select(button => button.Content as string));
        Assert.True(LanguageFixture.ButtonsOf(card)[1].IsDefault);
        Assert.True(LanguageFixture.ButtonsOf(card)[0].IsCancel);
        fixture.Press("Later");
        await showing;
        Assert.False(AppRestart.Requested);
    }

    [AvaloniaFact]
    public async Task Choosing_the_current_language_shows_nothing()
    {
        using var fixture = new LanguageFixture();
        var showing = fixture.OpenSettings();
        fixture.Select("en");
        Assert.Equal("English", fixture.ClosedText);
        fixture.Press("OK");
        await showing;
        Assert.Equal("en", fixture.Stored.Language);
        Assert.False(fixture.Vm.Dialogs.IsOpen);
        Assert.Null(fixture.Vm.Notification);
    }

    [AvaloniaFact]
    public void File_of_a_newer_schema_makes_the_row_read_only()
    {
        using var fixture = new LanguageFixture(prepare: paths => File.WriteAllText(Path.Combine(paths.SettingsDirectory, LanguageChoiceFile.FileName), """{ "schemaVersion": 99, "language": "de" }"""));
        Assert.True(fixture.Stored.ReadOnly);
        _ = fixture.OpenSettings();
        Assert.False(fixture.List.IsEnabled);
        Assert.Equal("Deutsch (after restart)", fixture.ClosedText);
        Assert.Equal("This setting was saved by a newer FileCat. Change it there. FileCat uses Deutsch after a restart.", fixture.Note);
        fixture.Press("Cancel");
    }

    [AvaloniaTheory]
    [InlineData(true, "Set by --ui-language for this run.")]
    [InlineData(false, "Set by FILECAT_UI_LANGUAGE for this run.")]
    public async Task Override_in_force_is_named_and_no_restart_is_offered(bool isArgument, string sentence)
    {
        using var fixture = new LanguageFixture(argument: isArgument ? "en" : null, environment: isArgument ? null : "en");
        var showing = fixture.OpenSettings();
        Assert.True(fixture.List.IsEnabled);
        Assert.Equal(sentence, fixture.Note);
        fixture.Select("de");
        Assert.Equal("Deutsch", fixture.ClosedText); // A restart would not change it.
        Assert.Equal(sentence + " FileCat uses Deutsch when it is started without that setting.", fixture.Note);
        fixture.Press("OK");
        await fixture.Until(() => fixture.Cards.Count == 1 && LanguageFixture.ButtonsOf(fixture.Cards[0]).Count == 1);
        Assert.Contains("FileCat uses Deutsch when it is started without that setting.", LanguageFixture.TextOf(fixture.Cards[0]), StringComparison.Ordinal);
        fixture.Press("OK");
        await showing;
        Assert.Equal("de", fixture.Stored.Language);
    }

    [AvaloniaFact]
    public void Test_languages_appear_only_in_a_test_build()
    {
        string[] tests = [.. LanguageRegistry.All.Where(language => language.State == LanguageState.Test).Select(language => language.Id)];
        Assert.NotEmpty(tests); // The solution is built with them.
        using var fixture = new LanguageFixture();
        _ = fixture.OpenSettings();
        object?[] items = [.. fixture.List.Items];
        Assert.Equal(tests, items.OfType<LanguageItem>().TakeLast(tests.Length).Select(item => item.ToString()));
        var separator = Assert.IsType<ComboBoxItem>(items[^(tests.Length + 1)]);
        Assert.IsType<Separator>(separator.Content);
        Assert.False(separator.IsEnabled);
        fixture.Press("Cancel");
    }

    [AvaloniaFact]
    public void About_dialog_and_environment_file_name_the_language_and_its_source()
    {
        using var fixture = new LanguageFixture();
        var facts = AboutDialog.Facts(fixture.Vm);
        int at = facts.FindIndex(fact => fact.Key == AboutFactKey.Language);
        Assert.Equal(("Language", "English"), (facts[at].Label, facts[at].Value));
        Assert.Equal(AboutFactKey.Theme, facts[at - 1].Key);
        Assert.Equal("Čeština · Preview: drafted with AI assistance; not yet reviewed by a native speaker.", AboutDialog.LanguageFact(LanguageFixture.Czech).ToString());
        Assert.Equal("Deutsch · Reviewed by Ana Kos and Ben Vale.", AboutDialog.LanguageFact(LanguageFixture.German).ToString());
        Assert.Equal("Українська", AboutDialog.LanguageFact(LanguageFixture.Ukrainian).ToString());

        Assert.Equal("UI language: en (system)", LineOf(LanguageFixture.Decide(["nb"])));
        Assert.Equal("UI language: en (system); offered: cs", LineOf(LanguageFixture.Decide(["cs"])));
        Assert.Equal("UI language: de (argument)", LineOf(LanguageFixture.Decide([], argument: "de")));
        Assert.Equal("UI language: en (stored); disabled choice: fr", LineOf(LanguageFixture.Decide([], LanguageChoice.Default with { Language = "fr" })));
        Assert.Equal("UI language: en (english)", LineOf(LanguageFixture.Decide(["de"], isElevated: true)));
        Assert.Equal("Regional format: numbers invariant, dates invariant", DiagnosticsBundle.FormatLine(RegionalFormat.Invariant));

        static string LineOf(LanguageDecision decision) => DiagnosticsBundle.LanguageLine(decision.Language, decision);
    }

    private static LanguageItem ItemOf(UiLanguage language) => SettingsLanguageRow.ItemOf(new LanguageEntry(language.Id, language, LanguageEntryKind.Language));
}
