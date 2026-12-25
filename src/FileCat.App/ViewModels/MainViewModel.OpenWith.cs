using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    internal bool SupportsOpenWith => OperatingSystem.IsWindows() || Services.Shell.AsksForProgram || Services.Shell.FileApplications is not null;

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
        if (!SupportsOpenWith) return CommandAvailability.No(OpenWithMsg.NotOnThisSystemText);
        if (Services.Shell.IsElevated) return CommandAvailability.No(OpenWithMsg.UsualProcessText(ProcessAuthority.Account));
        return target is { Kind: EntryKind.File, FileSystemPath: not null }
            ? CommandAvailability.Yes : CommandAvailability.No(OpenWithMsg.FocusLocalFileText);
    }

    internal async Task OpenWithAsync(ItemRef? target)
    {
        var availability = OpenWithAvailability(target);
        if (!availability.Enabled) { Notify(availability.Reason!); return; }
        string path = target!.FileSystemPath!;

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
                    Notify(OpenWithMsg.ChooserFailedText(target.Name), true);
                return;
            }

            if (Services.Shell.AsksForProgram)
            {
                Services.Shell.OpenAsking(path);
                Services.RecordFile(target.Parent, target.Name);
                return;
            }

            var applications = Services.Shell.FileApplications!;
            var choice = await OpenWithDialog.ChooseAsync(dialogs, View.TopLevel, target.Name, () => Task.Run(() => applications.Find(path)));
            if (choice is not { } selected) return;
            if (analysisResult && (ActiveTab != tab || !await VerifyAnalysisPanelItemsAsync(tab!, [target]))) return;
            await Task.Run(() => applications.Launch(path, selected.File, selected.ApplicationId));
            Services.RecordFile(target.Parent, target.Name);
        }
        catch (Exception ex)
        {
            Notify(OpenWithMsg.CannotOpenText(target.Name, ErrorText.ForPeople(ex)), true);
        }
    }
}
