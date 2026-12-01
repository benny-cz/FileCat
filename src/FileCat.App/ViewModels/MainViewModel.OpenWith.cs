using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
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
        if (Services.Shell.FileApplications is null) return CommandAvailability.No("Application selection is unavailable on this system.");
        if (Services.Shell.IsElevated) return CommandAvailability.No(ProcessAuthority.UsualProcessAdvice);
        return target is { Kind: EntryKind.File, FileSystemPath: not null }
            ? CommandAvailability.Yes : CommandAvailability.No("Focus a local file to choose an application.");
    }

    internal async Task OpenWithAsync(ItemRef? target)
    {
        var availability = OpenWithAvailability(target);
        if (!availability.Enabled) { Notify(availability.Reason!); return; }
        var applications = Services.Shell.FileApplications!;
        string path = target!.FileSystemPath!;
        string name = Formatters.SafeName(target.Name);
        var dialogs = Dialogs;
        if (dialogs.IsOpen) return;
        try
        {
            var choice = await OpenWithDialog.ChooseAsync(dialogs, View.TopLevel, name, () => Task.Run(() => applications.Find(path)));
            if (choice is not { } selected) return;
            await Task.Run(() => applications.Launch(path, selected.File, selected.ApplicationId));
            Services.RecordFile(target.Parent, target.Name);
        }
        catch (Exception ex)
        {
            Notify($"Could not open \"{name}\": {Formatters.SafeName(ex.Message)}", true);
        }
    }
}
