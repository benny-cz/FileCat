using Avalonia.Controls;
using Avalonia.Automation;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Commands;
using FileCat.Core.Resources;
using Location = FileCat.Core.Resources.Location;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

/// <summary>FileCat's own item context menu. Shell context menus arrive only via the out-of-process host (TV-16).</summary>
public static class ContextMenuFactory
{
    /// <summary>Location actions only; a focused row or Commander mark never becomes an implicit target.</summary>
    public static ContextMenu BuildBackground(MainViewModel vm, PanelViewModel panel, TabViewModel tab, Location location)
    {
        var provider = vm.Services.Providers.For(location);
        var caps = provider.GetCapabilities(location);
        string? unavailable = MainViewModel.LocationWriteBlockReason(tab, location)?.ToString();
        bool canPaste = unavailable is null && location.IsFileSystem && (caps & LocationCapabilities.TransferTarget) != 0;
        bool canCreate = location.Scheme is Schemes.FileSystem or Schemes.Zip or Schemes.Archive or Schemes.Sftp or Schemes.Mtp &&
                         (caps & LocationCapabilities.CreateDirectory) != 0 && unavailable is null;
        var items = new List<Control>();
        void Add(string id, bool enabled, string? reason = null, Func<Task>? action = null)
        {
            var def = vm.Services.Commands.Get(id)!;
            var item = new MenuItem { Header = HeaderOf(def.ShownTitle), Icon = MenuIconFactory.Create(id), IsEnabled = enabled };
            var chord = vm.Services.Keymap.GetChords(id).FirstOrDefault();
            MenuKeyText.SetChord(item, chord);
            if (!enabled)
            {
                ToolTip.SetTip(item, reason);
                ToolTip.SetShowOnDisabled(item, true);
                AutomationProperties.SetHelpText(item, reason);
            }
            item.Click += async (_, _) => await (action?.Invoke() ?? vm.ExecuteLocationContextAsync(id, panel, tab, location));
            items.Add(item);
        }
        Add(CommandIds.PasteFromClipboard, canPaste,
            unavailable ?? (location.IsFileSystem || location.Scheme == Schemes.ResultSet
                ? provider.ExplainUnavailable(location, LocationCapabilities.TransferTarget)
                : MainWindowMsg.PasteNeedsFolder));
        Add(CommandIds.MakeDirectory, canCreate,
            unavailable ?? ((caps & LocationCapabilities.CreateDirectory) == 0
                ? provider.ExplainUnavailable(location, LocationCapabilities.CreateDirectory)
                : MainWindowMsg.CreateFolderPlaces));
        items.Add(new Separator());
        Add(CommandIds.Refresh, true);
        int generation = tab.Listing.Generation;
        long navigation = tab.NavigationGeneration;
        string? noPermissions = MainViewModel.NotInFlatpak(CommandIds.PermissionsOwnership), noTerminal = MainViewModel.NotInFlatpak(CommandIds.OpenTerminal);
        Add(CommandIds.PermissionsOwnership, noPermissions is null, noPermissions, () =>
        {
            if (!panel.Tabs.Contains(tab) || tab.NavigationGeneration != navigation)
            {
                vm.Notify(MainWindowMsg.PermissionsLocationChangedText);
                return Task.CompletedTask;
            }
            return vm.InspectFolderPermissionsAsync(tab, location, generation);
        });
        if (location.IsFileSystem) Add(CommandIds.OpenTerminal, noTerminal is null, noTerminal);
        var copy = new MenuItem
        {
            Header = location.IsFileSystem ? MainWindowMsg.CopyLocationPath : MainWindowMsg.CopyLocationName,
            Icon = MenuIconFactory.Create(CommandIds.CopyPaths),
        };
        copy.Click += async (_, _) => await vm.ExecuteLocationContextAsync("location.copyPath", panel, tab, location);
        items.Add(copy);
        return new ContextMenu { ItemsSource = items };
    }

    [Technical]
    private static readonly string[] Items =
    [
        CommandIds.Open, CommandIds.OpenWithSystem, CommandIds.OpenWith, CommandIds.View, CommandIds.Edit, "-",
        CommandIds.Copy, CommandIds.Move, CommandIds.Rename, CommandIds.Delete, "-",
        CommandIds.CutToClipboard, CommandIds.CopyToClipboard, CommandIds.PasteFromClipboard, "-",
        CommandIds.OpenInTarget, CommandIds.Reveal, CommandIds.CopyPaths, "-",
        CommandIds.Properties, CommandIds.PermissionsOwnership, CommandIds.HiddenData, CommandIds.FileRecord, "more",
    ];

    private static readonly string[] MoreItems =
    [
        CommandIds.Duplicate, CommandIds.DeletePermanent, "-",
        CommandIds.CopyNames, CommandIds.OpenInNewTab, CommandIds.OpenTerminal, CommandIds.Checksum, CommandIds.VerifyChecksums, CommandIds.StorageAttributes,
        // Beside compression where this build offers EFS, or dimmed there on a Windows that FileCat does not change EFS on.
        CommandIds.EfsProtection, CommandIds.EfsFileBackup,
    ];

    public static ContextMenu Build(MainViewModel vm, string? invokedAnalysisRoot = null, IReadOnlyList<string>? markedAnalysisRoots = null) =>
        Build(vm, invokedAnalysisRoot, markedAnalysisRoots, vm.ActiveTab is { Location: not null } tab ? MainViewModel.CapturePermissionsSelection(tab) : null,
            MainViewModel.OpenWithTarget(vm.ActiveTab), vm.CaptureExtractContextSelection(vm.ActiveTab));

    internal static ContextMenu Build(MainViewModel vm, string? invokedAnalysisRoot, IReadOnlyList<string>? markedAnalysisRoots,
        MainViewModel.PermissionSelection? permissions, ItemRef? openWithTarget,
        MainViewModel.ExtractContextSelection? extractSelection)
    {
        var items = BuildItems(vm, Items, permissions, openWithTarget);
        if (extractSelection is { Archives.Count: > 0 } extraction)
        {
            var extract = new MenuItem { Header = MainWindowMsg.ExtractTo, Icon = MenuIconFactory.Create(CommandIds.Unpack) };
            string help = Fmt.Sentences(
                MainWindowMsg.ExtractHelpText(extractSelection.Archives.Count, PathValue.Local(extractSelection.SourceFolder)),
                extractSelection.ExcludedCount > 0 ? MainWindowMsg.ExtractExcludedText(extractSelection.ExcludedCount) : null);
            ToolTip.SetTip(extract, help);
            AutomationProperties.SetHelpText(extract, help);
            extract.Click += async (_, _) => await vm.ExtractToAsync(extraction);
            string? delete = HeaderOf(vm, CommandIds.Delete);
            int afterDelete = items.FindIndex(c => c is MenuItem { Header: string h } && h == delete);
            items.Insert(afterDelete < 0 ? 0 : afterDelete + 1, extract);
        }
        if (invokedAnalysisRoot is not null || markedAnalysisRoots is { Count: > 0 })
        {
            var analysis = new List<Control>();
            if (invokedAnalysisRoot is not null) analysis.Add(Analyze(vm, MainViewModel.AnalyzeDiskSpaceTitle, [invokedAnalysisRoot]));
            if (markedAnalysisRoots is { Count: > 0 }) analysis.Add(Analyze(vm, MainViewModel.AnalyzeSelectedFoldersTitle, markedAnalysisRoots));
            analysis.Add(new Separator());
            string? properties = HeaderOf(vm, CommandIds.Properties);
            int at = items.FindIndex(c => c is MenuItem { Header: string h } && h == properties);
            if (at < 0)
            {
                analysis.RemoveAt(analysis.Count - 1);
                if (items.Count > 0) items.Add(new Separator());
                items.AddRange(analysis);
            }
            else items.InsertRange(at, analysis);
        }
        // A drive or a disk image: its deleted files, straight from here (plan §17), above Properties.
        if (vm.RecoveryOfferForFocus() is { } recovery)
        {
            var recover = new MenuItem { Header = recovery, Icon = MenuIconFactory.Create(CommandIds.FindDeleted) };
            recover.Click += (_, _) => vm.RecoverFromFocus();
            string? properties = HeaderOf(vm, CommandIds.Properties);
            int at = items.FindIndex(c => c is MenuItem { Header: string h } && h == properties);
            if (at < 0) items.AddRange([new Separator(), recover]);
            else items.InsertRange(at, [recover, new Separator()]);
        }
        // Beside checksum files or signatures (D-57): checking a file against them is one step away, above Properties.
        if (vm.ActiveTab is { HasSidecars: true } tab && tab.Listing.TryGetFocused(out var focused) && focused.Kind == Core.Resources.EntryKind.File
            && BuildItems(vm, [CommandIds.VerifyChecksums]) is [MenuItem verify])
        {
            string? properties = HeaderOf(vm, CommandIds.Properties);
            int at = items.FindIndex(c => c is MenuItem { Header: string h } && h == properties);
            if (at < 0) items.AddRange([new Separator(), verify]);
            else items.Insert(at, verify);
        }
        return new ContextMenu { ItemsSource = items };
    }

    /// <summary>A command's title as a menu's header, which reads a single underscore as the mark of an access key.</summary>
    internal static string HeaderOf(string title) => title.Replace("_", "__", StringComparison.Ordinal);

    private static string? HeaderOf(MainViewModel vm, string id) => vm.Services.Commands.Get(id) is { } command ? HeaderOf(command.ShownTitle) : null;

    internal static MenuItem Analyze(MainViewModel vm, string title, IReadOnlyList<string> roots)
    {
        var item = new MenuItem { Header = title, Icon = MenuIconFactory.Create(CommandIds.DiskSpace) };
        item.Click += (_, _) => vm.OpenDiskSpace(roots);
        return item;
    }

    internal static MenuItem? OpenWithItem(MainViewModel vm, ItemRef? target, CommandScope? scope = null)
    {
        if (target is null || !vm.OpenWithAvailability(target).Enabled) return null;
        var id = CommandIds.OpenWith;
        var item = new MenuItem { Header = HeaderOf(vm.Services.Commands.Get(id)!.ShownTitle), Icon = MenuIconFactory.Create(id) };
        var chord = vm.Services.Keymap.GetChords(id).FirstOrDefault();
        MenuKeyText.SetChord(item, chord);
        item.Click += async (_, _) => await (scope is null ? vm.OpenWithAsync(target) : vm.OpenWithInAsync(scope, target));
        return item;
    }

    private static List<Control> BuildItems(MainViewModel vm, IReadOnlyList<string> items, MainViewModel.PermissionSelection? permissions = null,
        ItemRef? openWithTarget = null)
    {
        var list = new List<Control>();
        foreach (var id in items)
        {
            if (id == "-")
            {
                if (list.Count > 0 && list[^1] is not Separator) list.Add(new Separator());
                continue;
            }
            if (id == "more")
            {
                var extra = BuildItems(vm, MoreItems);
                if (extra.Count > 0)
                    list.Add(new MenuItem { Header = MainWindowMsg.MoreActions, Icon = MenuIconFactory.Create("menu.more"), ItemsSource = extra });
                continue;
            }
            var def = vm.Services.Commands.Get(id);
            if (def is null) continue;
            if (id == CommandIds.OpenWith)
            {
                if (OpenWithItem(vm, openWithTarget) is { } openWith) list.Add(openWith);
                continue;
            }
            if (id == CommandIds.PermissionsOwnership && permissions is { } captured)
            {
                string? refusal = captured.Refusal;
                var permissionItem = new MenuItem { Header = HeaderOf(def.ShownTitle), Icon = MenuIconFactory.Create(id) };
                if (refusal is not null) Dim(permissionItem, refusal);
                permissionItem.Click += async (_, _) => await vm.InspectPermissionsAsync(captured);
                list.Add(permissionItem);
                continue;
            }
            var a = vm.GetAvailability(id);
            // Commands that do not apply stay out. EFS on another Windows would be missed, so it says why (O22).
            bool saysWhy = !a.Enabled && vm.EfsSaysWhyNot(id) && vm.GetAvailability(CommandIds.StorageAttributes).Enabled;
            if (!a.Enabled && !saysWhy) continue;
            var mi = new MenuItem { Header = HeaderOf(def.ShownTitle), Icon = MenuIconFactory.Create(id) };
            if (saysWhy) Dim(mi, a.Reason!);
            var chord = vm.Services.Keymap.GetChords(id).FirstOrDefault();
            MenuKeyText.SetChord(mi, chord);
            mi.Click += (_, _) => vm.Execute(id);
            list.Add(mi);
        }
        if (list.Count > 0 && list[^1] is Separator) list.RemoveAt(list.Count - 1);
        return list;
    }

    /// <summary>An item that cannot be chosen and says why, on hover and to a screen reader.</summary>
    private static void Dim(MenuItem item, string reason)
    {
        item.IsEnabled = false;
        ToolTip.SetTip(item, reason);
        ToolTip.SetShowOnDisabled(item, true);
        AutomationProperties.SetHelpText(item, reason);
    }
}
