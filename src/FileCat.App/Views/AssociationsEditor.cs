using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.Core.Localization;
using FileCat.Core.Selection;
using FileCat.Core.State;
using FileCat.Core.Jobs;
using FileCat.Core.Tools;

namespace FileCat.App.Views;

/// <summary>Ordered, lossless Settings draft for first-match file associations.</summary>
internal sealed class AssociationsEditor
{
    private sealed class Entry(ToolDefinition tool)
    {
        public ToolDefinition Tool { get; } = tool;
        public string ArgumentsText { get; set; } = ToolTextGrammar.FormatArguments(tool.Arguments);
    }

    private readonly List<Entry> _draft;
    private readonly Func<IReadOnlyList<SavedFilter>> _savedFilters;
    private readonly ListBox _list = new() { Height = 160 };
    private readonly TextBox _name = new() { PlaceholderText = SettingsMsg.NewAssociation };
    private readonly TextBox _mask = new();
    private readonly TokenBox _intent = new(SettingsTokens.AssociationActions) { MinWidth = 140 };
    private readonly TextBox _program = new();
    private readonly TextBox _arguments = new();
    private readonly TextBox _directory = new();
    private readonly TextBox _hotkey = new();
    private readonly CheckBox _shell = new() { Content = SettingsMsg.AllowAssociationShell };
    private readonly CheckBox _advanced = new() { Content = SettingsMsg.EditAssociationsAsText };
    // l10n: technical (names of font families)
    private readonly TextBox _raw = new() { AcceptsReturn = true, MinHeight = 120, FontFamily = new FontFamily("Cascadia Mono,Consolas,monospace") };
    private readonly TextBlock _rawError = new() { Classes = { "error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button _duplicate = new() { Content = SettingsMsg.DuplicateAssociation };
    private readonly Button _remove = new() { Content = SettingsMsg.RemoveAssociation };
    private readonly Button _up = new() { Content = SettingsMsg.MoveAssociationUp };
    private readonly Button _down = new() { Content = SettingsMsg.MoveAssociationDown };
    private readonly StackPanel _structured = new() { Spacing = 6 };
    private readonly StackPanel _rawPanel = new() { Spacing = 6, IsVisible = false };
    private readonly TextBlock _structuredError = new() { Classes = { "error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly ToolInvocationPreview _invocation;
    private Action? _retirePreview;
    private bool _updating;
    /// <summary>Settings that cannot be saved (read-only): the associations can be looked through, not changed.</summary>
    private readonly bool _readOnly;

    public AssociationsEditor(IEnumerable<ToolDefinition> associations, Func<IReadOnlyList<SavedFilter>> savedFilters, string sampleFolder,
        bool readOnly = false, JobManager? jobs = null)
    {
        _readOnly = readOnly;
        _savedFilters = savedFilters;
        _draft = Clone(associations).Select(t => new Entry(t)).ToList();
        _invocation = new ToolInvocationPreview(PreviewedTool.Association, _arguments, SnapshotInvocation, sampleFolder);
        AutomationProperties.SetName(_list, SettingsMsg.AssociationListName);
        AutomationProperties.SetName(_name, SettingsMsg.AssociationNameBox);
        AutomationProperties.SetName(_mask, SettingsMsg.AssociationMaskBox);
        AutomationProperties.SetName(_intent, SettingsMsg.AssociationActionBox);
        AutomationProperties.SetName(_program, SettingsMsg.AssociationProgramBox);
        AutomationProperties.SetName(_arguments, SettingsMsg.AssociationArgumentsBox);
        AutomationProperties.SetName(_directory, SettingsMsg.AssociationDirectoryBox);
        AutomationProperties.SetName(_hotkey, SettingsMsg.AssociationShortcutBox);
        AutomationProperties.SetName(_raw, SettingsMsg.AssociationsTextBox);
        _raw.Text = Associations.Format(_draft.Select(e => e.Tool), CurrentResolver());
        _raw.TextChanged += (_, _) => { _rawError.IsVisible = false; _retirePreview?.Invoke(); };
        _list.SelectionChanged += (_, _) => { if (!_updating) ShowSelected(); };
        foreach (var field in new[] { _name, _mask, _program, _arguments, _directory, _hotkey })
            field.TextChanged += (_, _) => UpdateSelected();
        _intent.SelectionChanged += (_, _) => UpdateSelected();
        _shell.IsCheckedChanged += (_, _) => UpdateSelected();

        var add = new Button { Content = SettingsMsg.AddAssociation };
        add.Click += (_, _) =>
        {
            _draft.Add(new Entry(new ToolDefinition
            {
                Name = string.Empty, Mask = "*.txt", Intent = Associations.View,
                Arguments = ["{file}"],
            }));
            Refresh(_draft.Count - 1);
            _name.Focus();
        };
        _duplicate.Click += (_, _) =>
        {
            if (Selected is not { } entry) return;
            _draft.Insert(_list.SelectedIndex + 1, new Entry(Clone([entry.Tool])[0]));
            Refresh(_list.SelectedIndex + 1);
            _mask.Focus();
        };
        _remove.Click += (_, _) =>
        {
            int index = _list.SelectedIndex;
            if (index < 0) return;
            _draft.RemoveAt(index);
            Refresh(Math.Min(index, _draft.Count - 1));
        };
        _up.Click += (_, _) => Move(-1);
        _down.Click += (_, _) => Move(1);
        _structured.Children.Add(new TextBlock { Text = SettingsMsg.AssociationOrderNote, TextWrapping = TextWrapping.Wrap });
        _structured.Children.Add(_structuredError);
        _structured.Children.Add(_list);
        _structured.Children.Add(DialogLayout.Actions(add, _duplicate, _remove, _up, _down));
        _structured.Children.Add(Field(SettingsMsg.NameField, _name));
        _structured.Children.Add(Field(SettingsMsg.MaskField, _mask));
        _structured.Children.Add(Field(SettingsMsg.ActionField, _intent));
        _structured.Children.Add(Field(SettingsMsg.ProgramField, _program));
        var browse = new Button { Content = SettingsMsg.BrowseForAssociationProgram };
        var browseError = new TextBlock { Classes = { "error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        browse.Click += async (_, _) =>
        {
            var owner = TopLevel.GetTopLevel(browse);
            if (owner is null) return;
            try
            {
                var picked = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = SettingsMsg.ChooseAssociationProgram, AllowMultiple = false,
                });
                if (!ReferenceEquals(TopLevel.GetTopLevel(browse), owner) || picked.Count == 0) return;
                if (picked[0].TryGetLocalPath() is { } path && Path.IsPathFullyQualified(path))
                {
                    _program.Text = path;
                    browseError.IsVisible = false;
                }
                else
                {
                    browseError.Text = SettingsMsg.ChooseLocalProgram;
                    browseError.IsVisible = true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                browseError.Text = SettingsMsg.ProgramPickerFailed(ErrorText.ForPeople(ex));
                browseError.IsVisible = true;
            }
        };
        _structured.Children.Add(browse);
        _structured.Children.Add(browseError);
        _structured.Children.Add(Field(SettingsMsg.ArgumentsField, _arguments));
        _structured.Children.Add(_invocation.View);
        _structured.Children.Add(Field(SettingsMsg.DirectoryField, _directory));
        _structured.Children.Add(Field(SettingsMsg.ShortcutField, _hotkey));
        _structured.Children.Add(_shell);
        _structured.Children.Add(new TextBlock { Text = SettingsMsg.InterpretedNamesNote, TextWrapping = TextWrapping.Wrap, Classes = { "muted", "small" } });

        var sample = new TextBox { Text = SettingsMsg.SampleName(".txt") };
        AutomationProperties.SetName(sample, SettingsMsg.SampleNameBox);
        var action = new TokenBox(SettingsTokens.AssociationActions) { SelectedIndex = 0, MinWidth = 140 };
        AutomationProperties.SetName(action, SettingsMsg.SampleActionBox);
        var preview = new SelectableTextBlock { Text = SettingsMsg.FirstMatchHint, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(preview, SettingsMsg.FirstMatchName);
        sample.TextChanged += (_, _) => _retirePreview?.Invoke();
        action.SelectionChanged += (_, _) => _retirePreview?.Invoke();
        var previewButton = new Button { Content = SettingsMsg.PreviewFirstMatch };
        previewButton.Click += (_, _) =>
        {
            if (!TryGet(out var definitions, out var error, out _))
            {
                preview.Text = SettingsMsg.FixAssociationFirst(error!);
                return;
            }
            string name = Path.GetFileName(sample.Text ?? string.Empty);
            if (string.IsNullOrWhiteSpace(name))
            {
                preview.Text = SettingsMsg.EnterSampleName;
                return;
            }
            string intent = action.Token ?? Associations.View;
            var actionName = SettingsTokens.NameOf(SettingsTokens.AssociationActions, intent);
            var winner = Associations.Find(definitions, intent, name, CurrentResolver());
            preview.Text = winner is null
                ? SettingsMsg.NoAssociationMatches(name, actionName)
                : Fmt.Lines(SettingsMsg.AssociationWinsText(name, actionName, definitions.IndexOf(winner) + 1, winner.Mask ?? string.Empty),
                    SettingsMsg.PreviewProgramText(PathValue.Local(winner.Executable)),
                    Fmt.LabelValue(SettingsMsg.ArgumentsFieldText, LocalizedText.Of(MessageArg.Text(ToolTextGrammar.FormatArguments(winner.Arguments), 16384))),
                    SettingsMsg.NoProgramStartedText);
        };
        _structured.Children.Add(Field(SettingsMsg.SampleNameField, sample));
        _structured.Children.Add(DialogLayout.Actions(action, previewButton));
        _structured.Children.Add(preview);
        _rawPanel.Children.Add(new TextBlock { Text = SettingsMsg.AssociationsTextNote, TextWrapping = TextWrapping.Wrap });
        _rawPanel.Children.Add(_raw);
        AdvancedTextFileExchange.AddTo(_rawPanel, _raw, DefinitionList.Association, jobs);
        _rawPanel.Children.Add(_rawError);
        _advanced.IsCheckedChanged += (_, _) => SwitchMode();
        View = new StackPanel { Margin = new Thickness(0, 6, 0, 10), Spacing = 6, Children =
        {
            new TextBlock { Text = SettingsMsg.Associations, FontWeight = FontWeight.SemiBold },
            _advanced, _structured, _rawPanel,
        } };
        Refresh(_draft.Count > 0 ? 0 : -1);
        _retirePreview = () => preview.Text = SettingsMsg.FirstMatchOutOfDate;
    }

    public Control View { get; }

    public bool TryGet(out List<ToolDefinition> associations, out LocalizedText? error, out TextBox field)
    {
        foreach (var text in new[] { _name, _mask, _program, _arguments, _directory, _hotkey, _raw })
            AutomationProperties.SetHelpText(text, null);
        field = _advanced.IsChecked == true ? _raw : _mask;
        Func<string, string?> resolve;
        try { resolve = CurrentResolver(); }
        catch (InvalidOperationException ex)
        {
            associations = [];
            error = Fmt.LabelValue(SettingsMsg.SavedFiltersText, ErrorText.ForPeople(ex));
            return false;
        }
        if (_advanced.IsChecked == true)
        {
            associations = Associations.Parse(_raw.Text, resolve, out error);
            return error is null;
        }
        associations = _draft.Select(e => e.Tool).ToList();
        for (int i = 0; i < _draft.Count; i++)
        {
            var entry = _draft[i];
            var tool = entry.Tool;
            LocalizedText? maskError = null;
            if (string.IsNullOrWhiteSpace(tool.Name)) { error = SettingsMsg.AssociationNeedsNameText(i + 1); field = _name; }
            else if (string.IsNullOrWhiteSpace(tool.Mask) || !Mask.TryParse(tool.Mask, resolve, out _, out maskError))
            { error = maskError is null ? SettingsMsg.AssociationNeedsMaskText(i + 1) : SettingsMsg.AssociationMaskWrongText(i + 1, maskError); field = _mask; }
            else if (!Associations.IsIntent(tool.Intent)) { error = SettingsMsg.AssociationNeedsActionText(i + 1); field = _mask; }
            else if (string.IsNullOrWhiteSpace(tool.Executable)) { error = SettingsMsg.AssociationNeedsProgramText(i + 1); field = _program; }
            else if (!ToolTextGrammar.TryParseArguments(entry.ArgumentsText, out var args, out var argumentError))
            { error = SettingsMsg.AssociationArgumentsWrongText(i + 1, argumentError!); field = _arguments; }
            else { tool.Arguments = args; continue; }
            Refresh(i);
            return false;
        }
        error = null;
        return true;
    }

    private Entry? Selected
    {
        get { int i = _list.SelectedIndex; return i >= 0 && i < _draft.Count ? _draft[i] : null; }
    }

    private void UpdateSelected()
    {
        if (_updating || Selected is not { } entry) return;
        _structuredError.IsVisible = false;
        _invocation.Retire();
        var tool = entry.Tool;
        if (_name.Text != (tool.Name ?? string.Empty)) tool.Name = _name.Text ?? string.Empty;
        if (_mask.Text != (tool.Mask ?? string.Empty)) tool.Mask = _mask.Text ?? string.Empty;
        if (_intent.Token is { } intent && intent != tool.Intent) tool.Intent = intent;
        if (_program.Text != (tool.Executable ?? string.Empty)) tool.Executable = _program.Text ?? string.Empty;
        if (_arguments.Text != entry.ArgumentsText) entry.ArgumentsText = _arguments.Text ?? string.Empty;
        if (_directory.Text != (tool.WorkingDirectory ?? string.Empty)) tool.WorkingDirectory = _directory.Text ?? string.Empty;
        if (_hotkey.Text != (tool.Hotkey ?? string.Empty)) tool.Hotkey = string.IsNullOrEmpty(_hotkey.Text) ? null : _hotkey.Text;
        if ((_shell.IsChecked == true) != tool.ShellMode) tool.ShellMode = _shell.IsChecked == true;
        Refresh(_list.SelectedIndex, show: false);
    }

    private void Move(int delta)
    {
        int i = _list.SelectedIndex, j = i + delta;
        if (i < 0 || j < 0 || j >= _draft.Count) return;
        (_draft[i], _draft[j]) = (_draft[j], _draft[i]);
        Refresh(j);
    }

    private void Refresh(int index, bool show = true)
    {
        _updating = true;
        _list.ItemsSource = _draft.Select((e, i) =>
        {
            var action = SettingsTokens.NameOf(SettingsTokens.AssociationActions, e.Tool.Intent);
            string mask = e.Tool.Mask ?? string.Empty;
            return string.IsNullOrWhiteSpace(e.Tool.Name) ? SettingsMsg.NewAssociationRow(i + 1, mask, action)
                : SettingsMsg.AssociationRow(i + 1, mask, action, e.Tool.Name);
        }).ToList();
        _list.SelectedIndex = index >= 0 && _draft.Count > 0 ? Math.Min(index, _draft.Count - 1) : -1;
        _updating = false;
        _retirePreview?.Invoke();
        _invocation.Retire();
        if (show) ShowSelected();
        else RefreshButtons();
    }

    private void ShowSelected()
    {
        _updating = true;
        var entry = Selected;
        var tool = entry?.Tool;
        _name.Text = tool?.Name ?? string.Empty;
        _mask.Text = tool?.Mask ?? string.Empty;
        _intent.Token = tool?.Intent;
        _program.Text = tool?.Executable ?? string.Empty;
        _arguments.Text = entry?.ArgumentsText ?? string.Empty;
        _directory.Text = tool?.WorkingDirectory ?? string.Empty;
        _hotkey.Text = tool?.Hotkey ?? string.Empty;
        _shell.IsChecked = tool?.ShellMode ?? false;
        // Read-only text stays selectable; the action and the shell switch stay off.
        foreach (var control in new Control[] { _name, _mask, _program, _arguments, _directory, _hotkey })
            control.IsEnabled = entry is not null;
        _intent.IsEnabled = _shell.IsEnabled = entry is not null && !_readOnly;
        _updating = false;
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        bool selected = Selected is not null && !_readOnly;
        _duplicate.IsEnabled = _remove.IsEnabled = selected;
        _up.IsEnabled = selected && _list.SelectedIndex > 0;
        _down.IsEnabled = selected && _list.SelectedIndex < _draft.Count - 1;
    }

    private void SwitchMode()
    {
        if (_updating) return;
        if (_advanced.IsChecked == true)
        {
            // Invalid typed arguments must remain in place; switching would otherwise discard them.
            _updating = true;
            _advanced.IsChecked = false;
            _updating = false;
            if (!TryGet(out var definitions, out var error, out var field))
            {
                _structuredError.Text = error;
                _structuredError.IsVisible = true;
                field.Focus();
                return;
            }
            _raw.Text = Associations.Format(definitions, CurrentResolver());
            _updating = true;
            _advanced.IsChecked = true;
            _updating = false;
            _rawError.IsVisible = false;
            _structured.IsVisible = false;
            _rawPanel.IsVisible = true;
        }
        else
        {
            var parsed = Associations.Parse(_raw.Text, CurrentResolver(), out var error);
            if (error is not null)
            {
                _updating = true;
                _advanced.IsChecked = true;
                _updating = false;
                _rawError.Text = error;
                _rawError.IsVisible = true;
                _raw.Focus();
                return;
            }
            _draft.Clear();
            _draft.AddRange(parsed.Select(t => new Entry(t)));
            _rawError.IsVisible = false;
            _structured.IsVisible = true;
            _rawPanel.IsVisible = false;
            Refresh(_draft.Count > 0 ? 0 : -1);
        }
    }

    private static Control Field([DisplayText] string title, Control control) => new StackPanel
    {
        Spacing = 3,
        Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold }, control },
    };

    private static List<ToolDefinition> Clone(IEnumerable<ToolDefinition> associations) =>
        JsonSerializer.Deserialize<List<ToolDefinition>>(JsonSerializer.Serialize(associations)) ?? [];

    private (ToolDefinition? Tool, LocalizedText? Error) SnapshotInvocation()
    {
        if (Selected is not { } entry) return (null, SettingsMsg.SelectAssociationFirstText);
        if (string.IsNullOrWhiteSpace(entry.Tool.Executable)) return (null, SettingsMsg.EnterProgramText);
        if (!ToolTextGrammar.TryParseArguments(entry.ArgumentsText, out var arguments, out var error))
            return (null, Fmt.LabelValue(SettingsMsg.ArgumentsFieldText, error!));
        var tool = Clone([entry.Tool])[0];
        tool.Arguments = arguments;
        return (tool, null);
    }

    private Func<string, string?> CurrentResolver()
    {
        var filters = _savedFilters();
        return name => filters.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))?.Mask;
    }
}
