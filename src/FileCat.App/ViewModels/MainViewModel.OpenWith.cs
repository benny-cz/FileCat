using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    internal bool SupportsOpenWith => OperatingSystem.IsWindows() || Services.Shell.FileApplications is not null;

    internal static ItemRef? OpenWithTarget(TabViewModel? tab, int? invokedStoreIndex = null)
    {
        if (tab?.Location is null) return null;
        var listing = tab.Listing;
        if (invokedStoreIndex is { } storeIndex)
            return listing.GetVisibleIndex(storeIndex) >= 0 ? listing.GetItemRef(storeIndex) : null;
        return listing.TryGetFocused(out var entry) && entry.Kind != EntryKind.Parent
            ? listing.GetItemRef(listing.FocusedStoreIndex) : null;
    }

    internal CommandAvailability OpenWithAvailability(ItemRef? target)
    {
        if (!SupportsOpenWith) return CommandAvailability.No("Application selection is unavailable on this system.");
        if (Services.Shell.IsElevated) return CommandAvailability.No(ProcessAuthority.UsualProcessAdvice);
        return target is { Kind: EntryKind.File, FileSystemPath: not null }
            ? CommandAvailability.Yes : CommandAvailability.No("Focus a local file to choose an application.");
    }

    internal async Task OpenWithAsync(ItemRef? target)
    {
        var availability = OpenWithAvailability(target);
        if (!availability.Enabled) { Notify(availability.Reason!); return; }
        string path = target!.FileSystemPath!;
        string name = Formatters.SafeName(target.Name);
        var dialogs = Dialogs;
        if (dialogs.IsOpen) return;
        try
        {
            var tab = ActiveTab;
            bool analysisResult = tab?.Location?.Scheme == Schemes.AnalysisFolder;
            if (analysisResult && (!await VerifyAnalysisPanelItemsAsync(tab!, [target]) || ActiveTab != tab || dialogs.IsOpen)) return;
            if (OperatingSystem.IsWindows())
            {
                var result = await WindowsContextMenu.ShowOpenWithAsync(path, NativeOwner());
                if (result is not (WindowsContextMenu.Result.Handled or WindowsContextMenu.Result.Cancelled))
                    Notify($"Could not open the Windows application chooser for \"{name}\".", true);
                return;
            }

            var applications = Services.Shell.FileApplications!;
            var choice = await OpenWithDialog.ChooseAsync(dialogs, View.TopLevel, name, () => Task.Run(() => applications.Find(path)));
            if (choice is not { } selected) return;
            if (analysisResult && (ActiveTab != tab || !await VerifyAnalysisPanelItemsAsync(tab!, [target]))) return;
            await Task.Run(() => applications.Launch(path, selected.File, selected.ApplicationId));
            Services.RecordFile(target.Parent, target.Name);
        }
        catch (Exception ex)
        {
            Notify($"Could not open \"{name}\": {Formatters.SafeName(ex.Message)}", true);
        }
    }
}
