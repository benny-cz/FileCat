using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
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
        internal string? Problem;
        internal bool IncludeHidden = true;
        internal ConflictPolicy Conflicts = ConflictPolicy.Ask;

        /// <summary>Why Enter did not start: the word was not typed (M-44). Cleared by the next edit; it blocks nothing.</summary>
        internal string? WordProblem;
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
        { _status = "Choose an ordinary local or connected server folder in each panel."; return; }
        if (Active.State == ListingState.Loading || Active.IsRefreshing || Target.State == ListingState.Loading || Target.IsRefreshing)
        { _status = "Wait for both folder listings to finish before reviewing F5."; return; }
        if (Active.State != ListingState.Complete || Target.State != ListingState.Complete ||
            Active.Issues.Count != 0 || Target.Issues.Count != 0)
        { _status = "F5 needs two complete listings without read errors. Refresh the affected panel with Ctrl+R."; return; }
        if (Active.ViewSpecVersion != Active.AppliedViewSpecVersion)
        { _status = "Wait for the source filter or sort to settle before reviewing F5."; return; }
        if (Active.MarkedCount > 4096)
        { _status = "Review at most 4,096 marked roots at once. Narrow the marks and retry."; return; }
        ItemRef[] roots;
        int visibleRoots;
        if (explicitRoots is null)
        {
            var captured = Active.CaptureTransferRoots();
            if (captured is null) { _status = "Focus or mark a file or folder to copy."; return; }
            try { roots = captured.Value.Roots.ToArray(); }
            finally { captured.Value.Roots.Release(); }
            visibleRoots = captured.Value.VisibleRoots;
        }
        else
        {
            roots = explicitRoots;
            visibleRoots = explicitVisibleRoots;
            if (roots.Length > 64 || visibleRoots < 0 || visibleRoots > roots.Length)
            { _status = "Review at most 64 collected server references in one transfer."; return; }
        }
        if (roots.Length == 0) { _status = "Focus or mark a file or folder to copy."; return; }
        if (kind == JobKind.Move && (source.IsFileSystem || target.IsFileSystem || source.Scheme != target.Scheme ||
            source.Session != target.Session))
        { _status = "F6 currently moves only within one connected server. Use F5 to copy between local and server folders."; return; }
        if (kind == JobKind.Move && _remote!.Provider.Resolve(source) == _remote.Provider.Resolve(target))
        { _status = "Choose a different server folder in the TARGET panel before F6."; return; }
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
        if (count == 0) { review.Problem = "No visible source remains. F4 includes hidden marks."; return; }
        ItemRef[] selected = review.Roots[..count];
        Location source = review.SourceLocation, target = review.TargetLocation;
        if (selected.Any(item =>
            item.Parent != source && (review.ResultOrigin is null || source.IsFileSystem ||
                item.Parent.Scheme != source.Scheme || item.Parent.Session != source.Session) ||
            item.Kind is not (EntryKind.File or EntryKind.Directory) || (item.Flags & EntryFlags.Link) != 0))
        { review.Problem = "Select ordinary files and folders; a link or unsupported item is selected."; return; }
        if (!source.IsFileSystem && !target.IsFileSystem && source.Scheme == target.Scheme && source.Session == target.Session &&
            selected.Any(item => item.IsContainer && RemotePath.IsSameOrUnder(_remote!.Provider.Resolve(target),
                RemotePath.Combine(_remote.Provider.Resolve(item.Parent), item.Name))))
        { review.Problem = "The target is inside a selected source folder. Choose a different destination."; return; }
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
                            if (_paths.Refusal(path) is { } refusal) throw new IOException(refusal);
                            bool ordinary = item.IsContainer ? TerminalLocalFacts.IsOrdinaryDirectory(path)
                                : TerminalLocalFacts.IsOrdinaryFile(path);
                            if (!ordinary) throw new IOException("A selected local source is no longer an ordinary item: " + path);
                            var version = SourcePathReview.Capture(path, _jobs.FileOperations, ct.ThrowIfCancellationRequested) ??
                                throw new IOException("A selected local source disappeared: " + path);
                            if (version.Info.IsDirectory != item.IsContainer || version.Info.IsLink ||
                                !item.IsContainer && item.Size >= 0 && version.Info.Size != item.Size ||
                                item.Modified > 0 && version.Info.ModifiedUtc.Ticks != item.Modified)
                                throw new IOException("A selected local source changed since its listing: " + path);
                            observed.Add(item, version);
                        }
                        localSources = observed;
                    }
                    if (review.TargetLocation.IsFileSystem)
                    {
                        string path = review.TargetLocation.Path;
                        string? refusal = _paths.Refusal(path);
                        if (refusal is not null || !TerminalLocalFacts.IsOrdinaryDirectory(path))
                            throw new IOException(refusal ?? "The target is no longer an ordinary local folder.");
                        localDestination = DestinationPathReview.Capture(path, _jobs.FileOperations, ct.ThrowIfCancellationRequested);
                        if (localDestination.CreatesDirectory) throw new IOException("The target folder disappeared during review.");
                    }
                    return (Sources: localSources, Destination: localDestination);
                }, stop.Token).ConfigureAwait(false);
                sources = evidence.Sources;
                destination = evidence.Destination;
            }
            if (!review.TargetLocation.IsFileSystem)
            {
                var provider = _remote?.Provider ?? throw new IOException("The connected server is no longer available.");
                bool ordinary = await Task.Run(() =>
                    provider.IsOrdinaryDestinationDirectory(review.TargetLocation, stop.Token),
                    stop.Token).ConfigureAwait(false);
                if (!ordinary)
                    throw new IOException("The server target has a linked, missing or non-folder path component. " +
                        "Open its real folder in TARGET, then review again.");
            }
            if (review.SeveralSourceFolders)
            {
                var provider = _remote?.Provider ?? throw new IOException("The connected server is no longer available.");
                bool fresh = await Task.Run(() => provider.MatchesSelectedSources(selected, stop.Token),
                    stop.Token).ConfigureAwait(false);
                if (!fresh) throw new IOException("A collected original changed or disappeared on the server. Review the set again.");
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
                review.Problem = error.Message;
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

    /// <summary>A conflict rule in words, as the review shows it (L-59).</summary>
    internal static string ConflictLabel(ConflictPolicy policy) => policy switch
    {
        ConflictPolicy.Ask => "Ask",
        ConflictPolicy.Skip => "Skip",
        ConflictPolicy.Replace => "Replace",
        ConflictPolicy.ReplaceIfNewer => "Replace if newer",
        ConflictPolicy.KeepBothRenameIncoming => "Keep both, rename incoming",
        ConflictPolicy.KeepBothRenameExisting => "Keep both, rename existing",
        _ => policy.ToString(),
    };

    private static string VerifyLabel(VerifyMode mode) => mode == VerifyMode.Native ? "Server size" : "Read back bytes";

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
            if (TransferNeedsReplaceWord(review) && !Typed(FieldText, "replace"))
            {
                review.WordProblem = TypeWordRefusal("replace", "replace local files, whose old bytes are deleted");
                return;
            }
            if (!RemoteTransferCurrent(review))
            { review.Problem = "A source or target panel changed during review. Press Esc, refresh its listing and review again."; return; }
            if (review.SourceLocation.IsFileSystem && review.LocalSources is null ||
                review.TargetLocation.IsFileSystem && review.LocalDestination is null)
            { review.Problem = "Local source or target evidence is incomplete. Review F5 again."; return; }
            int count = review.EffectiveCount;
            if (count == 0) { review.Problem = "No visible source remains. F4 includes hidden marks."; return; }
            ItemRef[] selected = review.Roots[..count];
            if (review.ResultOrigin is { } resultOrigin &&
                (_providers.For(resultOrigin) is not ResultSetProvider provider ||
                 provider.Get(resultOrigin) is not { } set ||
                 review.Kind == JobKind.Move && ResultSetProvider.IsWorkingSet(resultOrigin) &&
                     _workingSetStore?.IsReadOnly != false ||
                 !selected.All(set.Contains)))
            { review.Problem = "The collected server reference changed or is read-only. Review the working set again."; return; }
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
                _status = $"{job.ShortId} accepted - F12 shows conflicts, progress and journal outcomes.";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { review.Problem = error.Message; }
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
        frame.Put(0, 0, review.Kind == JobKind.Move ? "=^.^=  MOVE / SERVER REVIEW" : "=^.^=  COPY / SERVER REVIEW",
            true, tone: FrameTone.Accent);
        string source = review.SeveralSourceFolders
            ? $"FROM {UiCount(review.Roots.Select(root => root.Parent).Distinct().Count())} server folders (paths below)"
            : "FROM " + ShownLocationPath(review.SourceLocation, review.Source.Provider);
        frame.Put(2, 0, TerminalText.TailCell(source, _width), tone: FrameTone.Muted);
        frame.Put(3, 0, TerminalText.TailCell("INTO " + ShownLocationPath(review.TargetLocation, review.Target.Provider), _width),
            tone: FrameTone.Target);
        int count = review.EffectiveCount;
        int hidden = review.Roots.Length - review.VisibleRoots;
        frame.Put(5, 0, Many(count, "root") + (hidden > 0 ? $"   {UiCount(hidden)} hidden by filter {(review.IncludeHidden ? "included" : "excluded")}" : ""),
            tone: FrameTone.Mark);
        frame.Put(6, 0, review.Kind == JobKind.Move
            ? FitKeys(_width, "Server rename: existing destination names are refused; no bytes are copied.",
                "Server rename: taken names are refused; no bytes copied.")
            // The rule in words, never its enum name, and the verify mode kept at 60 columns (L-59).
            : FitKeys(_width, $"Conflict F2: {ConflictLabel(review.Conflicts)}    Verify F6: {VerifyLabel(review.Verify)}",
                $"F2 {ConflictLabel(review.Conflicts)}  F6 {VerifyLabel(review.Verify)}"),
            tone: review.Kind == JobKind.Copy && review.Conflicts == ConflictPolicy.Replace ? FrameTone.Warning : FrameTone.Default);
        if (review.Kind == JobKind.Copy && review.Conflicts == ConflictPolicy.Replace && !review.TargetLocation.IsFileSystem)
            frame.Put(7, 0, FitKeys(_width, "Server replacement may not be atomic. Operations records backup and recovery steps.",
                "Server replacement may not be atomic; Operations records backup and recovery.",
                "Replacing may not be atomic; Operations has backup/recovery."), tone: FrameTone.Warning);
        else if (TransferNeedsReplaceWord(review))
            frame.Put(7, 0, FitKeys(_width, "Replace deletes each old local file once the download is in place; Undo cannot restore it.",
                "Replace deletes each old local file; Undo cannot restore it."), tone: FrameTone.Warning);
        else frame.Put(7, 0, FitKeys(_width, "Selected sources and destination are checked again when the job starts.",
                "Sources and destination are rechecked when the job starts."), tone: FrameTone.Muted);
        int rows = Math.Max(1, _height - 13);
        review.InspectIndex = Math.Clamp(review.InspectIndex, 0, Math.Max(0, count - 1));
        string position;
        if (review.Details && count > 0)
        {
            var item = review.Roots[review.InspectIndex];
            string sourcePath = item.FileSystemPath ??
                review.Source.Provider!.GetDisplayPath(item.Parent).TrimEnd('/') + "/" + item.Name;
            string targetPath = review.TargetLocation.IsFileSystem
                ? Path.Join(review.TargetLocation.Path, item.Name)
                : review.Target.Provider!.GetDisplayPath(review.TargetLocation).TrimEnd('/') + "/" + item.Name;
            var details = new List<(string Text, FrameTone Tone)>
            {
                ($"Root {UiCount(review.InspectIndex + 1)}/{UiCount(count)} · {(item.IsContainer ? "folder" : "file")}", FrameTone.Mark),
                ("SOURCE · exact selected original", FrameTone.Muted),
            };
            details.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(sourcePath), _width - 2)
                .Select(line => (line, FrameTone.Default)));
            details.Add(("DESTINATION · proposed name in TARGET", FrameTone.Muted));
            details.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(targetPath), _width - 2)
                .Select(line => (line, FrameTone.Target)));
            review.DetailOffset = Math.Clamp(review.DetailOffset, 0, Math.Max(0, details.Count - rows));
            for (int i = 0; i < rows && i + review.DetailOffset < details.Count; i++)
            {
                var (line, tone) = details[i + review.DetailOffset];
                frame.Put(8 + i, 2, line, limit: _width - 2, tone: tone);
            }
            string where = $"Root {UiCount(review.InspectIndex + 1)}/{UiCount(count)}   Lines {UiCount(review.DetailOffset + 1)}-" +
                $"{UiCount(Math.Min(details.Count, review.DetailOffset + rows))}/{UiCount(details.Count)}";
            position = FitKeys(_width, where + "   Up/Down PgUp/PgDn Scroll   Left/Right Root   F3 List",
                where + "  Up/Down Scroll  Left/Right Root  F3 List", where + "  Up/Down  Left/Right Root  F3 List",
                where + "  Up/Down Left/Right", where);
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
                string prefix = (index == review.InspectIndex ? "> " : "  ") + $"{UiCount(index + 1)}. ";
                frame.Put(8 + i, 0, prefix + TerminalText.TailCell(TerminalText.PathEvidence(path) +
                    (item.IsContainer ? "/" : ""), _width - TerminalText.Width(prefix)), limit: _width,
                    tone: index == review.InspectIndex ? FrameTone.Mark : FrameTone.Default);
            }
            string range = $"Roots {UiCount(Math.Min(count, review.Offset + 1))}-{UiCount(Math.Min(count, review.Offset + rows))}/{UiCount(count)}";
            position = FitKeys(_width, range + "   Up/Down Select   PgUp/PgDn Page   F3 Full paths" + (hidden > 0 ? "   F4 Hidden marks" : ""),
                range + "  Up/Down Select  PgUp/PgDn Page  F3 Full paths" + (hidden > 0 ? "  F4 Hidden marks" : ""),
                range + "  Up/Down PgUp/PgDn  F3 Full paths" + (hidden > 0 ? "  F4 Hidden marks" : ""),
                range + "  Up/Down PgUp/PgDn  F3 Paths" + (hidden > 0 ? "  F4 Hidden" : ""));
        }
        string? problem = !RemoteTransferCurrent(review) ? "A panel or its selection changed; Esc and review F5 again."
            : review.Problem ?? review.WordProblem;
        string state = problem ?? (review.Prepared ? review.Kind == JobKind.Move
                ? "Ready. The server will move each selected entry into the TARGET folder."
                : "Ready. Existing names use the chosen conflict policy."
            : review.SeveralSourceFolders ? "Checking each original server folder before this review is ready…"
                : "Checking source and target folders without blocking the terminal…");
        frame.Put(_height - 3, 0, TerminalText.Evidence(state), limit: _width,
            tone: problem is not null ? FrameTone.Warning : review.Prepared ? FrameTone.Success : FrameTone.Muted);
        // The word takes the row above the keys; the list's position and its keys then sit below the list, so none is lost.
        if (TransferNeedsReplaceWord(review))
        {
            frame.Put(_height - 4, 0, position, limit: _width, tone: FrameTone.Muted);
            PutField(frame, _height - 2, TypeWordLabel("replace"), FrameTone.Warning);
        }
        else frame.Put(_height - 2, 0, position, limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, DetailsKeys(review.Details && count > 0, review.Prepared && problem is null && count > 0
            // F4 is named only where marks are hidden (L-59).
            ? review.Kind == JobKind.Move ? FitKeys(_width, hidden > 0
                        ? "Enter/F8 Move   F9 Queue   F4 Hidden marks   Esc Cancel" : "Enter/F8 Move   F9 Queue   Esc Cancel",
                    hidden > 0 ? "Enter/F8 Move  F9 Queue  F4 Hidden  Esc Cancel" : "Enter/F8 Move  F9 Queue  Esc Cancel")
                : FitKeys(_width, hidden > 0
                        ? "Enter/F8 Start   F9 Queue   F2 Conflict   F4 Hidden   F6 Verify   Esc Cancel"
                        : "Enter/F8 Start   F9 Queue   F2 Conflict   F6 Verify   Esc Cancel",
                    hidden > 0 ? "Enter Start  F9 Queue  F4 Hidden  Esc Cancel"
                        : "Enter/F8 Start  F9 Queue  F2 Rule  F6 Verify  Esc Cancel")
            : hidden > 0 ? "Start unavailable   F4 Hidden   Esc Cancel" : "Start unavailable   Esc Cancel"),
            tone: FrameTone.Accent);
    }
}
