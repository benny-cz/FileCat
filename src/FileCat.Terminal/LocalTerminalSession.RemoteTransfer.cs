using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Search;
using FileCat.Core.Threading;
using FileCat.Remote.Sftp;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private sealed class RemoteTransferReview(JobKind kind, ListingModel source, Location sourceLocation, ListingModel target,
        Location targetLocation, ItemRef[] roots, int visibleRoots)
    {
        internal JobKind Kind { get; } = kind;
        internal ListingModel Source { get; } = source;
        internal Location SourceLocation { get; } = sourceLocation;
        internal int SourceGeneration { get; } = source.Generation;
        internal long MarkRevision { get; } = source.MarkRevision;
        internal int SourceViewRevision { get; } = source.AppliedViewSpecVersion;
        internal int FocusedStore { get; } = source.HasMarks || roots.Length > 1 ? -1 : source.FocusedStoreIndex;
        internal ListingModel Target { get; } = target;
        internal Location TargetLocation { get; } = targetLocation;
        internal int TargetGeneration { get; } = target.Generation;
        internal ItemRef[] Roots { get; } = roots;
        internal int VisibleRoots { get; } = visibleRoots;
        internal CancellationTokenSource? Stop;
        internal int PreparationRevision;
        internal bool Closed;
        internal IReadOnlyDictionary<ItemRef, SourcePathReview>? LocalSources;
        internal DestinationPathReview? LocalDestination;
        internal bool Prepared;
        internal LocalizedText? Problem;
        internal bool IncludeHidden = true;
        internal ConflictPolicy Conflicts = ConflictPolicy.Ask;

        /// <summary>Why Enter did not start: the word was not typed (M-44). Cleared by the next edit; it blocks nothing.</summary>
        internal LocalizedText? WordProblem;
        internal VerifyMode Verify = VerifyMode.Native;
        internal int Offset;
        internal int InspectIndex;
        internal int DetailOffset;
        internal bool Details;
        internal int EffectiveCount => IncludeHidden ? Roots.Length : VisibleRoots;
        internal Location? ResultOrigin;
        internal bool SeveralSourceFolders => Roots.Take(EffectiveCount).Any(root => root.Parent != SourceLocation);
    }

    private RemoteTransferReview? _remoteTransfer;

    private void OpenRemoteTransfer(JobKind kind, Location? resultOrigin = null,
        ItemRef[]? explicitRoots = null, int explicitVisibleRoots = 0, bool pathsChecked = false)
    {
        if (kind is not (JobKind.Copy or JobKind.Move)) return;
        if (_exitWhenIdle || _foregroundLost || Active.Location is not { } source || Target.Location is not { } target ||
            (!source.IsFileSystem && _remote?.Owns(source) != true) ||
            (!target.IsFileSystem && _remote?.Owns(target) != true))
        { _status = RemoteMsg.ChooseOrdinaryLocalConnectedServerFolderText; return; }
        if (Active.State == ListingState.Loading || Active.IsRefreshing || Target.State == ListingState.Loading || Target.IsRefreshing)
        { _status = RemoteMsg.WaitBothFolderListingsToFinishText(); return; }
        if (Active.State != ListingState.Complete || Target.State != ListingState.Complete ||
            Active.Issues.Count != 0 || Target.Issues.Count != 0)
        { _status = RemoteMsg.F5NeedsTwoCompleteListingsWithoutText(); return; }
        if (Active.ViewSpecVersion != Active.AppliedViewSpecVersion)
        { _status = RemoteMsg.WaitSourceFilterSortToSettleText(); return; }
        if (Active.MarkedCount > 4096)
        { _status = RemoteMsg.ReviewAtMostLimitMarkedRootsText(4_096); return; }
        ItemRef[] roots;
        int visibleRoots;
        if (explicitRoots is null)
        {
            var captured = Active.CaptureTransferRoots();
            if (captured is null) { _status = RemoteMsg.FocusMarkFileFolderToCopyText; return; }
            try { roots = captured.Value.Roots.ToArray(); }
            finally { captured.Value.Roots.Release(); }
            visibleRoots = captured.Value.VisibleRoots;
        }
        else
        {
            roots = explicitRoots;
            visibleRoots = explicitVisibleRoots;
            if (roots.Length > 64 || visibleRoots < 0 || visibleRoots > roots.Length)
            { _status = RemoteMsg.ReviewAtMost64CollectedServerText; return; }
        }
        if (roots.Length == 0) { _status = RemoteMsg.FocusMarkFileFolderToCopyText; return; }
        if (kind == JobKind.Move && (source.IsFileSystem || target.IsFileSystem || source.Scheme != target.Scheme ||
            source.Session != target.Session))
        { _status = RemoteMsg.F6CurrentlyMovesOnlyWithinOneText(); return; }
        if (kind == JobKind.Move && _remote!.Provider.Resolve(source) == _remote.Provider.Resolve(target))
        { _status = RemoteMsg.ChooseDifferentServerFolderTargetPanelText(); return; }
        // The local folder's refusal stats its path: read off the loop, and the review opens when it passes (review round 3, past pages #3's list).
        if (!pathsChecked && (source.IsFileSystem || target.IsFileSystem))
        {
            Action open = () => OpenRemoteTransfer(kind, resultOrigin, explicitRoots, explicitVisibleRoots, pathsChecked: true);
            // A collected set's F5 and F6 come here from its own flow: held to the page then in front, panels or not.
            var asNow = VisiblePage == Page.Panels ? PanelAsNow() : PageAsNow();
            WhenPathAllowed(source.IsFileSystem ? source.Path : target.Path, asNow,
                source.IsFileSystem && target.IsFileSystem ? () => WhenPathAllowed(target.Path, asNow, open) : open);
            return;
        }
        CloseRemoteTransfer();
        var review = _remoteTransfer = new RemoteTransferReview(kind, Active, source, Target, target, roots, visibleRoots);
        review.ResultOrigin = resultOrigin;
        _page = Page.RemoteTransferReview;
        BeginRemoteTransferPreparation(review);
    }

    private void BeginRemoteTransferPreparation(RemoteTransferReview review)
    {
        int revision = ++review.PreparationRevision;
        try { review.Stop?.Cancel(); }
        catch (ObjectDisposedException) { }
        review.Stop = null;
        review.LocalSources = null;
        review.LocalDestination = null;
        review.Prepared = false;
        review.Problem = null;
        review.Offset = review.InspectIndex = review.DetailOffset = 0;
        review.Details = false;
        int count = review.EffectiveCount;
        if (count == 0) { review.Problem = RemoteMsg.NoVisibleSourceRemainsF4IncludesText(); return; }
        ItemRef[] selected = review.Roots[..count];
        Location source = review.SourceLocation, target = review.TargetLocation;
        if (selected.Any(item =>
            item.Parent != source && (review.ResultOrigin is null || source.IsFileSystem ||
                item.Parent.Scheme != source.Scheme || item.Parent.Session != source.Session) ||
            item.Kind is not (EntryKind.File or EntryKind.Directory) || (item.Flags & EntryFlags.Link) != 0))
        { review.Problem = RemoteMsg.SelectOrdinaryFilesFoldersLinkUnsupportedText; return; }
        if (!source.IsFileSystem && !target.IsFileSystem && source.Scheme == target.Scheme && source.Session == target.Session &&
            selected.Any(item => item.IsContainer && RemotePath.IsSameOrUnder(_remote!.Provider.Resolve(target),
                RemotePath.Combine(_remote.Provider.Resolve(item.Parent), item.Name))))
        { review.Problem = RemoteMsg.TargetInsideSelectedSourceFolderChooseText; return; }
        var stop = review.Stop = new CancellationTokenSource();
        _ = PrepareRemoteTransferAsync(review, selected, revision, stop);
    }

    private async Task PrepareRemoteTransferAsync(RemoteTransferReview review, ItemRef[] selected,
        int revision, CancellationTokenSource stop)
    {
        try
        {
            IReadOnlyDictionary<ItemRef, SourcePathReview>? sources = null;
            DestinationPathReview? destination = null;
            if (review.SourceLocation.IsFileSystem || review.TargetLocation.IsFileSystem)
            {
                string localPath = review.SourceLocation.IsFileSystem ? review.SourceLocation.Path : review.TargetLocation.Path;
                var evidence = await _io.RunOwned(PathUtil.GetDeviceKey(localPath), IoPriority.Interactive, ct =>
                {
                    IReadOnlyDictionary<ItemRef, SourcePathReview>? localSources = null;
                    DestinationPathReview? localDestination = null;
                    if (review.SourceLocation.IsFileSystem)
                    {
                        var observed = new Dictionary<ItemRef, SourcePathReview>();
                        foreach (var item in selected)
                        {
                            ct.ThrowIfCancellationRequested();
                            string path = item.FileSystemPath!;
                            if (_paths.Refusal(path) is { } refusal) throw Fault.New<IOException>(refusal);
                            bool ordinary = item.IsContainer ? TerminalLocalFacts.IsOrdinaryDirectory(path)
                                : TerminalLocalFacts.IsOrdinaryFile(path);
                            if (!ordinary) throw Fault.New<IOException>(RemoteMsg.SourceNoLongerOrdinaryText(PathValue.Local(path)));
                            var version = SourcePathReview.Capture(path, _jobs.FileOperations, ct.ThrowIfCancellationRequested) ??
                                throw Fault.New<IOException>(RemoteMsg.SourceDisappearedText(PathValue.Local(path)));
                            if (version.Info.IsDirectory != item.IsContainer || version.Info.IsLink ||
                                !item.IsContainer && item.Size >= 0 && version.Info.Size != item.Size ||
                                item.Modified > 0 && version.Info.ModifiedUtc.Ticks != item.Modified)
                                throw Fault.New<IOException>(RemoteMsg.SourceChangedSinceListingText(PathValue.Local(path)));
                            observed.Add(item, version);
                        }
                        localSources = observed;
                    }
                    if (review.TargetLocation.IsFileSystem)
                    {
                        string path = review.TargetLocation.Path;
                        LocalizedText? refusal = _paths.Refusal(path);
                        if (refusal is not null || !TerminalLocalFacts.IsOrdinaryDirectory(path))
                            throw Fault.New<IOException>(refusal ?? RemoteMsg.TargetNoLongerOrdinaryLocalFolderText);
                        localDestination = DestinationPathReview.Capture(path, _jobs.FileOperations, ct.ThrowIfCancellationRequested);
                        if (localDestination.CreatesDirectory) throw Fault.New<IOException>(RemoteMsg.TargetFolderDisappearedDuringReviewText);
                    }
                    return (Sources: localSources, Destination: localDestination);
                }, stop.Token).ConfigureAwait(false);
                sources = evidence.Sources;
                destination = evidence.Destination;
            }
            if (!review.TargetLocation.IsFileSystem)
            {
                var provider = _remote?.Provider ?? throw Fault.New<IOException>(RemoteMsg.ConnectedServerNoLongerAvailableText);
                bool ordinary = await Task.Run(() =>
                    provider.IsOrdinaryDestinationDirectory(review.TargetLocation, stop.Token),
                    stop.Token).ConfigureAwait(false);
                if (!ordinary)
                    throw Fault.New<IOException>(RemoteMsg.ServerTargetHasLinkedMissingNonText);
            }
            if (review.SeveralSourceFolders)
            {
                var provider = _remote?.Provider ?? throw Fault.New<IOException>(RemoteMsg.ConnectedServerNoLongerAvailableText);
                bool fresh = await Task.Run(() => provider.MatchesSelectedSources(selected, stop.Token),
                    stop.Token).ConfigureAwait(false);
                if (!fresh) throw Fault.New<IOException>(RemoteMsg.CollectedOriginalChangedDisappearedServerReviewText);
            }
            _owner.TryPost(() =>
            {
                if (!ReferenceEquals(_remoteTransfer, review) || _disposed || review.Closed ||
                    review.PreparationRevision != revision) return;
                review.LocalSources = sources;
                review.LocalDestination = destination;
                review.Prepared = true;
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            _owner.TryPost(() =>
            {
                if (!ReferenceEquals(_remoteTransfer, review) || _disposed || review.Closed ||
                    review.PreparationRevision != revision) return;
                review.Problem = ErrorText.ForPeople(error);
                Changed?.Invoke();
            });
        }
        finally { stop.Dispose(); }
    }

    private bool RemoteTransferCurrent(RemoteTransferReview review) =>
        !_disposed && !_exitWhenIdle && !_foregroundLost && ReferenceEquals(_remoteTransfer, review) &&
        ReferenceEquals(Active, review.Source) && ReferenceEquals(Target, review.Target) &&
        Active.Location == review.SourceLocation && Target.Location == review.TargetLocation &&
        Active.Generation == review.SourceGeneration && Target.Generation == review.TargetGeneration &&
        Active.MarkRevision == review.MarkRevision &&
        Active.ViewSpecVersion == review.SourceViewRevision &&
        Active.AppliedViewSpecVersion == review.SourceViewRevision &&
        (review.FocusedStore < 0 || Active.FocusedStoreIndex == review.FocusedStore) &&
        Active.State == ListingState.Complete && Target.State == ListingState.Complete &&
        !Active.IsRefreshing && !Target.IsRefreshing && Active.Issues.Count == 0 && Target.Issues.Count == 0 &&
        (review.SourceLocation.IsFileSystem || _remote?.Owns(review.SourceLocation) == true) &&
        (review.TargetLocation.IsFileSystem || _remote?.Owns(review.TargetLocation) == true);

    /// <summary>
    /// A download that replaces local files through the reviewed replace, which deletes each old file (H-10): its approval
    /// asks for "replace" typed (M-44). Downloads into a server, or with another conflict rule, do not.
    /// </summary>
    private bool TransferNeedsReplaceWord(RemoteTransferReview review) =>
        review.Kind == JobKind.Copy && review.Conflicts == ConflictPolicy.Replace && review.TargetLocation.IsFileSystem &&
        _jobs.FileOperations.CanReplaceReviewed(review.TargetLocation.Path);

    private void RemoteTransferKey(KeyChord key, string? text)
    {
        if (_remoteTransfer is not { } review) return;
        // While the word is asked for, letters type it; the review's own keys are F-keys, arrows, Enter and Esc.
        if (TransferNeedsReplaceWord(review) && TerminalInput.IsTypedText(key, text) && key.Key.Length == 1)
        { if (Edit(key, text)) review.WordProblem = null; return; }
        if (TransferNeedsReplaceWord(review) && key.Key is "Back" or "Delete" && key.Mods == KeyMods.None)
        { if (Edit(key, text)) review.WordProblem = null; return; }
        if (key.Mods != KeyMods.None) return;
        int count = review.EffectiveCount;
        int page = Math.Max(1, _height - 13);
        switch (key.Key)
        {
            // Esc goes back one level (M-56): from the details to the list, which keeps its typed word; from the list, out.
            case "Escape":
                if (review.Details && count > 0) { review.Details = false; review.DetailOffset = 0; }
                else CloseRemoteTransfer();
                return;
            case "F3": if (count > 0) { review.Details = !review.Details; review.DetailOffset = 0; } return;
            case "F2":
                if (review.Kind != JobKind.Copy) return;
                review.Conflicts = review.Conflicts switch
                {
                    ConflictPolicy.Ask => ConflictPolicy.Skip,
                    ConflictPolicy.Skip => ConflictPolicy.KeepBothRenameIncoming,
                    ConflictPolicy.KeepBothRenameIncoming => ConflictPolicy.Replace,
                    _ => ConflictPolicy.Ask,
                };
                // A word typed for another rule never carries over.
                _field.Set("", 16);
                review.WordProblem = null;
                return;
            case "F4":
                if (review.Roots.Length > review.VisibleRoots)
                {
                    review.IncludeHidden = !review.IncludeHidden;
                    BeginRemoteTransferPreparation(review);
                }
                return;
            case "F6": if (review.Kind == JobKind.Copy) review.Verify = review.Verify == VerifyMode.Native ? VerifyMode.ReadBack : VerifyMode.Native; return;
            case "Up":
                if (review.Details) review.DetailOffset = Math.Max(0, review.DetailOffset - 1);
                else review.InspectIndex = Math.Max(0, review.InspectIndex - 1);
                return;
            case "Down":
                if (count == 0) return;
                if (review.Details) review.DetailOffset++;
                else review.InspectIndex = Math.Min(count - 1, review.InspectIndex + 1);
                return;
            case "Left" when review.Details:
                review.InspectIndex = Math.Max(0, review.InspectIndex - 1); review.DetailOffset = 0; return;
            case "Right" when review.Details:
                if (count == 0) return;
                review.InspectIndex = Math.Min(count - 1, review.InspectIndex + 1); review.DetailOffset = 0; return;
            case "PageUp":
                if (review.Details) review.DetailOffset = Math.Max(0, review.DetailOffset - page);
                else review.InspectIndex = Math.Max(0, review.InspectIndex - page);
                return;
            case "PageDown":
                if (count == 0) return;
                if (review.Details) review.DetailOffset += page;
                else review.InspectIndex = Math.Min(count - 1, review.InspectIndex + page);
                return;
            case "Enter" or "F8": SubmitRemoteTransfer(QueueMode.Start); return;
            case "F9": SubmitRemoteTransfer(QueueMode.Queue); return;
        }
    }

    private void SubmitRemoteTransfer(QueueMode mode)
    {
        if (!CanAccept) { _sizeBlockedApproval = true; return; }
        lock (_admission)
        {
            if (_remoteTransfer is not { Prepared: true, Problem: null } review) return;
            if (TransferNeedsReplaceWord(review) && !Typed(FieldText, TypedWord.Replace))
            {
                review.WordProblem = SessionMsg.TypeWordThenPressEnterToReplaceLocalText(WordToType(TypedWord.Replace));
                return;
            }
            if (!RemoteTransferCurrent(review))
            { review.Problem = RemoteMsg.SourceTargetPanelChangedDuringReviewText(); return; }
            if (review.SourceLocation.IsFileSystem && review.LocalSources is null ||
                review.TargetLocation.IsFileSystem && review.LocalDestination is null)
            { review.Problem = RemoteMsg.LocalSourceTargetEvidenceIncompleteReviewText(); return; }
            int count = review.EffectiveCount;
            if (count == 0) { review.Problem = RemoteMsg.NoVisibleSourceRemainsF4IncludesText(); return; }
            ItemRef[] selected = review.Roots[..count];
            if (review.ResultOrigin is { } resultOrigin &&
                (_providers.For(resultOrigin) is not ResultSetProvider provider ||
                 provider.Get(resultOrigin) is not { } set ||
                 review.Kind == JobKind.Move && ResultSetProvider.IsWorkingSet(resultOrigin) &&
                     _workingSetStore?.IsReadOnly != false ||
                 !selected.All(set.Contains)))
            { review.Problem = RemoteMsg.CollectedServerReferenceChangedReadOnlyText; return; }
            var request = new JobRequest
            {
                Kind = review.Kind,
                Sources = selected,
                Destination = review.TargetLocation,
                ExpectedSources = review.LocalSources,
                ExpectedDestinationPath = review.LocalDestination,
                RequireSourceListingRevision = !review.SourceLocation.IsFileSystem,
                RequireRemoteDestinationDirectory = !review.TargetLocation.IsFileSystem,
                Mode = mode,
                Options = new TransferOptions { Conflicts = review.Conflicts, Verify = review.Verify },
            };
            try
            {
                var job = _jobs.SubmitWithRegistration(request, accepted =>
                {
                    _origins.TryAdd(accepted, (review.Source, review.SourceLocation, review.MarkRevision));
                    if (review.Kind == JobKind.Move && review.ResultOrigin is { } resultOrigin)
                        _referenceMoveOrigins.TryAdd(accepted, resultOrigin);
                    review.Source.RememberOperation(selected);
                });
                CloseRemoteTransfer();
                _status = RemoteMsg.IdAcceptedF12ShowsConflictsProgressText(job.ShortId);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { review.Problem = ErrorText.ForPeople(error); }
        }
    }

    private void CloseRemoteTransfer()
    {
        if (_remoteTransfer is { } review)
        {
            review.Closed = true;
            try { review.Stop?.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        _remoteTransfer = null;
        ClosePage(Page.RemoteTransferReview);
    }

    private void DrawRemoteTransfer(TerminalFrame frame)
    {
        if (_remoteTransfer is not { } review) return;
        frame.PutTitle(review.Kind == JobKind.Move ? RemoteMsg.MoveTitleText : RemoteMsg.CopyTitleText);
        int column = Widest(RemoteMsg.FromLabelText, RemoteMsg.IntoLabelText) + 1;
        PutTailFact(frame, 2, RemoteMsg.FromLabelText, column, review.SeveralSourceFolders
            ? RemoteMsg.ServerFoldersBelowText(review.Roots.Select(root => root.Parent).Distinct().Count())
            : TerminalEvidence.Escaped(ShownLocationPath(review.SourceLocation, review.Source.Provider)), FrameTone.Muted);
        PutTailFact(frame, 3, RemoteMsg.IntoLabelText, column,
            TerminalEvidence.Escaped(ShownLocationPath(review.TargetLocation, review.Target.Provider)), FrameTone.Target);
        int count = review.EffectiveCount;
        int hidden = review.Roots.Length - review.VisibleRoots;
        frame.Put(5, 0, TerminalText.InRow(3, DisplayMsg.RootCountText(count), hidden > 0
            ? RemoteMsg.HiddenByFilterText(review.IncludeHidden ? HiddenMarks.Included : HiddenMarks.LeftOut, hidden) : null), tone: FrameTone.Mark);
        frame.Put(6, 0, review.Kind == JobKind.Move
            ? FitKeys(_width, RemoteMsg.MoveRule())
            // The rule in words, never its enum name, and the verify mode kept at 60 columns (L-59).
            : FitKeys(_width, RemoteMsg.CopyRules(RemoteMsg.ConflictRuleText(review.Conflicts), RemoteMsg.CheckOfCopiesText(review.Verify))),
            tone: review.Kind == JobKind.Copy && review.Conflicts == ConflictPolicy.Replace ? FrameTone.Warning : FrameTone.Default);
        if (review.Kind == JobKind.Copy && review.Conflicts == ConflictPolicy.Replace && !review.TargetLocation.IsFileSystem)
            frame.Put(7, 0, FitKeys(_width, RemoteMsg.ServerReplacementMayNotAtomicOperations()), tone: FrameTone.Warning);
        else if (TransferNeedsReplaceWord(review))
            frame.Put(7, 0, FitKeys(_width, RemoteMsg.ReplaceDeletesEachOldLocalFile()), tone: FrameTone.Warning);
        else frame.Put(7, 0, FitKeys(_width, RemoteMsg.SelectedSourcesDestinationCheckedAgainWhen()), tone: FrameTone.Muted);
        int rows = Math.Max(1, _height - 13);
        review.InspectIndex = Math.Clamp(review.InspectIndex, 0, Math.Max(0, count - 1));
        LocalizedText position;
        if (review.Details && count > 0)
        {
            var item = review.Roots[review.InspectIndex];
            string sourcePath = item.FileSystemPath ??
                review.Source.Provider!.GetDisplayPath(item.Parent).TrimEnd('/') + "/" + item.Name;
            string targetPath = review.TargetLocation.IsFileSystem
                ? Path.Join(review.TargetLocation.Path, item.Name)
                : review.Target.Provider!.GetDisplayPath(review.TargetLocation).TrimEnd('/') + "/" + item.Name;
            var details = new List<(TerminalLine Text, FrameTone Tone)>
            {
                (item.IsContainer ? RemoteMsg.RootFolderPositionText(review.InspectIndex + 1, count) : RemoteMsg.RootFilePositionText(review.InspectIndex + 1, count), FrameTone.Mark),
                (RemoteMsg.SourceExactOriginalText, FrameTone.Muted),
            };
            details.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(sourcePath), _width - 2).Select(line => ((TerminalLine)line, FrameTone.Default)));
            details.Add((RemoteMsg.DestinationProposedNameTargetText, FrameTone.Muted));
            details.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(targetPath), _width - 2).Select(line => ((TerminalLine)line, FrameTone.Target)));
            review.DetailOffset = Math.Clamp(review.DetailOffset, 0, Math.Max(0, details.Count - rows));
            for (int i = 0; i < rows && i + review.DetailOffset < details.Count; i++)
            {
                var (line, tone) = details[i + review.DetailOffset];
                frame.Put(8 + i, 2, line, limit: _width - 2, tone: tone);
            }
            position = FitKeys(_width, RemoteMsg.TransferPathsKeys(review.InspectIndex + 1, count, review.DetailOffset + 1,
                Math.Min(details.Count, review.DetailOffset + rows), details.Count));
        }
        else
        {
            review.Offset = Math.Clamp(review.Offset, 0, Math.Max(0, count - rows));
            if (review.InspectIndex < review.Offset) review.Offset = review.InspectIndex;
            if (review.InspectIndex >= review.Offset + rows) review.Offset = review.InspectIndex - rows + 1;
            for (int i = 0; i < rows && i + review.Offset < count; i++)
            {
                int index = i + review.Offset;
                var item = review.Roots[index];
                string path = review.SeveralSourceFolders
                    ? review.Source.Provider!.GetDisplayPath(item.Parent).TrimEnd('/') + "/" + item.Name
                    : item.Name;
                PutNumberedPath(frame, 8 + i, index, index == review.InspectIndex, TerminalText.PathEvidence(path) + (item.IsContainer ? "/" : ""));
            }
            int from = Math.Min(count, review.Offset + 1), to = Math.Min(count, review.Offset + rows);
            position = FitKeys(_width, hidden > 0 ? RemoteMsg.TransferListKeysWithHiddenMarks(from, to, count) : RemoteMsg.TransferListKeys(from, to, count));
        }
        LocalizedText? problem = !RemoteTransferCurrent(review) ? RemoteMsg.PanelItsSelectionChangedEscReviewText()
            : review.Problem ?? review.WordProblem;
        LocalizedText state = problem ?? (review.Prepared ? review.Kind == JobKind.Move
                ? RemoteMsg.ReadyServerWillMoveEachSelectedText
                : RemoteMsg.ReadyExistingNamesUseChosenConflictText
            : review.SeveralSourceFolders ? RemoteMsg.CheckingEachOriginalServerFolderBeforeText
                : RemoteMsg.CheckingSourceTargetFoldersWithoutBlockingText);
        frame.Put(_height - 3, 0, state, limit: _width,
            tone: problem is not null ? FrameTone.Warning : review.Prepared ? FrameTone.Success : FrameTone.Muted);
        // The word takes the row above the keys; the list's position and its keys then sit below the list, so none is lost.
        if (TransferNeedsReplaceWord(review))
        {
            frame.Put(_height - 4, 0, position, limit: _width, tone: FrameTone.Muted);
            PutField(frame, _height - 2, TypeWordLabel(TypedWord.Replace), FrameTone.Warning);
        }
        else frame.Put(_height - 2, 0, position, limit: _width, tone: FrameTone.Muted);
        var keys = KeysOf(review.Details && count > 0);
        frame.Put(_height - 1, 0, review.Prepared && problem is null && count > 0
            // F4 is named only where marks are hidden (L-59).
            ? FitKeys(_width, review.Kind == JobKind.Move
                ? hidden > 0 ? RemoteMsg.MoveKeysWithHiddenMarks(keys) : RemoteMsg.MoveKeys(keys)
                : hidden > 0 ? RemoteMsg.TransferKeysWithHiddenMarks(keys) : RemoteMsg.TransferKeys(keys))
            : hidden > 0 ? RemoteMsg.TransferUnavailableKeysWithHiddenMarksText(keys) : RemoteMsg.TransferUnavailableKeysText(keys),
            tone: FrameTone.Accent);
    }
}
