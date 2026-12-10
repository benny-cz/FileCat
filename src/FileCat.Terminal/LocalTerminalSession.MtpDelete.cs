using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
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
        internal string? ParentIdentity, Problem;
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
        { _status = "Open a storage and focus one device file before F8; the device list cannot be changed."; return; }
        if (!CanMtpDelete || Active.Location is not { } folder || Active.Provider is not IMtpMutationDestination destination ||
            Active.Provider is not ISelectedSourceReview sourceReview || !Active.TryGetFocused(out var entry))
        {
            _status = Active.Location is { Scheme: Schemes.Mtp } current && current.Path.Length > 0 &&
                Active.Provider is { } provider &&
                (provider.GetCapabilities(current) & LocationCapabilities.Delete) == 0
                ? provider.ExplainUnavailable(current, LocationCapabilities.Delete)
                : "Choose one available device file for F8. Device folder deletion needs a separate review.";
            return;
        }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = "Finish the device listing before reviewing deletion. Press R to refresh."; return; }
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
        string? identity = null, problem = null;
        var token = stop.Token;
        try
        {
            identity = await Task.Run(() =>
            {
                string parent = destination.CaptureDestinationIdentity(draft.Folder, LocationCapabilities.Delete, token);
                if (!sourceReview.MatchesSelectedSources([draft.Item], token))
                    throw new IOException("The selected device file changed. Refresh and review it again.");
                return parent;
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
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
            { draft.Problem = "Device listing or selection changed; Esc, refresh, review."; return; }
            if (!Typed(FieldText, "delete"))
            { draft.Problem = TypeWordRefusal("delete", "delete this file from the device permanently"); return; }
            if (draft.Problem is not null) return;
            try
            {
                var job = _jobs.SubmitWithRegistration(new JobRequest
                {
                    Kind = JobKind.Delete, Sources = [draft.Item], ExpectedProviderDestinationIdentity = identity,
                    Description = "Delete one device file permanently",
                }, accepted =>
                {
                    _origins.TryAdd(accepted, (draft.Listing, draft.Folder, draft.MarkRevision));
                    draft.Listing.RememberOperation([draft.Item]);
                });
                CloseMtpDeleteReview();
                _status = $"{job.ShortId} accepted - F12 shows the permanent device deletion outcome.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { draft.Problem = ex.Message; }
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
        frame.Put(0, 0, "=^.^=  DEVICE / DELETE ONE FILE PERMANENTLY", true, tone: FrameTone.Warning);
        frame.Put(2, 0, "File " + TerminalText.TailCell(source, Math.Max(12, _width - 6)),
            tone: FrameTone.Target);
        frame.Put(3, 0, $"{Many(draft.Item.Size, "listed byte")}. No device Trash or Undo.", tone: FrameTone.Warning);
        PutField(frame, 5, TypeWordLabel("delete"));
        frame.Put(7, 0, draft.Details ? "F3 List  Up/Down Scroll complete evidence" : "F3 Complete path and object IDs",
            tone: FrameTone.Muted);
        if (draft.Details)
        {
            var lines = new List<(string Text, FrameTone Tone)> { ("SOURCE · exact device file", FrameTone.Muted) };
            lines.AddRange(TerminalText.Wrap(source, _width - 2)
                .Select(line => (line, FrameTone.Target)));
            lines.Add(("FILE OBJECT ID · selected", FrameTone.Muted));
            lines.AddRange(TerminalText.Wrap(TerminalText.Evidence(draft.Item.ProviderSourceIdentity ?? "unavailable"), _width - 2)
                .Select(line => (line, FrameTone.Mark)));
            lines.Add(("PARENT OBJECT ID · reviewed", FrameTone.Muted));
            lines.AddRange(TerminalText.Wrap(TerminalText.Evidence(draft.ParentIdentity ?? "checking…"), _width - 2)
                .Select(line => (line, FrameTone.Mark)));
            int rows = Math.Max(1, _height - 13);
            draft.DetailOffset = Math.Clamp(draft.DetailOffset, 0, Math.Max(0, lines.Count - rows));
            for (int i = 0; i < rows && i + draft.DetailOffset < lines.Count; i++)
            {
                var (line, tone) = lines[i + draft.DetailOffset];
                frame.Put(8 + i, 2, line, limit: _width - 2, tone: tone);
            }
        }
        frame.Put(_height - 4, 0, FitKeys(_width, "Typing delete removes this exact file from the device. Esc keeps it.",
                "Typing delete removes this exact file. Esc keeps it."),
            tone: FrameTone.Warning);
        string? problem = !MtpDeleteCurrent(draft)
            ? "Device listing or selection changed; Esc, refresh, review."
            : draft.Problem ?? (Typed(FieldText, "delete") ? null : TypeWordRule("delete"));
        frame.Put(_height - 2, 0, TerminalText.Evidence(problem ?? (draft.ParentIdentity is null
            ? "Checking the selected file and parent folder ID…" : FitKeys(_width, "Ready. Object and parent IDs are checked again before deletion.",
                "Ready. Object and parent IDs are rechecked before deletion."))),
            tone: problem is null ? FrameTone.Success : FrameTone.Warning);
        frame.Put(_height - 1, 0, DetailsKeys(draft.Details, problem is null && draft.ParentIdentity is not null && CanAccept
            ? FitKeys(_width, "Enter Delete permanently  F3 Complete path  Esc Cancel",
                "Enter Delete  F3 Path  Esc Cancel")
            : "Delete unavailable   F3 Path   Esc Cancel"), tone: FrameTone.Accent);
    }
}
