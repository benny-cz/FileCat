using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Mtp;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private sealed class MtpDeleteDraft(ListingModel listing, Location folder, int generation, long markRevision,
        ItemRef item)
    {
        internal ListingModel Listing { get; } = listing;
        internal Location Folder { get; } = folder;
        internal int Generation { get; } = generation;
        internal long MarkRevision { get; } = markRevision;
        internal ItemRef Item { get; } = item;
        internal string? ParentIdentity;
        internal LocalizedText? Problem;
        internal bool Details;
        internal int DetailOffset;
    }

    private MtpDeleteDraft? _mtpDelete;
    private CancellationTokenSource? _mtpDeleteStop;
    private int _mtpDeleteGeneration;

    private bool CanMtpDelete => Active.Location is { Scheme: Schemes.Mtp, Session: not null } folder &&
        folder.Path.Length > 0 && Active.MarkedCount == 0 && Active.Provider is IMtpMutationDestination &&
        Active.Provider is ISelectedSourceReview &&
        (Active.Provider.GetCapabilities(folder) & LocationCapabilities.Delete) != 0 &&
        Active.TryGetFocused(out var entry) && entry.Kind == EntryKind.File &&
        !entry.Has(EntryFlags.Link | EntryFlags.Unavailable | EntryFlags.Protected) &&
        Active.Provider.GetItemRef(folder, entry).ProviderSourceIdentity is not null;

    private void OpenMtpDeleteReview()
    {
        if (_foregroundLost || ExitPending()) return;
        if (Active.Location is { Scheme: Schemes.Mtp } root &&
            (root.Session is null || root.Path.Length == 0))
        { _status = MtpMsg.OpenStorageFocusOneDeviceFileText(); return; }
        if (!CanMtpDelete || Active.Location is not { } folder || Active.Provider is not IMtpMutationDestination destination ||
            Active.Provider is not ISelectedSourceReview sourceReview || !Active.TryGetFocused(out var entry))
        {
            _status = Active.Location is { Scheme: Schemes.Mtp } current && current.Path.Length > 0 &&
                Active.Provider is { } provider &&
                (provider.GetCapabilities(current) & LocationCapabilities.Delete) == 0
                ? provider.ExplainUnavailable(current, LocationCapabilities.Delete)
                : MtpMsg.ChooseFileToDeleteText();
            return;
        }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = MtpMsg.FinishBeforeDeletionText(ReadAgainChord); return; }
        ItemRef item = Active.Provider.GetItemRef(folder, entry);
        int generation = ++_mtpDeleteGeneration;
        var draft = _mtpDelete = new MtpDeleteDraft(Active, folder, Active.Generation, Active.MarkRevision, item);
        CancelWork(_mtpDeleteStop);
        var stop = _mtpDeleteStop = new CancellationTokenSource();
        _field.Set("", 16);
        _page = Page.MtpDeleteReview;
        _ = CaptureMtpDeleteAsync(draft, destination, sourceReview, generation, stop);
    }

    private async Task CaptureMtpDeleteAsync(MtpDeleteDraft draft, IMtpMutationDestination destination,
        ISelectedSourceReview sourceReview, int generation, CancellationTokenSource stop)
    {
        string? identity = null;
        LocalizedText? problem = null;
        var token = stop.Token;
        try
        {
            identity = await Task.Run(() =>
            {
                string parent = destination.CaptureDestinationIdentity(draft.Folder, LocationCapabilities.Delete, token);
                if (!sourceReview.MatchesSelectedSources([draft.Item], token))
                    throw Fault.New<IOException>(MtpMsg.SelectedDeviceFileChangedRefreshReviewText);
                return parent;
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
        _owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.MtpDeleteReview) || generation != _mtpDeleteGeneration ||
                !ReferenceEquals(_mtpDelete, draft)) return;
            draft.ParentIdentity = identity;
            draft.Problem = problem;
            Changed?.Invoke();
        });
    }

    private bool MtpDeleteCurrent(MtpDeleteDraft draft) => !_disposed && !_exitWhenIdle && !_foregroundLost &&
        ReferenceEquals(Active, draft.Listing) && Active.Location == draft.Folder &&
        Active.Generation == draft.Generation && Active.MarkRevision == draft.MarkRevision &&
        Active.State == ListingState.Complete && !Active.IsRefreshing && Active.Issues.Count == 0 &&
        CanMtpDelete;

    private void MtpDeleteReviewKey(KeyChord key, string? text)
    {
        // Esc goes back one level (M-56): from the details to the review, which keeps its typed word; from the review, out.
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            if (_mtpDelete is { Details: true } open) { open.Details = false; open.DetailOffset = 0; }
            else CloseMtpDeleteReview();
            return;
        }
        if (key == new KeyChord("F3", KeyMods.None))
        { if (_mtpDelete is { } draft) { draft.Details = !draft.Details; draft.DetailOffset = 0; } return; }
        if (_mtpDelete is { Details: true } details && key.Mods == KeyMods.None)
        {
            if (key.Key == "Up") { details.DetailOffset = Math.Max(0, details.DetailOffset - 1); return; }
            if (key.Key == "Down") { details.DetailOffset++; return; }
            if (key.Key == "PageUp") { details.DetailOffset = Math.Max(0, details.DetailOffset - Math.Max(1, _height - 13)); return; }
            if (key.Key == "PageDown") { details.DetailOffset += Math.Max(1, _height - 13); return; }
        }
        if (key == new KeyChord("Enter", KeyMods.None)) { SubmitMtpDelete(); return; }
        if (Edit(key, text) && _mtpDelete is { } changed) changed.Problem = null;
    }

    private void SubmitMtpDelete()
    {
        if (!CanAccept) { _sizeBlockedApproval = true; return; }
        lock (_admission)
        {
            if (_mtpDelete is not { ParentIdentity: { } identity } draft) return;
            if (!MtpDeleteCurrent(draft))
            { draft.Problem = MtpMsg.DeviceListingSelectionChangedEscRefreshText(); return; }
            if (!Typed(FieldText, TypedWord.Delete))
            { draft.Problem = SessionMsg.TypeWordThenPressEnterToDeleteThisText(WordToType(TypedWord.Delete)); return; }
            if (draft.Problem is not null) return;
            try
            {
                var job = _jobs.SubmitWithRegistration(new JobRequest
                {
                    Kind = JobKind.Delete, Sources = [draft.Item], ExpectedProviderDestinationIdentity = identity,
                    Description = MtpMsg.DeleteOneDeviceFilePermanentlyText,
                }, accepted =>
                {
                    _origins.TryAdd(accepted, (draft.Listing, draft.Folder, draft.MarkRevision));
                    draft.Listing.RememberOperation([draft.Item]);
                });
                CloseMtpDeleteReview();
                _status = MtpMsg.IdAcceptedF12ShowsPermanentDeviceText(job.ShortId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { draft.Problem = ErrorText.ForPeople(ex); }
        }
    }

    private void CloseMtpDeleteReview()
    {
        ++_mtpDeleteGeneration;
        CancelWork(_mtpDeleteStop);
        _mtpDeleteStop?.Dispose();
        _mtpDeleteStop = null;
        _mtpDelete = null;
        _field.Set("");
        _sizeBlockedApproval = false;
        ClosePage(Page.MtpDeleteReview);
    }

    private void DrawMtpDeleteReview(TerminalFrame frame)
    {
        if (_mtpDelete is not { } draft) return;
        // The device path as the panel's location row shows it, each separator single (H-17).
        string source = ShownDevicePath(draft.Folder, draft.Listing.Provider, draft.Item.Name);
        frame.PutTitle(MtpMsg.DeleteTitleText, FrameTone.Warning);
        PutPathEnd(frame, 2, MtpMsg.FileLabelText, Widest(MtpMsg.FileLabelText) + 1, source, FrameTone.Target);
        frame.Put(3, 0, MtpMsg.ListedBytesNoUndoText(draft.Item.Size), tone: FrameTone.Warning);
        PutField(frame, 5, TypeWordLabel(TypedWord.Delete));
        frame.Put(7, 0, draft.Details ? MtpMsg.F3ListUpDownScrollCompleteText() : MtpMsg.F3CompletePathObjectIDsText(),
            tone: FrameTone.Muted);
        if (draft.Details)
        {
            var lines = new List<(TerminalLine Text, FrameTone Tone)> { (MtpMsg.SourceExactDeviceFileText, FrameTone.Muted) };
            lines.AddRange(TerminalText.Wrap(source, _width - 2).Select(line => ((TerminalLine)line, FrameTone.Target)));
            lines.Add((MtpMsg.FileObjectIdSelectedText, FrameTone.Muted));
            lines.AddRange(DeviceIdLines(draft.Item.ProviderSourceIdentity, MtpMsg.IdUnavailableText));
            lines.Add((MtpMsg.ParentObjectIdReviewedText, FrameTone.Muted));
            lines.AddRange(DeviceIdLines(draft.ParentIdentity, MtpMsg.CheckingText));
            int rows = Math.Max(1, _height - 13);
            draft.DetailOffset = Math.Clamp(draft.DetailOffset, 0, Math.Max(0, lines.Count - rows));
            for (int i = 0; i < rows && i + draft.DetailOffset < lines.Count; i++)
            {
                var (line, tone) = lines[i + draft.DetailOffset];
                frame.Put(8 + i, 2, line, limit: _width - 2, tone: tone);
            }
        }
        frame.Put(_height - 4, 0, FitKeys(_width, SessionMsg.TypingWordRemovesThisExactFile(WordToType(TypedWord.Delete))),
            tone: FrameTone.Warning);
        var problem = !MtpDeleteCurrent(draft)
            ? MtpMsg.DeviceListingSelectionChangedEscRefreshText()
            : draft.Problem ?? (Typed(FieldText, TypedWord.Delete) ? null : TypeWordRule(TypedWord.Delete));
        frame.Put(_height - 2, 0, problem ?? (draft.ParentIdentity is null
            ? MtpMsg.CheckingSelectedFileParentFolderIdText : FitKeys(_width, MtpMsg.ReadyObjectParentIDsCheckedAgain())),
            tone: problem is null ? FrameTone.Success : FrameTone.Warning);
        frame.Put(_height - 1, 0, problem is null && draft.ParentIdentity is not null && CanAccept
            ? FitKeys(_width, MtpMsg.DeleteKeys(KeysOf(draft.Details)))
            : MtpMsg.DeleteUnavailableKeysText(KeysOf(draft.Details)), tone: FrameTone.Accent);
    }
}
