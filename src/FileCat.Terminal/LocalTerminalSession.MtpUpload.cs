using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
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
        internal LocalizedText? Problem;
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
        { _status = MtpMsg.TargetDeviceUnchangedOpenStorageFolderText(); return; }
        if (Target.Provider is not IMtpMutationDestination targetProvider || !CanMtpUploadTarget)
        {
            _status = Target.Provider is { } provider
                ? MtpMsg.TargetUnchangedReasonText(provider.ExplainUnavailable(destination, LocationCapabilities.TransferTarget))
                : MtpMsg.TargetCannotReceiveText;
            return;
        }
        if (Active.Location is not { IsFileSystem: true } source)
        { _status = MtpMsg.OnlyOrdinaryLocalFilesFoldersCanText; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0 ||
            Target.State != ListingState.Complete || Target.IsRefreshing || Target.Issues.Count != 0)
        { _status = MtpMsg.FinishBothFolderListingsBeforeReviewingText; return; }
        if (Active.ViewSpecVersion != Active.AppliedViewSpecVersion)
        { _status = MtpMsg.WaitLocalFilterSortToSettleText; return; }
        if (Active.MarkedCount > 4096)
        { _status = MtpMsg.ReviewAtMostLimitMarkedLocalText(4_096); return; }
        var selection = Active.CaptureTransferRoots();
        if (selection is null) { _status = MtpMsg.MarkFocusLocalFileFolderToText; return; }
        ItemRef[] roots;
        try { roots = selection.Value.Roots.ToArray(); }
        finally { selection.Value.Roots.Release(); }
        if (roots.Length == 0) { _status = MtpMsg.MarkFocusLocalFileFolderToText; return; }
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
        { draft.Problem = MtpMsg.NoVisibleSourceRemainsF4IncludesText(); return; }
        if (draft.EffectiveCount > 256)
        { draft.Problem = MtpMsg.ThisDeviceReviewAllows256EffectiveText(); return; }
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
        string? identity = null;
        LocalizedText? problem = null;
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
                        throw Fault.New<IOException>(MtpMsg.ThisDeviceUploadExceedsLimitItemText(1_000));
                    if (item.Parent != draft.Source ||
                        item.Kind is not (EntryKind.File or EntryKind.Directory) ||
                        (item.Flags & (EntryFlags.Link | EntryFlags.Unavailable | EntryFlags.Protected)) != 0)
                        throw Fault.New<IOException>(MtpMsg.OnlyOrdinaryLocalFilesFoldersCanUploadedText());
                    string path = item.FileSystemPath ?? throw Fault.New<IOException>(MtpMsg.SelectedLocalItemHasNoPathText);
                    if (_paths.Refusal(path) is { } refusal) throw Fault.New<IOException>(refusal);
                    if (!SourcePathReview.MatchesSelectionMetadata(item, _jobs.FileOperations))
                        throw Fault.New<IOException>(MtpMsg.SelectedLocalRowChangedSinceListingText);
                    if (SourcePathReview.Capture(path, _jobs.FileOperations, token.ThrowIfCancellationRequested) is not { } current)
                        throw Fault.New<IOException>(MtpMsg.SelectedLocalItemDisappearedWhileItsText);
                    if (current.Identity is null || current.Info.IsDirectory != item.IsContainer || current.Info.IsLink ||
                        (current.Info.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw Fault.New<IOException>(MtpMsg.SourceChangedHasNoStableIdentityText());
                    sources.Add(item, current);
                    if (item.IsContainer)
                    {
                        var tree = FileTreeReview.Capture(path, _jobs.FileOperations, local,
                            token.ThrowIfCancellationRequested, remainingBytes, remainingItems);
                        if (tree is null || tree.Items.Count == 0 ||
                            tree.Items.FirstOrDefault(entry => entry.Path == path)?.Version != current)
                            throw Fault.New<IOException>(MtpMsg.FolderChangedContainsUnsupportedLinkExceedsText(1_000, 64L << 20));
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
                        throw Fault.New<IOException>(MtpMsg.SelectedTreeEscapedItsReviewedSourceText);
                    return new(path, relative.Replace(Path.DirectorySeparatorChar, '/'), folder, size);
                }
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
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

    private LocalizedText MtpUploadUnavailableReason(MtpUploadDraft draft) =>
        ReferenceEquals(Target, draft.TargetListing) && Target.Location == draft.Target &&
        CanMtpUploadTarget && draft.EffectiveFolders &&
        (Target.Provider!.GetCapabilities(draft.Target) & LocationCapabilities.CreateDirectory) == 0
            ? FitKeys(_width, MtpMsg.StorageCannotCreateFolders())
            : MtpMsg.SelectionChangedText();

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
                    Description = MtpMsg.CopyLocalRootsToFolderText(draft.EffectiveCount, PathValue.Local(draft.TargetListing.Provider!.GetDisplayPath(draft.Target))),
                }, accepted =>
                {
                    _origins.TryAdd(accepted, (draft.Origin, draft.Source, draft.MarkRevision));
                    draft.Origin.RememberOperation(selected);
                });
                CloseMtpUploadReview();
                _status = MtpMsg.IdAcceptedF12ShowsDeviceCopyText(job.ShortId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { draft.Problem = ErrorText.ForPeople(ex); }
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
        frame.PutTitle(Fmt.Gap(MtpMsg.CopyToDeviceTitleText, DisplayMsg.RootCountText(draft.EffectiveCount)));
        // The device paths as the panel's location row shows them, each separator single (H-17).
        string target = ShownDevicePath(draft.Target, draft.TargetListing.Provider);
        PutFromAndTo(frame, 2, TerminalText.PathEvidence(draft.Source.Path), target);
        long bytes = draft.Mappings?.Where(row => !row.Folder && row.Size > 0).Sum(row => row.Size) ??
            draft.Roots.Take(draft.EffectiveCount).Where(item => item.Size > 0).Sum(item => item.Size);
        frame.Put(4, 0, MtpMsg.UploadSelectedText(draft.EffectiveCount, MtpMsg.ReviewedItemCountText(draft.Mappings?.Length ?? 0), bytes), tone: FrameTone.Mark);
        int hidden = draft.Roots.Length - draft.VisibleRoots;
        frame.Put(5, 0, hidden == 0 ? MtpMsg.AllRootsVisibleText
            : MtpMsg.UploadHiddenMarksText(draft.IncludeHidden ? HiddenMarks.Included : HiddenMarks.LeftOut, hidden),
            tone: hidden == 0 ? FrameTone.Muted : FrameTone.Mark);
        int rows = Math.Max(1, _height - 12);
        var mappings = draft.Mappings;
        int count = mappings?.Length ?? draft.EffectiveCount;
        draft.Index = Math.Clamp(draft.Index, 0, Math.Max(0, count - 1));
        LocalizedText position;
        if (draft.Details && count > 0)
        {
            var item = mappings is null ?
                new MtpUploadMapping(draft.Roots[draft.Index].FileSystemPath ?? "", draft.Roots[draft.Index].Name,
                    draft.Roots[draft.Index].IsContainer, draft.Roots[draft.Index].Size) : mappings[draft.Index];
            var lines = new List<(TerminalLine Text, FrameTone Tone)>
            {
                (item.Folder ? MtpMsg.UploadFolderPositionText(draft.Index + 1, count) : MtpMsg.UploadFilePositionText(draft.Index + 1, count, item.Size), FrameTone.Mark),
                (item.Folder ? MtpMsg.SourceExactLocalFolderText : MtpMsg.SourceExactLocalFileText, FrameTone.Muted),
            };
            lines.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(item.Source), _width - 2).Select(line => ((TerminalLine)line, FrameTone.Default)));
            lines.Add((MtpMsg.DestinationProposedDeviceItemText, FrameTone.Muted));
            lines.AddRange(TerminalText.Wrap(target + "\\" + TerminalText.MemberPathEvidence(item.Relative, '\\'), _width - 2)
                .Select(line => ((TerminalLine)line, FrameTone.Target)));
            draft.DetailOffset = Math.Clamp(draft.DetailOffset, 0, Math.Max(0, lines.Count - rows));
            for (int i = 0; i < rows && i + draft.DetailOffset < lines.Count; i++)
            {
                var (line, tone) = lines[i + draft.DetailOffset];
                frame.Put(6 + i, 2, line, limit: _width - 2, tone: tone);
            }
            position = FitKeys(_width, MtpMsg.UploadPathsKeys(draft.Index + 1, count));
        }
        else
        {
            draft.Offset = Math.Clamp(draft.Offset, 0, Math.Max(0, count - rows));
            if (draft.Index < draft.Offset) draft.Offset = draft.Index;
            if (draft.Index >= draft.Offset + rows) draft.Offset = draft.Index - rows + 1;
            for (int i = 0; i < rows && i + draft.Offset < count; i++)
            {
                int index = i + draft.Offset;
                PutNumberedPath(frame, 6 + i, index, index == draft.Index, TerminalText.PathEvidence(mappings is null ? draft.Roots[index].Name :
                    Path.GetRelativePath(draft.Source.Path, mappings[index].Source)));
            }
            position = count == 0 ? MtpMsg.NoVisibleRootsF4IncludesHiddenText() :
                MtpMsg.ItemsOffsetCountCount2UpDownText(draft.Offset + 1, Math.Min(count, draft.Offset + rows), count);
        }
        frame.Put(_height - 4, 0, draft.EffectiveFolders
            ? MtpMsg.FilesSkipFoldersMergeLocalKeptText
            : FitKeys(_width, MtpMsg.ExistingNamesSkipLocalSourcesStay()),
            tone: FrameTone.Warning);
        frame.Put(_height - 3, 0, position, tone: FrameTone.Muted);
        LocalizedText? problem = !MtpUploadCurrent(draft)
            ? MtpUploadUnavailableReason(draft)
            : draft.Problem;
        frame.Put(_height - 2, 0, problem ?? (draft.ReviewedSources is null ||
            draft.ReviewedTrees is null || draft.Mappings is null || draft.TargetIdentity is null
                ? MtpMsg.CheckingLocalTreeBytesDeviceFolderText :
            FitKeys(_width, MtpMsg.ReadyReviewedPathsDeviceFolderRechecked())),
            tone: problem is null ? FrameTone.Success : FrameTone.Warning);
        var keys = KeysOf(draft.Details && count > 0);
        frame.Put(_height - 1, 0, problem is null && draft.EffectiveCount > 0 && draft.ReviewedSources is not null &&
            draft.ReviewedTrees is not null && draft.Mappings is not null &&
            draft.TargetIdentity is not null && CanAccept
            ? FitKeys(_width, hidden > 0 ? MtpMsg.UploadKeysWithHiddenMarks(keys) : MtpMsg.UploadKeys(keys))
            : hidden > 0 ? MtpMsg.UploadUnavailableKeysWithHiddenMarksText(keys) : MtpMsg.UploadUnavailableKeysText(keys),
            tone: FrameTone.Accent);
    }
}
