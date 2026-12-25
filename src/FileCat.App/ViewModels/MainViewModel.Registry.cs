using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia;
using Avalonia.Platform.Storage;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Platform.Windows;
using Location = FileCat.Core.Resources.Location;
using System.Globalization;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private bool TryGetFocusedRegistryItem(out ItemRef item)
    {
        item = null!;
        var listing = ActiveTab?.Listing;
        if (listing is null || !listing.TryGetFocused(out var row) || row.Kind is not (EntryKind.RegistryKey or EntryKind.RegistryValue))
            return false;
        item = listing.GetItemRef(listing.FocusedStoreIndex);
        return item.Parent.Scheme == Schemes.Registry;
    }

    /// <summary>A key as FileCat shows it, for a message.</summary>
    private PathValue KeyPath(Location key) => PathValue.Shown(Services.Providers.Display(key));

    /// <summary>A value by its whole path.</summary>
    private LocalizedText ValuePath(Location key, string name) => name.Length == 0 ? RegistryMsg.DefaultValueOfText(KeyPath(key)) : ChildPath(key, name);

    private LocalizedText ChildPath(Location key, string name) => DialogText.ShownPath(Services.Providers.Display(key) + "\\" + name);

    /// <summary>A value's name whole; one without a name as Windows' Registry Editor shows it.</summary>
    private static LocalizedText ValueName(string name) => name.Length == 0 ? ControlsMsg.DefaultValueNameText : DialogText.WholeName(name);

    private async Task ExportRegistryAsync()
    {
        var location = ActiveTab?.Location;
        ItemRef? selected = TryGetFocusedRegistryItem(out var item) ? item : null;
        if (selected is null && (location?.Scheme != Schemes.Registry || location.Path.Length == 0)) return;
        var choices = new List<ChoiceItem>();
        if (location?.Scheme == Schemes.Registry && location.Path.Length > 0)
            choices.Add(new ChoiceItem(RegistryMsg.CurrentKeyAndSubtree, Services.Providers.Display(location)));
        if (selected is not null)
            choices.Add(selected.Kind == EntryKind.RegistryValue
                ? new ChoiceItem(RegistryMsg.SelectedValue, ValuePath(selected.Parent, selected.Name))
                : new ChoiceItem(RegistryMsg.SelectedKeyAndSubtree, ChildPath(selected.Parent, selected.Name)));
        var pick = await Dialogs.ChooseAsync(new ChoiceOptions(RegistryMsg.ExportTitle, choices.ToArray()) { Hint = RegistryMsg.ExportHint });
        if (pick.Index < 0) return;
        bool current = location?.Scheme == Schemes.Registry && location.Path.Length > 0 && pick.Index == 0;
        var key = current ? location! : selected!.Kind == EntryKind.RegistryKey
            ? selected.Parent.WithPath(selected.Parent.Path.Length == 0 ? selected.Name : selected.Parent.Path + "\\" + selected.Name)
            : selected.Parent;
        string? valueName = current || selected?.Kind != EntryKind.RegistryValue ? null : selected.Name;
        await ExportRegistrySelectionAsync(key, valueName);
    }

    private async Task ExportRegistrySelectionAsync(Location key, string? valueName)
    {
        // l10n: technical (the key's or the value's own name, and the extension of the format)
        string suggested = (valueName ?? key.Path[(key.Path.LastIndexOf('\\') + 1)..]).Replace(' ', '_') + ".reg";
        var path = await ChooseRegistryExportPathAsync(suggested);
        if (path is null || !await ConfirmRegistryExportDestinationAsync(path)) return;
        try
        {
            Notify(RegistryMsg.ExportingText);
            await Task.Run(() => RegistryInterchange.Export(key, valueName, path));
            Notify(RegistryMsg.ExportedText(KeyPath(key), PathValue.Local(path)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or
                                   System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            if (CanRequestAdministratorTask && AdministratorAccessDenied(ex))
                await RequestAdministratorRegistryExportAsync([(key, valueName)], Path.GetFileName(path));
            else Notify(RegistryMsg.ExportFailedText(ErrorText.ForPeople(ex)), true);
        }
    }

    private async Task<string?> ChooseRegistryExportPathAsync(string suggested)
    {
        var top = View.TopLevel;
        if (top is null) return null;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = RegistryMsg.SaveRegTitle,
            SuggestedFileName = suggested,
            DefaultExtension = "reg",
            FileTypeChoices = [new FilePickerFileType(RegistryMsg.RegistryFiles) { Patterns = ["*.reg"] }],
        });
        string? path = file?.TryGetLocalPath();
        if (path is null) { if (file is not null) Notify(RegistryMsg.ChooseLocalExportText, true); return null; }
        // l10n: technical (the extension of the format)
        return path.EndsWith(".reg", StringComparison.OrdinalIgnoreCase) ? path : path + ".reg";
    }

    private async Task<bool> ConfirmRegistryExportDestinationAsync(string path) => !File.Exists(path) ||
        await Dialogs.ConfirmAsync(RegistryMsg.ReplaceExportTitle, RegistryMsg.ReplaceExportQuestion(PathValue.Local(path)), RegistryMsg.ReplaceFile, danger: true);

    private async Task ImportRegistryAsync()
    {
        var tab = ActiveTab;
        var scope = tab?.Location;
        if (scope?.Scheme != Schemes.Registry || scope.Path.Length == 0) return;
        var top = View.TopLevel;
        if (top is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = RegistryMsg.ImportTitle(PathValue.Shown(scope.Path)),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(RegistryMsg.RegistryFiles) { Patterns = ["*.reg"] }],
        });
        var file = files.FirstOrDefault();
        string? path = file?.TryGetLocalPath();
        if (path is null) { if (file is not null) Notify(RegistryMsg.ChooseLocalRegText, true); return; }
        RegistryImportPlan plan;
        try
        {
            Notify(RegistryMsg.ReadingImportText);
            plan = await Task.Run(() => RegistryImport.Preview(path, scope));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or FormatException or NotSupportedException or System.ComponentModel.Win32Exception)
        { Notify(RegistryMsg.CannotPreviewImportText(ErrorText.ForPeople(ex)), true); return; }
        if (plan.Changes.Count == 0) { Notify(RegistryMsg.ImportChangesNothingText); return; }
        LocalizedText Describe(RegistryChange c)
        {
            LocalizedText Value() => c.Name.Length == 0 ? RegistryMsg.DefaultValueOfText(PathValue.Shown(c.Key.Path)) : DialogText.ShownPath(c.Key.Path + "\\" + c.Name);
            return c.Action switch
            {
                RegistryAction.CreateKey => RegistryMsg.StepAddKeyText(PathValue.Shown(c.Key.Path + "\\" + c.Name)),
                RegistryAction.DeleteKey => RegistryMsg.StepDeleteTreeText(PathValue.Shown(c.Key.Path + "\\" + c.Name)),
                RegistryAction.DeleteValue => RegistryMsg.StepDeleteValueText(Value()),
                RegistryAction.SetValue when c.Expected is null => RegistryMsg.StepAddValueText(Value(), RegistryValueCodec.TypeName(c.Desired!.Type), c.Desired.Data.Length),
                RegistryAction.SetValue => RegistryMsg.StepSetValueText(Value(), RegistryValueCodec.TypeName(c.Desired!.Type), c.Desired.Data.Length),
                _ => LocalizedText.Of(MessageArg.Code(c.Action.ToString())),
            };
        }
        const int shown = 200;
        var detail = RegistryImportPreview(Fmt.Lines([.. plan.Changes.Take(shown).Select(Describe),
            plan.Changes.Count > shown ? RegistryMsg.MoreChangesText(plan.Changes.Count - shown) : null]).ToString().ReplaceLineEndings());
        static LocalizedText? Counted(params ReadOnlySpan<(int Count, Func<long, LocalizedText> Text)> parts)
        {
            var items = new List<LocalizedText>();
            foreach (var (count, text) in parts)
                if (count > 0) items.Add(text(count));
            return items.Count == 0 ? null : Fmt.List(items, ListKind.Plain);
        }
        var counts = Fmt.Sentences(
            Counted((plan.AddedKeys, RegistryMsg.KeysText), (plan.AddedValues, RegistryMsg.ValuesText)) is { } added ? RegistryMsg.ImportAddsText(added) : null,
            Counted((plan.OverwrittenValues, RegistryMsg.ValuesText)) is { } overwritten ? RegistryMsg.ImportOverwritesText(overwritten) : null,
            Counted((plan.DeletedValues, RegistryMsg.ValuesText), (plan.DeletedTrees, RegistryMsg.SubtreesText)) is { } deleted ? RegistryMsg.ImportDeletesText(deleted) : null,
            RegistryMsg.IncomingBytesText(plan.DataBytes));
        var body = new StackPanel { Spacing = 8, Children =
        {
            OverlayDialogService.ReviewLine(RegistryMsg.ScopeText(KeyPath(scope))),
            OverlayDialogService.ReviewLine(RegistryMsg.FileText(PathValue.Local(path))),
            new TextBlock { Text = counts, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = RegistryMsg.ImportRules, TextWrapping = TextWrapping.Wrap },
            detail,
        } };
        var result = await Dialogs.ShowCustomAsync(RegistryMsg.ImportReviewTitle, body,
            [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(RegistryMsg.ImportChanges, "import", IsDefault: true)],
            resizable: true, behavior: new DialogBehavior { SizeKey = "registry.import-review" });
        if (result as string != "import") return;
        var job = Services.Jobs.Submit(new JobRequest
        {
            Kind = JobKind.Registry,
            RegistryChanges = plan.Changes,
            Destination = scope,
            Description = RegistryMsg.ImportJobText(plan.Changes.Count, Path.GetFileName(path)),
        });
        Track(job, tab!);
    }

    internal static TextBox RegistryImportPreview(string text) => new()
    {
        Text = text,
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        MinWidth = 220, MinHeight = 220, MaxHeight = 350,
    };

    private static LocalizedText? RegistryNameError(string name, bool key) =>
        name.Contains('\0') || name.Length > 16383 || key && (name.Length == 0 || name.Contains('\\'))
            ? RegistryMsg.InvalidNameText : null;

    private RegistryValueSnapshot ReadRegistrySnapshot(ItemRef item)
    {
        using var key = WindowsRegistryProvider.Open(item.Parent, false);
        var raw = RegistryRaw.Read(key, item.Name);
        if (raw.Data.Length != raw.Length) throw Fault.New<IOException>(RegistryMsg.TooLargeToEditText(RegistryRaw.EditLimit));
        return new RegistryValueSnapshot(raw.Type, raw.Data);
    }

    private void SubmitRegistry(RegistryChange change, LocalizedText title, ItemRef? source = null, string? focus = null)
    {
        var tab = ActiveTab;
        if (tab is null) return;
        var job = Services.Jobs.Submit(new JobRequest
        {
            Kind = JobKind.Registry,
            Registry = change,
            Sources = source is null ? [] : [source],
            Destination = change.TargetKey ?? change.Key,
            Description = title,
        });
        Track(job, tab);
        if (focus is not null) _focusAfter[job] = focus;
    }

    private async Task CreateRegistryAsync()
    {
        var loc = ActiveTab?.Location;
        if (loc is null || (Services.Providers.For(loc).GetCapabilities(loc) & LocationCapabilities.CreateDirectory) == 0)
        {
            Notify(RegistryMsg.CreateNeedsWritableKeyText, true);
            return;
        }
        var choice = await Dialogs.ChooseAsync(new ChoiceOptions(RegistryMsg.CreateTitle, [
            new ChoiceItem(RegistryMsg.KeyChoice, RegistryMsg.KeyChoiceDetail), new ChoiceItem(RegistryMsg.ValueChoice, RegistryMsg.ValueChoiceDetail),
        ]) { Hint = RegistryMsg.CreateHint() });
        if (choice.Index < 0) return;
        bool key = choice.Index == 0;
        var named = await Dialogs.PromptAsync(new PromptOptions(key ? RegistryMsg.CreateKeyTitle : RegistryMsg.CreateValueTitle, key ? RegistryMsg.NewKeyName : RegistryMsg.ValueNamePrompt)
        {
            Validate = n => RegistryNameError(n, key),
            ConfirmText = RegistryMsg.Next,
        });
        if (named is null) return;
        if (key)
        {
            SubmitRegistry(new RegistryChange(RegistryAction.CreateKey, loc, named.Text), RegistryMsg.CreateKeyJobText(named.Text), focus: named.Text);
            return;
        }
        using (var opened = WindowsRegistryProvider.Open(loc, false))
            if (RegistryRaw.ReadIfPresent(opened, named.Text, RegistryRaw.PreviewLimit) is not null)
            {
                Notify(RegistryMsg.ValueExistsText(), true);
                return;
            }
        var desired = await EditRegistryDialogAsync(named.Text, null, loc);
        if (desired is null) return;
        SubmitRegistry(new RegistryChange(RegistryAction.SetValue, loc, named.Text, Desired: desired),
            RegistryMsg.CreateValueJobText(ValueName(named.Text)), focus: named.Text);
    }

    private async Task EditRegistryValueAsync(ItemRef item)
    {
        try
        {
            var original = await Task.Run(() => ReadRegistrySnapshot(item));
            var desired = await EditRegistryDialogAsync(item.Name, original, item.Parent);
            if (desired is null || desired.Type == original.Type && desired.Data.AsSpan().SequenceEqual(original.Data)) return;
            if (!await Dialogs.ConfirmAsync(RegistryMsg.SaveValueTitle,
                DialogText.Paragraphs(RegistryMsg.WriteValueQuestionText(ValueName(item.Name), KeyPath(item.Parent)), Fmt.Sentences(
                    RegistryMsg.ValueChangeText(RegistryValueCodec.TypeName(original.Type), RegistryValueCodec.TypeName(desired.Type), original.Data.Length, desired.Data.Length),
                    RegistryMsg.ValueChangeChecksText)), RegistryMsg.SaveValue)) return;
            SubmitRegistry(new RegistryChange(RegistryAction.SetValue, item.Parent, item.Name, original, desired),
                RegistryMsg.EditValueJobText(ValueName(item.Name)), item);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Notify(RegistryMsg.CannotEditValueText(ErrorText.ForPeople(ex)), true);
        }
    }

    private async Task<RegistryValueSnapshot?> EditRegistryDialogAsync(string name, RegistryValueSnapshot? original, Location? watch = null)
    {
        var current = original is null ? null : new RegistryValueData(original.Type, original.Data, original.Data.Length);
        bool rawOnly = false;
        string initial = current is null ? "" : RegistryValueCodec.Format(current, out rawOnly);
        var types = RegistryValueCodec.EditableTypes.Concat(current is null ? [] : [current.Type]).Distinct().ToArray();
        var names = types.Select(RegistryValueCodec.TypeName).ToArray();
        var type = new ComboBox { ItemsSource = names, SelectedIndex = current is null ? 0 : Array.IndexOf(types, current.Type), MinWidth = 180 };
        Avalonia.Automation.AutomationProperties.SetName(type, RegistryMsg.ValueType);
        var input = new TextBox { Text = initial, MinWidth = 500, MaxHeight = 280, PlaceholderText = RegistryMsg.StoredData }; // lines: set per type below
        Avalonia.Automation.AutomationProperties.SetName(input, RegistryMsg.ValueData);
        var reinterpret = new CheckBox { Content = RegistryMsg.Reinterpret, IsVisible = original is not null };
        var preview = new TextBlock { HorizontalAlignment = HorizontalAlignment.Left, TextWrapping = TextWrapping.Wrap, MaxWidth = 650, Classes = { "muted" } };
        // Shown only while they say something (empty lines would still take the dialog's spacing).
        var issue = new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "error" }, IsVisible = false };
        var changed = new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "error" }, IsVisible = false };
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock { Text = RegistryMsg.EditorHint(ValueName(name)), TextWrapping = TextWrapping.Wrap });
        body.Children.Add(type);
        body.Children.Add(input);
        body.Children.Add(reinterpret);
        body.Children.Add(preview);
        body.Children.Add(issue);
        body.Children.Add(changed);
        using var monitor = watch is null ? null : new RegistryChangeMonitor(watch,
            () => Services.Ui.Post(() => (changed.Text, changed.IsVisible) = (RegistryMsg.KeyChangedMeanwhile, true)),
            _ => Services.Ui.Post(() => (changed.Text, changed.IsVisible) = (RegistryMsg.WatchStopped, true)));
        RegistryValueSnapshot? parsed = null;
        void Refresh()
        {
            uint selected = types[Math.Max(0, type.SelectedIndex)];
            bool retype = original is not null && selected != original.Type && reinterpret.IsChecked == true;
            reinterpret.IsVisible = original is not null && selected != original.Type;
            bool hex = selected == 3 || !RegistryValueCodec.EditableTypes.Contains(selected) || rawOnly && original?.Type == selected;
            input.PlaceholderText = hex ? RegistryMsg.HexExample("00 FF 2A") : selected is 4 or 11 ? RegistryMsg.NumberExample : selected == 7 ? RegistryMsg.StringPerLine : RegistryMsg.StoredText;
            // Lines only where the data has them (strings of a multi-string, rows of bytes): a number or a string is one
            // line, and Enter saves it.
            bool lines = hex || selected == 7;
            input.AcceptsReturn = lines;
            input.MinHeight = lines ? 80 : 0;
            input.TextWrapping = selected is 4 or 11 ? TextWrapping.NoWrap : TextWrapping.Wrap;
            if (retype) parsed = new RegistryValueSnapshot(selected, original!.Data);
            else if (RegistryValueCodec.TryParse(selected, input.Text ?? "", hex, out var bytes, out var error)) parsed = new RegistryValueSnapshot(selected, bytes);
            else { parsed = null; issue.Text = error; issue.IsVisible = true; preview.Text = ""; return; }
            issue.Text = "";
            issue.IsVisible = false;
            preview.Text = RegistryMsg.Preview(RegistryValueCodec.TypeName(selected), parsed.Data.Length, RegistryRaw.Preview(new RegistryValueData(selected, parsed.Data, parsed.Data.Length)));
        }
        type.SelectionChanged += (_, _) => Refresh();
        input.TextChanged += (_, _) => Refresh();
        reinterpret.IsCheckedChanged += (_, _) => Refresh();
        Refresh();
        var result = await Dialogs.ShowCustomAsync(original is null ? RegistryMsg.CreateRegistryValueTitle : RegistryMsg.EditRegistryValueTitle, body,
            [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(DialogContractsMsg.Save, "save", IsDefault: true)], input,
            () => parsed is not null);
        return result as string == "save" ? parsed : null;
    }

    private const int MaxRegistryBatch = 1000;

    /// <summary>Marked Registry items, or the focused one when none are marked (plan §4.3); null with a reason otherwise.</summary>
    private IReadOnlyList<ItemRef>? RegistryBatch(bool delete)
    {
        var sel = SourceSelection();
        if (sel is null) return null;
        var items = sel.Value.Items;
        if (items.Count > MaxRegistryBatch)
        {
            Notify(delete ? RegistryMsg.DeleteAtMostText(MaxRegistryBatch) : RegistryMsg.CopyAtMostText(MaxRegistryBatch), true);
            return null;
        }
        var list = items.ToList();
        if (list.Any(i => i.Parent.Scheme != Schemes.Registry || i.Kind is not (EntryKind.RegistryKey or EntryKind.RegistryValue))) return null;
        if (list.Any(i => i.Kind == EntryKind.RegistryKey && i.Parent.Path.Length == 0))
        {
            Notify(RegistryMsg.RootsAreNoItemsText, true);
            return null;
        }
        return list;
    }

    private static Location KeyOf(ItemRef item) => item.Parent.WithPath(item.Parent.Path.Length == 0 ? item.Name : item.Parent.Path + "\\" + item.Name);

    /// <summary>A key's or a value's name, for a message.</summary>
    private static LocalizedText Label(ItemRef item) => item.Kind == EntryKind.RegistryValue ? ValueName(item.Name) : DialogText.WholeName(item.Name);

    /// <summary>The name that FileCat proposes for the file of an exported key or value.</summary>
    private static string ProposedFileName(string name, [Technical] string extension) => name.Length == 0
        ? RegistryMsg.DefaultValueFileName(extension) : FileStem(name) + extension;

    internal static string FileStem(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private sealed record RegistryPreflight(List<RegistryChange> Changes, int Keys, int Values, int NestedKeys, int NestedValues, long Bytes, int Links);

    /// <summary>Captures what F8 will delete: each value's exact data, each subtree's fingerprint (guards in the job).</summary>
    private RegistryPreflight PreflightDelete(IReadOnlyList<ItemRef> items)
    {
        var changes = new List<RegistryChange>();
        int keys = 0, values = 0, nestedKeys = 0, nestedValues = 0, links = 0;
        long bytes = 0;
        foreach (var item in items)
        {
            if (item.Kind == EntryKind.RegistryValue)
            {
                var snapshot = ReadRegistrySnapshot(item);
                changes.Add(new RegistryChange(RegistryAction.DeleteValue, item.Parent, item.Name, snapshot));
                values++;
                bytes += snapshot.Data.Length;
                continue;
            }
            var scope = RegistryTree.Scan(KeyOf(item));
            changes.Add(new RegistryChange(RegistryAction.DeleteKey, item.Parent, item.Name, TreeDigest: RegistryTree.Digest(scope)));
            keys++;
            nestedKeys += scope.KeyCount - 1;
            nestedValues += scope.ValueCount;
            bytes += scope.DataBytes;
            links += scope.LinkCount;
        }
        return new RegistryPreflight(changes, keys, values, nestedKeys, nestedValues, bytes, links);
    }

    private async Task DeleteRegistryAsync()
    {
        var items = RegistryBatch(delete: true);
        if (items is null) return;
        if (items.Any(i => RegistryAliases.IsAliasPath(i.Parent.Path))) { Notify(RegistryAliases.ReadOnlyReason, true); return; }
        RegistryPreflight plan;
        try
        {
            Notify(RegistryMsg.InspectingBeforeDeleteText);
            plan = await Task.Run(() => PreflightDelete(items));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            Notify(RegistryMsg.CannotInspectDeleteText(ErrorText.ForPeople(ex)), true);
            return;
        }
        LocalizedText nested = Fmt.List([RegistryMsg.KeysText(plan.NestedKeys), RegistryMsg.ValuesText(plan.NestedValues)], ListKind.Plain);
        var question = items.Count > 1
            ? Fmt.Sentences(RegistryMsg.DeleteItemsQuestionText(
                Fmt.List([.. plan.Values > 0 ? [RegistryMsg.ValuesText(plan.Values)] : Array.Empty<LocalizedText>(),
                    .. plan.Keys > 0 ? [RegistryMsg.KeysText(plan.Keys)] : Array.Empty<LocalizedText>()], ListKind.Plain),
                RegistryMsg.DataBytesText(plan.Bytes)), plan.Keys > 0 ? RegistryMsg.BeneathTheKeysText(nested) : null)
            : plan.Keys == 1
                ? RegistryMsg.DeleteKeyQuestionText(PathValue.Shown(Services.Providers.Display(items[0].Parent) + "\\" + items[0].Name),
                    Fmt.List([RegistryMsg.KeysText(plan.NestedKeys), RegistryMsg.ValuesText(plan.NestedValues), RegistryMsg.DataBytesText(plan.Bytes)], ListKind.Plain))
                : RegistryMsg.DeleteValueQuestionText(ValuePath(items[0].Parent, items[0].Name), RegistryMsg.DataBytesText(plan.Bytes));
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock { HorizontalAlignment = HorizontalAlignment.Left, TextWrapping = TextWrapping.Wrap, MaxWidth = 640, Text = question });
        body.Children.Add(new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            TextWrapping = TextWrapping.Wrap, MaxWidth = 640, Classes = { "muted" },
            Text = Fmt.Sentences(RegistryMsg.DeleteNotesText(), plan.Links > 0 ? RegistryMsg.LinksDeletedText(plan.Links) : null),
        });
        var backup = new CheckBox
        {
            Content = RegistryMsg.BackupFirst(PathValue.Local(Services.Paths.RegistryBackupDirectory)),
            IsChecked = plan.Keys > 0 && plan.Links == 0,
            IsVisible = plan.Links == 0,
        };
        body.Children.Add(backup);
        if (plan.Links > 0)
            body.Children.Add(new TextBlock { HorizontalAlignment = HorizontalAlignment.Left, TextWrapping = TextWrapping.Wrap, MaxWidth = 640, Classes = { "muted" }, Text = RegistryMsg.NoBackupForLinks });
        var answer = await Dialogs.ShowCustomAsync(RegistryMsg.DeleteTitle, body,
            [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(DialogContractsMsg.DeletePermanently, "delete", IsDefault: true, IsDanger: true)]);
        if (answer as string != "delete") return;
        if (WindowsTokenAuthority.IsHighIntegrity && backup.IsChecked == true && backup.IsVisible)
        {
            Notify(RegistryMsg.BackupNeedsUserText, true);
            return;
        }
        string? backupPath = null;
        if (backup.IsChecked == true && backup.IsVisible)
        {
            string stem = items[0].Name.Length == 0 ? "(Default)" : FileStem(items[0].Name); // l10n: stored-form (the name of the backup file)
            backupPath = Path.Combine(Services.Paths.RegistryBackupDirectory, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + " " + stem + ".reg");
            try
            {
                Notify(RegistryMsg.SavingBackupText);
                await Task.Run(() => RegistryInterchange.ExportMany(
                    items.Select(i => i.Kind == EntryKind.RegistryKey ? (KeyOf(i), (string?)null) : (i.Parent, (string?)i.Name)).ToList(), backupPath));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
            {
                if (!await Dialogs.ConfirmAsync(RegistryMsg.BackupFailedTitle, DialogText.Paragraphs(RegistryMsg.BackupNotSavedText(ErrorText.ForPeople(ex)),
                    RegistryMsg.DeleteWithoutBackupQuestionText), RegistryMsg.DeleteWithoutBackup, danger: true))
                    return;
                backupPath = null;
            }
        }
        var job = Services.Jobs.Submit(new JobRequest
        {
            Kind = JobKind.Registry,
            RegistryChanges = plan.Changes,
            Sources = items,
            Destination = items[0].Parent,
            Description = items.Count > 1 ? RegistryMsg.DeleteItemsJobText(items.Count)
                : plan.Keys == 1 ? RegistryMsg.DeleteSubtreeJobText(items[0].Name) : RegistryMsg.DeleteValueJobText(ValueName(items[0].Name)),
        });
        if (ActiveTab is { } tab) Track(job, tab);
        if (backupPath is not null)
            Notify(RegistryMsg.BackupSavedText(PathValue.Local(backupPath)));
    }

    private async Task RenameRegistryAsync()
    {
        if (!TryGetFocusedRegistryItem(out var item)) return;
        var named = await Dialogs.PromptAsync(new PromptOptions(RegistryMsg.RenameTitle, RegistryMsg.NewNamePrompt)
        {
            Text = item.Name,
            Validate = n => RegistryNameError(n, item.Kind == EntryKind.RegistryKey) ?? (n == item.Name ? RegistryMsg.NameUnchangedText : null),
            ConfirmText = DialogContractsMsg.Rename,
        });
        if (named is null) return;
        if (item.Kind == EntryKind.RegistryKey)
            SubmitRegistry(new RegistryChange(RegistryAction.RenameKey, item.Parent, item.Name, TargetName: named.Text),
                RegistryMsg.RenameKeyJobText(item.Name, named.Text), item, named.Text);
        else
        {
            var original = await Task.Run(() => ReadRegistrySnapshot(item));
            if (!await Dialogs.ConfirmAsync(RegistryMsg.RenameValueTitle, RegistryMsg.RenameValueRules, RegistryMsg.RenameValue)) return;
            SubmitRegistry(new RegistryChange(RegistryAction.RenameValue, item.Parent, item.Name, original, TargetKey: item.Parent, TargetName: named.Text),
                RegistryMsg.RenameValueJobText(ValueName(item.Name), ValueName(named.Text)), item, named.Text);
        }
    }

    private async Task CopyRegistryAsync()
    {
        var items = RegistryBatch(delete: false);
        if (items is null) return;
        var target = Workspace.ActiveTarget?.ActiveTab?.Location;
        if (target is null) { Notify(RegistryMsg.ChooseTargetPanelText); return; }
        await CopyRegistryItemsAsync(items, target);
    }

    private async Task CopyRegistryItemsAsync(IReadOnlyList<ItemRef> items, Location target)
    {
        if (items.Count == 0 || items.Count > MaxRegistryBatch ||
            items.Any(i => i.Parent.Scheme != Schemes.Registry || i.Kind is not (EntryKind.RegistryKey or EntryKind.RegistryValue) ||
                i.Kind == EntryKind.RegistryKey && i.Parent.Path.Length == 0))
        {
            Notify(RegistryMsg.CopyAtMostKeysOrValuesText(MaxRegistryBatch), true);
            return;
        }
        if (target is { IsFileSystem: true })
        {
            // Typed Registry data never becomes a byte file silently; the named export is offered instead (plan §12.1).
            await ExportRegistryToFolderAsync(items, target);
            return;
        }
        if (target.Scheme != Schemes.Registry || target.Path.Length == 0)
        {
            Notify(RegistryMsg.ChooseKeyOrFolderText);
            return;
        }
        if (RegistryAliases.IsAliasPath(target.Path)) { Notify(RegistryAliases.ReadOnlyReason, true); return; }
        if (items.Count == 1) await CopyOneRegistryItemAsync(items[0], target);
        else await CopyRegistryBatchAsync(items, target);
    }

    private async Task ExportRegistryToFolderAsync(IReadOnlyList<ItemRef> items, Location folder)
    {
        if (items.Select(i => WindowsRegistryProvider.ViewOf(i.Parent.Session)).Distinct().Count() > 1)
        {
            Notify(RegistryMsg.OneViewPerFileText, true);
            return;
        }
        string parent = Path.GetFileName(items[0].Parent.Path);
        // l10n: technical (the key's own name, and the extension of the format)
        string proposed = parent.Length == 0 ? RegistryMsg.RegistryFileName(".reg") : FileStem(parent) + ".reg";
        var named = await Dialogs.PromptAsync(new PromptOptions(RegistryMsg.ExportToFileTitle,
            items.Count == 1 ? RegistryMsg.ExportOnePrompt(Label(items[0]), PathValue.Local(folder.Path)) : RegistryMsg.ExportManyPrompt(items.Count, PathValue.Local(folder.Path)))
        {
            Text = items.Count == 1 ? ProposedFileName(items[0].Name, ".reg") : proposed,
            SelectStem = true,
            ConfirmText = DialogContractsMsg.Export,
            Validate = n => n.EndsWith(".reg", StringComparison.OrdinalIgnoreCase) && n.Length > 4 && n.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                ? null : RegistryMsg.EnterRegName,
        });
        if (named is null) return;
        string path = Path.Combine(folder.Path, named.Text);
        if (!await ConfirmRegistryExportDestinationAsync(path)) return;
        var selection = items.Select(i => i.Kind == EntryKind.RegistryKey ? (KeyOf(i), (string?)null) : (i.Parent, (string?)i.Name)).ToArray();
        try
        {
            Notify(RegistryMsg.ExportingToRegText);
            await Task.Run(() => RegistryInterchange.ExportMany(selection, path));
            Notify(RegistryMsg.ExportedToFileText(PathValue.Local(path)));
            RefreshTabsShowing(folder.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or
                                   System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            if (CanRequestAdministratorTask && AdministratorAccessDenied(ex))
                await RequestAdministratorRegistryExportAsync(selection, named.Text);
            else Notify(RegistryMsg.ExportFailedText(ErrorText.ForPeople(ex)), true);
        }
    }

    /// <summary>Several items keep their names; existing destination items are reported and never overwritten.</summary>
    private async Task CopyRegistryBatchAsync(IReadOnlyList<ItemRef> items, Location target)
    {
        (List<RegistryChange> Changes, List<ItemRef> Copied, List<LocalizedText> Existing, int NestedKeys, int NestedValues, int Links) plan;
        try
        {
            Notify(RegistryMsg.InspectingBeforeCopyText);
            plan = await Task.Run(() =>
            {
                var changes = new List<RegistryChange>();
                var copied = new List<ItemRef>();
                var existing = new List<LocalizedText>();
                int nestedKeys = 0, nestedValues = 0, links = 0;
                using var destination = WindowsRegistryProvider.Open(target, writable: false);
                foreach (var item in items)
                {
                    if (item.Kind == EntryKind.RegistryValue)
                    {
                        if (RegistryRaw.ReadIfPresent(destination, item.Name, RegistryRaw.PreviewLimit) is not null) { existing.Add(Label(item)); continue; }
                        changes.Add(new RegistryChange(RegistryAction.CopyValue, item.Parent, item.Name, ReadRegistrySnapshot(item), TargetKey: target, TargetName: item.Name));
                    }
                    else
                    {
                        if (RegistryRaw.SubKeyExists(destination, item.Name)) { existing.Add(Label(item)); continue; }
                        var scope = RegistryTree.Scan(KeyOf(item));
                        if (scope.LinkCount > 0) { links += scope.LinkCount; continue; }
                        nestedKeys += scope.KeyCount - 1;
                        nestedValues += scope.ValueCount;
                        changes.Add(new RegistryChange(RegistryAction.CopyKey, item.Parent, item.Name, TargetKey: target, TargetName: item.Name,
                            TreeDigest: RegistryTree.Digest(scope)));
                    }
                    copied.Add(item);
                }
                return (changes, copied, existing, nestedKeys, nestedValues, links);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            Notify(RegistryMsg.CannotInspectCopyText(ErrorText.ForPeople(ex)), true);
            return;
        }
        if (plan.Changes.Count == 0)
        {
            Notify(plan.Existing.Count > 0 ? RegistryMsg.AllNamesExistText : RegistryMsg.OnlyLinksSelectedText, true);
            return;
        }
        if (!await Dialogs.ConfirmAsync(RegistryMsg.CopyItemsTitle, Fmt.Sentences(
                RegistryMsg.CopyItemsQuestionText(KeyPath(target), RegistryMsg.ItemsText(plan.Changes.Count)),
                plan.NestedKeys + plan.NestedValues > 0
                    ? RegistryMsg.BeneathThemText(Fmt.List([RegistryMsg.KeysText(plan.NestedKeys), RegistryMsg.ValuesText(plan.NestedValues)], ListKind.Plain)) : null,
                RegistryMsg.CopiesInheritText,
                plan.Existing.Count > 0 ? RegistryMsg.NamesSkippedText(plan.Existing.Count, Fmt.List(plan.Existing, ListKind.Plain, 5, plan.Existing.Count - 5)) : null,
                plan.Links > 0 ? RegistryMsg.LinkKeysSkippedText : null), DialogContractsMsg.Copy))
            return;
        var job = Services.Jobs.Submit(new JobRequest
        {
            Kind = JobKind.Registry,
            RegistryChanges = plan.Changes,
            Sources = plan.Copied,
            Destination = target,
            Description = RegistryMsg.CopyItemsJobText(plan.Changes.Count),
        });
        if (ActiveTab is { } tab) Track(job, tab);
    }

    private async Task CopyOneRegistryItemAsync(ItemRef item, Location target)
    {
        if (item.Kind == EntryKind.RegistryKey)
        {
            RegistryTreeSnapshot scope;
            try
            {
                Notify(RegistryMsg.InspectingSubtreeText);
                scope = await Task.Run(() => RegistryTree.Scan(item.Parent.WithPath(item.Parent.Path + "\\" + item.Name)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                Notify(RegistryMsg.CannotInspectSubtreeText(ErrorText.ForPeople(ex)), true);
                return;
            }
            if (scope.LinkCount > 0)
            {
                Notify(RegistryMsg.SubtreeHasLinksText(scope.LinkCount), true);
                return;
            }
            var targetName = await Dialogs.PromptAsync(new PromptOptions(RegistryMsg.CopyKeyTitle, Fmt.Lines(RegistryMsg.CopyKeyDestinationText(KeyPath(target)), RegistryMsg.NewKeyNameText))
            {
                Text = item.Name, Validate = n => RegistryNameError(n, true), ConfirmText = RegistryMsg.ReviewCopy,
            });
            if (targetName is null) return;
            if (!await Dialogs.ConfirmAsync(RegistryMsg.CopySubtreeTitle, Fmt.Sentences(
                RegistryMsg.CopyItemsQuestionText(PathValue.Shown(Services.Providers.Display(target) + "\\" + targetName.Text),
                    Fmt.List([RegistryMsg.KeysText(scope.KeyCount), RegistryMsg.ValuesText(scope.ValueCount), RegistryMsg.DataBytesText(scope.DataBytes)], ListKind.Plain)),
                RegistryMsg.CopySubtreeRulesText), RegistryMsg.CopySubtree)) return;
            SubmitRegistry(new RegistryChange(RegistryAction.CopyKey, item.Parent, item.Name,
                TargetKey: target, TargetName: targetName.Text, TreeDigest: RegistryTree.Digest(scope)),
                RegistryMsg.CopySubtreeJobText(item.Name), item);
            return;
        }
        var name = await Dialogs.PromptAsync(new PromptOptions(RegistryMsg.CopyValueTitle, Fmt.Lines(RegistryMsg.CopyKeyDestinationText(KeyPath(target)), RegistryMsg.NamePromptText))
        {
            Text = item.Name, Validate = n => RegistryNameError(n, false), ConfirmText = DialogContractsMsg.Copy,
        });
        if (name is null) return;
        var original = await Task.Run(() => ReadRegistrySnapshot(item));
        if (!await Dialogs.ConfirmAsync(RegistryMsg.CopyValueTitle, Fmt.Sentences(
            RegistryMsg.CopyValueQuestionText(RegistryValueCodec.TypeName(original.Type), original.Data.Length, ValuePath(target, name.Text)),
            RegistryMsg.NoSilentOverwriteText), RegistryMsg.CopyValue)) return;
        SubmitRegistry(new RegistryChange(RegistryAction.CopyValue, item.Parent, item.Name, original, TargetKey: target, TargetName: name.Text),
            RegistryMsg.CopyValueJobText(ValueName(item.Name)), item);
    }

    private void ViewRegistryValue(ItemRef item, bool raw) => _ = ViewRegistryValueAsync(item, raw);

    private async Task ViewRegistryKeyAsync(ItemRef item)
    {
        var location = item.Parent.WithPath(item.Parent.Path.Length == 0 ? item.Name : item.Parent.Path + "\\" + item.Name);
        try
        {
            if ((item.Flags & EntryFlags.Link) != 0)
            {
                using var parent = WindowsRegistryProvider.Open(item.Parent, false);
                string? target = await Task.Run(() => RegistryRaw.LinkTarget(parent, item.Name));
                await Dialogs.AlertAsync(RegistryMsg.LinkTitle, DialogText.Paragraphs(
                    Fmt.Lines(DialogText.ShownPath(Services.Providers.Display(location)), target is null ? RegistryMsg.LinkTargetUnavailableText : RegistryMsg.LinkTargetText(PathValue.Shown(target))),
                    RegistryMsg.LinkOpenHintText()));
                return;
            }
            var details = await Task.Run(() =>
            {
                using var key = WindowsRegistryProvider.Open(location, false);
                return (key.SubKeyCount, key.ValueCount, Acl: RegistryAcl.Inspect(location));
            });
            await Dialogs.AlertAsync(RegistryMsg.KeyTitle, DialogText.Paragraphs(
                Fmt.Lines(DialogText.ShownPath(Services.Providers.Display(location)),
                    Fmt.Parts(RegistryMsg.DirectSubkeysText(details.SubKeyCount), RegistryMsg.DirectValuesText(details.ValueCount))),
                Fmt.Lines(RegistryMsg.OwnerSidText(Sid(details.Acl.OwnerSid)), RegistryMsg.GroupSidText(Sid(details.Acl.GroupSid)),
                    RegistryMsg.AccessEntriesText(details.Acl.AceCount), RegistryMsg.SddlText(details.Acl.Sddl)),
                RegistryMsg.SystemAclNotReadText));

            static LocalizedText Sid(string? sid) => sid is null ? RegistryMsg.SidNotAvailableText : LocalizedText.Of(MessageArg.Code(sid));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { Notify(RegistryMsg.CannotInspectKeyText(ErrorText.ForPeople(ex)), true); }
    }

    private async Task OpenRegistryLinkFromResultAsync(ItemRef item, TabViewModel tab)
    {
        try
        {
            var target = await Task.Run(() =>
            {
                using var parent = WindowsRegistryProvider.Open(item.Parent, false);
                return RegistryRaw.LinkTarget(parent, item.Name);
            });
            if (target is null) { Notify(RegistryMsg.NoLongerALinkText); return; }
            await OpenRegistryLinkAsync(target, tab);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { Notify(RegistryMsg.CannotInspectLinkText(ErrorText.ForPeople(ex)), true); }
    }

    /// <summary>Explicit conversion (REG-003): a value's stored bytes, exactly, into a file. The type is not part of the file.</summary>
    private async Task SaveRegistryDataAsync()
    {
        if (!TryGetFocusedRegistryItem(out var item) || item.Kind != EntryKind.RegistryValue) return;
        RegistryValueSnapshot value;
        try { value = await Task.Run(() => ReadRegistrySnapshot(item)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Notify(RegistryMsg.CannotReadValueText(ErrorText.ForPeople(ex)), true);
            return;
        }
        if (View.TopLevel is not { } top) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = RegistryMsg.SaveDataTitle,
            SuggestedFileName = ProposedFileName(item.Name, ".bin"),
        });
        string? path = file?.TryGetLocalPath();
        if (path is null) return;
        try
        {
            await Task.Run(() =>
            {
                using var owner = Services.Jobs.BeginDirectMutation();
                // l10n: technical (the name of a temporary file)
                string temp = path + ".filecat-" + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(temp, value.Data);
                File.Move(temp, path, overwrite: true);
            });
            Notify(RegistryMsg.SavedDataText(value.Data.Length, RegistryValueCodec.TypeName(value.Type), PathValue.Local(path)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify(RegistryMsg.CannotSaveDataText(ErrorText.ForPeople(ex)), true);
        }
    }

    /// <summary>
    /// Explicit conversion (REG-003): a file's bytes become a value's stored data, unchanged. An existing value keeps its
    /// type and is guarded by its captured data; a new value is REG_BINARY.
    /// </summary>
    private async Task LoadRegistryDataAsync()
    {
        var key = ActiveTab?.Location;
        if (key?.Scheme != Schemes.Registry || key.Path.Length == 0 || RegistryAliases.IsAliasPath(key.Path)) return;
        ItemRef? existing = TryGetFocusedRegistryItem(out var focused) && focused.Kind == EntryKind.RegistryValue && Equals(focused.Parent, key) ? focused : null;
        string name;
        RegistryValueSnapshot? expected = null;
        if (existing is not null)
        {
            name = existing.Name;
            try { expected = await Task.Run(() => ReadRegistrySnapshot(existing)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                Notify(RegistryMsg.CannotReadValueText(ErrorText.ForPeople(ex)), true);
                return;
            }
        }
        else
        {
            var named = await Dialogs.PromptAsync(new PromptOptions(RegistryMsg.LoadDataTitle, RegistryMsg.NewValuePrompt)
            {
                Validate = n => RegistryNameError(n, false),
                ConfirmText = RegistryMsg.ChooseFile,
            });
            if (named is null) return;
            name = named.Text;
        }
        if (View.TopLevel is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = RegistryMsg.LoadFromFileTitle, AllowMultiple = false });
        string? path = files.FirstOrDefault()?.TryGetLocalPath();
        if (path is null) return;
        byte[] data;
        try
        {
            data = await Task.Run(() => ReadRegistryImportBytes(path));
        }
        catch (InvalidDataException ex)
        {
            Notify(ErrorText.ForPeople(ex), true);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify(RegistryMsg.CannotReadFileText(ErrorText.ForPeople(ex)), true);
            return;
        }
        uint type = expected?.Type ?? 3;
        const int large = 1024 * 1024;
        if (!await Dialogs.ConfirmAsync(RegistryMsg.LoadDataTitle, Fmt.Sentences(
                RegistryMsg.StoreDataQuestionText(data.Length, Path.GetFileName(path), ValueName(name), RegistryValueCodec.TypeName(type), KeyPath(key)),
                expected is null ? RegistryMsg.NewValueCreatedText : RegistryMsg.DataReplacedText(expected.Data.Length),
                data.Length > large ? RegistryMsg.LargeValueWarningText(large) : null),
                expected is null ? RegistryMsg.CreateValue : RegistryMsg.ReplaceData))
            return;
        SubmitRegistry(new RegistryChange(RegistryAction.SetValue, key, name, expected, new RegistryValueSnapshot(type, data)),
            RegistryMsg.LoadDataJobText(ValueName(name)), existing, name);
    }

    internal static byte[] ReadRegistryImportBytes(string path)
    {
        // The chosen pathname can be replaced or grown after a metadata check.
        // Bound the bytes on the handle that actually supplies the value.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long length = stream.Length;
        if (length > RegistryRaw.EditLimit)
            throw Fault.New<InvalidDataException>(RegistryMsg.FileTooLargeText(length, RegistryRaw.EditLimit));
        var bytes = new byte[checked((int)length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
            throw Fault.New<InvalidDataException>(RegistryMsg.FileGrewText(length));
        return bytes;
    }

    /// <summary>
    /// Switches the explicit WOW64 view while keeping the current path (plan §12.1): the view is part of the location,
    /// never a detour through Wow6432Node. A path missing in the other view opens its nearest existing parent.
    /// </summary>
    private async Task SwitchRegistryViewAsync()
    {
        var tab = ActiveTab;
        var current = tab?.Location;
        if (tab is null || current?.Scheme != Schemes.Registry) return;
        // l10n: technical (the views of the Registry, as a location keeps them)
        string[] views = ["default", "64", "32"];
        var items = views.Select(v => new ChoiceItem((current.Session ?? "default") == v ? RegistryMsg.CurrentView(WindowsRegistryProvider.ViewLabel(v)) : WindowsRegistryProvider.ViewLabel(v),
            v switch
            {
                "64" => RegistryMsg.View64Detail,
                "32" => RegistryMsg.View32Detail,
                _ => RegistryMsg.ViewDefaultDetail,
            })).ToList();
        var pick = await Dialogs.ChooseAsync(new ChoiceOptions(RegistryMsg.ViewTitle, items)
        {
            SelectedIndex = Math.Max(0, Array.IndexOf(views, current.Session ?? "default")),
            Hint = RegistryMsg.ViewHint(@"HKLM\SOFTWARE"),
        });
        if (pick.Index < 0 || views[pick.Index] == (current.Session ?? "default")) return;
        var target = new Location(Schemes.Registry, current.Path, session: views[pick.Index]);
        var existing = await Task.Run(() =>
        {
            for (var probe = target; ; probe = probe.WithPath(probe.Path[..probe.Path.LastIndexOf('\\')]))
            {
                if (probe.Path.Length == 0 || !probe.Path.Contains('\\')) return probe;
                try
                {
                    using (WindowsRegistryProvider.Open(probe, false)) return probe;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
            }
        });
        tab.Navigate(existing);
        if (!Equals(existing, target))
            Notify(RegistryMsg.PathNotInViewText(views[pick.Index] switch { "32" => RegistryViewKind.Bits32, "64" => RegistryViewKind.Bits64, _ => RegistryViewKind.Default },
                PathValue.Shown(current.Path), PathValue.Shown(existing.Path)));
    }

    /// <summary>
    /// HKCR and HKCC are browsed read-only (plan §12.3); this names the concrete key behind the view (per-user or
    /// machine registration, or the resolved hardware profile) and opens it, so the write target is always visible.
    /// </summary>
    private async Task OpenWritableRegistryAsync()
    {
        var tab = ActiveTab;
        var alias = tab?.Location;
        if (tab is null || alias?.Scheme != Schemes.Registry || !RegistryAliases.IsAliasPath(alias.Path)) return;
        IReadOnlyList<RegistryWriteTarget> targets;
        try { targets = await Task.Run(() => RegistryAliases.WritableTargets(alias)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Notify(RegistryMsg.CannotResolveKeyText(KeyPath(alias), ErrorText.ForPeople(ex)), true);
            return;
        }
        if (targets.Count == 0)
        {
            Notify(RegistryMsg.AliasOutsideHivesText, true);
            return;
        }
        var chosen = targets[0];
        if (targets.Count > 1)
        {
            var items = targets.Select(t => new ChoiceItem(RegistryMsg.WritableTarget(t.Label, PathValue.Shown(t.Target.Path)),
                Fmt.Sentences(t.Exists ? RegistryMsg.TargetExistsText : RegistryMsg.TargetNotYetText, t.Note))).ToList();
            var pick = await Dialogs.ChooseAsync(new ChoiceOptions(RegistryMsg.WritableTitle, items)
            {
                Hint = RegistryMsg.WritableHint,
            });
            if (pick.Index < 0) return;
            chosen = targets[pick.Index];
        }
        tab.Navigate(chosen.Existing);
        Notify(chosen.Exists
            ? RegistryMsg.OpenedTargetText(chosen.Kind, KeyPath(chosen.Target))
            : RegistryMsg.TargetMissingText(PathValue.Shown(chosen.Target.Path), PathValue.Shown(chosen.Existing.Path)));
    }

    private async Task OpenRegistryLinkAsync(string target, TabViewModel tab)
    {
        string? path = RegistryAliases.MapNativePath(target);
        if (path is null || !Services.Providers.For(tab.Location!).TryParse(path, tab.Location, out var location) || location is null)
        {
            await Dialogs.AlertAsync(RegistryMsg.LinkTitle, DialogText.Paragraphs(RegistryMsg.LinkTargetText(PathValue.Shown(target)), RegistryMsg.LinkNotLocalText));
            return;
        }
        if (await Dialogs.ConfirmAsync(RegistryMsg.FollowLinkTitle, DialogText.Paragraphs(
            Fmt.Lines(RegistryMsg.LinkToText, DialogText.ShownPath(target)),
            Fmt.Sentences(RegistryMsg.OpenTargetQuestionText(KeyPath(location)), RegistryMsg.JobsNeverFollowText)), RegistryMsg.OpenTarget))
            tab.Navigate(location);
    }

    private async Task ViewRegistryValueAsync(ItemRef item, bool raw)
    {
        try
        {
            var value = await Task.Run(() =>
            {
                using var key = WindowsRegistryProvider.Open(item.Parent, false);
                return RegistryRaw.Read(key, item.Name);
            });
            if (value.Data.Length != value.Length)
            {
                Notify(RegistryMsg.ValueTooLargeToViewText(value.Length, RegistryRaw.EditLimit), true);
                return;
            }
            LocalizedText display = item.Name.Length == 0 ? RegistryMsg.DefaultValueOfText(PathValue.Shown(item.Parent.Path)) : DialogText.ShownPath(item.Parent.Path + "\\" + item.Name);
            void ShowBytes() => new ViewerWindow(Services, new MemoryContentSource(Fmt.Parts(display, LocalizedText.Of(MessageArg.Code(value.TypeName))), value.Data), display,
                hex: true, deviceKey: null, preparedReader: null, viewedPath: display, viewedPathIsProvider: true).Show();
            if (raw)
            {
                ShowBytes();
                return;
            }
            var result = await Dialogs.ShowCustomAsync(RegistryMsg.ValueTitle,
                new TextBlock
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Text = DialogText.Paragraphs(Fmt.Lines(display, RegistryMsg.TypeAndSizeText(value.TypeName, value.Length)), RegistryRaw.Preview(value), RegistryMsg.NotExpandedText),
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 640,
                },
                [new DialogButton(DialogContractsMsg.Close, "close", IsDefault: true, IsCancel: true), new DialogButton(RegistryMsg.ViewRawBytes, "raw")]);
            if (result as string == "raw") ShowBytes();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Notify(RegistryMsg.CannotReadRegistryValueText(ErrorText.ForPeople(ex)), true);
        }
    }
}
