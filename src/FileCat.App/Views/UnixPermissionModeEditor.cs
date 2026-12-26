using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.Core.FileSystem;
using FileCat.Core.Permissions;
using FileCat.App.Messages;

namespace FileCat.App.Views;

internal sealed class UnixPermissionModeEditor : StackPanel
{
    private static readonly (ModeClass Class, UnixFileMode[] Bits)[] Rows =
    [
        (ModeClass.Owner, [UnixFileMode.UserRead, UnixFileMode.UserWrite, UnixFileMode.UserExecute]),
        (ModeClass.Group, [UnixFileMode.GroupRead, UnixFileMode.GroupWrite, UnixFileMode.GroupExecute]),
        (ModeClass.Others, [UnixFileMode.OtherRead, UnixFileMode.OtherWrite, UnixFileMode.OtherExecute])
    ];

    private readonly Func<UnixFileMode, bool?> _initial;
    private UnixPermissionModeDraft _draft;
    private readonly TextBox _octal = new() { Width = 80 };
    private readonly TextBlock _summary = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly List<(CheckBox Box, UnixFileMode Bit)> _boxes = [];
    private bool _updating;

    internal UnixPermissionModeEditor(Func<UnixFileMode, bool?> initial, bool groupClassLimit)
    {
        _initial = initial;
        _draft = new(initial);
        Spacing = 4;
        // Only a selection whose objects differ has no octal value; a screen reader also reads the placeholder.
        if (Enum.GetValues<UnixFileMode>().Any(bit => bit is not UnixFileMode.None && initial(bit) is null))
            _octal.PlaceholderText = PermissionsUiMsg.Mixed;
        (UnixRight Right, Func<ModeClass, string> BoxName)[] columns =
            [(UnixRight.Read, PermissionsUiMsg.ReadBox), (UnixRight.Write, PermissionsUiMsg.WriteBox), (UnixRight.Execute, PermissionsUiMsg.ExecuteBox)];
        var grid = new Grid
        {
            ColumnDefinitions = new("*,Auto,Auto,Auto"), RowDefinitions = new("Auto,Auto,Auto,Auto"),
            ColumnSpacing = 12, HorizontalAlignment = HorizontalAlignment.Left
        };
        for (int c = 0; c < columns.Length; c++)
            Add(grid, new TextBlock { Text = PermissionsUiMsg.UnixRightName(columns[c].Right) }, 0, c + 1);
        for (int r = 0; r < Rows.Length; r++)
        {
            var (of, bits) = Rows[r];
            if (of == ModeClass.Group && groupClassLimit) of = ModeClass.GroupLimit;
            string label = of switch
            {
                ModeClass.Owner => PermissionsUiMsg.OwnerClass,
                ModeClass.Group => PermissionsUiMsg.GroupClass,
                ModeClass.GroupLimit => PermissionsUiMsg.EntryLimit,
                _ => PermissionsUiMsg.OthersClass
            };
            Add(grid, new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }, r + 1, 0);
            for (int c = 0; c < bits.Length; c++)
                Add(grid, Box(columns[c].BoxName(of), bits[c]), r + 1, c + 1);
        }
        Children.Add(grid);
        var special = new WrapPanel { Orientation = Orientation.Horizontal };
        special.Children.Add(Box(PermissionsUiMsg.SetUserId, UnixFileMode.SetUser, PermissionsUiMsg.SetUserId));
        special.Children.Add(Box(PermissionsUiMsg.SetGroupId, UnixFileMode.SetGroup, PermissionsUiMsg.SetGroupId));
        special.Children.Add(Box(PermissionsUiMsg.Sticky, UnixFileMode.StickyBit, PermissionsUiMsg.Sticky));
        Children.Add(special);
        AutomationProperties.SetName(_octal, PermissionsUiMsg.OctalName);
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Polite);
        Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children =
            { new TextBlock { Text = PermissionsUiMsg.Octal, VerticalAlignment = VerticalAlignment.Center }, _octal, _summary } });
        Children.Add(_error);
        RefreshDraft();

        _octal.PropertyChanged += (_, change) =>
        {
            if (_updating || change.Property != TextBox.TextProperty) return;
            _draft.EditOctal(_octal.Text);
            RefreshDraft();
            Changed?.Invoke();
        };
    }

    internal event Action? Changed;

    internal bool HasChanges => TryGetChange(out var change) && change.TouchedBits != 0;
    internal bool TryGetChange(out ChangePermissionMode change) => _draft.TryGetChange(_octal.Text, out change);

    internal void Discard()
    {
        _draft = new(_initial);
        RefreshDraft();
        Changed?.Invoke();
    }

    private CheckBox Box(string name, UnixFileMode bit, string? caption = null)
    {
        var box = new CheckBox { Content = caption, MinWidth = caption is null ? 0 : 24 };
        AutomationProperties.SetName(box, name);
        _boxes.Add((box, bit));
        box.IsCheckedChanged += (_, _) =>
        {
            if (_updating) return;
            _draft.ChangeBit(bit, box.IsChecked);
            RefreshDraft();
            Changed?.Invoke();
        };
        return box;
    }

    private void RefreshDraft()
    {
        _updating = true;
        _octal.Text = _draft.Octal;
        if (_draft.IsValid)
            foreach (var (box, bit) in _boxes)
            {
                box.IsThreeState = _initial(bit) is null;
                box.IsChecked = _draft.State(bit);
            }
        _updating = false;

        _error.IsVisible = !_draft.IsValid;
        _error.Text = _draft.IsValid ? string.Empty : PermissionsUiMsg.EnterOctal;
        AutomationProperties.SetHelpText(_octal, _draft.IsValid ? string.Empty : PermissionsUiMsg.EnterOctal);
        _summary.Text = !_draft.IsValid ? string.Empty : _draft.Mode is { } mode ? UnixPermissions.Format(mode) : PermissionsUiMsg.MixedMode;
    }

    private static void Add(Grid grid, Control child, int row, int column)
    {
        Grid.SetRow(child, row);
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }
}
