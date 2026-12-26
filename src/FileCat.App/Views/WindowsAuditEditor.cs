using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using FileCat.App.Services;
using FileCat.Core.FileSystem;
using FileCat.Core.Permissions;
using FileCat.Platform.Windows.Permissions;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

internal sealed class WindowsAuditEditor : StackPanel
{
    internal static string MaskLabel => PermissionsUiMsg.AuditMask;
    private readonly WindowsSacl _baseline;
    private readonly string _authority;
    private readonly ListBox _entries = new Controls.CountedListBox()
    {
        MinHeight = 80, MaxHeight = 200, ItemsPanel = PermissionInspectorView.AllRows(),
        ItemTemplate = new FuncDataTemplate<string>((value, _) => new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap })
    };
    private readonly CheckBox _add = new() { Content = PermissionsUiMsg.AddAuditEntry };
    private readonly CheckBox _remove = new() { Content = PermissionsUiMsg.RemoveSelectedEntry };
    private readonly TextBox _sid = new() { PlaceholderText = "S-1-…" };
    private readonly TextBox _mask = new();
    private readonly CheckBox _success = new() { Content = PermissionsUiMsg.AuditSuccessful };
    private readonly CheckBox _failure = new() { Content = PermissionsUiMsg.AuditFailed };
    private readonly Button _reset = new() { Content = PermissionsUiMsg.DiscardEntryChanges };
    private bool _setting;
    private string? _initialSid;
    private string? _initialMask;
    private byte _initialFlags;

    internal WindowsAuditEditor(WindowsSacl baseline, string authority)
    {
        _baseline = baseline;
        _authority = authority;
        Spacing = 7;
        AutomationProperties.SetName(_entries, PermissionsUiMsg.AuditEntries);
        AutomationProperties.SetName(_sid, PermissionsUiMsg.AuditAccountSid);
        // The spoken name is the visible label: NVDA said only "Audit rights mask, edit" for an empty mask, and speech
        // input users say what they see.
        AutomationProperties.SetName(_mask, MaskLabel);
        _entries.ItemsSource = baseline.Entries.Select((entry, index) => PermissionsUiMsg.NumberedRule(index + 1, Describe(entry))).ToArray();
        Children.Add(_entries);
        Children.Add(new WrapPanel { Children = { _add, _remove, _reset } });
        Children.Add(new TextBlock { Text = PermissionsUiMsg.AccountSid });
        Children.Add(_sid);
        Children.Add(new TextBlock { Text = MaskLabel });
        Children.Add(_mask);
        Children.Add(new WrapPanel { Children = { _success, _failure } });
        _entries.SelectionChanged += (_, _) => { if (!_setting) LoadEntry(); };
        _add.IsCheckedChanged += (_, _) => { if (!_setting) LoadEntry(); };
        _remove.IsCheckedChanged += (_, _) => Refresh();
        _sid.TextChanged += (_, _) => Refresh();
        _mask.TextChanged += (_, _) => Refresh();
        _success.IsCheckedChanged += (_, _) => Refresh();
        _failure.IsCheckedChanged += (_, _) => Refresh();
        _reset.Click += (_, _) =>
        {
            _setting = true;
            _add.IsChecked = false;
            LoadEntry();
        };
        _entries.SelectedIndex = baseline.Entries.IsEmpty ? -1 : 0;
        LoadEntry();
    }

    internal event Action? Changed;
    private WindowsAuditAce? Selected =>
        (uint)_entries.SelectedIndex < (uint)_baseline.Entries.Length ? _baseline.Entries[_entries.SelectedIndex] : null;
    private bool Editable => Selected is { } selected && WindowsPermissionAuditPatch.CanEditFileEntry(selected);
    private bool Adding => _add.IsChecked == true;
    private byte Flags => (byte)((_success.IsChecked == true ? WindowsPermissionAuditPatch.Success : 0) |
        (_failure.IsChecked == true ? WindowsPermissionAuditPatch.Failure : 0));
    private bool Dirty => Adding || _remove.IsChecked == true || Editable &&
        (_sid.Text != _initialSid || _mask.Text != _initialMask || Flags != _initialFlags);

    internal (PermissionDelta? Change, LocalizedText? Error) ReadChange()
    {
        if (!Dirty || !Adding && !Editable) return (null, null);
        int? index = Adding ? null : _entries.SelectedIndex;
        var expected = Adding ? null : Selected;
        if (_remove.IsChecked == true) return (new ChangeWindowsAuditAce(index, expected, null), null);
        if (Flags == 0) return (null, PermissionsUiMsg.ChooseAuditedAccessText);
        var text = _mask.Text.AsSpan().Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        if (text.Length is < 1 or > 8 || !uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint mask) ||
            mask == 0 || (mask & ~WindowsFileAccessRights.Known) != 0)
            return (null, PermissionsUiMsg.EnterAuditMaskText);
        try
        {
            var principal = new Principal(PrincipalKind.WindowsSid, _sid.Text?.Trim() ?? "", _authority);
            var replacement = WindowsPermissionAuditPatch.FileEntry(principal, mask, Flags);
            if (expected is not null && expected.Bytes.AsSpan().SequenceEqual(replacement.Bytes.AsSpan())) return (null, null);
            return (new ChangeWindowsAuditAce(index, expected, replacement), null);
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException)
        {
            return (null, PermissionsUiMsg.EnterAccountSidText);
        }
    }

    private void LoadEntry()
    {
        _setting = true;
        var selected = Adding ? null : Selected;
        _remove.IsChecked = false;
        _sid.Text = _initialSid = selected?.Principal?.Id ?? "";
        _mask.Text = _initialMask = selected?.Mask is uint mask ? PermissionPresentation.Hex(WindowsFileAccessRights.MapGeneric(mask), 8) : "";
        _success.IsChecked = selected?.AuditsSuccess == true || Adding;
        _failure.IsChecked = selected?.AuditsFailure == true;
        _initialFlags = Flags;
        _setting = false;
        Refresh();
    }

    private void Refresh()
    {
        if (_setting) return;
        bool dirty = Dirty;
        bool edit = (Adding || Editable) && _remove.IsChecked != true;
        _entries.IsEnabled = !dirty;
        _add.IsEnabled = !dirty || Adding;
        _remove.IsEnabled = !Adding && Editable;
        _reset.IsVisible = dirty;
        _sid.IsEnabled = _mask.IsEnabled = _success.IsEnabled = _failure.IsEnabled = edit;
        Changed?.Invoke();
    }

    internal static LocalizedText Describe(WindowsAuditAce? entry)
    {
        if (entry is null) return PermissionsUiMsg.NoAuditEntryText;
        var source = PermissionPresentation.SourcePart((entry.Flags & 0x10) != 0);
        var flags = PermissionsUiMsg.RuleFlagsText(PermissionPresentation.Hex(entry.Flags, 2));
        if (entry.Type != 2)
            return Fmt.Parts(entry.Type switch
            {
                0x11 => PermissionsUiMsg.IntegrityLabelText,
                0x12 => PermissionsUiMsg.ResourceAttributesText,
                0x13 => PermissionsUiMsg.CentralPolicyIdText,
                _ => PermissionsUiMsg.SystemAceText(PermissionPresentation.Hex(entry.Type, 2))
            }, source, flags);
        var events = (entry.AuditsSuccess, entry.AuditsFailure) switch
        {
            (true, true) => PermissionsUiMsg.SuccessAndFailureText,
            (true, false) => PermissionsUiMsg.SuccessText,
            (false, true) => PermissionsUiMsg.FailureText,
            _ => PermissionsUiMsg.NoAuditEventsText
        };
        return Fmt.Parts(events, LocalizedText.Of(MessageArg.Code(entry.Principal?.Id)),
            entry.Mask is uint mask ? PermissionsUiMsg.AccessMaskText(PermissionPresentation.Hex(mask, 8)) : null, source, flags);
    }
}
