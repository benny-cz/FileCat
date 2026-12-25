using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App.Views;

/// <summary>
/// Settings → Columns: profiles in Alt+0–9 order with their columns. Widths are pixels; 0 fills the remaining
/// space. Changes apply on OK.
/// </summary>
internal sealed class ColumnProfilesEditor
{
    private sealed class Profile(string name, List<(string Key, double Width)> columns)
    {
        /// <summary>The name that settings store; of a built-in profile the one by which FileCat knows it.</summary>
        public string Name { get; set; } = name;
        public List<(string Key, double Width)> Columns { get; } = columns;

        /// <summary>One of FileCat's own when the editor took it over: it has its name in the UI language until somebody types another.</summary>
        public bool IsBuiltIn { get; set; }

        /// <summary>The name as its box shows it.</summary>
        public string ShownName => ColumnProfile.DisplayName(Name, IsBuiltIn).ToString();
    }

    [Technical]
    private static readonly (string Key, double Width)[] NewColumns = [("name", 0), ("size", 86), ("modified", 128)];

    private enum ListAction
    {
        New,
        Duplicate,
        Remove,
        Up,
        Down,
    }

    private readonly ColumnProfileSet _set;
    private readonly List<Profile> _profiles;
    private readonly ListBox _profileList = new() { Height = 200 };
    private readonly ListBox _columnList = new() { Height = 200 };
    private readonly TextBox _name = new();
    private readonly NumericUpDown _width = new() { Minimum = 0, Maximum = 2000, Increment = 10, FormatString = "0", MinWidth = 140 };
    private readonly ComboBox _add = new() { MinWidth = 180, ItemsSource = ColumnProfileSet.Choices.Select(c => c.Title).ToList(), SelectedIndex = 0 };
    private readonly TextBlock _addDescription = new() { Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Dictionary<ListAction, Button> _profileActions = [];
    private readonly Dictionary<ListAction, Button> _columnActions = [];
    private readonly Button _addButton = new() { Content = DialogContractsMsg.Add };
    /// <summary>Why the action just used stopped being available, said where the keyboard went instead.</summary>
    private readonly TextBlock _status = new() { Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private LocalizedText? _said;
    private Button? _statusFor;
    /// <summary>What the editor itself put into the name's box. The box reports that later, as if somebody had typed it.</summary>
    private string _nameGiven = string.Empty;
    private bool _updating;
    /// <summary>Settings that cannot be saved (read-only): profiles and columns can be looked through, not changed.</summary>
    private readonly bool _readOnly;

    public ColumnProfilesEditor(ColumnProfileSet set, bool readOnly = false)
    {
        _set = set;
        _readOnly = readOnly;
        _profiles = Load(set.Profiles);
        AutomationProperties.SetName(_profileList, SettingsMsg.ProfileListName);
        AutomationProperties.SetName(_columnList, SettingsMsg.ColumnListName);
        AutomationProperties.SetName(_name, SettingsMsg.ProfileNameBox);
        AutomationProperties.SetName(_width, SettingsMsg.ColumnWidthBox);
        AutomationProperties.SetName(_add, SettingsMsg.ColumnToAdd);
        // l10n: technical (an automation id, which tests and scripts find the line by)
        AutomationProperties.SetAutomationId(_status, "Column editor action status");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        _profileList.SelectionChanged += (_, _) => { if (!_updating) ShowProfile(); };
        _columnList.SelectionChanged += (_, _) => { if (!_updating) ShowColumn(); };
        _add.SelectionChanged += (_, _) => { UpdateAddDescription(); UpdateActions(); };
        // l10n: technical (an automation id, which tests and scripts find the line by)
        AutomationProperties.SetAutomationId(_addDescription, "Column description");
        UpdateAddDescription();
        _name.TextChanged += (_, _) =>
        {
            // l10n: same-process (the box still holds the name that the editor gave it)
            if (_updating || Selected is not { } p || (_name.Text ?? string.Empty) == _nameGiven) return;
            (p.Name, p.IsBuiltIn) = (_nameGiven = _name.Text ?? string.Empty, false);
            RefreshProfiles();
        };
        _name.LostFocus += (_, _) => AutomationProperties.SetHelpText(_name, null);
        _width.ValueChanged += (_, _) =>
        {
            int ci = _columnList.SelectedIndex;
            if (_updating || Selected is not { } p || ci < 0 || ci >= p.Columns.Count) return;
            p.Columns[ci] = (p.Columns[ci].Key, (double)(_width.Value ?? 0));
            RefreshColumns();
        };

        var profileButtons = Buttons(_profileActions,
            (ListAction.New, SettingsMsg.NewItem, SettingsMsg.NewProfileButton,
                () => AddProfile(new Profile(SettingsMsg.NewProfileName, [.. NewColumns]))),
            (ListAction.Duplicate, SettingsMsg.DuplicateItem, SettingsMsg.DuplicateProfileButton,
                () => { if (Selected is { } p) AddProfile(new Profile(p.ShownName + " " + SettingsMsg.CopyMark, [.. p.Columns])); }),
            (ListAction.Remove, DialogContractsMsg.Remove, SettingsMsg.RemoveProfileButton, RemoveProfile),
            (ListAction.Up, SettingsMsg.MoveUp, SettingsMsg.ProfileUpButton, () => MoveProfile(-1)),
            (ListAction.Down, SettingsMsg.MoveDown, SettingsMsg.ProfileDownButton, () => MoveProfile(1)));
        var restore = new Button { Content = SettingsMsg.RestoreDefaults };
        restore.Click += (_, _) =>
        {
            _profiles.Clear();
            _profiles.AddRange(Load(ColumnProfiles.Defaults));
            RefreshProfiles(select: 0);
        };
        AutomationProperties.SetName(_addButton, SettingsMsg.AddColumnButton);
        _addButton.Click += (_, _) => AddColumn();
        var columnButtons = Buttons(_columnActions,
            (ListAction.Remove, DialogContractsMsg.Remove, SettingsMsg.RemoveColumnButton, RemoveColumn),
            (ListAction.Up, SettingsMsg.MoveUp, SettingsMsg.ColumnUpButton, () => MoveColumn(-1)),
            (ListAction.Down, SettingsMsg.MoveDown, SettingsMsg.ColumnDownButton, () => MoveColumn(1)));

        var left = new StackPanel
        {
            Spacing = 6,
            Children = { Label(SettingsMsg.ProfilesLabel()), _profileList, profileButtons, restore, Label(SettingsMsg.NameField), _name },
        };
        var right = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Label(SettingsMsg.ColumnsLabel), _columnList,
                DialogLayout.Actions(_add, _addButton),
                _addDescription,
                columnButtons,
                DialogLayout.Actions(Label(SettingsMsg.WidthLabel), _width, Note(SettingsMsg.WidthNote)),
                Note(SettingsMsg.ColumnsNote),
            },
        };
        View = new StackPanel { Spacing = 6, Margin = new Thickness(8), Children = { new DialogColumns(left, right), _status } };
        RefreshProfiles(select: 0);
        UpdateActions();
    }

    public Control View { get; }

    private void UpdateAddDescription()
    {
        string? description = _add.SelectedIndex >= 0 && _add.SelectedIndex < ColumnProfileSet.Choices.Count
            ? ColumnProfileSet.Choices[_add.SelectedIndex].Description : null;
        _addDescription.Text = description;
        _addDescription.IsVisible = !string.IsNullOrEmpty(description);
        AutomationProperties.SetHelpText(_add, description ?? "");
    }

    /// <summary>Where the keyboard starts when Settings opens on this page: the list of profiles.</summary>
    internal Control InitialFocus => _profileList;

    /// <summary>Selects a profile by its Alt+ number (a panel's own, when Settings opens from its column header).</summary>
    internal void SelectProfile(int profile) => RefreshProfiles(select: Math.Clamp(profile, 0, _profiles.Count - 1));

    public bool HasChanges()
    {
        var original = Load(_set.Profiles);
        return _profiles.Count != original.Count || _profiles.Where((profile, index) =>
            profile.Name != original[index].Name || !profile.Columns.SequenceEqual(original[index].Columns)).Any();
    }

    private Profile? Selected
    {
        get
        {
            int i = _profileList.SelectedIndex;
            return i >= 0 && i < _profiles.Count ? _profiles[i] : null;
        }
    }

    /// <summary>Stores the edited profiles; tabs pick them up immediately.</summary>
    public void Apply() =>
        _set.Replace(_profiles.Select((p, i) =>
        {
            ColumnSpec[] columns = [.. p.Columns.Select(c => ColumnProfileSet.Create(c.Key, c.Width)).OfType<ColumnSpec>()];
            // With other columns a built-in profile becomes the user's, under the name that the user saw here.
            string name = p.IsBuiltIn && !ColumnProfileSet.IsBuiltIn((p.Name, columns)) ? p.ShownName : p.Name.Trim();
            // l10n: stored-form (a name made for a profile without one, which nobody saw)
            string unnamed = $"Profile {i}";
            return (name.Length == 0 ? unnamed : name, columns);
        }));

    private static List<Profile> Load(IEnumerable<(string Name, ColumnSpec[] Columns)> profiles) =>
        profiles.Select(p => new Profile(p.Name, p.Columns.Select(c => (ColumnProfileSet.KeyOf(c), c.Star ? 0d : c.Width)).ToList())
        {
            IsBuiltIn = ColumnProfileSet.IsBuiltIn(p),
        }).ToList();

    private void AddProfile(Profile p)
    {
        if (_profiles.Count >= ColumnProfileSet.MaxProfiles) return;
        _profiles.Add(p);
        RefreshProfiles(select: _profiles.Count - 1);
        // New and Duplicate are naming tasks; put the suggested name under the caret so
        // typing replaces it, while leaving it intact if the user accepts the suggestion.
        _name.Focus();
        _name.SelectAll();
    }

    private void RemoveProfile()
    {
        int i = _profileList.SelectedIndex;
        if (i < 0 || _profiles.Count <= 1) return;
        _profiles.RemoveAt(i);
        RefreshProfiles(select: Math.Min(i, _profiles.Count - 1));
    }

    private void MoveProfile(int delta)
    {
        int i = _profileList.SelectedIndex, k = i + delta;
        if (i < 0 || k < 0 || k >= _profiles.Count) return;
        (_profiles[i], _profiles[k]) = (_profiles[k], _profiles[i]);
        RefreshProfiles(select: k);
    }

    private void AddColumn()
    {
        if (Selected is not { } p || _add.SelectedIndex < 0) return;
        var choice = ColumnProfileSet.Choices[_add.SelectedIndex];
        if (p.Columns.Any(c => c.Key == choice.Key)) return;
        p.Columns.Add((choice.Key, choice.DefaultWidth));
        RefreshColumns(select: p.Columns.Count - 1);
    }

    private void RemoveColumn()
    {
        int i = _columnList.SelectedIndex;
        if (Selected is not { } p || i < 0 || i >= p.Columns.Count || p.Columns[i].Key == "name") return;
        p.Columns.RemoveAt(i);
        RefreshColumns(select: Math.Min(i, p.Columns.Count - 1));
    }

    private void MoveColumn(int delta)
    {
        int i = _columnList.SelectedIndex, k = i + delta;
        if (Selected is not { } p || i < 0 || k < 0 || k >= p.Columns.Count) return;
        (p.Columns[i], p.Columns[k]) = (p.Columns[k], p.Columns[i]);
        RefreshColumns(select: k);
    }

    private void RefreshProfiles(int? select = null)
    {
        _updating = true;
        int index = select ?? _profileList.SelectedIndex;
        _profileList.ItemsSource = _profiles.Select((p, i) =>
            Fmt.Gap(LocalizedText.Of(MessageArg.Key(new KeyChord("D" + i, KeyMods.Alt))), DialogText.WholeName(p.ShownName)).ToString()).ToList();
        _profileList.SelectedIndex = Math.Clamp(index, 0, _profiles.Count - 1);
        _updating = false;
        if (select is not null) ShowProfile();
        UpdateActions();
    }

    private void ShowProfile()
    {
        _updating = true;
        _name.Text = _nameGiven = Selected?.ShownName ?? string.Empty;
        _updating = false;
        RefreshColumns(select: 0);
        UpdateActions();
    }

    private void RefreshColumns(int? select = null)
    {
        _updating = true;
        int index = select ?? _columnList.SelectedIndex;
        var p = Selected;
        _columnList.ItemsSource = p?.Columns.Select(c =>
        {
            var title = ColumnProfileSet.Choices.FirstOrDefault(x => x.Key == c.Key)?.TitleText ?? LocalizedText.Foreign(c.Key);
            return c.Width <= 0 ? SettingsMsg.ColumnFills(title) : SettingsMsg.ColumnWidth(title, (long)Math.Round(c.Width));
        }).ToList() ?? [];
        _columnList.SelectedIndex = p is null || p.Columns.Count == 0 ? -1 : Math.Clamp(index, 0, p.Columns.Count - 1);
        _updating = false;
        ShowColumn();
    }

    private void ShowColumn()
    {
        _updating = true;
        var p = Selected;
        int i = _columnList.SelectedIndex;
        _width.Value = p is not null && i >= 0 && i < p.Columns.Count ? (decimal)Math.Max(0, p.Columns[i].Width) : 0;
        _updating = false;
        UpdateActions();
    }

    private void UpdateActions()
    {
        if (_profileActions.Count == 0 || _columnActions.Count == 0) return;
        int pi = _profileList.SelectedIndex;
        int ci = _columnList.SelectedIndex;
        var profile = Selected;
        bool atLimit = _profiles.Count >= ColumnProfileSet.MaxProfiles;
        var limit = SettingsMsg.MaxProfilesReachedText(ColumnProfileSet.MaxProfiles);
        ActionState(_profileActions[ListAction.New], !atLimit, limit, _name);
        ActionState(_profileActions[ListAction.Duplicate], profile is not null && !atLimit,
            atLimit ? limit : SettingsMsg.SelectProfileToDuplicateText, _name);
        ActionState(_profileActions[ListAction.Remove], profile is not null && _profiles.Count > 1,
            _profiles.Count <= 1 ? SettingsMsg.OneProfileRequiredText : SettingsMsg.SelectProfileToRemoveText, _profileList);
        ActionState(_profileActions[ListAction.Up], pi > 0, SettingsMsg.FirstProfileCannotMoveUpText, _profileList);
        ActionState(_profileActions[ListAction.Down], pi >= 0 && pi < _profiles.Count - 1,
            SettingsMsg.LastProfileCannotMoveDownText, _profileList);

        bool choiceAvailable = profile is not null && _add.SelectedIndex >= 0 &&
            _add.SelectedIndex < ColumnProfileSet.Choices.Count;
        bool duplicate = choiceAvailable && profile!.Columns.Any(c => c.Key == ColumnProfileSet.Choices[_add.SelectedIndex].Key);
        ActionState(_addButton, choiceAvailable && !duplicate,
            duplicate ? SettingsMsg.ColumnAlreadyInProfileText : SettingsMsg.ChooseProfileAndColumnText, _add);
        bool selectedColumn = profile is not null && ci >= 0 && ci < profile.Columns.Count;
        bool requiredName = selectedColumn && profile!.Columns[ci].Key == "name";
        ActionState(_columnActions[ListAction.Remove], selectedColumn && !requiredName,
            requiredName ? SettingsMsg.NameColumnRequiredText : SettingsMsg.SelectColumnToRemoveText, _columnList);
        ActionState(_columnActions[ListAction.Up], selectedColumn && ci > 0,
            SettingsMsg.FirstColumnCannotMoveUpText, _columnList);
        ActionState(_columnActions[ListAction.Down], selectedColumn && ci < profile!.Columns.Count - 1,
            SettingsMsg.LastColumnCannotMoveDownText, _columnList);
        _name.IsEnabled = profile is not null;
        _width.IsEnabled = selectedColumn && !_readOnly;
    }

    /// <summary>
    /// An unavailable action says why, on hover and to a screen reader; an available one needs no note. An action that
    /// stops being available while it has the keyboard (New at the limit, Add once its column is in, Up at the top)
    /// would drop focus out of the dialog: it goes to <paramref name="fallback"/>, the list or box the action works on or
    /// leads to, and the reason is said.
    /// </summary>
    private void ActionState(Button button, bool enabled, LocalizedText unavailableReason, Control fallback)
    {
        // Read-only settings: every action stays off however the lists are moved through (Settings says why at the top).
        if (_readOnly) (enabled, unavailableReason) = (false, SettingsMsg.TheseSettingsReadOnlyText);
        if (!enabled && button.IsEnabled && button.IsFocused)
        {
            // New and Duplicate lead to naming the profile, where typing cuts a screen reader short. The name's description
            // holds the reason before the keyboard arrives, so it is read with the name (O24) and the status stays silent.
            bool naming = ReferenceEquals(fallback, _name);
            if (naming) AutomationProperties.SetHelpText(_name, unavailableReason);
            AutomationProperties.SetLiveSetting(_status, naming ? AutomationLiveSetting.Off : AutomationLiveSetting.Polite);
            TakeKeyboard(fallback);
            bool again = _status.IsVisible && _said == unavailableReason;
            _status.Text = _said = unavailableReason;
            _status.IsVisible = true;
            if (again) LiveRegions.Repeat(_status);
            _statusFor = button;
        }
        else if (enabled && ReferenceEquals(_statusFor, button))
        {
            _status.IsVisible = false;
            _statusFor = null;
        }
        button.IsEnabled = enabled;
        string? help = enabled ? null : unavailableReason.ToString();
        ToolTip.SetTip(button, help);
        ToolTip.SetShowOnDisabled(button, true);
        AutomationProperties.SetHelpText(button, help);
    }

    /// <summary>
    /// The keyboard to a list's selected row (its rows were just rebuilt and it may be out of sight, so it is brought into
    /// view and laid out first), or to the control.
    /// </summary>
    private static void TakeKeyboard(Control target)
    {
        if (target is ListBox list)
        {
            int index = Math.Max(0, list.SelectedIndex);
            list.ScrollIntoView(index);
            list.UpdateLayout();
            if (list.ContainerFromIndex(index) is Control row && row.Focus(NavigationMethod.Tab)) return;
        }
        target.Focus(NavigationMethod.Tab);
    }

    private static WrapPanel Buttons(Dictionary<ListAction, Button> actions,
        params (ListAction Action, string Text, string Name, Action Click)[] buttons)
    {
        var panel = DialogLayout.Actions();
        foreach (var (action, text, name, click) in buttons)
        {
            var b = new Button { Content = text };
            AutomationProperties.SetName(b, name);
            b.Click += (_, _) => click();
            panel.Children.Add(b);
            actions[action] = b;
        }
        return panel;
    }

    private static TextBlock Label([DisplayText] string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };

    private static TextBlock Note([DisplayText] string text) =>
        new() { Text = text, Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 420, VerticalAlignment = VerticalAlignment.Center };
}
