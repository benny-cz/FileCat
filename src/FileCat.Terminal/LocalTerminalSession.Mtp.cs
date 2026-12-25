using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Mtp;
using System.Text;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private MtpProvider? _mtp;
    private sealed record MtpCreateDraft(ListingModel Listing, Location Folder, int Generation, long MarkRevision);
    private MtpCreateDraft? _mtpCreate;
    private string? _mtpCreateIdentity;
    private LocalizedText? _mtpCreateProblem;
    private CancellationTokenSource? _mtpCreateStop;
    private int _mtpCreateGeneration;

    /// <summary>A private fixture can exercise device-to-local review without depending on attached hardware.</summary>
    internal void RegisterMtpForTests(ResourceProvider provider)
    {
        if (_paths is not PrototypePaths || provider.Scheme != Schemes.Mtp || _providers.IsRegistered(Schemes.Mtp))
            throw Fault.New<InvalidOperationException>(MtpMsg.MtpTestInjectionRequiresFreshPrivateText);
        _providers.Register(provider);
    }

    /// <summary>Device browsing is admitted separately from any MTP mutation job.</summary>
    private bool RefuseMtpPanelCommand(KeyChord key, string? text)
    {
        if (key == new KeyChord("R", KeyMods.None))
        {
            Active.Refresh();
            _status = MtpMsg.ReadingDeviceListingAgainNoFilesText;
            _statusIsDeviceReread = true;
            return true;
        }
        if (key.Mods == KeyMods.None && key.Key is
            "Escape" or "Tab" or "Up" or "Down" or "PageUp" or "PageDown" or "Home" or "End" or
            "Enter" or "O" or "S" or "N" or "P" or "C") return false;
        if (TerminalInput.IsTypedText(key, text) && text is "/" or "," or "." or "[" or "]") return false;
        if (key == new KeyChord("F12", KeyMods.None) || key == new KeyChord("J", KeyMods.Ctrl)) return false;
        string? command = _keymap.Resolve(key, CommandContext.Panel);
        if (command == CommandIds.Copy)
        { OpenExtractReview(); return true; }
        if (command == CommandIds.MakeDirectory)
        { OpenMtpCreateFolder(); return true; }
        if (command == CommandIds.Rename)
        { OpenMtpRenameReview(); return true; }
        if (command is CommandIds.Delete or CommandIds.DeletePermanent)
        { OpenMtpDeleteReview(); return true; }
        if (command is CommandIds.View or CommandIds.ViewAlternate or CommandIds.NewTab or
            CommandIds.CloseTab or CommandIds.NextTab or CommandIds.PreviousTab or
            CommandIds.OpenInNewTab or CommandIds.Parent or CommandIds.Back or CommandIds.Forward or
            CommandIds.SortName or CommandIds.SortExtension or CommandIds.SortTime or CommandIds.SortSize or
            CommandIds.SortNone or CommandIds.ContextMenu or CommandIds.Undo || IsActionsChord(key, command)) return false;
        _status = MtpMsg.DeviceChangesNeedReviewedMtpRouteText();
        return true;
    }

    private void OpenMtpViewer(bool hex)
    {
        if (Active.Location is not { Scheme: Schemes.Mtp } location || Active.Provider is not { } provider ||
            !Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.File ||
            entry.Has(EntryFlags.Link | EntryFlags.Unavailable | EntryFlags.Protected))
        { _status = MtpMsg.ChooseAvailableDeviceFileReadOnlyText; return; }
        var item = provider.GetItemRef(location, entry);
        OpenViewerWith(() => new ArchiveMemberContent(provider.OpenContent(item) ??
                throw Fault.New<IOException>(MtpMsg.DeviceDidNotOpenThisFileText)),
            hex, Page.Panels, MtpMsg.OpeningThisDeviceFileReadOnlyText, ViewerSubject.DeviceFile);
    }

    private bool CanMtpCreateFolder => Active.Location is { Scheme: Schemes.Mtp, Session: not null } folder &&
        folder.Path.Length > 0 && Active.Provider is IMtpMutationDestination &&
        (Active.Provider.GetCapabilities(folder) & LocationCapabilities.CreateDirectory) != 0;

    private void OpenMtpCreateFolder()
    {
        if (_foregroundLost || ExitPending()) return;
        if (Active.Location is not { Scheme: Schemes.Mtp, Session: not null } folder || folder.Path.Length == 0)
        { _status = MtpMsg.DeviceChangesNeedReviewedMtpRouteLiveText(); return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = MtpMsg.ReadBeforeNewFolderText(ReadAgainChord); return; }
        if (Active.Provider is not IMtpMutationDestination destination || !CanMtpCreateFolder)
        {
            _status = Active.Provider is { } provider ? provider.ExplainUnavailable(folder, LocationCapabilities.CreateDirectory)
                : MtpMsg.FolderCannotCreateSubfoldersText;
            return;
        }
        int generation = ++_mtpCreateGeneration;
        var review = _mtpCreate = new MtpCreateDraft(Active, folder, Active.Generation, Active.MarkRevision);
        _mtpCreateIdentity = _mtpCreateProblem = null;
        CancelWork(_mtpCreateStop);
        var stop = _mtpCreateStop = new CancellationTokenSource();
        _field.Set("", 255);
        _page = Page.MtpCreateReview;
        _ = CaptureMtpCreateAsync(destination, review, generation, stop);
    }

    private async Task CaptureMtpCreateAsync(IMtpMutationDestination destination, MtpCreateDraft review,
        int generation, CancellationTokenSource stop)
    {
        string? identity = null;
        LocalizedText? problem = null;
        var token = stop.Token;
        try
        {
            identity = await Task.Run(() => destination.CaptureDestinationIdentity(review.Folder,
                LocationCapabilities.CreateDirectory, token), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { problem = ErrorText.ForPeople(ex); }
        _owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.MtpCreateReview) || generation != _mtpCreateGeneration ||
                !ReferenceEquals(_mtpCreate, review)) return;
            _mtpCreateIdentity = identity;
            _mtpCreateProblem = problem;
            Changed?.Invoke();
        });
    }

    private bool MtpCreateCurrent(MtpCreateDraft review) => !_disposed && !_exitWhenIdle && !_foregroundLost &&
        ReferenceEquals(Active, review.Listing) && Active.Location == review.Folder &&
        Active.Generation == review.Generation && Active.MarkRevision == review.MarkRevision &&
        Active.State == ListingState.Complete && !Active.IsRefreshing && Active.Issues.Count == 0 && CanMtpCreateFolder;

    private LocalizedText? MtpCreateNameProblem()
    {
        string name = FieldText;
        if (name.Length == 0) return MtpMsg.EnterOneFolderNameText;
        if (name is "." or ".." || name.Contains('/') || name.Contains('\\'))
            return MtpMsg.UseOneDeviceFolderNameWithoutText;
        if (TerminalText.ControlNameProblem(name) is { } control) return control;
        if (Encoding.UTF8.GetByteCount(name) > 255) return MtpMsg.FolderNameExceeds255Utf8Text;
        return null;
    }

    private void MtpCreateReviewKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseMtpCreateReview(); return; }
        if (key == new KeyChord("Enter", KeyMods.None)) { SubmitMtpCreateFolder(); return; }
        if (Edit(key, text)) _mtpCreateProblem = null;
    }

    private void SubmitMtpCreateFolder()
    {
        if (!CanAccept) { _sizeBlockedApproval = true; return; }
        lock (_admission)
        {
            if (_mtpCreate is not { } review || _mtpCreateIdentity is not { } identity) return;
            if (!MtpCreateCurrent(review))
            { _mtpCreateProblem = MtpMsg.DeviceListingChangedEscRefreshReviewText(); return; }
            if (MtpCreateNameProblem() is { } nameProblem) { _mtpCreateProblem = nameProblem; return; }
            try
            {
                var job = _jobs.Submit(new JobRequest
                {
                    Kind = JobKind.CreateDirectory, Destination = review.Folder, NewName = FieldText,
                    ExpectedProviderDestinationIdentity = identity,
                    Description = MtpMsg.CreateOneFolderFolderText(PathValue.Local(review.Listing.Provider!.GetDisplayPath(review.Folder))),
                });
                CloseMtpCreateReview();
                _status = MtpMsg.IdAcceptedF12ShowsDeviceFolderText(job.ShortId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _mtpCreateProblem = ErrorText.ForPeople(ex); }
        }
    }

    private void CloseMtpCreateReview()
    {
        ++_mtpCreateGeneration;
        CancelWork(_mtpCreateStop);
        _mtpCreateStop?.Dispose();
        _mtpCreateStop = null;
        _mtpCreate = null;
        _mtpCreateIdentity = _mtpCreateProblem = null;
        _field.Set("");
        _sizeBlockedApproval = false;
        ClosePage(Page.MtpCreateReview);
    }

    private void DrawMtpCreateReview(TerminalFrame frame)
    {
        if (_mtpCreate is not { } review) return;
        frame.PutTitle(MtpMsg.CreateFolderTitleText);
        // The device paths as the panel's location row shows them, each separator single (H-17).
        frame.Put(2, 0, PathEndInRow(DisplayMsg.ParentPathText, ShownDevicePath(review.Folder, review.Listing.Provider)), tone: FrameTone.Target);
        frame.Put(3, 0, FitKeys(_width, MtpMsg.OneLiteralFolderNameExistingDevice()), tone: FrameTone.Muted);
        PutField(frame, 5, MtpMsg.NameFieldText);
        var nameProblem = MtpCreateNameProblem();
        if (FieldText.Length > 0 && nameProblem is null)
            frame.Put(7, 0, PathEndInRow(DisplayMsg.CreatePathText, ShownDevicePath(review.Folder, review.Listing.Provider, FieldText)), tone: FrameTone.Target);
        frame.Put(_height - 4, 0, FitKeys(_width, MtpMsg.NoDeviceTrashUndoJobChecks()),
            tone: FrameTone.Warning);
        var problem = !MtpCreateCurrent(review)
            ? MtpMsg.DeviceListingChangedEscRefreshReviewText()
            : _mtpCreateProblem ?? nameProblem;
        frame.Put(_height - 2, 0, problem ?? (_mtpCreateIdentity is null
            ? MtpMsg.CheckingDeviceFolderIdentityWriteAccessText : MtpMsg.ReadyOneNewFolderOccupiedNamesText),
            tone: problem is null ? FrameTone.Success : FrameTone.Warning);
        frame.Put(_height - 1, 0, _mtpCreateIdentity is not null && problem is null && CanAccept
            ? FitKeys(_width, MtpMsg.EnterCreateDeviceCtrlUClearEsc())
            : DisplayMsg.CreateUnavailableKeysText(), tone: FrameTone.Accent);
    }
}
