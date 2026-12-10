using System.Text;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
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
        internal string? ParentIdentity, Problem;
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

    private string MtpPanelFooter()
    {
        bool copyToLocal = Active.Location?.Session is not null && Target.Location is { IsFileSystem: true };
        string full = "F1 Help Enter Browse F3 View" + (CanMtpRename ? " F2 Rename" : "") +
            (copyToLocal ? " F5 Copy to local" : "") + (CanMtpCreateFolder ? " F7 New folder" : "") +
            (CanMtpDelete ? " F8 Delete file" : "") +
            " R Refresh C Menu F12 Ops F10 Quit";
        string compact = !copyToLocal && !CanMtpRename && !CanMtpCreateFolder && !CanMtpDelete
            ? "MTP READ ONLY Enter Browse F3 View R Refresh F10 Quit"
            : "MTP " + (CanMtpRename ? "F2 Rename " : "") +
              (copyToLocal ? "F5 Copy " : "") + (CanMtpCreateFolder ? "F7 Folder " : "") +
              (CanMtpDelete ? "F8 Delete " : "") +
              "R Refresh F10 Quit";
        return FitKeys(_width, full, compact);
    }

    private void OpenMtpRenameReview()
    {
        if (_foregroundLost || ExitPending()) return;
        if (!CanMtpRename || Active.Location is not { } folder || Active.Provider is not IMtpMutationDestination destination ||
            Active.Provider is not ISelectedSourceReview sourceReview || !Active.TryGetFocused(out var entry))
        { _status = "Choose one available file or folder inside writable device storage for F2 rename."; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = "Finish the device listing before reviewing a rename. Press R to refresh."; return; }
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
        string? identity = null, problem = null;
        var token = stop.Token;
        try
        {
            identity = await Task.Run(() =>
            {
                string parent = destination.CaptureDestinationIdentity(draft.Folder, LocationCapabilities.Rename, token);
                if (!sourceReview.MatchesSelectedSources([draft.Item], token))
                    throw new IOException("The selected device item changed. Refresh and review it again.");
                return parent;
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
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

    private string? MtpRenameNameProblem(MtpRenameDraft draft)
    {
        string name = FieldText;
        if (name.Length == 0) return "Enter one new device name.";
        if (name == draft.Item.Name) return "Enter a different name, or Esc to keep the original.";
        if (name is "." or ".." || name.Contains('/') || name.Contains('\\'))
            return "Use one device name without a slash.";
        if (TerminalText.ControlNameProblem(name) is { } control) return control;
        if (Encoding.UTF8.GetByteCount(name) > 255) return "The name exceeds 255 UTF-8 bytes.";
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
            { draft.Problem = "Device listing or selection changed; Esc, refresh, review."; return; }
            if (MtpRenameNameProblem(draft) is { } nameProblem) { draft.Problem = nameProblem; return; }
            if (draft.Problem is not null) return;
            try
            {
                var job = _jobs.Submit(new JobRequest
                {
                    Kind = JobKind.Rename, Sources = [draft.Item], NewName = FieldText,
                    ExpectedProviderDestinationIdentity = identity,
                    Description = "Rename one item on " + draft.Listing.Provider!.GetDisplayPath(draft.Folder),
                });
                CloseMtpRenameReview();
                _status = $"{job.ShortId} accepted - F12 shows the device rename outcome.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { draft.Problem = ex.Message; }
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

    private void DrawMtpRenameReview(TerminalFrame frame)
    {
        if (_mtpRename is not { } draft) return;
        // The device paths as the panel's location row shows them, each separator single (H-17).
        string source = ShownDevicePath(draft.Folder, draft.Listing.Provider, draft.Item.Name);
        string proposed = ShownDevicePath(draft.Folder, draft.Listing.Provider, FieldText);
        frame.Put(0, 0, "=^.^=  DEVICE / RENAME ONE ITEM", true, tone: FrameTone.Accent);
        frame.Put(2, 0, "From " + TerminalText.TailCell(source, Math.Max(12, _width - 6)));
        frame.Put(3, 0, "To   " + TerminalText.TailCell(proposed, Math.Max(12, _width - 6)),
            tone: FrameTone.Target);
        PutField(frame, 5, "Name > ");
        frame.Put(7, 0, draft.Details ? "F3 List  Up/Down Scroll complete paths" : "F3 Complete paths and object ID",
            tone: FrameTone.Muted);
        if (draft.Details)
        {
            var lines = new List<(string Text, FrameTone Tone)> { ("SOURCE · selected device object", FrameTone.Muted) };
            lines.AddRange(TerminalText.Wrap(source, _width - 2)
                .Select(line => (line, FrameTone.Default)));
            lines.Add(("OBJECT ID · selected", FrameTone.Muted));
            lines.AddRange(TerminalText.Wrap(TerminalText.Evidence(draft.Item.ProviderSourceIdentity ?? "unavailable"), _width - 2)
                .Select(line => (line, FrameTone.Mark)));
            lines.Add(("DESTINATION · proposed name", FrameTone.Muted));
            lines.AddRange(TerminalText.Wrap(proposed, _width - 2)
                .Select(line => (line, FrameTone.Target)));
            int rows = Math.Max(1, _height - 13);
            draft.DetailOffset = Math.Clamp(draft.DetailOffset, 0, Math.Max(0, lines.Count - rows));
            for (int i = 0; i < rows && i + draft.DetailOffset < lines.Count; i++)
            {
                var (line, tone) = lines[i + draft.DetailOffset];
                frame.Put(8 + i, 2, line, limit: _width - 2, tone: tone);
            }
        }
        frame.Put(_height - 4, 0, FitKeys(_width, "Occupied names refuse. No device Trash or Undo; original bytes stay.",
                "Occupied names refuse. No device Undo; bytes stay."),
            tone: FrameTone.Warning);
        string? problem = !MtpRenameCurrent(draft)
            ? "Device listing or selection changed; Esc, refresh, review."
            : draft.Problem ?? MtpRenameNameProblem(draft);
        frame.Put(_height - 2, 0, TerminalText.Evidence(problem ?? (draft.ParentIdentity is null
            ? "Checking the item and its parent folder ID…" : FitKeys(_width, "Ready. Object and parent IDs are checked again before rename.",
                "Ready. Object and parent IDs are rechecked before rename."))),
            tone: problem is null ? FrameTone.Success : FrameTone.Warning);
        frame.Put(_height - 1, 0, DetailsKeys(draft.Details, problem is null && draft.ParentIdentity is not null && CanAccept
            ? FitKeys(_width, "Enter Rename  F3 Complete paths  Ctrl+U Clear  Esc Cancel",
                "Enter Rename  F3 Paths  Esc Cancel")
            : "Rename unavailable   F3 Paths   Esc Cancel"), tone: FrameTone.Accent);
    }
}
