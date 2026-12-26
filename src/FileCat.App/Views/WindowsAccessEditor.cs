using System.Globalization;
using System.Security.AccessControl;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Services;
using FileCat.Core.FileSystem;
using FileCat.Core.Permissions;
using FileCat.Platform.Windows.Permissions;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

internal sealed class WindowsAccessEditor : StackPanel
{
    // Each right with its name for a file and, where a folder has another one, for a folder.
    private static readonly (FileSystemRights Right, LocalizedText Name, LocalizedText? FolderName)[] Rights =
    [
        (FileSystemRights.ReadData, PermissionsUiMsg.RightReadDataText, PermissionsUiMsg.RightListFolderText),
        (FileSystemRights.WriteData, PermissionsUiMsg.RightWriteDataText, PermissionsUiMsg.RightAddFilesText),
        (FileSystemRights.AppendData, PermissionsUiMsg.RightAppendDataText, PermissionsUiMsg.RightAddSubfoldersText),
        (FileSystemRights.ExecuteFile, PermissionsUiMsg.RightExecuteFileText, PermissionsUiMsg.RightTraverseFolderText),
        (FileSystemRights.ReadAttributes, PermissionsUiMsg.RightReadAttributesText, null),
        (FileSystemRights.WriteAttributes, PermissionsUiMsg.RightWriteAttributesText, null),
        (FileSystemRights.ReadExtendedAttributes, PermissionsUiMsg.RightReadExtendedAttributesText, null),
        (FileSystemRights.WriteExtendedAttributes, PermissionsUiMsg.RightWriteExtendedAttributesText, null),
        (FileSystemRights.Delete, PermissionsUiMsg.RightDeleteThisFileText, PermissionsUiMsg.RightDeleteThisFolderText),
        (FileSystemRights.ReadPermissions, PermissionsUiMsg.RightReadSecurityText, null),
        (FileSystemRights.ChangePermissions, PermissionsUiMsg.RightWriteDaclText, null),
        (FileSystemRights.TakeOwnership, PermissionsUiMsg.RightWriteOwnerText, null),
        (FileSystemRights.Synchronize, PermissionsUiMsg.RightSynchronizeText, null)
    ];
    private readonly WindowsDacl? _baseline;
    private readonly string _authority;
    private readonly ListBox _entries = new Controls.CountedListBox { MinHeight = 80, MaxHeight = 210, ItemsPanel = PermissionInspectorView.AllRows(), ItemTemplate =
        new FuncDataTemplate<string>((value, _) => new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap }) };
    private readonly CheckBox _add = new() { Content = PermissionsUiMsg.AddExplicitEntry };
    private readonly CheckBox _remove = new() { Content = PermissionsUiMsg.RemoveSelectedEntry };
    private readonly CheckBox _inheritFiles = new() { Content = PermissionsUiMsg.InheritIntoFiles };
    private readonly CheckBox _inheritFolders = new() { Content = PermissionsUiMsg.InheritIntoSubfolders };
    private readonly TextBox _sid = new() { PlaceholderText = "S-1-…", MinWidth = 175 };
    private readonly ComboBox _kind = new() { ItemsSource = new[] { PermissionsUiMsg.RuleAllow, PermissionsUiMsg.RuleDeny }, SelectedIndex = 0 };
    private readonly ComboBox _preset = new()
    {
        ItemsSource = new[] { WindowsAccessKind.Read, WindowsAccessKind.ReadAndExecute, WindowsAccessKind.Modify, WindowsAccessKind.FullControl }
            .Select(kind => kind.DisplayName().ToString()).ToArray(),
        SelectedIndex = 0
    };
    private readonly CheckBox _replace = new() { Content = PermissionsUiMsg.ReplaceOtherRights };
    private readonly Button _usePreset = new() { Content = PermissionsUiMsg.UsePreset };
    private readonly TextBox _mask = new() { MinWidth = 110 };
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel _special = new() { Orientation = Orientation.Horizontal };
    private readonly Button _reset = new() { Content = PermissionsUiMsg.DiscardEntryChanges, IsVisible = false };
    private readonly List<(uint Bit, CheckBox Box)> _advanced = [];
    private bool _setting;
    private uint _initialMask;

    internal WindowsAccessEditor(WindowsDacl? baseline, string authority, Func<string, Task>? copy, bool directory = false,
        bool allowInheritance = true)
    {
        _baseline = baseline;
        _authority = authority;
        Spacing = 8;
        AutomationProperties.SetName(_entries, PermissionsUiMsg.WindowsEntries);
        _entries.ItemsSource = baseline?.Entries.Select((entry, index) => PermissionsUiMsg.NumberedRule(index + 1, Describe(entry))).ToArray();
        AutomationProperties.SetName(_sid, PermissionsUiMsg.NewEntrySid);
        AutomationProperties.SetName(_kind, PermissionsUiMsg.NewEntryType);
        AutomationProperties.SetName(_preset, directory ? PermissionsUiMsg.FolderPreset : PermissionsUiMsg.FilePreset);
        AutomationProperties.SetName(_mask, PermissionsUiMsg.WindowsMask);
        AutomationProperties.SetLiveSetting(_notice, AutomationLiveSetting.Polite);
        if (baseline is not null) Children.Add(_entries);
        if (baseline is not null && copy is not null)
        {
            var copySid = new Button { Content = PermissionsUiMsg.CopySelectedSid };
            copySid.Click += async (_, _) => { if (Selected?.Principal is { } principal) await copy(principal.Id); };
            _entries.SelectionChanged += (_, _) => copySid.IsEnabled = Selected?.Principal.HasValue == true;
            copySid.IsEnabled = false;
            Children.Add(copySid);
        }
        Children.Add(baseline is null ? _reset : Row(_add, _remove, _reset));
        Children.Add(_special);
        _special.Children.Add(_kind);
        _special.Children.Add(_sid);
        if (directory && allowInheritance)
        {
            _special.Children.Add(_inheritFiles);
            _special.Children.Add(_inheritFolders);
            _inheritFiles.IsCheckedChanged += (_, _) => Refresh();
            _inheritFolders.IsCheckedChanged += (_, _) => Refresh();
        }
        Children.Add(Row(_preset, _replace, _usePreset));
        Children.Add(Row(new TextBlock { Text = PermissionsUiMsg.AdvancedMask, VerticalAlignment = VerticalAlignment.Center }, _mask));
        var advanced = new WrapPanel { Orientation = Orientation.Horizontal };
        var rights = directory
            ? Rights.Append((Right: FileSystemRights.DeleteSubdirectoriesAndFiles, Name: PermissionsUiMsg.RightDeleteChildrenText, FolderName: null)) : Rights;
        foreach (var right in rights)
        {
            var name = directory ? right.FolderName ?? right.Name : right.Name;
            var box = new CheckBox { Content = name.ToString() };
            uint bit = (uint)right.Right;
            _advanced.Add((bit, box));
            advanced.Children.Add(box);
            box.IsCheckedChanged += (_, _) =>
            {
                if (_setting || !TryMask(out uint current)) return;
                _mask.Text = FormatMask(box.IsChecked == true ? current | bit : current & ~bit);
            };
        }
        Children.Add(advanced);
        Children.Add(_notice);

        _entries.SelectionChanged += (_, _) => { if (!_setting) StartEntry(); };
        _add.IsCheckedChanged += (_, _) => { if (!_setting) StartEntry(); };
        _remove.IsCheckedChanged += (_, _) => Refresh();
        _kind.SelectionChanged += (_, _) => Refresh();
        _mask.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty) Refresh(); };
        _sid.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty) Refresh(); };
        _usePreset.Click += (_, _) =>
        {
            var mask = WindowsFileAccessRights.PresetMask((WindowsFileAccessPreset)_preset.SelectedIndex);
            if (_replace.IsChecked != true && TryMask(out uint existing)) mask |= existing;
            _mask.Text = FormatMask(mask | (_initialMask & ~WindowsFileAccessRights.Known));
        };
        _reset.Click += (_, _) =>
        {
            _setting = true;
            _add.IsChecked = false;
            _setting = false;
            StartEntry();
        };
        _entries.SelectedIndex = baseline is { Entries.Length: > 0 } ? 0 : -1;
        StartEntry();
    }

    internal event Action? Changed;
    private bool Adding => _baseline is null || _add.IsChecked == true;
    private WindowsAce? Selected => _baseline is { } baseline && (uint)_entries.SelectedIndex < (uint)baseline.Entries.Length
        ? baseline.Entries[_entries.SelectedIndex] : null;
    private bool CanEditSelected => Selected is { Kind: not WindowsAceKind.Opaque, Flags: var flags, Principal: not null } && (flags & 0x10) == 0;

    internal (PermissionDelta? Change, LocalizedText? Error) ReadChange()
    {
        if (!Adding && !CanEditSelected) return (null, null);
        if (!Adding && _remove.IsChecked == true) return (new ChangeWindowsAce(_entries.SelectedIndex, Selected!, null), null);
        if (!TryMask(out uint mask)) return (null, PermissionsUiMsg.EnterMaskText);
        if (!Adding && mask == _initialMask) return (null, null);
        if (mask == 0) return (null, PermissionsUiMsg.ChooseOneRightText);
        if ((mask & ~WindowsFileAccessRights.Known) != (_initialMask & ~WindowsFileAccessRights.Known))
            return (null, PermissionsUiMsg.KeepUnsupportedBitsText);
        try
        {
            if (Adding)
            {
                var principal = new Principal(PrincipalKind.WindowsSid, _sid.Text ?? string.Empty, _authority);
                byte flags = (byte)((_inheritFiles.IsChecked == true ? 1 : 0) | (_inheritFolders.IsChecked == true ? 2 : 0));
                var entry = WindowsPermissionAclPatch.SimpleEntry(_kind.SelectedIndex == 1 ? WindowsAceKind.Deny : WindowsAceKind.Allow,
                    principal, mask, flags);
                return (new AddWindowsAce(entry), null);
            }
            var selected = Selected!;
            return (new ChangeWindowsAce(_entries.SelectedIndex, selected,
                WindowsPermissionAclPatch.SimpleEntry(selected.Kind, selected.Principal!.Value, mask, selected.Flags)), null);
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException)
        { return (null, PermissionsUiMsg.EnterSidText); }
    }

    private void StartEntry()
    {
        _setting = true;
        _remove.IsChecked = false;
        _sid.Text = string.Empty;
        _inheritFiles.IsChecked = false;
        _inheritFolders.IsChecked = false;
        _initialMask = Adding ? 0 : WindowsFileAccessRights.MapGeneric(Selected?.Mask ?? 0);
        _mask.Text = FormatMask(_initialMask);
        _setting = false;
        Refresh();
    }

    private void Refresh()
    {
        if (_setting) return;
        _setting = true;
        bool editable = (Adding || CanEditSelected) && _remove.IsChecked != true;
        bool valid = TryMask(out uint mask);
        bool dirty = Adding || _remove.IsChecked == true || CanEditSelected && (!valid || mask != _initialMask);
        _entries.IsEnabled = !dirty;
        _add.IsEnabled = !dirty || Adding;
        _remove.IsEnabled = !Adding && CanEditSelected;
        _special.IsVisible = Adding;
        _reset.IsVisible = dirty;
        _mask.IsEnabled = _preset.IsEnabled = _replace.IsEnabled = _usePreset.IsEnabled = editable;
        foreach (var (bit, box) in _advanced)
        {
            box.IsEnabled = editable && valid;
            box.IsChecked = valid && (mask & bit) != 0;
        }
        bool denying = Adding ? _kind.SelectedIndex == 1 : Selected?.Kind == WindowsAceKind.Deny;
        var notice = denying && (mask & (uint)FileSystemRights.Synchronize) != 0 ? PermissionsUiMsg.DenyingSynchronizeText
            : !Adding && !CanEditSelected ? PermissionsUiMsg.SelectKnownEntryText : LocalizedText.Empty;
        _notice.Text = notice;
        _notice.IsVisible = !notice.IsEmpty;
        _setting = false;
        Changed?.Invoke();
    }

    private bool TryMask(out uint mask)
    {
        ReadOnlySpan<char> text = _mask.Text.AsSpan().Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        mask = 0;
        if (text.Length is < 1 or > 8 || !uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint raw)) return false;
        mask = WindowsFileAccessRights.MapGeneric(raw);
        return true;
    }

    internal static LocalizedText Describe(WindowsAce entry)
    {
        var flags = PermissionsUiMsg.RuleFlagsText(PermissionPresentation.Hex(entry.Flags, 2));
        if (entry.Kind == WindowsAceKind.Opaque) return Fmt.Parts(PermissionsUiMsg.OpaqueAceText(PermissionPresentation.Hex(entry.Type, 2)), flags);
        uint mask = WindowsFileAccessRights.MapGeneric(entry.Mask ?? 0);
        return Fmt.Parts(PermissionPresentation.WindowsType(entry), LocalizedText.Of(MessageArg.Code(entry.Principal?.Id)),
            LocalizedText.Of(MessageArg.Code(FormatMask(mask))), PermissionPresentation.SourcePart((entry.Flags & 0x10) != 0), flags);
    }

    [return: Technical]
    private static string FormatMask(uint mask) => PermissionPresentation.Hex(mask, 8);

    private static WrapPanel Row(params Control[] controls)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var control in controls) row.Children.Add(control);
        return row;
    }
}
