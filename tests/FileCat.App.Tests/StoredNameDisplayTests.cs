using System.Globalization;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App.Tests;

/// <summary>
/// A name that FileCat gives by itself and stores is a fixed word in the file and a message on the screen (rule R8 of the
/// plan's §4.12.2). A name that it proposes is a text of the window's language, and once a person took it, theirs (rule R7).
/// The built-in column profiles on their own are in <see cref="ColumnProfileNameTests"/>.
/// </summary>
public sealed class StoredNameDisplayTests
{
    private const string Pseudo = "qps-ploc";

    private static bool IsPseudo(string text) => text.StartsWith('[') && text.EndsWith(']');

    private static string SavedName(string workspaceFile) =>
        JsonSerializer.Deserialize(File.ReadAllBytes(workspaceFile), StateJsonContext.Default.WorkspaceState)!.Name;

    /// <summary>The usual workspace has a name in its file only: no window shows it.</summary>
    [AvaloniaFact]
    public void Default_workspace_token_is_stored_in_every_language()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            using var language = Loc.UseForTest(Pseudo);
            Assert.Equal("Default", vm.Workspace.ToState(null).Name);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public void Column_profile_names_are_stored_as_tokens_and_shown_by_messages()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            using var language = Loc.UseForTest(Pseudo);
            vm.Execute(CommandIds.ColumnProfilePrefix + "2");
            string notice = vm.CurrentNotification!.Message;
            Assert.Contains(services.Columns.NameOf(2).ToString(), notice, StringComparison.Ordinal);
            Assert.True(IsPseudo(services.Columns.NameOf(2).ToString()), notice);
            Assert.Equal("Full", services.Columns.ToSettings()[2].Name);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public async Task Proposed_names_are_in_the_UI_language_and_stored_as_typed()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            using var language = Loc.UseForTest(Pseudo);
            var dialogs = new NameDialogs(options => options.Text);
            vm.Dialogs = dialogs;

            await vm.SaveNamedWorkspaceAsync();

            // A name for a file has the accents of the pseudo-language, but no brackets.
            string proposed = Assert.Single(dialogs.Proposed);
            Assert.Equal(WorkspacesMsg.ProposedName, proposed);
            Assert.NotEqual("Project", proposed);
            string path = Path.Combine(services.Paths.WorkspacesDirectory, proposed + ".json");
            Assert.Equal(proposed, SavedName(path));

            // The name is the user's now: another language changes nothing about it.
            using var english = Loc.UseForTest("en");
            Assert.Equal(proposed, SavedName(path));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [Fact]
    public void Proposed_file_names_are_in_the_UI_language_and_valid()
    {
        Assert.Equal("notes.txt - File-system details.txt", ReportWindow.ProposedFileName("/home/notes.txt", ReportsMsg.DetailsTitleText));
        Assert.Equal("report - File-system details.txt", ReportWindow.ProposedFileName("/", ReportsMsg.DetailsTitleText));
        Assert.Equal("disk (edited).img", HexEditorWindow.EditedName("/home/disk.img"));

        using var language = Loc.UseForTest(Pseudo);
        string[] names = [ReportWindow.ProposedFileName("/home/notes.txt", ReportsMsg.DetailsTitleText),
            ReportWindow.ProposedFileName("/", LocalizedText.Rendered("Before / after: \"what\"?")), HexEditorWindow.EditedName("/home/disk.img")];
        Assert.All(names, name => Assert.DoesNotContain(name, character => Path.GetInvalidFileNameChars().Contains(character)));
        Assert.StartsWith("notes.txt - [", names[0], StringComparison.Ordinal);
        Assert.EndsWith(".txt", names[1], StringComparison.Ordinal);
        Assert.StartsWith("disk (", names[2], StringComparison.Ordinal);
        Assert.NotEqual("disk (edited).img", names[2]);
        Assert.EndsWith(".img", names[2], StringComparison.Ordinal);
    }

    /// <summary>The other names of files that the desktop program writes or gives as an example, each with its English form.</summary>
    private static readonly (string English, Func<string> Shown)[] FileNames =
    [
        ("checksums", () => OperationDialogsMsg.ManifestName),
        ("FileCat operation 1a2b3c4d.txt", () => MainWindowMsg.ReportFileName("1a2b3c4d", ".txt")),
        ("filecat-association.txt", () => DialogsMsg.DefinitionsFileName(DefinitionList.Association, ".txt")),
        ("filecat-command.txt", () => DialogsMsg.DefinitionsFileName(DefinitionList.Command, ".txt")),
        ("filecat-filter.txt", () => DialogsMsg.DefinitionsFileName(DefinitionList.Filter, ".txt")),
        ("example file.txt", () => SettingsMsg.SampleFileName(".txt")),
        ("example.txt", () => SettingsMsg.SampleName(".txt")),
        ("backup.zip", () => SettingsMsg.SampleRuleName(".zip")),
    ];

    [Fact]
    public void Names_of_written_and_example_files_are_in_the_UI_language_and_valid()
    {
        Assert.Equal(FileNames.Select(name => name.English), FileNames.Select(name => name.Shown()));

        using var language = Loc.UseForTest(Pseudo);
        Assert.All(FileNames, name =>
        {
            string shown = name.Shown();
            Assert.NotEqual(name.English, shown);
            Assert.Equal(Path.GetExtension(name.English), Path.GetExtension(shown));
            Assert.DoesNotContain(shown, character => Path.GetInvalidFileNameChars().Contains(character));
        });
    }

    /// <summary>What the settings call a new entry is a text of the UI language, and their own check accepts it.</summary>
    [AvaloniaFact]
    public void Names_of_new_entries_in_the_settings_are_in_the_UI_language_and_accepted()
    {
        using var language = Loc.UseForTest(Pseudo);
        string made = SettingsMsg.NewFilterName, copy = SettingsMsg.CopyMark;
        Assert.NotEqual("new-filter", made);
        Assert.NotEqual("copy", copy);

        var filters = new SavedFiltersEditor([]);
        Press(filters.View, SettingsMsg.AddFilter);
        Press(filters.View, SettingsMsg.AddFilter);
        Press(filters.View, SettingsMsg.DuplicateFilter);
        Assert.True(filters.TryGet(out var saved, out var problem, out _), problem?.ToString());
        Assert.Equal([made, made + "2", made + "2-" + copy], saved.Select(filter => filter.Name));

        var appearance = new AppearanceCustomization();
        var rules = new PanelRulesEditor(appearance, () => { });
        Press(rules.View, SettingsMsg.AddRule);
        Press(rules.View, SettingsMsg.DuplicateItem);
        Assert.Equal([SettingsMsg.NewRuleName, SettingsMsg.NewRuleName + " " + copy], appearance.HighlightRules.Select(rule => rule.Name));
        Assert.NotEqual("New rule", appearance.HighlightRules[0].Name);
    }

    /// <summary>
    /// A built-in column profile is stored by its fixed word while it has its own columns. With other columns it is the user's,
    /// under the name that the user saw; the others keep their words, also after the settings were read again in English.
    /// </summary>
    [AvaloniaFact]
    public void A_changed_builtin_column_profile_keeps_the_name_that_was_shown()
    {
        using var language = Loc.UseForTest(Pseudo);
        var set = new ColumnProfileSet(null);
        var words = set.Profiles.Select(profile => profile.Name).ToList();
        string shown = set.NameOf(2);
        Assert.True(IsPseudo(shown), shown);

        var editor = new ColumnProfilesEditor(set);
        editor.Apply();
        Assert.Equal(words, set.Profiles.Select(profile => profile.Name));

        editor.SelectProfile(2);
        editor.View.GetLogicalDescendants().OfType<ListBox>()
            .Single(list => AutomationProperties.GetName(list) == SettingsMsg.ColumnListName).SelectedIndex = 1;
        Press(editor.View, SettingsMsg.RemoveColumnButton);
        editor.Apply();
        Assert.Equal(words.Select((word, index) => index == 2 ? shown : word), set.ToSettings().Select(profile => profile.Name));

        using var english = Loc.UseForTest("en");
        var stored = new ColumnProfileSet(set.ToSettings());
        Assert.Equal(shown, stored.NameOf(2));
        Assert.Equal(words[1], stored.NameOf(1));
    }

    /// <summary>Presses the button with this text or accessible name.</summary>
    private static void Press(Control view, string name) => view.GetLogicalDescendants().OfType<Button>()
        .First(button => button.Content as string == name || AutomationProperties.GetName(button) == name)
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public async Task A_typed_name_equal_to_a_token_stays_the_users_text()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            using var language = Loc.UseForTest(Pseudo);
            // A workspace called like the usual one, and a tab called like a built-in column profile.
            vm.Dialogs = new NameDialogs(_ => "Default");
            await vm.SaveNamedWorkspaceAsync();
            Assert.Equal("Default", SavedName(Path.Combine(services.Paths.WorkspacesDirectory, "Default.json")));

            var tab = vm.Workspace.ActivePanel!.ActiveTab!;
            tab.CustomName = "Brief";
            Assert.Equal("Brief", tab.TabName);
            Assert.Equal("Brief", tab.TabHeader);
            Assert.Equal("Brief", tab.ToState().CustomName);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    /// <summary>
    /// A name that the Disk usage window proposes for a saved analysis, a comparison or a report has its words in the window's
    /// language. The time in it and the ending are the same in every language and region, and the store takes the name.
    /// </summary>
    [Fact]
    public void Proposed_analysis_names_keep_their_stamp()
    {
        var region = CultureInfo.CurrentCulture;
        try
        {
            // A region with another calendar: the year of a localized date would be 2569.
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("th-TH");
            string stamp = DiskSpaceViewModel.FileStamp(new DateTime(2026, 12, 3, 4, 5, 6));
            Assert.Equal("2026-12-03 040506", stamp);

            (string English, Func<string> Proposed)[] names =
            [
                ("Analysis 2026-12-03 040506.fcdsa", () => DiskUsageWindowMsg.ProposedAnalysisName(stamp, ".fcdsa")),
                ("Analysis 2026-12-03 040506.html", () => DiskUsageWindowMsg.ProposedAnalysisName(stamp, ".html")),
                ("Comparison 2026-12-03 040506.fcdsc", () => DiskUsageWindowMsg.ProposedComparisonName(stamp, ".fcdsc")),
                ("Comparison.fcdsc", () => DiskUsageWindowMsg.ProposedPlainComparisonName(".fcdsc")),
                ("Pinned analysis 2026-12-03 040506.fcdsa", () => DiskUsageDialogsMsg.ProposedPinnedName(stamp, ".fcdsa")),
                ("Recovered 2026-12-03 040506.fcdsa", () => DiskUsageDialogsMsg.ProposedRecoveredName(stamp, ".fcdsa"))
            ];
            foreach (var (english, proposed) in names)
            {
                Assert.Equal(english, proposed());
                using var language = Loc.UseForTest(Pseudo);
                string name = proposed();
                Assert.NotEqual(english, name);
                Assert.False(IsPseudo(name), name);
                Assert.Equal(english.Contains(stamp, StringComparison.Ordinal), name.Contains(stamp, StringComparison.Ordinal));
                Assert.EndsWith(Path.GetExtension(english), name, StringComparison.Ordinal);
                AnalysisExportDestination.ValidateName(name);
                if (name.EndsWith(".fcdsa", StringComparison.Ordinal)) AnalysisPrivateInventoryStore.ValidateName(name);
            }
        }
        finally { CultureInfo.CurrentCulture = region; }
    }

    /// <summary>Answers every question for a name.</summary>
    private sealed class NameDialogs(Func<PromptOptions, string> answer) : IDialogService
    {
        public List<string> Proposed { get; } = [];
        public bool IsOpen => false;
        public Task<PromptResult?> PromptAsync(PromptOptions options)
        {
            Proposed.Add(options.Text);
            return Task.FromResult<PromptResult?>(new PromptResult(answer(options), false));
        }
        public Task<bool> ConfirmAsync(string title, string message, string? confirmText = null, bool danger = false, string? cancelText = null) =>
            throw new NotSupportedException();
        public Task AlertAsync(string title, string message) => throw new NotSupportedException();
        public Task<ChoiceResult> ChooseAsync(ChoiceOptions options) => throw new NotSupportedException();
        public Task<KeyboardReferenceChoice?> KeyboardReferenceAsync(IReadOnlyList<KeyboardHelpEntry> commands, string? selectedId = null,
            bool remapOnly = false) => throw new NotSupportedException();
        public Task<object?> ShowCustomAsync(string title, Control content, IReadOnlyList<DialogButton> buttons, Control? initialFocus = null,
            Func<bool>? canConfirm = null, DialogCloser? closer = null, bool resizable = false,
            Control? pinnedReview = null, DialogBehavior? behavior = null) => throw new NotSupportedException();
    }
}
