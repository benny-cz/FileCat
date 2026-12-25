using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.Input;
using System.Text.Json;
using FileCat.Core.Tools;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App.Views;

/// <summary>Settings grouped by task; every change is applied immediately after OK and saved to settings.json.</summary>
public static class SettingsDialog
{
    /// <summary>A control that the search of the settings finds by its text.</summary>
    private sealed record SearchEntry(int Tab, Control Control, [DisplayText] string Text);

    /// <summary>The arguments of an editor that has none of its own: the files.</summary>
    [Technical]
    private const string EditorArguments = "{files}";

    /// <summary>
    /// Why Settings are read-only in an administrator window (Windows) or in FileCat running as root, which neither reads
    /// nor saves the profile's settings (I655).
    /// </summary>
    internal static LocalizedText ElevatedReadOnlyReason(bool windows) =>
        windows ? SettingsMsg.AdministratorSettingsReadOnlyText : SettingsMsg.RootSettingsReadOnlyText;

    /// <summary>The characters that a saved filter's name may not have, because a mask with "@name" would end there.</summary>
    internal const string RefusedInFilterNames = "*?;,|\"@ ";

    /// <param name="startPage">The page to open on (the file list's header menu opens Columns); null for the first.</param>
    /// <param name="columnProfile">The column profile the Columns page selects (a panel's own); null for the first.</param>
    /// <param name="atLanguage">The command “Language…”: the keyboard starts in that row of the Appearance page.</param>
    internal static async Task ShowAsync(MainViewModel vm, SettingsPage? startPage = null, int? columnProfile = null, bool atLanguage = false)
    {
        var s = vm.Services.Settings;
        // The shared modal owns vertical scrolling. Tabs wrap with the available client width.
        var tabs = new TabControl { ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel()) };
        tabs.SelectionChanged += (_, change) =>
        {
            if (!ReferenceEquals(change.Source, tabs)) return;
            Dispatcher.UIThread.Post(() =>
            {
                // A long page can leave the next page halfway down in the shared modal scroller.
                // Return to the tab strip; a search jump reveals its target afterward.
                if (tabs.GetVisualAncestors().OfType<ScrollViewer>()
                    .FirstOrDefault(view => view.Name == "DialogBodyScroll") is { } scroll)
                    scroll.Offset = new Vector(scroll.Offset.X, 0);
            }, DispatcherPriority.Loaded);
        };
        // The titles of the pages, for the search below: a hit names its page.
        List<LocalizedText> pageTitles = [];
        void AddPage(SettingsPage page, LocalizedText title, Control content)
        {
            pageTitles.Add(title);
            tabs.Items.Add(new TabItem { Header = title.ToString(), Tag = page, Content = content });
        }

        // ---- Appearance
        var language = SettingsLanguageRow.Create(vm);
        // The editor previews a separate draft and restores the saved appearance on Cancel.
        var appearanceEditor = new AppearanceEditor(s);
        var animations = new CheckBox { Content = ThemesMsg.Animate, IsChecked = s.ThemeAnimations };
        var fontSize = new NumericUpDown { Name = "ListFontSize", Minimum = 9, Maximum = 24, Increment = 1, Value = (decimal)s.FontSize, Width = 130, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        var contentFontSize = new NumericUpDown { Name = "ContentFontSize", Minimum = 9, Maximum = 32, Increment = 1,
            Value = (decimal)ReadabilityPolicy.ContentSize(s.ContentFontSize), Width = 130, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        var density = new ComboBox { ItemsSource = new[] { SettingsMsg.DensityCompact, SettingsMsg.DensityComfortable },
            SelectedIndex = ReadabilityPolicy.Comfortable(s.RowDensity) ? 1 : 0, MinWidth = 220 };
        var keyBar = new CheckBox { Content = SettingsMsg.ShowFunctionKeyBar, IsChecked = s.ShowFunctionKeyBar };
        var toolbar = new CheckBox { Content = SettingsMsg.ShowToolbar, IsChecked = s.ShowToolbar };
        var classicToolbar = new CheckBox { Content = SettingsMsg.ClassicToolbar, IsChecked = s.ClassicToolbar };
        var toolbarNote = Note(SettingsMsg.ToolbarNote);
        var allPlaces = new CheckBox { Content = SettingsMsg.KeepLocationMenuOrder, IsChecked = !s.CompactPlaces };
        var placesNote = Note(SettingsMsg.PlacesNote());
        var driveButtons = new CheckBox { Content = SettingsMsg.ShowPlaceButtons, IsChecked = s.ShowDriveButtons };
        var cmdLine = new CheckBox { Content = SettingsMsg.ShowCommandLine, IsChecked = s.ShowCommandLine };
        if (MainViewModel.NotInFlatpak(CommandIds.CommandLineFocus) is { } noCommandLine)
        {
            cmdLine.IsEnabled = false;
            ToolTip.SetTip(cmdLine, noCommandLine.ToString());
            ToolTip.SetShowOnDisabled(cmdLine, true);
            Avalonia.Automation.AutomationProperties.SetHelpText(cmdLine, noCommandLine);
        }
        // With seconds first; the shorter forms stay for those who chose them, and a format typed into the settings file
        // is offered as it is, so saving never replaces it.
        var dateFormats = AppearanceTransferV1.DateFormats.ToList();
        if (!dateFormats.Contains(s.DateFormat)) dateFormats.Add(s.DateFormat);
        var dateFormat = new TokenBox(dateFormats.Select(format => (format, SettingsTokens.DateFormatName(format)))) { Token = s.DateFormat, MinWidth = 220 };
        AddPage(SettingsPage.Appearance, SettingsMsg.AppearancePageText, Form([.. RowsOf(language), ("", appearanceEditor.View), ("", animations),
            (SettingsMsg.InterfaceDensity, density), (SettingsMsg.ListFontSize, fontSize), (SettingsMsg.ContentFontSize, contentFontSize),
            ("", Note(SettingsMsg.ContentFontSizeNote())), (SettingsMsg.DateFormatLabel, dateFormat),
            ("", keyBar), ("", toolbar), ("", classicToolbar), ("", toolbarNote), ("", driveButtons), ("", allPlaces), ("", placesNote), ("", cmdLine),
            ("", Note(SettingsMsg.ThemeNote))]));

        // ---- Behavior
        var hidden = new CheckBox { Content = SettingsMsg.ShowHiddenItems, IsChecked = s.ShowHidden };
        var hiddenNote = Note(SettingsMsg.HiddenItemsNote());
        var natural = new CheckBox { Content = SettingsMsg.NaturalSort, IsChecked = s.NaturalSort };
        var dirsFirst = new CheckBox { Content = SettingsMsg.FoldersFirst, IsChecked = s.DirectoriesFirst };
        var confirmRecycle = new CheckBox { Content = SettingsMsg.ConfirmRecycle(RecycleText.Kind), IsChecked = s.ConfirmRecycle };
        var sizeOnSpace = new CheckBox { Content = SettingsMsg.SpaceSizesFolder(), IsChecked = s.SizeFolderOnSpace };
        var sizeSlow = new CheckBox { Content = SettingsMsg.SpaceSizesSlowFolders, IsChecked = s.SizeFolderOnSlowLocations };
        BindDependentOption(sizeOnSpace, sizeSlow, supported: true, SettingsMsg.SpaceSizesSlowFoldersOff());
        var anywhere = new CheckBox { Content = SettingsMsg.QuickSearchAnywhere, IsChecked = s.QuickSearchMatchAnywhere };
        var quickFilter = new CheckBox { Content = SettingsMsg.QuickSearchHides, IsChecked = s.QuickSearchHidesNonmatchingItems };
        var filtersEditor = new SavedFiltersEditor(s.SavedFilters, readOnly: vm.Services.SettingsReadOnly, jobs: vm.Services.Jobs);
        var single = new CheckBox { Content = SettingsMsg.SingleWindow, IsChecked = s.SingleInstance };
        var awake = new CheckBox { Content = SettingsMsg.KeepAwake, IsChecked = s.KeepAwakeDuringJobs };
        // Named as the copy dialog names them (stored as Native and ReadBack).
        var verify = new ComboBox { ItemsSource = new[] { OperationDialogsMsg.VerifyFast, OperationDialogsMsg.VerifyContent }, SelectedIndex = s.DefaultVerify == "ReadBack" ? 1 : 0, MinWidth = 220 };
        // D-57: how large a file beside a checksum or signature may be to be checked when shown.
        var verifyUpTo = new NumericUpDown { Minimum = 0, Maximum = 1 << 20, Increment = 64, FormatString = Fmt.MebibyteBoxFormat, Value = s.VerifyAutomaticallyUpToMiB, Width = 160, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        AddPage(SettingsPage.Behavior, SettingsMsg.BehaviorPageText, Form(("", hidden), ("", hiddenNote), ("", natural), ("", dirsFirst), ("", confirmRecycle),
            ("", sizeOnSpace), ("", sizeSlow), ("", anywhere), ("", quickFilter), ("", single), ("", awake),
            (SettingsMsg.DefaultCopyVerification, verify),
            (SettingsMsg.VerifyAutomaticallyUpTo, verifyUpTo),
            ("", Note(SettingsMsg.VerifyNote)),
            ("", filtersEditor.View),
            ("", Note(SettingsMsg.FiltersNote()))));

        // ---- Tools
        var editorExe = new TextBox { Text = s.Editor?.Executable ?? string.Empty, PlaceholderText = SettingsMsg.AutomaticEditor(PathValue.Local(ToolLauncher.DetectEditor().Executable)) };
        var editorArgs = new TextBox { Text = s.Editor is null ? EditorArguments : ToolTextGrammar.FormatArguments(s.Editor.Arguments) };
        var editorShellMode = new CheckBox
        {
            Content = SettingsMsg.AllowBatchShell,
            IsChecked = s.Editor?.ShellMode ?? false,
        };
        var browseEditor = new Button { Content = SettingsMsg.BrowseForEditor };
        var browseStatus = Note(string.Empty);
        browseEditor.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(browseEditor);
            if (top is null) return;
            try
            {
                var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = SettingsMsg.ChooseEditorTitle,
                    AllowMultiple = false,
                });
                if (!ReferenceEquals(TopLevel.GetTopLevel(browseEditor), top) || picked.Count == 0) return;
                if (picked[0].TryGetLocalPath() is { } path && Path.IsPathFullyQualified(path))
                {
                    editorExe.Text = path;
                    browseStatus.Text = string.Empty;
                }
                else
                    browseStatus.Text = SettingsMsg.ChooseLocalProgram;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                browseStatus.Text = SettingsMsg.ProgramPickerFailed(ErrorText.ForPeople(ex));
            }
        };
        var tokens = new ComboBox { ItemsSource = ToolLauncher.Placeholders, SelectedIndex = 0, MinWidth = 150 };
        Avalonia.Automation.AutomationProperties.SetName(tokens, SettingsMsg.TokenToAdd);
        var previewResult = new SelectableTextBlock
        {
            Text = SettingsMsg.PreviewHint,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 520,
        };
        Avalonia.Automation.AutomationProperties.SetName(previewResult, SettingsMsg.EditorPreviewName);
        var addToken = new Button { Content = SettingsMsg.AddToken };
        addToken.Click += (_, _) =>
        {
            if (tokens.SelectedItem is not string token) return;
            if (!ToolTextGrammar.TryParseArguments(editorArgs.Text, out var arguments, out var parseError))
            {
                Avalonia.Automation.AutomationProperties.SetHelpText(editorArgs, parseError);
                previewResult.Text = Fmt.LabelValue(SettingsMsg.EditorArgumentsText, parseError!);
                editorArgs.Focus();
                return;
            }
            Avalonia.Automation.AutomationProperties.SetHelpText(editorArgs, null);
            arguments.Add(token);
            editorArgs.Text = ToolTextGrammar.FormatArguments(arguments);
            editorArgs.Focus();
        };
        var previewFolder = vm.ActiveTab?.Location is { IsFileSystem: true } localLocation
            ? localLocation.Path : vm.Services.Paths.LocalDirectory;
        var previewFile = new TextBox { Text = ToolInvocationPreview.SampleIn(previewFolder) };
        var previewButton = new Button { Content = SettingsMsg.PreviewInvocation };
        int previewGeneration = 0;
        (string Program, string Arguments, string Sample, bool ShellMode)? previewSnapshot =
            (editorExe.Text ?? string.Empty, editorArgs.Text ?? string.Empty, previewFile.Text ?? string.Empty, editorShellMode.IsChecked == true);
        void RetirePreview(object? _, EventArgs __)
        {
            if (previewSnapshot is { } snapshot && snapshot ==
                (editorExe.Text ?? string.Empty, editorArgs.Text ?? string.Empty, previewFile.Text ?? string.Empty, editorShellMode.IsChecked == true)) return;
            previewGeneration++;
            previewSnapshot = null;
            previewResult.Text = SettingsMsg.PreviewOutOfDate;
        }
        editorExe.TextChanged += RetirePreview;
        editorArgs.TextChanged += RetirePreview;
        previewFile.TextChanged += RetirePreview;
        editorShellMode.IsCheckedChanged += (_, _) => RetirePreview(null, EventArgs.Empty);
        previewButton.Click += async (_, _) =>
        {
            int request = ++previewGeneration;
            var owner = TopLevel.GetTopLevel(previewButton);
            if (owner is null) return;
            string programText = editorExe.Text ?? string.Empty;
            string argumentsText = editorArgs.Text ?? string.Empty;
            string sampleText = previewFile.Text ?? string.Empty;
            // The tool of a preview: its name is not shown.
            string toolName = s.Editor?.Name ?? string.Empty;
            bool shellMode = editorShellMode.IsChecked == true;
            string tempDirectory = vm.Services.Paths.LocalDirectory;
            previewSnapshot = (programText, argumentsText, sampleText, shellMode);
            previewResult.Text = SettingsMsg.CheckingInvocation;
            var result = await Task.Run(() =>
            {
                if (!Path.IsPathFullyQualified(sampleText)) return SettingsMsg.EnterPreviewPathText;
                if (!ToolTextGrammar.TryParseArguments(argumentsText, out var arguments, out var parseError))
                    return Fmt.LabelValue(SettingsMsg.EditorArgumentsText, parseError!);
                if (!ToolTextGrammar.TryParseField(programText, out var executable, out var fieldError))
                    return Fmt.LabelValue(SettingsMsg.EditorProgramText, fieldError!);
                bool detected = string.IsNullOrWhiteSpace(executable);
                var tool = detected ? ToolLauncher.DetectEditor() : new ToolDefinition
                {
                    Name = toolName,
                    Executable = executable,
                    Arguments = arguments,
                    ShellMode = shellMode,
                };
                return ToolInvocationPreview.Describe(tool, sampleText, tempDirectory, SettingsMsg.PreviewTruncatedInspectText, detected);
            });
            if (request == previewGeneration && ReferenceEquals(TopLevel.GetTopLevel(previewButton), owner))
                previewResult.Text = result;
        };
        // "auto": Open terminal opens Windows Terminal when installed, else PowerShell 7, else Windows PowerShell; the command
        // line runs cmd.exe directly (H-19).
        // l10n: technical (tokens of the settings, which are the names of programs)
        string[] shells = OperatingSystem.IsWindows() ? ["auto", "cmd", "powershell", "pwsh", "wt"] : ["posix"];
        var shell = new TokenBox(shells.Select(token => (token, SettingsTokens.ShellName(token)))) { Token = s.Terminal.Shell, MinWidth = 220 };
        var userCommandsEditor = new UserCommandsEditor(s.UserCommands, previewFolder, readOnly: vm.Services.SettingsReadOnly,
            jobs: vm.Services.Jobs);
        var associationsEditor = new AssociationsEditor(s.Associations, filtersEditor.Snapshot, previewFolder,
            readOnly: vm.Services.SettingsReadOnly, jobs: vm.Services.Jobs);
        // Each box with its own explanation right below it.
        AddPage(SettingsPage.Tools, SettingsMsg.ToolsPageText, Form((SettingsMsg.EditorProgramLabel(), editorExe), ("", browseEditor), ("", browseStatus),
            (SettingsMsg.EditorArguments, editorArgs),
            (SettingsMsg.AddArgumentToken, DialogLayout.Actions(tokens, addToken)),
            (SettingsMsg.PreviewFileLabel, previewFile), ("", previewButton), ("", previewResult),
            ("", editorShellMode),
            ("", Note(SettingsMsg.BatchShellNote)),
            ("", Note(SettingsMsg.ArgumentsNote)), (SettingsMsg.CommandLineShell, shell), ("", userCommandsEditor.View),
            ("", associationsEditor.View),
            ("", Note(SettingsMsg.AssociationsNote()))));

        // ---- Columns
        var columnsEditor = new ColumnProfilesEditor(vm.Services.Columns, readOnly: vm.Services.SettingsReadOnly);
        if (columnProfile is { } profile) columnsEditor.SelectProfile(profile);
        AddPage(SettingsPage.Columns, SettingsMsg.ColumnsPageText, columnsEditor.View);

        // ---- Keyboard
        // l10n: technical (names of font families)
        var bindings = new TextBox
        {
            AcceptsReturn = true,
            MinHeight = 160,
            FontFamily = new FontFamily("Cascadia Mono,Consolas,monospace"),
            Text = BindingLines(s.KeyBindings),
            PlaceholderText = SettingsMsg.BindingsPlaceholder(),
        };
        var reference = new TextBlock { Text = SettingsMsg.KeyboardNote(), Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap };
        var chooseShortcut = new Button { Content = SettingsMsg.FindChangeShortcut };
        var shortcutStatus = Note(SettingsMsg.ShortcutsSavedWithOk);
        var contextPreview = new TextBlock { Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 620 };
        Avalonia.Automation.AutomationProperties.SetName(contextPreview, SettingsMsg.ContextPreviewName);
        void UpdateContextPreview()
        {
            var draft = ParseBindings(bindings.Text, vm.Services.Commands, out var parseError);
            if (parseError is not null) { contextPreview.Text = parseError; return; }
            var map = new Keymap(vm.Services.Commands, draft);
            if (map.Conflicts.Count > 0)
            {
                contextPreview.Text = SettingsMsg.ShortcutConflicts(Fmt.Sentences([.. map.Conflicts]));
                return;
            }
            var overlaps = vm.Services.Commands.All
                .Where(def => def.Context is CommandContext.Find or CommandContext.FindCriteria or CommandContext.FindResults)
                .SelectMany(def => map.GetChords(def.Id).Select(chord => (def, chord)))
                .SelectMany(use => map.Uses(use.chord)
                    .Where(other => other.Context == CommandContext.Panel)
                    .Select(other => (use.chord, use.def, other)))
                .Distinct()
                .Select(use => SettingsMsg.ShortcutInTwoContextsText(use.def.Context, use.chord, use.def.ShownTitle, use.other.ShownTitle))
                .ToArray();
            contextPreview.Text = overlaps.Length == 0 ? SettingsMsg.NoShortcutsOverlap
                : Fmt.Sentences([SettingsMsg.ShortcutsOverlapText, .. overlaps]);
        }
        bindings.TextChanged += (_, _) => UpdateContextPreview();
        UpdateContextPreview();
        chooseShortcut.Click += async (_, _) =>
        {
            var draft = ParseBindings(bindings.Text, vm.Services.Commands, out var parseError);
            if (parseError is not null)
            {
                shortcutStatus.Text = SettingsMsg.FixBindingsFirst(parseError);
                Avalonia.Automation.AutomationProperties.SetHelpText(bindings, parseError);
                bindings.Focus();
                return;
            }
            string? selected = null;
            while (true)
            {
                var keymap = new Keymap(vm.Services.Commands, draft);
                var entries = vm.Services.Commands.All
                    .Where(def => vm.AdvertisesEfsCommand(def.Id) && !def.Id.StartsWith(CommandIds.BookmarkSetPrefix, StringComparison.Ordinal)
                        && !def.Id.StartsWith(CommandIds.BookmarkGoPrefix, StringComparison.Ordinal)
                        && !def.Id.StartsWith(CommandIds.BookmarkTargetPrefix, StringComparison.Ordinal)
                        && !def.Id.StartsWith(CommandIds.ColumnProfilePrefix, StringComparison.Ordinal))
                    .Select(def => new KeyboardHelpEntry(def.Id, def.ShownTitle, def.Category,
                        keymap.GetGestureText(def.Id), def.Description, true, null,
                        def.Context.DisplayName(),
                        def.DefaultGestures.Length == 0 ? ListsMsg.Unbound : KeyNames.DisplayList(def.DefaultGestures))).ToArray();
                var choice = await vm.Dialogs.KeyboardReferenceAsync(entries, selected, remapOnly: true);
                if (choice is null) return;
                selected = choice.CommandId;
                var changed = await vm.CaptureShortcutAsync(choice.CommandId, draft);
                if (changed is not { } result) continue;
                draft = result.Bindings;
                bindings.Text = BindingLines(draft);
                shortcutStatus.Text = Fmt.Sentences(result.Message, SettingsMsg.SaveSettingsToKeepText);
            }
        };
        AddPage(SettingsPage.Keyboard, SettingsMsg.KeyboardPageText,
            Form(("", chooseShortcut), ("", shortcutStatus), ("", reference), (SettingsMsg.CustomBindings, bindings), ("", contextPreview)));

        // ---- Privacy
        var diag = new CheckBox { Content = SettingsMsg.DiagnosticMode, IsChecked = s.DiagnosticMode };
        var updates = new CheckBox { Content = SettingsMsg.CheckUpdates, IsChecked = s.CheckForUpdates };
        // The repeat rule is UpdateCheck.RunScheduledAsync's: only a finished check (an offline one included) is remembered.
        var updateNote = Note(SettingsMsg.UpdatesNote);
        Avalonia.Automation.AutomationProperties.SetHelpText(updates, updateNote.Text);
        bool helper = vm.Services.ShellPictures is not null;
        var shellPictures = new CheckBox
        {
            Content = SettingsMsg.ShellPictures,
            IsChecked = s.ShellPictures,
            IsEnabled = helper,
        };
        if (!helper)
        {
            ToolTip.SetTip(shellPictures, SettingsMsg.NoShellPictureHelper);
            ToolTip.SetShowOnDisabled(shellPictures, true);
            Avalonia.Automation.AutomationProperties.SetHelpText(shellPictures, SettingsMsg.NoShellPictureHelper);
        }
        var shellSlow = new CheckBox
        {
            Content = SettingsMsg.ShellPicturesSlow,
            IsChecked = s.ShellPicturesOnNetworkAndRemovable,
        };
        BindDependentOption(shellPictures, shellSlow, helper, SettingsMsg.ShellPicturesSlowOff, SettingsMsg.NoShellPictureHelper);
        var shellNote = Note(helper ? Fmt.Sentences(SettingsMsg.ShellNeverGetsText, vm.Services.ShellPictures?.DisabledReason) : SettingsMsg.NoShellHelperText);
        var paths = new SelectableTextBlock
        {
            Text = Fmt.Lines(SettingsMsg.SettingsFolderText(PathValue.Local(vm.Services.Paths.SettingsDirectory)),
                SettingsMsg.LocalDataFolderText(PathValue.Local(vm.Services.Paths.LocalDirectory)),
                vm.Services.Paths.IsPortable ? SettingsMsg.PortableModeText : null),
            TextWrapping = TextWrapping.Wrap,
        };
        AddPage(SettingsPage.Privacy, SettingsMsg.PrivacyPageText,
            Form(("", diag), ("", updates), ("", updateNote), ("", shellPictures), ("", shellSlow), ("", shellNote), (SettingsMsg.StorageLabel, paths)));

        var historyEditor = new AnalysisHistorySettingsEditor(vm.Services.AnalysisHistory.Policy, vm.Services.Paths.AnalysisHistoryDirectory,
            () => AnalysisHistoryBrowser.ShowAsync(vm.Services, vm.Dialogs));
        int historyTab = tabs.Items.Count;
        AddPage(SettingsPage.AnalysisHistory, SettingsMsg.AnalysisHistoryPageText, historyEditor.View);

        var error = new TextBlock { Classes = { "error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        Avalonia.Automation.AutomationProperties.SetLiveSetting(error, Avalonia.Automation.AutomationLiveSetting.Assertive);
        // Search the actual labels and explanations in every tab, including tabs not yet selected.
        var search = new TextBox { PlaceholderText = SettingsMsg.SearchSettings, MinWidth = 220, Classes = { "dialogSearch" } };
        Avalonia.Automation.AutomationProperties.SetName(search, SettingsMsg.SearchSettingsName);
        var results = new ListBox
        {
            MaxHeight = 190, IsVisible = false,
            ItemTemplate = new FuncDataTemplate<string>((hit, _) => new TextBlock { Text = hit, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis }),
        };
        Avalonia.Automation.AutomationProperties.SetName(results, SettingsMsg.MatchingSettings);
        var resultHint = new TextBlock { Classes = { "muted", "small" }, IsVisible = false };
        var goToResult = new Button { Content = SettingsMsg.GoToSetting, IsVisible = false };
        var searchEntries = tabs.Items.OfType<TabItem>().SelectMany((tab, index) =>
            (tab.Content as Control)?.GetLogicalDescendants().OfType<Control>()
                .Select(control => (Tab: index, Control: control, Text: control switch
                {
                    SelectableTextBlock selectable => selectable.Text,
                    TextBlock label => label.Text,
                    CheckBox check => check.Content as string,
                    Button button => button.Content as string,
                    _ => Avalonia.Automation.AutomationProperties.GetName(control),
                }))
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Text))
                .Select(entry => new SearchEntry(entry.Tab, entry.Control, entry.Text!))
            ?? []).ToList();
        searchEntries.InsertRange(0, tabs.Items.OfType<TabItem>().Select((tab, index) =>
            new SearchEntry(index, tab, pageTitles[index].ToString())));
        List<SearchEntry> matches = [];
        // Logical descendants include the controls in collapsed advanced editors. A result that
        // points into one of those editors cannot be brought into view until its mode is enabled.
        // Keep the mode switch searchable, then index its fields when the user opens it.
        static bool IsSearchable(Control control) => control.IsVisible &&
            control.GetLogicalAncestors().OfType<Control>().TakeWhile(ancestor => ancestor is not TabItem)
                .All(ancestor => ancestor.IsVisible);
        const int MostMatches = 40;
        void UpdateSearch()
        {
            var terms = (search.Text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            results.IsVisible = resultHint.IsVisible = goToResult.IsVisible = terms.Length > 0;
            // l10n: same-process (search over shown text)
            matches = terms.Length == 0 ? [] : searchEntries
                .Where(entry => IsSearchable(entry.Control) &&
                    terms.All(term => entry.Text.Contains(term, StringComparison.CurrentCultureIgnoreCase)))
                .Take(MostMatches).ToList();
            results.ItemsSource = matches.Select(entry => entry.Control is TabItem ? SettingsMsg.OpenPage(pageTitles[entry.Tab])
                : Fmt.Parts(pageTitles[entry.Tab], LocalizedText.Rendered(entry.Text)).ToString()).ToArray();
            results.SelectedIndex = matches.Count > 0 ? 0 : -1;
            resultHint.Text = matches.Count == 0 ? SettingsMsg.NoSettingsMatch :
                matches.Count == MostMatches ? SettingsMsg.FirstMatchesShown(MostMatches) : SettingsMsg.SettingsFound(matches.Count);
            goToResult.IsEnabled = matches.Count > 0;
        }
        // Switching a structured/advanced editor changes which search hits can actually be
        // reached. Refresh an active query as soon as those panes change visibility.
        foreach (var control in searchEntries.SelectMany(entry =>
                     new[] { entry.Control }.Concat(entry.Control.GetLogicalAncestors().OfType<Control>()
                         .TakeWhile(ancestor => ancestor is not TabItem))).Distinct())
            control.PropertyChanged += (_, change) =>
            {
                if (change.Property == Control.IsVisibleProperty && !string.IsNullOrWhiteSpace(search.Text))
                    UpdateSearch();
            };
        void GoToSetting()
        {
            int index = results.SelectedIndex;
            if (index < 0 || index >= matches.Count) return;
            var entry = matches[index];
            if (!IsSearchable(entry.Control)) { UpdateSearch(); return; }
            tabs.SelectedIndex = entry.Tab;
            Dispatcher.UIThread.Post(() =>
            {
                if (TopLevel.GetTopLevel(entry.Control) is null) return;
                entry.Control.BringIntoView();
                if (entry.Control.Focusable && entry.Control.IsEffectivelyEnabled) entry.Control.Focus();
            }, DispatcherPriority.Loaded);
        }
        search.TextChanged += (_, _) => UpdateSearch();
        search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            // Search never silently activates Settings' default OK button, even for no matches.
            e.Handled = true;
            if (matches.Count > 0) GoToSetting();
        };
        results.DoubleTapped += (_, _) => GoToSetting();
        goToResult.Click += (_, _) => GoToSetting();
        var body = new StackPanel { Spacing = 6, Children = { search, results, resultHint, goToResult, tabs } };
        // Opened for one page (the file list's header menu: Columns): that tab, and the keyboard in it.
        Control initialFocus = search;
        if (startPage is { } wanted && tabs.Items.OfType<TabItem>().FirstOrDefault(tab => tab.Tag is SettingsPage page && page == wanted) is { } start)
        {
            tabs.SelectedItem = start;
            if (ReferenceEquals(start.Content, columnsEditor.View)) initialFocus = columnsEditor.InitialFocus;
            if (atLanguage && language is not null) initialFocus = language.List;
        }
        var closer = new DialogCloser();
        Func<bool>? hasDraftChanges = null;
        var settingsActions = new WrapPanel();
        if (OperatingSystem.IsWindows())
        {
            var transfer = new Button { Content = SettingsMsg.CopyBetweenSessions, Margin = new Thickness(0, 0, 6, 4) };
            transfer.Click += async (_, _) =>
            {
                if (await AppearanceTransferDialog.ShowAsync(vm, hasDraftChanges?.Invoke() == true))
                    closer.Close("appearance transferred");
            };
            settingsActions.Children.Add(transfer);
        }
        if (!vm.ImportReadOnly)
        {
            var import = SettingsImportDialog.CreateButton(async (source, button) =>
            {
                button.IsEnabled = false;
                try
                {
                    if (await SettingsImportDialog.ShowAsync(vm, source, button, () => hasDraftChanges?.Invoke() == true) is not { } result) return;
                    if (result.Preferences > 0) closer.Close("settings imported");
                    await SettingsImportDialog.ShowResultAsync(vm, result);
                }
                finally { button.IsEnabled = true; }
            });
            import.Margin = new Thickness(0, 0, 0, 4);
            settingsActions.Children.Add(import);
        }
        if (settingsActions.Children.Count > 0) body.Children.Insert(0, settingsActions);
        if (vm.Services.SettingsReadOnly)
        {
            // Keep tabs, scrolling and text selection usable while preventing edits and preview side effects.
            foreach (var tab in tabs.Items.OfType<TabItem>())
                if (tab.Content is Control page)
                    foreach (var control in page.GetLogicalDescendants().OfType<Control>())
                        if (control is TextBox textBox) textBox.IsReadOnly = true;
                        else if (control is Button or ComboBox or CheckBox or NumericUpDown) control.IsEnabled = false;
            var reason = ProcessAuthority.IsElevatedOrRoot
                ? ElevatedReadOnlyReason(OperatingSystem.IsWindows())
                : vm.Services.SettingsStatus switch
            {
                StateLoadStatus.NewerSchemaReadOnly => SettingsMsg.SettingsOfNewerFileCatText,
                StateLoadStatus.OversizedReadOnly => SettingsMsg.SettingsTooLargeText,
                _ => SettingsMsg.SettingsUnreadableText,
            };
            body.Children.Insert(0, new TextBlock { Text = reason, Classes = { "warning" }, TextWrapping = TextWrapping.Wrap });
            await vm.Dialogs.ShowCustomAsync(SettingsMsg.SettingsReadOnlyTitle, body,
                [new DialogButton(DialogContractsMsg.Close, "close", IsDefault: true, IsCancel: true)],
                initialFocus: initialFocus, closer: closer,
                behavior: new DialogBehavior { DismissOnBackdrop = false, AlignTop = true });
            return;
        }

        string originalExecutable = editorExe.Text ?? "", originalArguments = editorArgs.Text ?? "";
        var parsedBindings = s.KeyBindings;
        var parsedFilters = s.SavedFilters;
        var parsedCommands = s.UserCommands;
        var parsedAssociations = s.Associations;
        var parsedArguments = s.Editor?.Arguments ?? [EditorArguments];
        string parsedExecutable = s.Editor?.Executable ?? "";
        bool Fail(LocalizedText fieldName, LocalizedText message, Control field, int page)
        {
            error.Text = Fmt.LabelValue(fieldName, message);
            error.IsVisible = true;
            Avalonia.Automation.AutomationProperties.SetHelpText(field, error.Text);
            tabs.SelectedIndex = page;
            var owner = TopLevel.GetTopLevel(tabs);
            var previousFocus = owner?.FocusManager?.GetFocusedElement();
            Dispatcher.UIThread.Post(() =>
            {
                if (owner is not null && ReferenceEquals(TopLevel.GetTopLevel(field), owner) &&
                    ReferenceEquals(owner.FocusManager?.GetFocusedElement(), previousFocus) &&
                    field.IsEffectivelyVisible && field.IsEffectivelyEnabled)
                    field.Focus();
            }, DispatcherPriority.Input);
            return false;
        }
        bool Validate()
        {
            // Each attempt starts from the captured structured values; reverting an edit after an error cannot reuse stale parsed data.
            parsedArguments = s.Editor?.Arguments ?? [EditorArguments];
            parsedExecutable = s.Editor?.Executable ?? "";
            error.IsVisible = false;
            if (!appearanceEditor.TryGet(out var appearanceError, out var appearanceField))
                return Fail(SettingsMsg.AppearancePageText, appearanceError, appearanceField, 0);
            if (!historyEditor.TryGet(out _, out var historyError, out var historyField))
                return Fail(SettingsMsg.AnalysisHistoryPageText, historyError!, historyField, historyTab);
            foreach (var field in new[] { bindings, editorExe, editorArgs })
                Avalonia.Automation.AutomationProperties.SetHelpText(field, null);
            parsedBindings = ParseBindings(bindings.Text, vm.Services.Commands, out var bindingError);
            if (bindingError is not null) return Fail(SettingsMsg.CustomBindingsText, bindingError, bindings, 4);
            var bindingConflicts = new Keymap(vm.Services.Commands, parsedBindings).Conflicts;
            if (bindingConflicts.Count > 0) return Fail(SettingsMsg.CustomBindingsText, Fmt.Sentences([.. bindingConflicts]), bindings, 4);
            if (!filtersEditor.TryGet(out parsedFilters, out var filterError, out var filterField))
                return Fail(SettingsMsg.SavedFiltersText, filterError!, filterField, 1);
            if (editorExe.Text != originalExecutable && !ToolTextGrammar.TryParseField(editorExe.Text, out parsedExecutable, out var executableError))
                return Fail(SettingsMsg.EditorProgramText, executableError!, editorExe, 2);
            if (editorArgs.Text != originalArguments && !ToolTextGrammar.TryParseArguments(editorArgs.Text, out parsedArguments, out var argumentError))
                return Fail(SettingsMsg.EditorArgumentsText, argumentError!, editorArgs, 2);
            if (!userCommandsEditor.TryGet(out parsedCommands, out var commandError, out var commandField))
                return Fail(SettingsMsg.UserCommandsText, commandError!, commandField, 2);
            if (!associationsEditor.TryGet(out parsedAssociations, out var associationError, out var associationField))
                return Fail(SettingsMsg.AssociationsText, associationError!, associationField, 2);
            return true;
        }
        bool reviewingDismissal = false;
        bool HasDraftChanges()
        {
            if (!historyEditor.TryGet(out var proposedHistory, out _, out _) || proposedHistory != vm.Services.AnalysisHistory.Policy) return true;
            // Compare values that OK would save, not navigation, search, or sample preview fields.
            if (language is { IsChanged: true } || appearanceEditor.HasChanges ||
                (animations.IsChecked == true) != s.ThemeAnimations ||
                (double)(fontSize.Value ?? 13) != s.FontSize ||
                ReadabilityPolicy.ContentSize((double)(contentFontSize.Value ?? 13)) != ReadabilityPolicy.ContentSize(s.ContentFontSize) ||
                (density.SelectedIndex == 1 ? "Comfortable" : "Compact") != s.RowDensity ||
                (dateFormat.Token ?? SettingsTokens.RegionalDateFormat) != s.DateFormat ||
                (keyBar.IsChecked == true) != s.ShowFunctionKeyBar ||
                (toolbar.IsChecked == true) != s.ShowToolbar ||
                (classicToolbar.IsChecked == true) != s.ClassicToolbar ||
                (allPlaces.IsChecked != true) != s.CompactPlaces ||
                (driveButtons.IsChecked == true) != s.ShowDriveButtons ||
                (cmdLine.IsChecked == true) != s.ShowCommandLine ||
                (hidden.IsChecked == true) != s.ShowHidden ||
                (natural.IsChecked == true) != s.NaturalSort ||
                (dirsFirst.IsChecked == true) != s.DirectoriesFirst ||
                (confirmRecycle.IsChecked == true) != s.ConfirmRecycle ||
                (sizeOnSpace.IsChecked == true) != s.SizeFolderOnSpace ||
                (sizeSlow.IsChecked == true) != s.SizeFolderOnSlowLocations ||
                (anywhere.IsChecked == true) != s.QuickSearchMatchAnywhere ||
                (quickFilter.IsChecked == true) != s.QuickSearchHidesNonmatchingItems ||
                (single.IsChecked == true) != s.SingleInstance ||
                (awake.IsChecked == true) != s.KeepAwakeDuringJobs ||
                (verify.SelectedIndex == 1 ? "ReadBack" : "Native") != s.DefaultVerify ||
                (int)(verifyUpTo.Value ?? 256) != s.VerifyAutomaticallyUpToMiB ||
                (editorExe.Text ?? "") != originalExecutable ||
                (editorArgs.Text ?? "") != originalArguments ||
                (editorShellMode.IsChecked == true) != (s.Editor?.ShellMode ?? false) ||
                (shell.Token ?? s.Terminal.Shell) != s.Terminal.Shell ||
                bindings.Text != BindingLines(s.KeyBindings) ||
                (diag.IsChecked == true) != s.DiagnosticMode ||
                (updates.IsChecked == true) != s.CheckForUpdates ||
                (shellPictures.IsChecked == true) != s.ShellPictures ||
                (shellSlow.IsChecked == true) != s.ShellPicturesOnNetworkAndRemovable ||
                columnsEditor.HasChanges()) return true;

            // Invalid edits are still draft changes; a valid edit is compared to the saved model.
            return !filtersEditor.TryGet(out var filters, out _, out _) ||
                JsonSerializer.Serialize(filters) != JsonSerializer.Serialize(s.SavedFilters) ||
                !userCommandsEditor.TryGet(out var commands, out _, out _) ||
                JsonSerializer.Serialize(commands) != JsonSerializer.Serialize(s.UserCommands) ||
                !associationsEditor.TryGet(out var associations, out _, out _) ||
                JsonSerializer.Serialize(associations) != JsonSerializer.Serialize(s.Associations);
        }
        hasDraftChanges = HasDraftChanges;
        async void ReviewImplicitDismissal()
        {
            if (reviewingDismissal) return;
            if (!HasDraftChanges())
            {
                closer.Close("cancel");
                return;
            }
            reviewingDismissal = true;
            try
            {
                if (await vm.Dialogs.ConfirmAsync(SettingsMsg.CloseSettingsTitle, SettingsMsg.CloseSettingsQuestion,
                    confirmText: SettingsMsg.DiscardDraft, danger: true, cancelText: DialogContractsMsg.KeepEditing))
                    closer.Close("cancel");
            }
            finally { reviewingDismissal = false; }
        }
        var r = await vm.Dialogs.ShowCustomAsync(SettingsMsg.SettingsTitle, body,
            [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(DialogContractsMsg.Ok, "ok", IsDefault: true) { Validate = Validate }],
            initialFocus: initialFocus,
            closer: closer, pinnedReview: error, behavior: new DialogBehavior
            {
                DismissOnBackdrop = false,
                AlignTop = true,
                OnImplicitDismiss = ReviewImplicitDismissal,
            });
        if (r as string != "ok")
        {
            appearanceEditor.Restore();
            return;
        }

        if (historyEditor.TryGet(out var historyPolicy, out _, out _) && historyPolicy != vm.Services.AnalysisHistory.Policy)
        {
            try { await vm.Services.AnalysisHistory.ReviewAndApplyAsync(vm.Dialogs, historyPolicy); }
            catch (Exception historyError) when (historyError is IOException or InvalidOperationException or ArgumentException)
            {
                appearanceEditor.Restore();
                await vm.Dialogs.ShowCustomAsync(SettingsMsg.HistoryPolicyKept, new TextBlock { Text = ErrorText.ForPeople(historyError), TextWrapping = TextWrapping.Wrap },
                    [new DialogButton(DialogContractsMsg.Close, false, IsDefault: true, IsCancel: true)]);
                return;
            }
        }

        appearanceEditor.ApplyTo(s);
        s.ThemeAnimations = animations.IsChecked == true;
        s.FontSize = (double)(fontSize.Value ?? 13);
        s.ContentFontSize = ReadabilityPolicy.ContentSize((double)(contentFontSize.Value ?? 13));
        s.RowDensity = density.SelectedIndex == 1 ? "Comfortable" : "Compact";
        s.DateFormat = dateFormat.Token ?? SettingsTokens.RegionalDateFormat;
        s.ShowFunctionKeyBar = keyBar.IsChecked == true;
        s.ShowToolbar = toolbar.IsChecked == true;
        s.ClassicToolbar = classicToolbar.IsChecked == true;
        s.CompactPlaces = allPlaces.IsChecked != true;
        s.ShowDriveButtons = driveButtons.IsChecked == true;
        s.ShowCommandLine = cmdLine.IsChecked == true;
        s.ShowHidden = hidden.IsChecked == true;
        s.NaturalSort = natural.IsChecked == true;
        s.DirectoriesFirst = dirsFirst.IsChecked == true;
        s.ConfirmRecycle = confirmRecycle.IsChecked == true;
        s.SizeFolderOnSpace = sizeOnSpace.IsChecked == true;
        s.SizeFolderOnSlowLocations = sizeSlow.IsChecked == true;
        s.QuickSearchMatchAnywhere = anywhere.IsChecked == true;
        s.QuickSearchHidesNonmatchingItems = quickFilter.IsChecked == true;
        s.SingleInstance = single.IsChecked == true;
        s.KeepAwakeDuringJobs = awake.IsChecked == true;
        s.DefaultVerify = verify.SelectedIndex == 1 ? "ReadBack" : "Native";
        int upTo = (int)(verifyUpTo.Value ?? 256);
        bool thresholdChanged = upTo != s.VerifyAutomaticallyUpToMiB;
        s.VerifyAutomaticallyUpToMiB = upTo;
        s.SavedFilters = parsedFilters;
        if (editorExe.Text != originalExecutable || editorArgs.Text != originalArguments ||
            (editorShellMode.IsChecked == true) != (s.Editor?.ShellMode ?? false))
        {
            var previous = s.Editor;
            s.Editor = string.IsNullOrWhiteSpace(parsedExecutable) ? null : new ToolDefinition
            {
                Name = previous?.Name ?? Path.GetFileNameWithoutExtension(parsedExecutable),
                Executable = parsedExecutable,
                Arguments = [.. parsedArguments],
                WorkingDirectory = previous?.WorkingDirectory ?? "{dir}",
                ShellMode = editorShellMode.IsChecked == true,
                Hotkey = previous?.Hotkey,
                Intent = previous?.Intent,
                Mask = previous?.Mask,
                Children = previous?.Children,
            };
        }
        s.Terminal.Shell = shell.Token ?? s.Terminal.Shell;
        s.UserCommands = parsedCommands;
        s.Associations = parsedAssociations;
        s.KeyBindings = parsedBindings;
        s.DiagnosticMode = diag.IsChecked == true;
        s.CheckForUpdates = updates.IsChecked == true;
        s.ShellPictures = shellPictures.IsChecked == true;
        s.ShellPicturesOnNetworkAndRemovable = shellSlow.IsChecked == true;
        columnsEditor.Apply();
        vm.ApplySettings();
        // Rows beside checksums show "not checked" or a result according to the new size.
        if (thresholdChanged) vm.Services.Metadata.Invalidate();
        // Last, because the question whether FileCat should start again now stands over a finished dialog.
        if (language is { IsChanged: true } && vm.TrySaveLanguageChoice(edit => edit.Language = language.Choice))
            await vm.FollowLanguageChoiceAsync(language.Choice);
    }

    private static IEnumerable<(string Label, Control Control)> RowsOf(SettingsLanguageRow? language) =>
        language is null ? [] : [(MainViewModel.LanguageLabel, language.List), ("", language.Note)];

    private static Control Form(params (string Label, Control Control)[] rows) => new DialogForm(rows) { Margin = new Thickness(8) };

    /// <summary>Keep the subordinate draft choice while its parent is off, and explain why it is unavailable.</summary>
    internal static void BindDependentOption(CheckBox parent, CheckBox child, bool supported,
        [DisplayText] string parentReason, [DisplayText] string? unsupportedReason = null)
    {
        child.Margin = new Thickness(20, 0, 0, 0);
        ToolTip.SetShowOnDisabled(child, true);
        void Update()
        {
            child.IsEnabled = supported && parent.IsChecked == true;
            string help = !supported ? unsupportedReason ?? SettingsMsg.OptionUnavailable
                : parent.IsChecked == true ? SettingsMsg.AdditionalOption(parent.Content as string ?? string.Empty)
                : parentReason;
            ToolTip.SetTip(child, help);
            Avalonia.Automation.AutomationProperties.SetHelpText(child, help);
        }
        parent.IsCheckedChanged += (_, _) => Update();
        Update();
    }

    /// <summary>"name = mask" lines; every mask must parse, including references between saved filters.</summary>
    internal static List<SavedFilter> ParseSavedFilters(string? text, out SavedFilterProblem? problem)
    {
        problem = null;
        var list = new List<SavedFilter>();
        foreach (var raw in (text ?? string.Empty).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int eq = line.IndexOf('=');
            var name = eq > 0 ? line[..eq].Trim() : string.Empty;
            if (name.Length == 0 || name.AsSpan().IndexOfAny(RefusedInFilterNames) >= 0)
            {
                problem = new(SettingsMsg.FilterLineInvalidText(line), FilterDefinitionField.Name, name);
                return list;
            }
            if (list.Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                problem = new(SettingsMsg.FilterDefinedTwiceText(name), FilterDefinitionField.Name, name);
                return list;
            }
            list.Add(new SavedFilter { Name = name, Mask = line[(eq + 1)..].Trim() });
        }
        string? Resolve(string n) => list.FirstOrDefault(f => string.Equals(f.Name, n, StringComparison.OrdinalIgnoreCase))?.Mask;
        foreach (var f in list)
        {
            if (!Core.Selection.Mask.TryParse(f.Mask, Resolve, out _, out var maskError))
            {
                problem = new(SettingsMsg.FilterInvalidText(f.Name, maskError!), FilterDefinitionField.Mask, f.Name);
                return list;
            }
        }
        return list;
    }

    private static TextBlock Note([DisplayText] string text) => new() { Text = text, Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };

    /// <summary>The Custom bindings box: on each line a command's ID, "=" and its shortcuts by the names that keys have for people.</summary>
    internal static string BindingLines(IReadOnlyDictionary<string, string[]> bindings) =>
        string.Join(Environment.NewLine, bindings.Select(binding => $"{binding.Key} = {KeyNames.DisplayList(binding.Value)}"));

    /// <summary>
    /// Reads the Custom bindings box, with the names that it shows or with those that a settings file may have, into what the
    /// settings store: each shortcut's invariant form.
    /// </summary>
    internal static Dictionary<string, string[]> ParseBindings(string? text, CommandRegistry registry, out LocalizedText? error)
    {
        error = null;
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var raw in (text ?? string.Empty).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0)
            {
                error = SettingsMsg.BindingLineInvalidText(line);
                return result;
            }
            var id = line[..eq].Trim();
            if (registry.Get(id) is null)
            {
                error = SettingsMsg.UnknownCommandIdText(id);
                return result;
            }
            var gestures = new List<string>();
            foreach (var g in KeyNames.SplitDisplay(line[(eq + 1)..]))
            {
                if (!KeyNames.TryParseDisplay(g, out var chord))
                {
                    error = SettingsMsg.NotKeyCombinationText(g);
                    return result;
                }
                gestures.Add(chord.ToInvariantString());
            }
            result[id] = [.. gestures];
        }
        return result;
    }
}
