using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Mtp;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    /// <summary>One reviewed local item and its place below the device folder: <paramref name="Relative"/>, its names
    /// joined by '/'.</summary>
    private sealed record MtpUploadMapping(string Source, string Relative, bool Folder, long Size);

    private sealed class MtpUploadDraft(ListingModel origin, Location source, int sourceGeneration, long markRevision,
        int sourceViewRevision, int focusedStore, ListingModel targetListing, Location target,
        int targetGeneration, ItemRef[] roots, int visibleRoots)
    {
        internal ListingModel Origin { get; } = origin;
        internal Location Source { get; } = source;
        internal int SourceGeneration { get; } = sourceGeneration;
        internal long MarkRevision { get; } = markRevision;
        internal int SourceViewRevision { get; } = sourceViewRevision;
        internal int FocusedStore { get; } = focusedStore;
        internal ListingModel TargetListing { get; } = targetListing;
        internal Location Target { get; } = target;
        internal int TargetGeneration { get; } = targetGeneration;
        internal ItemRef[] Roots { get; } = roots;
        internal int VisibleRoots { get; } = visibleRoots;
        internal bool IncludeHidden = true;
        internal int EffectiveCount => IncludeHidden ? Roots.Length : VisibleRoots;
        internal ItemRef[] EffectiveRoots => Roots[..EffectiveCount];
        internal bool EffectiveFolders => Roots.Take(EffectiveCount).Any(item => item.IsContainer);
        internal IReadOnlyDictionary<ItemRef, SourcePathReview>? ReviewedSources;
        internal IReadOnlyDictionary<ItemRef, ReviewedSourceTree>? ReviewedTrees;
        internal MtpUploadMapping[]? Mappings;
        internal string? TargetIdentity;
        internal string? Problem;
        internal int Index, Offset, DetailOffset;
        internal bool Details;
    }

    private MtpUploadDraft? _mtpUpload;
    private CancellationTokenSource? _mtpUploadStop;
    private int _mtpUploadGeneration;

    private bool CanMtpUploadTarget => Target.Location is { Scheme: Schemes.Mtp, Session: not null } location &&
        location.Path.Length > 0 && Target.Provider is IMtpMutationDestination &&
        (Target.Provider.GetCapabilities(location) & LocationCapabilities.TransferTarget) != 0;

    private void OpenMtpUploadReview()
    {
        if (_foregroundLost || ExitPending()) return;
        if (Target.Location is not { Scheme: Schemes.Mtp, Session: not null } destination ||
            destination.Path.Length == 0)
        { _status = "TARGET device unchanged: open a storage or folder there before F5."; return; }
        if (Target.Provider is not IMtpMutationDestination targetProvider || !CanMtpUploadTarget)
        { _status = "TARGET device unchanged: " +
            (Target.Provider?.ExplainUnavailable(destination, LocationCapabilities.TransferTarget) ?? "this device cannot receive files.");
            return; }
        if (Active.Location is not { IsFileSystem: true } source)
        { _status = "Only ordinary local files and folders can be reviewed for device upload. Open them in ACTIVE."; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0 ||
            Target.State != ListingState.Complete || Target.IsRefreshing || Target.Issues.Count != 0)
        { _status = "Finish both folder listings before reviewing a device upload. Refresh a failed panel."; return; }
        if (Active.ViewSpecVersion != Active.AppliedViewSpecVersion)
        { _status = "Wait for the local filter or sort to settle before reviewing the upload."; return; }
        if (Active.MarkedCount > 4096)
        { _status = "Review at most 4,096 marked local roots at once; narrow the marks and retry."; return; }
        var selection = Active.CaptureTransferRoots();
        if (selection is null) { _status = "Mark or focus a local file or folder to upload."; return; }
        ItemRef[] roots;
        try { roots = selection.Value.Roots.ToArray(); }
        finally { selection.Value.Roots.Release(); }
        if (roots.Length == 0) { _status = "Mark or focus a local file or folder to upload."; return; }
        var draft = _mtpUpload = new MtpUploadDraft(Active, source, Active.Generation, Active.MarkRevision,
            Active.AppliedViewSpecVersion, Active.HasMarks ? -1 : Active.FocusedStoreIndex,
            Target, destination, Target.Generation, roots, selection.Value.VisibleRoots);
        _page = Page.MtpUploadReview;
        BeginMtpUploadCapture(draft, targetProvider);
    }

    private void BeginMtpUploadCapture(MtpUploadDraft draft, IMtpMutationDestination targetProvider)
    {
        int generation = ++_mtpUploadGeneration;
        CancelWork(_mtpUploadStop);
        _mtpUploadStop?.Dispose();
        _mtpUploadStop = null;
        draft.ReviewedSources = null;
        draft.ReviewedTrees = null;
        draft.Mappings = null;
        draft.TargetIdentity = null;
        draft.Problem = null;
        draft.Index = draft.Offset = draft.DetailOffset = 0;
        draft.Details = false;
        if (draft.EffectiveCount == 0)
        { draft.Problem = "No visible source remains. F4 includes hidden marks."; return; }
        if (draft.EffectiveCount > 256)
        { draft.Problem = "This device review allows 256 effective roots. F4 can exclude hidden marks."; return; }
        ItemRef[] selected = draft.EffectiveRoots;
        bool folders = draft.EffectiveFolders;
        var stop = _mtpUploadStop = new CancellationTokenSource();
        _ = CaptureMtpUploadAsync(draft, targetProvider, selected, folders, generation, stop);
    }

    private async Task CaptureMtpUploadAsync(MtpUploadDraft draft, IMtpMutationDestination targetProvider,
        ItemRef[] selected, bool folders, int generation, CancellationTokenSource stop)
    {
        var token = stop.Token;
        Dictionary<ItemRef, SourcePathReview>? reviewed = null;
        Dictionary<ItemRef, ReviewedSourceTree>? trees = null;
        MtpUploadMapping[]? mappings = null;
        string? identity = null, problem = null;
        try
        {
            (reviewed, trees, mappings, identity) = await Task.Run(() =>
            {
                var sources = new Dictionary<ItemRef, SourcePathReview>();
                var sourceTrees = new Dictionary<ItemRef, ReviewedSourceTree>();
                var rows = new List<MtpUploadMapping>();
                var local = _providers.For(draft.Source);
                int remainingItems = 1000;
                long remainingBytes = JournalRecovery.StagedReviewByteLimit;
                foreach (var item in selected)
                {
                    token.ThrowIfCancellationRequested();
                    if (remainingItems == 0)
                        throw new IOException("This device upload exceeds the 1,000-item review limit. Narrow the selection.");
                    if (item.Parent != draft.Source ||
                        item.Kind is not (EntryKind.File or EntryKind.Directory) ||
                        (item.Flags & (EntryFlags.Link | EntryFlags.Unavailable | EntryFlags.Protected)) != 0)
                        throw new IOException("Only ordinary local files and folders can be uploaded. F4 can exclude a hidden mark.");
                    string path = item.FileSystemPath ?? throw new IOException("A selected local item has no path.");
                    if (_paths.Refusal(path) is { } refusal) throw new IOException(refusal);
                    if (!SourcePathReview.MatchesSelectionMetadata(item, _jobs.FileOperations))
                        throw new IOException("The selected local row changed since listing. Refresh and review it again.");
                    if (SourcePathReview.Capture(path, _jobs.FileOperations, token.ThrowIfCancellationRequested) is not { } current)
                        throw new IOException("The selected local item disappeared while its identity was checked.");
                    if (current.Identity is null || current.Info.IsDirectory != item.IsContainer || current.Info.IsLink ||
                        (current.Info.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Source changed or has no stable identity. Esc, refresh, retry.");
                    sources.Add(item, current);
                    if (item.IsContainer)
                    {
                        var tree = FileTreeReview.Capture(path, _jobs.FileOperations, local,
                            token.ThrowIfCancellationRequested, remainingBytes, remainingItems);
                        if (tree is null || tree.Items.Count == 0 ||
                            tree.Items.FirstOrDefault(entry => entry.Path == path)?.Version != current)
                            throw new IOException("The folder changed, contains an unsupported link, or exceeds the 1,000-item / 64 MiB review limit. Narrow the tree and retry.");
                        sourceTrees.Add(item, new ReviewedSourceTree(tree, local));
                        remainingItems -= tree.Items.Count;
                        remainingBytes -= tree.Bytes;
                        foreach (var entry in tree.Items)
                            rows.Add(Map(entry.Path, entry.Version.Info.IsDirectory, entry.Version.Info.Size));
                    }
                    else { rows.Add(Map(path, false, current.Info.Size)); remainingItems--; }
                }
                string destinationId = targetProvider.CaptureDestinationIdentity(draft.Target,
                    LocationCapabilities.TransferTarget |
                    (folders ? LocationCapabilities.CreateDirectory : 0), token);
                return (sources, sourceTrees, rows.ToArray(), destinationId);

                MtpUploadMapping Map(string path, bool folder, long size)
                {
                    string relative = Path.GetRelativePath(draft.Source.Path, path);
                    if (relative == "." || relative == ".." ||
                        relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                        throw new IOException("The selected tree escaped its reviewed source folder.");
                    return new(path, relative.Replace(Path.DirectorySeparatorChar, '/'), folder, size);
                }
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
        _owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.MtpUploadReview) || generation != _mtpUploadGeneration ||
                !ReferenceEquals(_mtpUpload, draft)) return;
            draft.ReviewedSources = reviewed;
            draft.ReviewedTrees = trees;
            draft.Mappings = mappings;
            draft.TargetIdentity = identity;
            draft.Problem = problem;
            Changed?.Invoke();
        });
    }

    private bool MtpUploadCurrent(MtpUploadDraft draft) => !_disposed && !_exitWhenIdle && !_foregroundLost &&
        ReferenceEquals(Active, draft.Origin) && Active.Location == draft.Source &&
        Active.Generation == draft.SourceGeneration && Active.MarkRevision == draft.MarkRevision &&
        Active.ViewSpecVersion == draft.SourceViewRevision &&
        Active.AppliedViewSpecVersion == draft.SourceViewRevision &&
        (draft.FocusedStore < 0 || Active.FocusedStoreIndex == draft.FocusedStore) &&
        Active.State == ListingState.Complete && !Active.IsRefreshing && Active.Issues.Count == 0 &&
        ReferenceEquals(Target, draft.TargetListing) && Target.Location == draft.Target &&
        Target.Generation == draft.TargetGeneration && Target.State == ListingState.Complete &&
        !Target.IsRefreshing && Target.Issues.Count == 0 && CanMtpUploadTarget &&
        (!draft.EffectiveFolders || (Target.Provider!.GetCapabilities(draft.Target) & LocationCapabilities.CreateDirectory) != 0);

    private string MtpUploadUnavailableReason(MtpUploadDraft draft) =>
        ReferenceEquals(Target, draft.TargetListing) && Target.Location == draft.Target &&
        CanMtpUploadTarget && draft.EffectiveFolders &&
        (Target.Provider!.GetCapabilities(draft.Target) & LocationCapabilities.CreateDirectory) == 0
            ? FitKeys(_width, "TARGET device unchanged: this storage cannot create folders for the selected tree.",
                "This device storage cannot create folders; nothing changed.")
            : "Folder, listing or selection changed; Esc, refresh, review.";

    private void MtpUploadReviewKey(KeyChord key)
    {
        if (_mtpUpload is not { } draft || key.Mods != KeyMods.None) return;
        int rows = Math.Max(1, _height - 12);
        int count = draft.Mappings?.Length ?? draft.EffectiveCount;
        switch (key.Key)
        {
            // Esc goes back one level (M-56): from the details to the list, then out of the review.
            case "Escape":
                if (draft.Details && count > 0) { draft.Details = false; draft.DetailOffset = 0; }
                else CloseMtpUploadReview();
                return;
            case "F4":
                if (draft.Roots.Length == draft.VisibleRoots) return;
                draft.IncludeHidden = !draft.IncludeHidden;
                BeginMtpUploadCapture(draft, (IMtpMutationDestination)draft.TargetListing.Provider!);
                return;
            case "F3": if (count > 0) { draft.Details = !draft.Details; draft.DetailOffset = 0; } return;
            case "Up":
                if (draft.Details) draft.DetailOffset = Math.Max(0, draft.DetailOffset - 1);
                else draft.Index = Math.Max(0, draft.Index - 1);
                return;
            case "Down":
                if (draft.Details) draft.DetailOffset++;
                else draft.Index = Math.Min(Math.Max(0, count - 1), draft.Index + 1);
                return;
            case "PageUp":
                if (draft.Details) draft.DetailOffset = Math.Max(0, draft.DetailOffset - rows);
                else draft.Index = Math.Max(0, draft.Index - rows);
                return;
            case "PageDown":
                if (draft.Details) draft.DetailOffset += rows;
                else draft.Index = Math.Min(Math.Max(0, count - 1), draft.Index + rows);
                return;
            case "Left" when draft.Details:
                draft.Index = Math.Max(0, draft.Index - 1); draft.DetailOffset = 0; return;
            case "Right" when draft.Details:
                draft.Index = Math.Min(Math.Max(0, count - 1), draft.Index + 1); draft.DetailOffset = 0; return;
            case "Enter": SubmitMtpUpload(QueueMode.Start); return;
            case "F9": SubmitMtpUpload(QueueMode.Queue); return;
        }
    }

    private void SubmitMtpUpload(QueueMode mode)
    {
        if (!CanAccept) { _sizeBlockedApproval = true; return; }
        lock (_admission)
        {
            if (_mtpUpload is not { } draft || draft.ReviewedSources is not { } reviewed ||
                draft.ReviewedTrees is not { } trees || draft.Mappings is null ||
                draft.TargetIdentity is not { } identity || draft.EffectiveCount == 0) return;
            if (!MtpUploadCurrent(draft))
            { draft.Problem = MtpUploadUnavailableReason(draft); return; }
            if (draft.Problem is not null) return;
            try
            {
                ItemRef[] selected = draft.EffectiveRoots;
                var job = _jobs.SubmitWithRegistration(new JobRequest
                {
                    Kind = JobKind.Copy, Sources = selected, Destination = draft.Target,
                    ExpectedSources = reviewed, ExpectedSourceTrees = trees,
                    ExpectedProviderDestinationIdentity = identity,
                    Options = new TransferOptions { Conflicts = ConflictPolicy.Skip }, Mode = mode,
                    Description = $"Copy {Many(draft.EffectiveCount, "local root")} to " +
                        draft.TargetListing.Provider!.GetDisplayPath(draft.Target),
                }, accepted =>
                {
                    _origins.TryAdd(accepted, (draft.Origin, draft.Source, draft.MarkRevision));
                    draft.Origin.RememberOperation(selected);
                });
                CloseMtpUploadReview();
                _status = $"{job.ShortId} accepted - F12 shows device copy and skipped-name outcomes.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { draft.Problem = ex.Message; }
        }
    }

    private void CloseMtpUploadReview()
    {
        ++_mtpUploadGeneration;
        CancelWork(_mtpUploadStop);
        _mtpUploadStop?.Dispose();
        _mtpUploadStop = null;
        _mtpUpload = null;
        _sizeBlockedApproval = false;
        ClosePage(Page.MtpUploadReview);
    }

    private void DrawMtpUploadReview(TerminalFrame frame)
    {
        if (_mtpUpload is not { } draft) return;
        frame.Put(0, 0, $"=^.^=  COPY / TO DEVICE  {Many(draft.EffectiveCount, "root")}", true, tone: FrameTone.Accent);
        frame.Put(2, 0, "From " + TerminalText.TailCell(TerminalText.PathEvidence(draft.Source.Path),
            Math.Max(12, _width - 6)));
        // The device paths as the panel's location row shows them, each separator single (H-17).
        string target = ShownDevicePath(draft.Target, draft.TargetListing.Provider);
        frame.Put(3, 0, "To   " + TerminalText.TailCell(target, Math.Max(12, _width - 6)), tone: FrameTone.Target);
        long bytes = draft.Mappings?.Where(row => !row.Folder && row.Size > 0).Sum(row => row.Size) ??
            draft.Roots.Take(draft.EffectiveCount).Where(item => item.Size > 0).Sum(item => item.Size);
        frame.Put(4, 0, $"Selected {Many(draft.EffectiveCount, "root")} · {Many(draft.Mappings?.Length ?? 0, "reviewed item")} · {TerminalText.Bytes(bytes)}.",
            tone: FrameTone.Mark);
        int hidden = draft.Roots.Length - draft.VisibleRoots;
        frame.Put(5, 0, hidden == 0 ? "All selected roots are visible." :
            $"F4 Hidden marks {(draft.IncludeHidden ? "IN" : "OUT")} · {UiCount(hidden)} hidden by filter",
            tone: hidden == 0 ? FrameTone.Muted : FrameTone.Mark);
        int rows = Math.Max(1, _height - 12);
        var mappings = draft.Mappings;
        int count = mappings?.Length ?? draft.EffectiveCount;
        draft.Index = Math.Clamp(draft.Index, 0, Math.Max(0, count - 1));
        string position;
        if (draft.Details && count > 0)
        {
            var item = mappings is null ?
                new MtpUploadMapping(draft.Roots[draft.Index].FileSystemPath ?? "", draft.Roots[draft.Index].Name,
                    draft.Roots[draft.Index].IsContainer, draft.Roots[draft.Index].Size) : mappings[draft.Index];
            var lines = new List<(string Text, FrameTone Tone)>
            {
                (item.Folder ? $"Folder {UiCount(draft.Index + 1)}/{UiCount(count)} · reviewed membership" :
                    $"File {UiCount(draft.Index + 1)}/{UiCount(count)} · {UiCount(item.Size)} listed bytes", FrameTone.Mark),
                ("SOURCE · exact local " + (item.Folder ? "folder" : "file"), FrameTone.Muted),
            };
            lines.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(item.Source), _width - 2)
                .Select(line => (line, FrameTone.Default)));
            lines.Add(("DESTINATION · proposed device item", FrameTone.Muted));
            lines.AddRange(TerminalText.Wrap(target + "\\" + TerminalText.MemberPathEvidence(item.Relative, '\\'), _width - 2)
                .Select(line => (line, FrameTone.Target)));
            draft.DetailOffset = Math.Clamp(draft.DetailOffset, 0, Math.Max(0, lines.Count - rows));
            for (int i = 0; i < rows && i + draft.DetailOffset < lines.Count; i++)
            {
                var (line, tone) = lines[i + draft.DetailOffset];
                frame.Put(6 + i, 2, line, limit: _width - 2, tone: tone);
            }
            string at = $"Item {UiCount(draft.Index + 1)}/{UiCount(count)}";
            position = FitKeys(_width, at + "   Up/Down PgUp/PgDn Scroll   Left/Right Item   F3 List",
                at + "  Up/Down Scroll  Left/Right Item  F3 List", at + "  Up/Down  Left/Right  F3 List");
        }
        else
        {
            draft.Offset = Math.Clamp(draft.Offset, 0, Math.Max(0, count - rows));
            if (draft.Index < draft.Offset) draft.Offset = draft.Index;
            if (draft.Index >= draft.Offset + rows) draft.Offset = draft.Index - rows + 1;
            for (int i = 0; i < rows && i + draft.Offset < count; i++)
            {
                int index = i + draft.Offset;
                string prefix = (index == draft.Index ? "> " : "  ") + $"{UiCount(index + 1)}. ";
                frame.Put(6 + i, 0, prefix + TerminalText.TailCell(
                    TerminalText.PathEvidence(mappings is null ? draft.Roots[index].Name :
                        Path.GetRelativePath(draft.Source.Path, mappings[index].Source)),
                    _width - TerminalText.Width(prefix)),
                    tone: index == draft.Index ? FrameTone.Mark : FrameTone.Default);
            }
            position = count == 0 ? "No visible roots. F4 includes hidden marks." :
                $"Items {UiCount(draft.Offset + 1)}-{UiCount(Math.Min(count, draft.Offset + rows))}/" +
                $"{UiCount(count)}   Up/Down Select   F3 Full paths";
        }
        frame.Put(_height - 4, 0, draft.EffectiveFolders
            ? "Files SKIP · folders MERGE · local kept · no Trash/Undo"
            : FitKeys(_width, "Existing names SKIP. Local sources stay; no device Trash or Undo.",
                "Existing names SKIP · local kept · no Trash/Undo"),
            tone: FrameTone.Warning);
        frame.Put(_height - 3, 0, position, tone: FrameTone.Muted);
        string? problem = !MtpUploadCurrent(draft)
            ? MtpUploadUnavailableReason(draft)
            : draft.Problem;
        frame.Put(_height - 2, 0, TerminalText.Evidence(problem ?? (draft.ReviewedSources is null ||
            draft.ReviewedTrees is null || draft.Mappings is null || draft.TargetIdentity is null
                ? "Checking local tree, bytes and device folder access…" :
            FitKeys(_width, "Ready. Reviewed paths and device folder are rechecked before upload.",
                "Ready. Paths and device folder are rechecked before upload."))),
            tone: problem is null ? FrameTone.Success : FrameTone.Warning);
        frame.Put(_height - 1, 0, DetailsKeys(draft.Details && count > 0, problem is null && draft.EffectiveCount > 0 && draft.ReviewedSources is not null &&
            draft.ReviewedTrees is not null && draft.Mappings is not null &&
            draft.TargetIdentity is not null && CanAccept
            ? FitKeys(_width, hidden > 0
                    ? "Enter Copy  F9 Queue  F3 Paths  F4 Hidden  Esc Cancel"
                    : "Enter Copy  F9 Queue  F3 Paths  Esc Cancel",
                hidden > 0 ? "Enter Copy  F9 Queue  F4 Hidden  Esc Cancel"
                    : "Enter Copy  F9 Queue  Esc Cancel")
            : hidden > 0 ? "Copy unavailable   F4 Hidden   Esc Cancel" : "Copy unavailable   Esc Cancel"),
            tone: FrameTone.Accent);
    }
}
