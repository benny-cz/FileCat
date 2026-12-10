using FileCat.App.Services;
using FileCat.Core.Analysis;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Resources;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    internal const string AnalyzeDiskSpaceTitle = "Analyze disk usage…";
    internal const string AnalyzeSelectedFoldersTitle = "Analyze selected folders…";

    private void OpenDiskSpaceFromTools()
    {
        string? folder = ActiveDiskSpaceFolder();
        OpenDiskSpace(folder is null ? [] : [folder], fromTools: true);
    }

    /// <summary>The active panel's folder as Disk usage scans it; null when the panel shows no filesystem folder.</summary>
    private string? ActiveDiskSpaceFolder() => ActiveTab?.Location is { IsFileSystem: true } location ? FullDiskSpacePath(location.Path) : null;

    internal void OpenDiskSpace(IReadOnlyList<string> roots, bool fromTools = false)
    {
        if (Scope is null && _dialogs is { IsOpen: true }) return;
        if (AnalysisAdmission.Refusal() is { } reason) { Notify(reason); return; }
        string? panelFilter = ActiveTab?.Listing is { IsDisposed: false, Filter: { } mask } ? AnalysisPanelFilter.Capture(mask) ?? "" : null;
        // M-09: on a panel folder the command scans at once, unless the user always wants the options first.
        bool startAtOnce = roots.Count > 0 && Services.Settings.AnalysisPreferences?.AlwaysShowOptions != true;
        if (fromTools) Services.DiskSpace.OpenFromTools(roots, panelFilter, startAtOnce);
        else Services.DiskSpace.Open(roots, panelFilter, startAtOnce);
    }

    private bool ShowReadOnlyAnalysisFolder(AnalysisPanelFolder folder)
    {
        using var pending = Services.AnalysisPanelFolders.Publish(folder);
        return ShowAnalysisPanelLocation(pending.Location);
    }

    private bool ShowAnalysisPanelTarget(ItemRef target) => target.Kind == EntryKind.Directory
        ? ShowAnalysisPanelLocation(Location.FileSystem(target.FileSystemPath!))
        : ShowAnalysisPanelLocation(target.Parent, target.Name);

    private bool ShowAnalysisPanelLocation(Location location, string? focusName = null)
    {
        if (_view?.TopLevel is not Avalonia.Controls.Window { IsVisible: true } main || Workspace.ActivePanel is not { } panel)
            return false;
        var tab = panel.OpenTab(location, focusName);
        if (focusName is not null) tab.Listing.ShowHidden = true;
        main.Activate();
        _view.FocusActivePanel();
        return true;
    }

    private static CommandAvailability? AnalysisResultsAvailability(string command, ListingModel listing)
    {
        switch (command)
        {
            case CommandIds.Edit or CommandIds.HexEdit or CommandIds.Duplicate:
                return CommandAvailability.No(AnalysisPanelFolderProvider.WriteRefusal);
            case CommandIds.Open or CommandIds.OpenWithSystem or CommandIds.View or CommandIds.ViewAlternate or CommandIds.Reveal
                or CommandIds.OpenInTarget or CommandIds.OpenInNewTargetTab:
                if (!listing.TryGetFocused(out var row) || row.Tag is not ItemRef)
                    return CommandAvailability.No(AnalysisPanelFolderProvider.OfflineRefusal);
                break;
            case CommandIds.Properties when listing.MarkedCount > 1:
                break;
            case CommandIds.Properties or CommandIds.PermissionsOwnership or CommandIds.Copy or CommandIds.CopyToClipboard:
                if (!HasVerifiedAnalysisSelection(listing))
                    return CommandAvailability.No(AnalysisPanelFolderProvider.OfflineRefusal);
                break;
        }
        return null;
    }

    private static bool HasVerifiedAnalysisSelection(ListingModel listing)
    {
        if (!listing.HasMarks) return listing.TryGetFocused(out var row) && row.Tag is ItemRef;

        Span<int> indices = stackalloc int[64];
        int after = -1;
        int count;
        while ((count = listing.CopyMarkedStoreIndices(after, indices)) > 0)
        {
            foreach (int index in indices[..count])
                if (listing.Store[index].Tag is not ItemRef) return false;
            after = indices[count - 1];
        }
        return true;
    }

    private async Task<bool> VerifyAnalysisPanelCommandAsync(TabViewModel tab, string command)
    {
        var listing = tab.Listing;
        bool useMarks = command is CommandIds.Properties or CommandIds.CopyToClipboard or CommandIds.Checksum;
        if (command == CommandIds.Properties && listing.MarkedCount > 1) return true;
        if (!useMarks && command is not (CommandIds.Open or CommandIds.OpenWithSystem or CommandIds.Enter or
            CommandIds.View or CommandIds.ViewAlternate or CommandIds.Reveal or CommandIds.OpenInTarget or
            CommandIds.OpenInNewTargetTab or CommandIds.OpenInNewTab or CommandIds.FileRecord or
            CommandIds.HiddenData or CommandIds.VerifyChecksums))
            return true;

        int focus = listing.FocusedStoreIndex;
        long marks = listing.MarkRevision;
        IReadOnlyList<ItemRef> items = useMarks ? listing.GetSelection(includeHiddenMarks: true) :
            listing.TryGetFocused(out _) ? [listing.GetItemRef(focus)] : [];
        try
        {
            if (!await VerifyAnalysisPanelItemsAsync(tab, items)) return false;
            if (ReferenceEquals(ActiveTab, tab) && (useMarks ? listing.MarkRevision == marks &&
                (listing.HasMarks || listing.FocusedStoreIndex == focus) : listing.FocusedStoreIndex == focus)) return true;
            Notify("The selection changed while FileCat checked the Disk Usage results.");
            return false;
        }
        finally { ItemSources.Release(items); }
    }

    internal async Task<bool> VerifyAnalysisPanelItemsAsync(TabViewModel tab, IReadOnlyList<ItemRef> items,
        CancellationToken cancellation = default)
    {
        var listing = tab.Listing;
        var location = tab.Location;
        if (location?.Scheme != Schemes.AnalysisFolder) return false;
        long navigation = tab.NavigationGeneration;
        var store = listing.Store;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation, Services.Io.StoppingToken);
        bool Current() => !listing.IsDisposed && tab.Location == location &&
            tab.NavigationGeneration == navigation && ReferenceEquals(listing.Store, store);

        try
        {
            foreach (var item in items)
            {
                if (!Current()) return false;
                if (await Services.AnalysisPanelFolders.IsCurrentAsync(location, item, lifetime.Token)) continue;
                if (Current())
                {
                    tab.Refresh();
                    Notify(AnalysisPanelFolderProvider.OfflineRefusal);
                }
                return false;
            }
            return Current() && !lifetime.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return false; }
        catch (AnalysisCloseUnconfirmedException)
        {
            Notify("FileCat could not confirm closure after checking the Disk Usage results.", true);
            return false;
        }
    }

    internal static string? DiskSpaceRoot(TabViewModel tab, int index)
    {
        var listing = tab.Listing;
        if (listing.IsDisposed || (uint)index >= (uint)listing.Store.Count) return null;
        var row = listing.Store[index];
        if (row.Kind == EntryKind.Drive && tab.Location?.Scheme == Schemes.Computer && row.Tag is DriveTag drive)
            return DiskSpaceDriveRoot(drive);
        return row.Kind == EntryKind.Directory && !row.Has(EntryFlags.Unavailable)
            ? FullDiskSpacePath(listing.GetItemRef(index).FileSystemPath) : null;
    }

    internal static string? DiskSpaceDriveRoot(DriveTag drive) => drive.Ready && drive.DriveType != nameof(DriveType.Network)
        ? FullDiskSpacePath(drive.RootPath) : null;

    private static string? FullDiskSpacePath(string? path) => path is not null && Path.IsPathFullyQualified(path) ? path : null;

    internal static IReadOnlyList<string>? MarkedDiskSpaceRoots(TabViewModel tab)
    {
        var listing = tab.Listing;
        if (listing.IsDisposed || listing.MarkedCount is 0 or > AnalysisLimits.Roots) return null;
        Span<int> indices = stackalloc int[AnalysisLimits.Roots];
        int count = listing.CopyMarkedStoreIndices(-1, indices);
        var roots = new string[count];
        for (int i = 0; i < count; i++)
        {
            if (DiskSpaceRoot(tab, indices[i]) is not { } root) return null;
            roots[i] = root;
        }
        return roots;
    }

    private async Task<bool> ConfirmExitWithAnalysesAsync()
    {
        if (!Services.HasTemporaryAnalyses) return true;
        var answer = await Dialogs.ShowCustomAsync("Disk usage analyses are open",
            new Avalonia.Controls.TextBlock { Text = "Exiting stops active scans and discards unsaved analysis results.",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            [new DialogButton("Keep FileCat open", "keep", IsDefault: true, IsCancel: true),
             new DialogButton("Review and save", "review"), new DialogButton("Stop and exit", "stop", IsDanger: true)]);
        if (answer as string == "review") Services.DiskSpace.ReviewTemporaryWork();
        return answer as string == "stop";
    }
}
