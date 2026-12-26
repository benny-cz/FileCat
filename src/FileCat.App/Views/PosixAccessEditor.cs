using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Services;
using FileCat.Core.Permissions;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

internal sealed class PosixAccessEditor : StackPanel
{
    private readonly PosixAccessDraft _draft;
    private readonly bool _isDefault;
    private readonly ListBox _rows = new Controls.CountedListBox { MinHeight = 85, MaxHeight = 230, ItemsPanel = PermissionInspectorView.AllRows(), ItemTemplate =
        new FuncDataTemplate<string>((text, _) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }) };
    private readonly ComboBox _kind = new() { ItemsSource = new[] { PermissionsUiMsg.UserChoice, PermissionsUiMsg.GroupChoice }, SelectedIndex = 0 };
    private readonly TextBox _principal = new() { PlaceholderText = PermissionsUiMsg.NumericId, MinWidth = 160 };
    private readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button _add = new() { Content = PermissionsUiMsg.AddEntry };
    private readonly Button _remove = new() { Content = PermissionsUiMsg.RemoveSelectedEntryButton };
    private readonly Button _collapse = new() { Content = PermissionsUiMsg.BaseAccessOnly };
    private readonly Button _toggleDefault = new();
    private readonly Button _copy = new() { Content = PermissionsUiMsg.CopySelectedAccountId };
    private readonly CheckBox[] _selectedRights = RightsControls(PermissionsUiMsg.SelectedEntryRight), _newRights = RightsControls(PermissionsUiMsg.NewEntryRight);
    private bool _rendering;

    internal PosixAccessEditor(PermissionSnapshot snapshot, Func<string, Task>? copy, bool isDefault = false)
    {
        _isDefault = isDefault;
        _draft = new(snapshot, isDefault);
        Spacing = 7;
        AutomationProperties.SetName(_rows, isDefault ? PermissionsUiMsg.DefaultAclEntries : PermissionsUiMsg.AccessAclEntries);
        AutomationProperties.SetName(_kind, PermissionsUiMsg.NewAclAccountType);
        AutomationProperties.SetName(_principal, PermissionsUiMsg.NewAclAccountId);
        AutomationProperties.SetLiveSetting(_problem, AutomationLiveSetting.Polite);
        Children.Add(new TextBlock { Text = isDefault ? PermissionsUiMsg.InheritedByNewChildren : PermissionsUiMsg.AccessNowLabel, FontWeight = FontWeight.SemiBold });
        Children.Add(_rows);
        Children.Add(Row(_selectedRights[0], _selectedRights[1], _selectedRights[2], _remove, _copy));
        _copy.IsVisible = copy is not null;
        _copy.Click += async (_, _) =>
        {
            if (copy is not null && _rows.SelectedIndex >= 0 && _draft.Rows[_rows.SelectedIndex].Principal is { } principal)
                await copy(principal.Id);
        };
        Children.Add(new TextBlock { Text = PermissionsUiMsg.AddNamedEntry, FontWeight = FontWeight.SemiBold });
        Children.Add(Row(_kind, _principal, _newRights[0], _newRights[1], _newRights[2], _add));
        Children.Add(_problem);
        Children.Add(isDefault ? _toggleDefault : _collapse);

        _rows.SelectionChanged += (_, _) => { if (!_rendering) RefreshSelection(); };
        foreach (var box in _selectedRights)
            box.IsCheckedChanged += (_, _) =>
            {
                if (_rendering || _rows.SelectedIndex < 0) return;
                int index = _rows.SelectedIndex;
                _draft.SetRights(index, ReadRights(_selectedRights));
                RefreshRows(index);
                Changed?.Invoke();
            };
        _principal.PropertyChanged += (_, change) =>
        {
            if (change.Property != TextBox.TextProperty) return;
            ValidateEntry();
            Changed?.Invoke();
        };
        _kind.SelectionChanged += (_, _) => { ValidateEntry(); Changed?.Invoke(); };
        _principal.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            AddEntry();
        }, RoutingStrategies.Tunnel);
        _add.Click += (_, _) => AddEntry();
        _remove.Click += (_, _) =>
        {
            int index = _rows.SelectedIndex;
            if (index < 0 || !_draft.Remove(index)) return;
            RefreshRows(index);
            Changed?.Invoke();
        };
        _collapse.Click += (_, _) => { _draft.Collapse(); RefreshRows(0); Changed?.Invoke(); };
        _toggleDefault.Click += (_, _) =>
        {
            if (_draft.Rows.IsEmpty) _draft.CreateDefault();
            else _draft.RemoveDefault();
            RefreshRows(0);
            Changed?.Invoke();
        };
        RefreshRows(0);
    }

    internal event Action? Changed;
    internal ChangePosixAcl Change => new(_isDefault, _draft.Rows);
    internal bool PendingEntry => !string.IsNullOrEmpty(_principal.Text);

    private void AddEntry()
    {
        if (!_draft.TryAdd(_kind.SelectedIndex == 1, _principal.Text, ReadRights(_newRights), out int index)) return;
        _principal.Text = string.Empty;
        foreach (var box in _newRights) box.IsChecked = false;
        RefreshRows(index);
        Changed?.Invoke();
    }

    private void RefreshRows(int index)
    {
        _rendering = true;
        byte mask = PosixAccessDraft.Mask(_draft.Rows);
        _rows.ItemsSource = _draft.Rows.Select(row => Fmt.Parts(PrincipalLabel(row), DescribeRights(row, mask)).ToString()).ToArray();
        _rows.SelectedIndex = Math.Min(index, _draft.Rows.Length - 1);
        _collapse.IsEnabled = _draft.Rows.Length > 3;
        bool hasRows = !_draft.Rows.IsEmpty;
        _toggleDefault.Content = hasRows ? PermissionsUiMsg.RemoveDefaultAcl : PermissionsUiMsg.CreateDefaultAcl;
        _kind.IsEnabled = hasRows;
        _principal.IsEnabled = hasRows;
        if (!hasRows) _principal.Text = string.Empty;
        foreach (var box in _newRights) box.IsEnabled = hasRows;
        RefreshSelection();
        ValidateEntry();
    }

    private void RefreshSelection()
    {
        _rendering = true;
        var selected = _rows.SelectedIndex >= 0 ? _draft.Rows[_rows.SelectedIndex] : (PosixAclEntry?)null;
        for (int i = 0; i < _selectedRights.Length; i++)
        {
            _selectedRights[i].IsEnabled = selected.HasValue;
            _selectedRights[i].IsChecked = selected is { } row && (row.Rights & (4 >> i)) != 0;
        }
        _remove.IsEnabled = selected is { } entry && PosixAccessDraft.IsNamed(entry);
        _copy.IsEnabled = selected?.Principal is not null;
        _rendering = false;
    }

    private void ValidateEntry()
    {
        var error = _draft.ValidateNewPrincipal(_kind.SelectedIndex == 1, _principal.Text, out _);
        _add.IsEnabled = error is null;
        _problem.IsVisible = PendingEntry && error is not null;
        _problem.Text = _problem.IsVisible ? error : null;
        AutomationProperties.SetHelpText(_principal, _problem.Text ?? PermissionsUiMsg.EnterAccountIdHelp);
    }

    private static CheckBox[] RightsControls(Func<UnixRight, string> name) => new[] { UnixRight.Read, UnixRight.Write, UnixRight.Execute }.Select(right =>
    {
        var box = new CheckBox { Content = PermissionsUiMsg.UnixRightName(right) };
        AutomationProperties.SetName(box, name(right));
        return box;
    }).ToArray();

    private static byte ReadRights(CheckBox[] boxes) => (byte)((boxes[0].IsChecked == true ? 4 : 0) |
        (boxes[1].IsChecked == true ? 2 : 0) | (boxes[2].IsChecked == true ? 1 : 0));

    private static WrapPanel Row(params Control[] controls)
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }

    internal static LocalizedText PrincipalLabel(PosixAclEntry row) => row.Tag switch
    {
        PosixAclTag.NamedUser => PermissionsMsg.UserEntryText(row.Principal!.Value.Id),
        PosixAclTag.NamedGroup => PermissionsMsg.GroupEntryText(row.Principal!.Value.Id),
        PosixAclTag.OwningGroup => PermissionsUiMsg.EntryOwningGroupText,
        PosixAclTag.Mask => PermissionsUiMsg.EntryLimitText,
        PosixAclTag.Other => PermissionsUiMsg.EntryOthersText,
        _ => PermissionsUiMsg.EntryOwnerText
    };

    internal static LocalizedText DescribeRights(PosixAclEntry row, byte mask)
    {
        string configured = PermissionInspectorView.Rwx(row.Rights);
        return row.Tag is PosixAclTag.OwningGroup or PosixAclTag.NamedUser or PosixAclTag.NamedGroup
            ? Fmt.Parts(PermissionsUiMsg.ConfiguredRightsText(configured),
                PermissionsUiMsg.EffectiveRightsText(PermissionInspectorView.Rwx(PosixAccessDraft.EffectiveRights(row, mask))))
            : LocalizedText.Of(MessageArg.Code(configured));
    }
}
