using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.Core.FileSystem;
using FileCat.Core.Permissions;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

internal sealed class DarwinAccessEditor : StackPanel
{
    private readonly ImmutableArray<DarwinAce> _original;
    private readonly string _authority;
    private readonly ListBox _entries = new Controls.CountedListBox { MaxHeight = 175, MinHeight = 60, ItemsPanel = PermissionInspectorView.AllRows(),
        ItemTemplate = new FuncDataTemplate<string>((value, _) => new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap }) };
    private readonly ComboBox _operation = new();
    private readonly ComboBox _position = new();
    private readonly TextBox _uuid = new() { MaxLength = 64 };
    private readonly ComboBox _kind = new() { ItemsSource = new[] { PermissionsUiMsg.RuleAllow, PermissionsUiMsg.RuleDeny } };
    private readonly StackPanel _fields = new() { Spacing = 6 };
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox _acceptRemoval = new() { Content = PermissionsUiMsg.AcceptAclRemoval };
    private readonly Button _reset = new() { Content = PermissionsUiMsg.DiscardEntryChanges, IsVisible = false };
    private readonly List<(uint Bit, CheckBox Box)> _rights = [], _inheritance = [];
    private readonly bool _directory;
    private bool _setting;
    private enum Operation { Edit, Insert, RemoveEntry, RemoveAcl }

    internal DarwinAccessEditor(PermissionSnapshot snapshot, Func<string, Task>? copy)
    {
        var baseline = snapshot.Access.Value?.Acl as DarwinAcl;
        _original = baseline?.Entries ?? [];
        _directory = snapshot.Binding?.Identity.Kind is PermissionObjectKind.Directory or PermissionObjectKind.VolumeRoot;
        _authority = snapshot.Subject.Authority.Id;
        Spacing = 7;
        AutomationProperties.SetName(_entries, PermissionsUiMsg.DarwinEntries);
        AutomationProperties.SetName(_operation, PermissionsUiMsg.DarwinOperation);
        AutomationProperties.SetName(_position, PermissionsUiMsg.DarwinPosition);
        AutomationProperties.SetName(_uuid, PermissionsUiMsg.DarwinUuid);
        AutomationProperties.SetName(_kind, PermissionsUiMsg.DarwinEntryType);
        AutomationProperties.SetLiveSetting(_notice, AutomationLiveSetting.Polite);
        _entries.ItemsSource = _original.Select((entry, index) => Fmt.Parts(PermissionsUiMsg.NumberedEntryText(index + 1),
            PermissionInspectorView.DarwinRule(entry, _directory)).ToString()).ToArray();
        _operation.ItemsSource = new[] { PermissionsUiMsg.EditSelectedEntry, PermissionsUiMsg.InsertEntry, PermissionsUiMsg.RemoveSelectedEntry,
            PermissionsUiMsg.RemoveExtendedAcl };
        _position.ItemsSource = Enumerable.Range(1, _original.Length).Select(index => PermissionsUiMsg.BeforeEntry(index)).Append(PermissionsUiMsg.AtEnd).ToArray();
        _operation.SelectedIndex = baseline is null ? (int)Operation.Insert : (int)Operation.Edit;
        _entries.SelectedIndex = _original.IsEmpty ? -1 : 0;
        Children.Add(_entries);
        if (copy is not null && !_original.IsEmpty)
        {
            var button = new Button { Content = PermissionsUiMsg.CopySelectedUuid };
            button.Click += async (_, _) => { if (Selected is { } entry) await copy(entry.Principal.Id); };
            Children.Add(button);
        }
        Children.Add(_operation);
        Children.Add(_position);
        _fields.Children.Add(new Label { Content = PermissionsUiMsg.Uuid, Target = _uuid });
        _fields.Children.Add(_uuid);
        _fields.Children.Add(_kind);
        var rights = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var (bit, label) in PermissionInspectorView.DarwinRights(_directory)) AddCheck(rights, _rights, bit, label);
        _fields.Children.Add(rights);
        if (_directory)
        {
            var inheritance = new WrapPanel { Orientation = Orientation.Horizontal };
            AddCheck(inheritance, _inheritance, DarwinPermissionAcl.FileInherit, PermissionsUiMsg.InheritToFiles);
            AddCheck(inheritance, _inheritance, DarwinPermissionAcl.DirectoryInherit, PermissionsUiMsg.InheritToFolders);
            AddCheck(inheritance, _inheritance, DarwinPermissionAcl.LimitInherit, PermissionsUiMsg.LimitInheritance);
            AddCheck(inheritance, _inheritance, DarwinPermissionAcl.InheritOnly, PermissionsUiMsg.InheritOnly);
            _fields.Children.Add(inheritance);
        }
        Children.Add(_fields);
        Children.Add(_acceptRemoval);
        Children.Add(_notice);
        Children.Add(_reset);
        _entries.SelectionChanged += (_, _) => ResetFields();
        _operation.SelectionChanged += (_, _) => ResetFields();
        _position.SelectionChanged += (_, _) => OnEdit();
        _kind.SelectionChanged += (_, _) => OnEdit();
        _uuid.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty) OnEdit(); };
        _acceptRemoval.IsCheckedChanged += (_, _) => OnEdit();
        _reset.Click += (_, _) => ResetFields();
        ResetFields();

        void AddCheck(WrapPanel panel, List<(uint Bit, CheckBox Box)> group, uint bit, string label)
        {
            var box = new CheckBox { Content = label };
            group.Add((bit, box));
            panel.Children.Add(box);
            box.IsCheckedChanged += (_, _) => OnEdit();
        }
    }

    internal event Action? Changed;
    private Operation CurrentOperation => (Operation)_operation.SelectedIndex;
    private DarwinAce? Selected => (uint)_entries.SelectedIndex < (uint)_original.Length ? _original[_entries.SelectedIndex] : null;

    internal (DarwinAclDelta? Change, LocalizedText? Error) ReadChange()
    {
        if (CurrentOperation == Operation.RemoveAcl)
            return _acceptRemoval.IsChecked == true ? (new RemoveDarwinAcl(), null) : (null, PermissionsUiMsg.ConfirmAclRemovalText);
        var selected = Selected;
        if (CurrentOperation == Operation.RemoveEntry)
            return selected is { Kind: DarwinAceKind.Allow or DarwinAceKind.Deny } original
                ? (new ChangeDarwinAce(_entries.SelectedIndex, original, null), null) : (null, null);
        bool insert = CurrentOperation == Operation.Insert;
        if (insert && !_reset.IsVisible) return (null, null);
        if (!insert && selected is not { Kind: DarwinAceKind.Allow or DarwinAceKind.Deny }) return (null, null);
        if (insert && _position.SelectedIndex < 0) return (null, PermissionsUiMsg.ChoosePositionText);
        if (!Guid.TryParseExact(_uuid.Text, "D", out var uuid) || uuid == Guid.Empty)
            return (null, PermissionsUiMsg.EnterUuidText);
        uint priorFlags = insert ? 0 : selected!.Value.Flags;
        uint rights = ReadBits(_rights) | (insert ? 0 : selected!.Value.Rights & ~DarwinPermissionAcl.EditableRights);
        uint flags = _directory ? (priorFlags & ~DarwinPermissionAcl.InheritanceFlags) | ReadBits(_inheritance) : priorFlags;
        var rule = new DarwinAce(new Principal(PrincipalKind.DarwinUuid, uuid.ToString("D"), _authority),
            _kind.SelectedIndex == 1 ? DarwinAceKind.Deny : DarwinAceKind.Allow, flags, rights);
        if (insert) return (new AddDarwinAce(_position.SelectedIndex, rule), null);
        return rule == selected!.Value ? (null, null) : (new ChangeDarwinAce(_entries.SelectedIndex, selected.Value, rule), null);
    }

    private static uint ReadBits(List<(uint Bit, CheckBox Box)> checkboxes) =>
        checkboxes.Aggregate(0u, (mask, option) => option.Box.IsChecked == true ? mask | option.Bit : mask);

    private void ResetFields()
    {
        if (_setting) return;
        _setting = true;
        bool insert = CurrentOperation == Operation.Insert;
        var selected = insert ? null : Selected;
        _position.IsVisible = insert;
        _position.SelectedIndex = insert && _original.IsEmpty ? 0 : -1;
        _fields.IsVisible = insert || CurrentOperation == Operation.Edit && selected is { Kind: DarwinAceKind.Allow or DarwinAceKind.Deny };
        _uuid.Text = selected?.Principal.Id ?? string.Empty;
        _kind.SelectedIndex = selected?.Kind == DarwinAceKind.Deny ? 1 : 0;
        foreach (var (bit, box) in _rights) box.IsChecked = (selected.GetValueOrDefault().Rights & bit) != 0;
        foreach (var (bit, box) in _inheritance) box.IsChecked = (selected.GetValueOrDefault().Flags & bit) != 0;
        _acceptRemoval.IsVisible = CurrentOperation == Operation.RemoveAcl;
        _acceptRemoval.IsChecked = false;
        _notice.Text = CurrentOperation == Operation.RemoveAcl ? PermissionsUiMsg.RemovalMayChangeAccess
            : !insert && selected is { Kind: DarwinAceKind.Opaque } ? PermissionsUiMsg.UnrecognizedEntry
            : _directory ? PermissionsUiMsg.RulesInOrderAndInheritance : PermissionsUiMsg.RulesInOrder;
        _entries.IsEnabled = true;
        _operation.IsEnabled = true;
        _reset.IsVisible = false;
        _setting = false;
        Changed?.Invoke();
    }

    private void OnEdit()
    {
        if (_setting) return;
        _entries.IsEnabled = false;
        _operation.IsEnabled = false;
        _reset.IsVisible = true;
        Changed?.Invoke();
    }
}
