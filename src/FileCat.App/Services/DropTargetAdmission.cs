using Avalonia.Input;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.App.Services;

/// <summary>One offered panel destination. Hover and Drop use the same advisory capability check.</summary>
internal static class DropTargetAdmission
{
    internal sealed record Offer(TabViewModel Tab, Location Destination, DragDropEffects Effect);
    internal static LocalizedText ChangedTargetMessage => ServicesMsg.DropTargetChangedText;
    internal static LocalizedText ExternalMoveRefusal => ServicesMsg.ExternalMoveRefusedText();
    internal static LocalizedText StagedMoveRefusal => ServicesMsg.StagedMoveRefusedText();

    /// <summary>Keep the first offered destination for one native drag, even if the panel navigates under the pointer.</summary>
    internal sealed class DragIntent
    {
        internal Offer? Original { get; private set; }
        internal bool TargetChanged { get; private set; }
        internal bool MoveRefused { get; private set; }

        internal (Offer? Accepted, LocalizedText? Refusal) Hover(Offer? current, LocalizedText? refusal)
        {
            if (refusal == ExternalMoveRefusal) MoveRefused = true;
            else if (current is not null) MoveRefused = false;
            if (TargetChanged) return (null, ChangedTargetMessage);
            if (Original is not null && current is not null && !SameTarget(Original, current))
            {
                TargetChanged = true;
                return (null, ChangedTargetMessage);
            }
            Original ??= current;
            return (current, refusal);
        }

        internal void Reset()
        {
            Original = null;
            TargetChanged = false;
            MoveRefused = false;
        }
    }

    /// <param name="ownDrag">The drag is FileCat's own, whose source deletes nothing on the drop's result.</param>
    internal static (Offer? Accepted, LocalizedText? Refusal) Check(PanelViewModel panel, bool hasFilePayload, bool move,
        bool ownDrag = false, bool ownItems = false, Location? ownSource = null, IReadOnlyList<ItemRef>? sourceItems = null)
    {
        if (!hasFilePayload)
            return (null, ServicesMsg.DropHasNoFilesText);
        // Drop returns a native performed effect before the asynchronous transfer review/job can complete.
        // Never report Move to a source that may delete its originals on that result. FileCat's own drag deletes nothing
        // on it, so its Shift-drag is a Move job, reviewed as F6's is (a Low of the review of d1757bca: it was refused
        // as another app's).
        if (move && !ownDrag) return (null, ExternalMoveRefusal);
        var tab = panel.ActiveTab;
        if (tab is null || tab.Listing.IsDisposed || tab.Location is not { } location)
            return (null, ServicesMsg.PanelHasNoDestinationText);
        if (ownSource?.Scheme == Schemes.Registry)
        {
            if (move) return (null, ServicesMsg.RegistryDragOnlyCopiesText);
            if (!location.IsFileSystem && location.Scheme != Schemes.Registry)
                return (null, ServicesMsg.DropRegistryItemsOntoFolderOrKeyText);
        }
        else if (ownSource?.Scheme == Schemes.Computer)
        {
            if (move) return (null, ServicesMsg.WholeDriveCopiedNotMovedText);
            if (!location.IsFileSystem || sourceItems is null || sourceItems.Count != 1 || sourceItems[0].Kind != EntryKind.Drive)
                return (null, ServicesMsg.SelectOneDriveToDropText);
        }
        else if (location.Scheme == Schemes.Registry && ownSource is not null)
            return (null, ServicesMsg.DropRegistryItemsHereText);
        if (location.Scheme == Schemes.Registry && !ownItems)
            return (null, ServicesMsg.ImportRegBeforeChangingRegistryText());
        if (location.Scheme == Schemes.Registry && location.Path.Length == 0)
            return (null, ServicesMsg.OpenRegistryKeyBeforeDropText());
        if (!location.IsFileSystem && location.Scheme is not (Schemes.Ftp or Schemes.Sftp or Schemes.Registry))
            return (null, ServicesMsg.PanelCannotReceiveDropText());
        if (tab.Listing.State != ListingState.Complete || tab.Listing.IsPartial || tab.Listing.LastRefreshError is not null)
            return (null, ServicesMsg.FolderNotAvailableForDropText());
        var provider = panel.Services.Providers.For(location);
        if (location.Scheme != Schemes.Registry &&
            (provider.GetCapabilities(location) & LocationCapabilities.TransferTarget) == 0)
            return (null, Fmt.Sentences(provider.ExplainUnavailable(location, LocationCapabilities.TransferTarget), ServicesMsg.ChooseSupportedFolderText()));
        return (new Offer(tab, location, move ? DragDropEffects.Move : DragDropEffects.Copy), null);
    }

    internal static bool SameTarget(Offer offered, Offer current) =>
        ReferenceEquals(offered.Tab, current.Tab) && offered.Destination == current.Destination;

    /// <summary>A transfer containing files must yield every advertised item as an absolute local path.</summary>
    internal static (IReadOnlyList<string>? Paths, LocalizedText? Refusal) CompletePaths(int advertisedCount, IReadOnlyList<string?> paths)
    {
        if (advertisedCount == 0 || advertisedCount != paths.Count || paths.Any(path => path is null || !Path.IsPathFullyQualified(path)))
            return (null, ServicesMsg.NoDroppedItemsAcceptedText(advertisedCount));
        return (paths.Select(path => path!).ToArray(), null);
    }
}
