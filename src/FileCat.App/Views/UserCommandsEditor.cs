using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Core.Jobs;
using FileCat.Core.Tools;

namespace FileCat.App.Views;

/// <summary>A private, ordered draft of F9 commands and their submenu tree.</summary>
internal sealed class UserCommandsEditor
{
    private sealed record Row(ToolDefinition Tool, List<ToolDefinition> Parent, int Index, int Depth);
    private readonly List<ToolDefinition> _draft;
    private readonly Dictionary<ToolDefinition, string> _argumentText = new(ReferenceEqualityComparer.Instance);
    private readonly ListBox _list = new() { Height = 180 };
    private readonly TextBox _name = new() { PlaceholderText = SettingsMsg.NewCommand };
    private readonly TextBox _program = new();
    private readonly TextBox _arguments = new();
    private readonly TextBox _directory = new();
    private readonly TextBox _hotkey = new();
    private readonly CheckBox _shell = new() { Content = SettingsMsg.AllowCommandShell };
    private readonly CheckBox _advanced = new() { Content = SettingsMsg.EditCommandsAsText };
    // l10n: technical (names of font families)
    private readonly TextBox _raw = new() { AcceptsReturn = true, MinHeight = 120, FontFamily = new FontFamily("Cascadia Mono,Consolas,monospace") };
    private readonly TextBlock _error = new() { Classes = { "error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly ToolInvocationPreview _invocation;
    private readonly StackPanel _structured = new() { Spacing = 6 };
    private readonly StackPanel _rawPanel = new() { Spacing = 6, IsVisible = false };
    private readonly Button _duplicate = new() { Content = SettingsMsg.DuplicateCommand };
    private readonly Button _remove = new() { Content = SettingsMsg.RemoveCommand };
    private readonly Button _up = new() { Content = SettingsMsg.MoveCommandUp };
    private readonly Button _down = new() { Content = SettingsMsg.MoveCommandDown };
    private List<Row> _rows = [];
    private bool _updating;
    /// <summary>Settings that cannot be saved (read-only): commands and menus can be looked through, not changed.</summary>
    private readonly bool _readOnly;

    public UserCommandsEditor(IEnumerable<ToolDefinition> commands, string sampleFolder, bool readOnly = false, JobManager? jobs = null)
    {
        _readOnly = readOnly;
        _draft = Clone(commands);
        RememberArguments(_draft);
        _invocation = new ToolInvocationPreview(PreviewedTool.Command, _arguments, SnapshotInvocation, sampleFolder);
        AutomationProperties.SetName(_list, SettingsMsg.CommandListName);
        AutomationProperties.SetName(_name, SettingsMsg.CommandNameBox);
        AutomationProperties.SetName(_program, SettingsMsg.CommandProgramBox);
        AutomationProperties.SetName(_arguments, SettingsMsg.CommandArgumentsBox);
        AutomationProperties.SetName(_directory, SettingsMsg.CommandDirectoryBox);
        AutomationProperties.SetName(_hotkey, SettingsMsg.CommandShortcutBox);
        AutomationProperties.SetName(_raw, SettingsMsg.CommandsTextBox);
        _raw.Text = UserCommandsText.Format(_draft);
        _list.SelectionChanged += (_, _) => { if (!_updating) ShowSelected(); };
        foreach (var field in new[] { _name, _program, _arguments, _directory, _hotkey })
            field.TextChanged += (_, _) => UpdateSelected();
        _shell.IsCheckedChanged += (_, _) => UpdateSelected();

        var add = new Button { Content = SettingsMsg.AddCommand };
        add.Click += (_, _) => Add(new ToolDefinition { Name = string.Empty, Arguments = ["{file}"] });
        var addMenu = new Button { Content = SettingsMsg.AddMenu };
        addMenu.Click += (_, _) => Add(new ToolDefinition { Name = string.Empty, Children = [] });
        _duplicate.Click += (_, _) =>
        {
            if (Selected is not { } row) return;
            var duplicate = Clone([row.Tool])[0];
            duplicate.Name += " " + SettingsMsg.CopyMark;
            row.Parent.Insert(row.Index + 1, duplicate);
            RememberArguments([duplicate]);
            Refresh(duplicate);
            _name.Focus();
            _name.SelectAll();
        };
        _remove.Click += (_, _) =>
        {
            if (Selected is not { } row) return;
            row.Parent.RemoveAt(row.Index);
            Refresh(row.Parent.ElementAtOrDefault(Math.Min(row.Index, row.Parent.Count - 1)));
        };
        _up.Click += (_, _) => Move(-1);
        _down.Click += (_, _) => Move(1);
        _structured.Children.Add(new TextBlock { Text = SettingsMsg.CommandOrderNote, TextWrapping = TextWrapping.Wrap });
        _structured.Children.Add(_list);
        _structured.Children.Add(DialogLayout.Actions(add, addMenu, _duplicate, _remove, _up, _down));
        _structured.Children.Add(Field(SettingsMsg.NameField, _name));
        _structured.Children.Add(Field(SettingsMsg.ProgramField, _program));
        var browse = new Button { Content = SettingsMsg.BrowseForCommandProgram };
        browse.Click += async (_, _) =>
        {
            var owner = TopLevel.GetTopLevel(browse);
            if (owner is null) return;
            try
            {
                var picked = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = SettingsMsg.ChooseCommandProgram, AllowMultiple = false,
                });
                if (!ReferenceEquals(TopLevel.GetTopLevel(browse), owner) || picked.Count == 0) return;
                if (picked[0].TryGetLocalPath() is { } path && Path.IsPathFullyQualified(path)) _program.Text = path;
                else ShowError(SettingsMsg.ChooseLocalProgramText);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                ShowError(SettingsMsg.ProgramPickerFailedText(ErrorText.ForPeople(ex)));
            }
        };
        _structured.Children.Add(browse);
        _structured.Children.Add(Field(SettingsMsg.ArgumentsField, _arguments));
        _structured.Children.Add(_invocation.View);
        _structured.Children.Add(Field(SettingsMsg.DirectoryField, _directory));
        _structured.Children.Add(Field(SettingsMsg.ShortcutField, _hotkey));
        _structured.Children.Add(_shell);
        _structured.Children.Add(new TextBlock { Text = SettingsMsg.InterpretedNamesNote, TextWrapping = TextWrapping.Wrap, Classes = { "muted", "small" } });
        _rawPanel.Children.Add(new TextBlock { Text = SettingsMsg.CommandsTextNote, TextWrapping = TextWrapping.Wrap });
        _rawPanel.Children.Add(new TextBlock
        {
            Text = SettingsMsg.CommandsTextHelp,
            TextWrapping = TextWrapping.Wrap,
            Classes = { "muted", "small" },
        });
        _rawPanel.Children.Add(_raw);
        AdvancedTextFileExchange.AddTo(_rawPanel, _raw, DefinitionList.Command, jobs);
        _advanced.IsCheckedChanged += (_, _) => SwitchMode();
        View = new StackPanel { Margin = new Thickness(0, 6, 0, 10), Spacing = 6, Children =
        {
            new TextBlock { Text = SettingsMsg.UserCommandsTitle(), FontWeight = FontWeight.SemiBold },
            _advanced, _structured, _rawPanel, _error,
        } };
        Refresh(_draft.FirstOrDefault());
    }

    public Control View { get; }

    public bool TryGet(out List<ToolDefinition> commands, out LocalizedText? error, out TextBox field)
    {
        foreach (var text in new[] { _name, _program, _arguments, _directory, _hotkey, _raw })
            AutomationProperties.SetHelpText(text, null);
        field = _advanced.IsChecked == true ? _raw : _name;
        if (_advanced.IsChecked == true)
        {
            commands = UserCommandsText.Parse(_raw.Text, out error);
            return error is null;
        }
        commands = _draft;
        foreach (var row in _rows)
        {
            var tool = row.Tool;
            int number = _rows.IndexOf(row) + 1;
            if (string.IsNullOrWhiteSpace(tool.Name))
            {
                error = SettingsMsg.CommandNeedsNameText(number);
                field = _name;
            }
            else if (row.Depth >= 32)
            {
                error = SettingsMsg.CommandTooDeepText(number, tool.Name);
            }
            else if (tool.Children is not null) continue;
            else if (string.IsNullOrWhiteSpace(tool.Executable))
            {
                error = SettingsMsg.CommandNeedsProgramText(number, tool.Name);
                field = _program;
            }
            else if (!ToolTextGrammar.TryParseArguments(_argumentText[tool], out var arguments, out var argumentError))
            {
                error = SettingsMsg.CommandArgumentsWrongText(number, tool.Name, argumentError!);
                field = _arguments;
            }
            else { tool.Arguments = arguments; continue; }
            Refresh(tool);
            ShowError(error);
            return false;
        }
        error = null;
        return true;
    }

    private Row? Selected => _list.SelectedIndex is var i && i >= 0 && i < _rows.Count ? _rows[i] : null;

    private void Add(ToolDefinition tool)
    {
        var selected = Selected;
        var parent = selected?.Tool.Children ?? selected?.Parent ?? _draft;
        int index = selected?.Tool.Children is not null ? parent.Count : selected is null ? parent.Count : selected.Index + 1;
        parent.Insert(index, tool);
        RememberArguments([tool]);
        Refresh(tool);
        _name.Focus();
    }

    private void Move(int delta)
    {
        if (Selected is not { } row) return;
        int next = row.Index + delta;
        if (next < 0 || next >= row.Parent.Count) return;
        (row.Parent[row.Index], row.Parent[next]) = (row.Parent[next], row.Parent[row.Index]);
        Refresh(row.Tool);
    }

    private void UpdateSelected()
    {
        if (_updating || Selected is not { } row) return;
        var tool = row.Tool;
        if (_name.Text != tool.Name) tool.Name = _name.Text ?? string.Empty;
        if (tool.Children is null)
        {
            if (_program.Text != tool.Executable) tool.Executable = _program.Text ?? string.Empty;
            if (_arguments.Text != _argumentText[tool]) _argumentText[tool] = _arguments.Text ?? string.Empty;
            if (_directory.Text != tool.WorkingDirectory) tool.WorkingDirectory = _directory.Text ?? string.Empty;
            if (_hotkey.Text != (tool.Hotkey ?? string.Empty)) tool.Hotkey = string.IsNullOrEmpty(_hotkey.Text) ? null : _hotkey.Text;
            if ((_shell.IsChecked == true) != tool.ShellMode) tool.ShellMode = _shell.IsChecked == true;
        }
        _error.IsVisible = false;
        _invocation.Retire();
        Refresh(tool, show: false);
    }

    private void Refresh(ToolDefinition? selected, bool show = true)
    {
        _rows = [];
        AddRows(_draft, 0);
        _updating = true;
        _list.ItemsSource = _rows.Select(TextOf).ToList();
        _list.SelectedIndex = selected is null ? -1 : _rows.FindIndex(r => ReferenceEquals(r.Tool, selected));
        _updating = false;
        _invocation.Retire();
        if (show) ShowSelected();
        else RefreshButtons();
    }

    /// <summary>A command or a menu in the list: under the menus that hold it, and by its name when it has one.</summary>
    private static string TextOf(Row row) => new string(' ', row.Depth * 2) + ((row.Tool.Children is null, string.IsNullOrWhiteSpace(row.Tool.Name)) switch
    {
        (true, false) => SettingsMsg.CommandRow(row.Tool.Name),
        (true, true) => SettingsMsg.NewCommandRow,
        (false, false) => SettingsMsg.MenuRow(row.Tool.Name),
        (false, true) => SettingsMsg.NewMenuRow,
    });

    private void AddRows(List<ToolDefinition> tools, int depth)
    {
        for (int i = 0; i < tools.Count; i++)
        {
            _rows.Add(new Row(tools[i], tools, i, depth));
            if (tools[i].Children is { } children) AddRows(children, depth + 1);
        }
    }

    private void ShowSelected()
    {
        _updating = true;
        var tool = Selected?.Tool;
        bool command = tool is { Children: null };
        _name.Text = tool?.Name ?? string.Empty;
        _name.PlaceholderText = tool?.Children is null ? SettingsMsg.NewCommand : SettingsMsg.NewMenu;
        _program.Text = command ? tool!.Executable : string.Empty;
        _arguments.Text = command ? _argumentText[tool!] : string.Empty;
        _directory.Text = command ? tool!.WorkingDirectory : string.Empty;
        _hotkey.Text = command ? tool!.Hotkey ?? string.Empty : string.Empty;
        _shell.IsChecked = command && tool!.ShellMode;
        _name.IsEnabled = tool is not null;
        // Read-only text stays selectable; the shell switch stays off.
        foreach (var control in new Control[] { _program, _arguments, _directory, _hotkey }) control.IsEnabled = command;
        _shell.IsEnabled = command && !_readOnly;
        _updating = false;
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        var row = _readOnly ? null : Selected;
        _duplicate.IsEnabled = _remove.IsEnabled = row is not null;
        _up.IsEnabled = row is { Index: > 0 };
        _down.IsEnabled = row is not null && row.Index < row.Parent.Count - 1;
    }

    private void SwitchMode()
    {
        if (_updating) return;
        if (_advanced.IsChecked == true)
        {
            _updating = true;
            _advanced.IsChecked = false;
            _updating = false;
            if (!TryGet(out var commands, out var error, out var field))
            {
                ShowError(error!);
                field.Focus();
                return;
            }
            _raw.Text = UserCommandsText.Format(commands);
            _updating = true;
            _advanced.IsChecked = true;
            _updating = false;
            _error.IsVisible = false;
            _structured.IsVisible = false;
            _rawPanel.IsVisible = true;
        }
        else
        {
            var parsed = UserCommandsText.Parse(_raw.Text, out var error);
            if (error is not null)
            {
                _updating = true;
                _advanced.IsChecked = true;
                _updating = false;
                ShowError(error);
                _raw.Focus();
                return;
            }
            _draft.Clear();
            _draft.AddRange(parsed);
            _argumentText.Clear();
            RememberArguments(_draft);
            _error.IsVisible = false;
            _structured.IsVisible = true;
            _rawPanel.IsVisible = false;
            Refresh(_draft.FirstOrDefault());
        }
    }

    private void ShowError(LocalizedText message)
    {
        _error.Text = message;
        _error.IsVisible = true;
    }

    private (ToolDefinition? Tool, LocalizedText? Error) SnapshotInvocation()
    {
        if (Selected?.Tool is not { Children: null } selected) return (null, SettingsMsg.SelectCommandFirstText);
        if (string.IsNullOrWhiteSpace(selected.Executable)) return (null, SettingsMsg.EnterProgramText);
        if (!ToolTextGrammar.TryParseArguments(_argumentText[selected], out var arguments, out var error))
            return (null, Fmt.LabelValue(SettingsMsg.ArgumentsFieldText, error!));
        var tool = Clone([selected])[0];
        tool.Arguments = arguments;
        return (tool, null);
    }

    private void RememberArguments(IEnumerable<ToolDefinition> tools)
    {
        foreach (var tool in tools)
        {
            if (tool.Children is { } children) RememberArguments(children);
            else _argumentText[tool] = ToolTextGrammar.FormatArguments(tool.Arguments);
        }
    }

    private static Control Field([DisplayText] string title, Control control) => new StackPanel
    {
        Spacing = 3,
        Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold }, control },
    };

    private static List<ToolDefinition> Clone(IEnumerable<ToolDefinition> tools) =>
        JsonSerializer.Deserialize<List<ToolDefinition>>(JsonSerializer.Serialize(tools)) ?? [];
}
