using System.Text;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Mtp;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private sealed class MtpRenameDraft(ListingModel listing, Location folder, int generation, long markRevision,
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

    private MtpRenameDraft? _mtpRename;
    private CancellationTokenSource? _mtpRenameStop;
    private int _mtpRenameGeneration;

    private bool CanMtpRename => Active.Location is { Scheme: Schemes.Mtp, Session: not null } folder &&
        folder.Path.Length > 0 && Active.MarkedCount == 0 && Active.Provider is IMtpMutationDestination &&
        Active.Provider is ISelectedSourceReview &&
        (Active.Provider.GetCapabilities(folder) & LocationCapabilities.Rename) != 0 &&
        Active.TryGetFocused(out var entry) && entry.Kind is EntryKind.File or EntryKind.Directory &&
        !entry.Has(EntryFlags.Link | EntryFlags.Unavailable | EntryFlags.Protected) &&
        Active.Provider.GetItemRef(folder, entry).ProviderSourceIdentity is not null;

    /// <summary>The keys in a device's folder: those that change it are there where the device allows it.</summary>
    private TextSegments MtpPanelKeys()
    {
        bool copies = Active.Location?.Session is not null && Target.Location is { IsFileSystem: true };
        bool renames = CanMtpRename, creates = CanMtpCreateFolder, deletes = CanMtpDelete;
        var full = HintRow.SideBySide(1, [MtpMsg.PanelStartKeysText(), renames ? MtpMsg.PanelRenameKeyText() : null,
            copies ? MtpMsg.PanelCopyToLocalKeyText() : null, creates ? MtpMsg.PanelNewFolderKeyText() : null,
            deletes ? MtpMsg.PanelDeleteFileKeyText() : null, MtpMsg.PanelEndKeysText()]);
        var narrow = !copies && !renames && !creates && !deletes ? MtpMsg.PanelReadOnlyKeysText().ToSegments()
            : HintRow.SideBySide(1, [MtpMsg.PanelDeviceSignText, renames ? MtpMsg.PanelRenameKeyText() : null,
                copies ? MtpMsg.PanelCopyKeyText() : null, creates ? MtpMsg.PanelFolderKeyText() : null,
                deletes ? MtpMsg.PanelDeleteKeyText() : null, MtpMsg.PanelShortEndKeysText()]);
        return FitPanelKeys(_width, [full, narrow], refreshes: true);
    }

    private void OpenMtpRenameReview()
    {
        if (_foregroundLost || ExitPending()) return;
        if (!CanMtpRename || Active.Location is not { } folder || Active.Provider is not IMtpMutationDestination destination ||
            Active.Provider is not ISelectedSourceReview sourceReview || !Active.TryGetFocused(out var entry))
        { _status = MtpMsg.ChooseOneAvailableFileFolderInsideText(); return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = MtpMsg.FinishBeforeRenameText(ReadAgainChord); return; }
        ItemRef item = Active.Provider.GetItemRef(folder, entry);
        int generation = ++_mtpRenameGeneration;
        var draft = _mtpRename = new MtpRenameDraft(Active, folder, Active.Generation, Active.MarkRevision, item);
        CancelWork(_mtpRenameStop);
        var stop = _mtpRenameStop = new CancellationTokenSource();
        // The current name with its stem selected, as every rename prompt opens (L-60): typing no longer appends.
        SetRenameField(_field, item.Name, whole: item.IsContainer);
        _page = Page.MtpRenameReview;
        _ = CaptureMtpRenameAsync(draft, destination, sourceReview, generation, stop);
    }

    private async Task CaptureMtpRenameAsync(MtpRenameDraft draft, IMtpMutationDestination destination,
        ISelectedSourceReview sourceReview, int generation, CancellationTokenSource stop)
    {
        string? identity = null;
        LocalizedText? problem = null;
        var token = stop.Token;
        try
        {
            identity = await Task.Run(() =>
            {
                string parent = destination.CaptureDestinationIdentity(draft.Folder, LocationCapabilities.Rename, token);
                if (!sourceReview.MatchesSelectedSources([draft.Item], token))
                    throw Fault.New<IOException>(MtpMsg.SelectedDeviceItemChangedRefreshReviewText);
                return parent;
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
        _owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.MtpRenameReview) || generation != _mtpRenameGeneration ||
                !ReferenceEquals(_mtpRename, draft)) return;
            draft.ParentIdentity = identity;
            draft.Problem = problem;
            Changed?.Invoke();
        });
    }

    private bool MtpRenameCurrent(MtpRenameDraft draft) => !_disposed && !_exitWhenIdle && !_foregroundLost &&
        ReferenceEquals(Active, draft.Listing) && Active.Location == draft.Folder &&
        Active.Generation == draft.Generation && Active.MarkRevision == draft.MarkRevision &&
        Active.State == ListingState.Complete && !Active.IsRefreshing && Active.Issues.Count == 0 &&
        CanMtpRename;

    private LocalizedText? MtpRenameNameProblem(MtpRenameDraft draft)
    {
        string name = FieldText;
        if (name.Length == 0) return MtpMsg.EnterOneNewDeviceNameText;
        if (name == draft.Item.Name) return MtpMsg.EnterDifferentNameEscToKeepText();
        if (name is "." or ".." || name.Contains('/') || name.Contains('\\'))
            return MtpMsg.UseOneDeviceNameWithoutSlashText;
        if (TerminalText.ControlNameProblem(name) is { } control) return control;
        if (Encoding.UTF8.GetByteCount(name) > 255) return MtpMsg.NameExceeds255Utf8BytesText;
        return null;
    }

    private void MtpRenameReviewKey(KeyChord key, string? text)
    {
        // Esc goes back one level (M-56): from the details to the review, which keeps its typed name; from the review, out.
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            if (_mtpRename is { Details: true } open) { open.Details = false; open.DetailOffset = 0; }
            else CloseMtpRenameReview();
            return;
        }
        if (key == new KeyChord("F3", KeyMods.None))
        { if (_mtpRename is { } draft) { draft.Details = !draft.Details; draft.DetailOffset = 0; } return; }
        if (_mtpRename is { Details: true } details && key.Mods == KeyMods.None)
        {
            if (key.Key == "Up") { details.DetailOffset = Math.Max(0, details.DetailOffset - 1); return; }
            if (key.Key == "Down") { details.DetailOffset++; return; }
            if (key.Key == "PageUp") { details.DetailOffset = Math.Max(0, details.DetailOffset - Math.Max(1, _height - 13)); return; }
            if (key.Key == "PageDown") { details.DetailOffset += Math.Max(1, _height - 13); return; }
        }
        if (key == new KeyChord("Enter", KeyMods.None)) { SubmitMtpRename(); return; }
        if (Edit(key, text) && _mtpRename is { } changed) changed.Problem = null;
    }

    private void SubmitMtpRename()
    {
        if (!CanAccept) { _sizeBlockedApproval = true; return; }
        lock (_admission)
        {
            if (_mtpRename is not { ParentIdentity: { } identity } draft) return;
            if (!MtpRenameCurrent(draft))
            { draft.Problem = MtpMsg.DeviceListingSelectionChangedEscRefreshText(); return; }
            if (MtpRenameNameProblem(draft) is { } nameProblem) { draft.Problem = nameProblem; return; }
            if (draft.Problem is not null) return;
            try
            {
                var job = _jobs.Submit(new JobRequest
                {
                    Kind = JobKind.Rename, Sources = [draft.Item], NewName = FieldText,
                    ExpectedProviderDestinationIdentity = identity,
                    Description = MtpMsg.RenameOneItemFolderText(PathValue.Local(draft.Listing.Provider!.GetDisplayPath(draft.Folder))),
                });
                CloseMtpRenameReview();
                _status = MtpMsg.IdAcceptedF12ShowsDeviceRenameText(job.ShortId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { draft.Problem = ErrorText.ForPeople(ex); }
        }
    }

    private void CloseMtpRenameReview()
    {
        ++_mtpRenameGeneration;
        CancelWork(_mtpRenameStop);
        _mtpRenameStop?.Dispose();
        _mtpRenameStop = null;
        _mtpRename = null;
        _field.Set("");
        _sizeBlockedApproval = false;
        ClosePage(Page.MtpRenameReview);
    }

    /// <summary>The two paths of a review of a device under each other, one cell behind their labels; each keeps its end.</summary>
    private void PutFromAndTo(TerminalFrame frame, int row, string from, string to)
    {
        int column = Widest(DisplayMsg.FromLabelText, DisplayMsg.ToLabelText) + 1;
        PutPathEnd(frame, row, DisplayMsg.FromLabelText, column, from);
        PutPathEnd(frame, row + 1, DisplayMsg.ToLabelText, column, to, FrameTone.Target);
    }

    /// <summary>The number that a device gives an item, on as many rows as it needs, or <paramref name="missing"/>.</summary>
    private IEnumerable<(TerminalLine Text, FrameTone Tone)> DeviceIdLines(string? id, LocalizedText missing) => id is null
        ? [(missing, FrameTone.Mark)] : TerminalText.Wrap(TerminalText.Evidence(id), _width - 2).Select(line => ((TerminalLine)line, FrameTone.Mark));

    private void DrawMtpRenameReview(TerminalFrame frame)
    {
        if (_mtpRename is not { } draft) return;
        // The device paths as the panel's location row shows them, each separator single (H-17).
        string source = ShownDevicePath(draft.Folder, draft.Listing.Provider, draft.Item.Name);
        string proposed = ShownDevicePath(draft.Folder, draft.Listing.Provider, FieldText);
        frame.PutTitle(MtpMsg.RenameTitleText);
        PutFromAndTo(frame, 2, source, proposed);
        PutField(frame, 5, MtpMsg.NameFieldText);
        frame.Put(7, 0, draft.Details ? MtpMsg.F3ListUpDownScrollCompletePathsText() : MtpMsg.F3CompletePathsObjectIdText(),
            tone: FrameTone.Muted);
        if (draft.Details)
        {
            var lines = new List<(TerminalLine Text, FrameTone Tone)> { (MtpMsg.SourceSelectedDeviceObjectText, FrameTone.Muted) };
            lines.AddRange(TerminalText.Wrap(source, _width - 2).Select(line => ((TerminalLine)line, FrameTone.Default)));
            lines.Add((MtpMsg.ObjectIdSelectedText, FrameTone.Muted));
            lines.AddRange(DeviceIdLines(draft.Item.ProviderSourceIdentity, MtpMsg.IdUnavailableText));
            lines.Add((MtpMsg.DestinationProposedNameText, FrameTone.Muted));
            lines.AddRange(TerminalText.Wrap(proposed, _width - 2).Select(line => ((TerminalLine)line, FrameTone.Target)));
            int rows = Math.Max(1, _height - 13);
            draft.DetailOffset = Math.Clamp(draft.DetailOffset, 0, Math.Max(0, lines.Count - rows));
            for (int i = 0; i < rows && i + draft.DetailOffset < lines.Count; i++)
            {
                var (line, tone) = lines[i + draft.DetailOffset];
                frame.Put(8 + i, 2, line, limit: _width - 2, tone: tone);
            }
        }
        frame.Put(_height - 4, 0, FitKeys(_width, MtpMsg.OccupiedNamesRefuseNoDeviceTrash()),
            tone: FrameTone.Warning);
        LocalizedText? problem = !MtpRenameCurrent(draft)
            ? MtpMsg.DeviceListingSelectionChangedEscRefreshText()
            : draft.Problem ?? MtpRenameNameProblem(draft);
        frame.Put(_height - 2, 0, problem ?? (draft.ParentIdentity is null
            ? MtpMsg.CheckingItemItsParentFolderIdText : FitKeys(_width, MtpMsg.ReadyObjectParentIDsCheckedAgainBefore())),
            tone: problem is null ? FrameTone.Success : FrameTone.Warning);
        frame.Put(_height - 1, 0, problem is null && draft.ParentIdentity is not null && CanAccept
            ? FitKeys(_width, MtpMsg.RenameKeys(KeysOf(draft.Details)))
            : MtpMsg.RenameUnavailableKeysText(KeysOf(draft.Details)), tone: FrameTone.Accent);
    }
}
