using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Remote.Sftp;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private enum RemoteMutationKind { CreateDirectory, Rename, Delete }

    private sealed record RemoteMutationReview(RemoteMutationKind Kind, ListingModel Listing, Location Location,
        int Generation, long MarkRevision, int FocusedStore, ItemRef[] Sources);

    private RemoteMutationReview? _remoteMutation;
    private LocalizedText? _remoteMutationProblem;

    /// <summary>Names to delete that look like another name in the server folder (H-12), and normalization twins (M-66).</summary>
    private Dictionary<string, string> _remoteLookAlikes = new(StringComparer.Ordinal);
    private IReadOnlySet<string> _remoteTwins = new HashSet<string>();

    /// <summary>What one selected server folder holds, counted off the loop for the permanent delete review (I-16).</summary>
    private sealed class RemoteDescendants
    {
        internal long Items;
        internal volatile bool Done, Partial, NotCounted, NotWhollyRead;
    }

    /// <summary>The selected folders' descendant counts by their index among the review's sources (I-16).</summary>
    private Dictionary<int, RemoteDescendants> _remoteDescendants = [];
    private CancellationTokenSource? _remoteDescendantStop;

    /// <summary>The most entries the delete review counts under one folder before it says "at least" (I-16).</summary>
    private const long RemoteDescendantLimit = 100_000;

    private sealed class CountSink(List<EntryData> into) : IEnumerationSink
    {
        internal int Issues;
        public void AddBatch(ReadOnlySpan<EntryData> entries) { foreach (var entry in entries) into.Add(entry); }
        public void ReportIssue(LocalizedText message) => Issues++;
    }

    /// <summary>
    /// Counts what the selected server folders hold, folder by folder on the server's lane at background priority, never
    /// following a link, at most <see cref="RemoteDescendantLimit"/> entries a folder: the review names how much a permanent
    /// deletion takes with each folder (I-16).
    /// </summary>
    private void CountRemoteDescendants(RemoteMutationReview review, ResourceProvider provider)
    {
        CancelWork(_remoteDescendantStop);
        var counts = new Dictionary<int, RemoteDescendants>();
        for (int i = 0; i < review.Sources.Length; i++)
            if (review.Sources[i].Kind == EntryKind.Directory) counts[i] = new RemoteDescendants();
        _remoteDescendants = counts;
        if (counts.Count == 0) return;
        var stop = _remoteDescendantStop = new CancellationTokenSource();
        long told = 0;
        void Tell(bool now)
        {
            long at = Environment.TickCount64;
            if (!now && at - Interlocked.Read(ref told) < 200) return;
            Interlocked.Exchange(ref told, at);
            _owner.TryPost(() => { if (!_disposed && ReferenceEquals(_remoteMutation, review)) Changed?.Invoke(); });
        }
        _ = _io.RunOwned(provider.GetDeviceKey(review.Location), IoPriority.Background, ct =>
        {
            foreach (var (index, count) in counts)
            {
                try
                {
                    var pending = new Queue<Location>();
                    if (provider.GetChildLocation(review.Sources[index]) is { } start) pending.Enqueue(start);
                    else { count.NotCounted = true; continue; }
                    while (pending.TryDequeue(out var folder))
                    {
                        ct.ThrowIfCancellationRequested();
                        var entries = new List<EntryData>();
                        var sink = new CountSink(entries);
                        provider.EnumerateAsync(folder, sink, ct).GetAwaiter().GetResult();
                        if (sink.Issues > 0) count.Partial = true;
                        foreach (var entry in entries)
                        {
                            if (entry.Kind == EntryKind.Parent) continue;
                            if (Interlocked.Increment(ref count.Items) >= RemoteDescendantLimit) { count.Partial = true; pending.Clear(); break; }
                            // A link is removed as a link, never followed into.
                            if (entry.Kind == EntryKind.Directory && !entry.Has(EntryFlags.Link) &&
                                provider.GetChildLocation(folder, entry) is { } child)
                                pending.Enqueue(child);
                        }
                        Tell(now: false);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or
                    InvalidOperationException)
                { count.Partial = true; count.NotWhollyRead = true; }
                count.Done = true;
                Tell(now: true);
            }
            return true;
        }, stop.Token).ContinueWith(task => { _ = task.Exception; stop.Dispose(); }, TaskScheduler.Default);
    }

    /// <summary>What a permanent deletion takes: the selected roots, and how much the folders hold once that is counted (I-16).</summary>
    private LocalizedText RemoteDeleteScope(int roots)
    {
        if (_remoteDescendants.Count == 0) return RemoteMsg.DeleteScopeText(roots);
        if (_remoteDescendants.Values.Any(count => !count.Done)) return RemoteMsg.DeleteScopeBeingCountedText(roots);
        long items = _remoteDescendants.Values.Sum(count => Interlocked.Read(ref count.Items));
        return RemoteMsg.DeleteScopeCountedText(roots, _remoteDescendants.Values.Any(count => count.Partial)
            ? RemoteMsg.AtLeastItemsInsideThemText(items) : RemoteMsg.ItemsInsideThemText(items));
    }

    /// <summary>A folder's count on its review row (I-16): "(1,234 items inside)", "(at least …)", or how far it is.</summary>
    private LocalizedText? RemoteDescendantText(int index) => _remoteDescendants.TryGetValue(index, out var count)
        ? RemoteMsg.ItemsInsideText(!count.Done ? FolderCount.Counting : count.NotCounted ? FolderCount.NotCounted
            : count.NotWhollyRead ? FolderCount.NotWhollyRead : count.Partial ? FolderCount.AtLeast : FolderCount.Whole, Interlocked.Read(ref count.Items))
        : null;

    private bool IsRemote(ListingModel listing) => listing.Location is { } location && _remote?.Owns(location) == true;

    private void OpenRemoteMutation(RemoteMutationKind kind)
    {
        if (_exitWhenIdle || _foregroundLost || _remote is null || Active.Location is not { } location ||
            !_remote.Owns(location)) return;
        if (Active.State == ListingState.Loading || Active.IsRefreshing)
        { _status = RemoteMsg.WaitServerListingToFinishBeforeText; return; }
        if (Active.State != ListingState.Complete || Active.Issues.Count != 0)
        { _status = RemoteMsg.ServerFolderMustListedCompletelyBeforeText(); return; }
        if (Active.MarkedCount > 4096)
        { _status = RemoteMsg.ReviewAtMostLimitMarkedServerText(4_096); return; }
        ItemRef[] sources = [];
        if (kind != RemoteMutationKind.CreateDirectory)
        {
            if (kind == RemoteMutationKind.Rename && Active.MarkedCount != 0)
            { _status = RemoteMsg.ClearMarksFocusOneServerItemText; return; }
            var selection = Active.GetSelection(includeHiddenMarks: false);
            try { sources = selection.ToArray(); }
            finally { ItemSources.Release(selection); }
            if (sources.Length == 0 || kind == RemoteMutationKind.Rename && sources.Length != 1 ||
                sources.Any(item => item.Parent != location || item.Kind is not (EntryKind.File or EntryKind.Directory)))
            { _status = kind == RemoteMutationKind.Rename ? RemoteMsg.FocusToRenameText : RemoteMsg.MarkToDeleteText; return; }
        }
        var opened = _remoteMutation = new RemoteMutationReview(kind, Active, location, Active.Generation,
            Active.MarkRevision, Active.FocusedStoreIndex, sources);
        _remoteMutationProblem = null;
        _remoteLookAlikes = new(StringComparer.Ordinal);
        _remoteTwins = TerminalText.NormalizationTwins(sources.Select(source => source.Name));
        if (kind == RemoteMutationKind.Delete)
        {
            // Against every entry of the listed server folder, marked or not (H-12).
            var neighbours = new List<string>(Active.Store.Count);
            for (int i = 0; i < Active.Store.Count; i++)
                if (Active.Store[i] is { Kind: not EntryKind.Parent } entry) neighbours.Add(entry.Name);
            FindListedLookAlikes(sources.Select(source => source.Name).ToArray(), neighbours, flagged =>
            {
                if (_disposed || !ReferenceEquals(_remoteMutation, opened)) return;
                _remoteLookAlikes = flagged;
                Changed?.Invoke();
            });
            // What each selected folder holds, so the review says how much goes with it (I-16).
            if (Active.Provider is { } listed) CountRemoteDescendants(opened, listed);
        }
        // A rename opens on the current name with its stem selected, as the local one does (L-60).
        if (kind == RemoteMutationKind.Rename) SetRenameField(_field, sources[0].Name, whole: sources[0].IsContainer);
        else _field.Set("", kind == RemoteMutationKind.Delete ? 16 : 255);
        _page = Page.RemoteMutationReview;
    }

    private bool RemoteMutationCurrent(RemoteMutationReview review) =>
        !_disposed && !_exitWhenIdle && !_foregroundLost && ReferenceEquals(Active, review.Listing) &&
        Active.Location == review.Location && _remote?.Owns(review.Location) == true &&
        Active.Generation == review.Generation && Active.MarkRevision == review.MarkRevision &&
        (review.Kind == RemoteMutationKind.CreateDirectory || Active.MarkedCount != 0 ||
            Active.FocusedStoreIndex == review.FocusedStore) &&
        Active.State == ListingState.Complete && !Active.IsRefreshing && Active.Issues.Count == 0;

    private LocalizedText? RemoteMutationNameProblem(RemoteMutationReview review)
    {
        if (review.Kind == RemoteMutationKind.Delete)
            return Typed(FieldText, TypedWord.Delete) ? null : SessionMsg.TypeWordThenPressEnterToRemoveItText(WordToType(TypedWord.Delete));
        if (TerminalText.ControlNameProblem(FieldText) is { } control) return control;
        if (RemotePath.ProblemWithName(FieldText) is { } name) return name;
        if (review.Kind == RemoteMutationKind.Rename && FieldText == review.Sources[0].Name)
            return RemoteMsg.EnterDifferentNameEscToKeepText();
        if (Active.FindStoreIndex(FieldText) >= 0)
            return RemoteMsg.ItemWithThatNameAlreadyThisText;
        return null;
    }

    private void RemoteMutationKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseRemoteMutation(); return; }
        if (key == new KeyChord("Enter", KeyMods.None)) { SubmitRemoteMutation(); return; }
        // Every name to delete in full, with any look-alike (H-12).
        if (key == new KeyChord("F3", KeyMods.None) && _remoteMutation is { Kind: RemoteMutationKind.Delete } shown)
        {
            OpenFullNames(RemoteMsg.DeleteFromServerPermanentlyText, shown.Sources.Select((source, index) =>
            {
                var name = FullNameLine(source.Name, isPath: false, _remoteTwins.Contains(source.Name), _remoteLookAlikes.GetValueOrDefault(source.Name),
                    marker: source.IsContainer ? "/" : "");
                return source.IsContainer ? Fmt.Gap(name, RemoteDescendantText(index)) : name;
            }));
            return;
        }
        if (Edit(key, text)) _remoteMutationProblem = null;
    }

    private void SubmitRemoteMutation()
    {
        if (!CanAccept) { _sizeBlockedApproval = true; return; }
        lock (_admission)
        {
            if (_remoteMutation is not { } review) return;
            if (!RemoteMutationCurrent(review))
            { _remoteMutationProblem = RemoteMsg.ServerListingSelectionChangedEscRefreshText(); return; }
            LocalizedText? refusal = LocationRefusal(review.Location);
            LocalizedText? problem = RemoteMutationNameProblem(review);
            if (refusal is not null || problem is not null)
            { _remoteMutationProblem = refusal ?? problem; return; }
            var request = new JobRequest
            {
                Kind = review.Kind switch
                {
                    RemoteMutationKind.CreateDirectory => JobKind.CreateDirectory,
                    RemoteMutationKind.Rename => JobKind.Rename,
                    _ => JobKind.Delete,
                },
                Sources = review.Sources,
                Destination = review.Kind == RemoteMutationKind.CreateDirectory ? review.Location : null,
                NewName = review.Kind == RemoteMutationKind.Delete ? null : FieldText,
            };
            try
            {
                var job = _jobs.SubmitWithRegistration(request, accepted =>
                {
                    if (review.Sources.Length == 0) return;
                    _origins.TryAdd(accepted, (review.Listing, review.Location, review.MarkRevision));
                    review.Listing.RememberOperation(review.Sources);
                });
                CloseRemoteMutation();
                _status = RemoteMsg.IdAcceptedF12ShowsItsJournalText(job.ShortId);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _remoteMutationProblem = ErrorText.ForPeople(error); }
        }
    }

    private void CloseRemoteMutation()
    {
        CancelWork(_remoteDescendantStop);
        _remoteDescendantStop = null;
        _remoteDescendants = [];
        _remoteMutation = null;
        _remoteMutationProblem = null;
        ClosePage(Page.RemoteMutationReview);
        _field.Set("");
    }

    private void DrawRemoteMutation(TerminalFrame frame)
    {
        if (_remoteMutation is not { } review) return;
        frame.PutTitle(review.Kind switch
        {
            RemoteMutationKind.CreateDirectory => RemoteMsg.CreateFolderTitleText,
            RemoteMutationKind.Rename => RemoteMsg.RenameTitleText,
            _ => RemoteMsg.DeleteTitleText,
        }, review.Kind == RemoteMutationKind.Delete ? FrameTone.Warning : FrameTone.Accent);
        // A server path separates names only by '/': a '\' in a server name is a name character (H-17).
        frame.Put(2, 0, TerminalText.TailCell(TerminalText.BarePathEvidence(_remote!.Provider.GetDisplayPath(review.Location),
            TerminalText.PathStyle.Unix), _width), tone: FrameTone.Target);
        bool current = RemoteMutationCurrent(review);
        if (review.Kind == RemoteMutationKind.Delete)
        {
            frame.Put(4, 0, RemoteDeleteScope(review.Sources.Length), limit: _width, tone: FrameTone.Warning);
            // Names keep their ends (H-12): "...-export-part-01.tar.zst" and "...-part-02.tar.zst" no longer read the same.
            int listRows = Math.Max(0, _height - 12);
            var shownSources = review.Sources.Take(listRows).ToArray();
            var rows = ReviewRows(shownSources.Select((source, index) => new ReviewItem("  ", source.Name,
                RemoteDescendantText(index) is { } inside ? TerminalText.InRow(2, "/", inside) : source.IsContainer ? "/" : "",
                LooksLike: _remoteLookAlikes.GetValueOrDefault(source.Name))).ToArray(), _width, _remoteTwins, out bool alike, out bool cut);
            for (int i = 0; i < rows.Length; i++)
                frame.Put(6 + i, 0, rows[i], limit: _width,
                    tone: _remoteLookAlikes.ContainsKey(shownSources[i].Name) ? FrameTone.Warning : FrameTone.Default);
            // Rows that read alike and names not listed are both said: on a permanent deletion neither may hide the other
            // (review round 2, #11).
            int more = review.Sources.Length - listRows;
            LocalizedText? listNote = alike && more > 0 ? FitKeys(_width - 2, RemoteMsg.AlikeAndMoreNotListed(AlikeMark, more))
                : alike ? AlikeNote
                : more > 0 ? RemoteMsg.MoreNotListedText(more)
                : cut ? CutNote : null;
            if (listNote is not null) frame.Put(_height - 6, 2, listNote, limit: _width - 2, tone: FrameTone.Muted);
            frame.Put(_height - 5, 0, FitKeys(_width, RemoteMsg.NoServerTrashUndoJobRecords()), tone: FrameTone.Warning);
            PutField(frame, _height - 3, TypeWordLabel(TypedWord.Delete));
        }
        else
        {
            if (review.Kind == RemoteMutationKind.Rename)
                frame.Put(4, 0, RemoteMsg.CurrentNameText(TerminalEvidence.Name(review.Sources[0].Name)), tone: FrameTone.Muted);
            frame.Put(5, 0, FitKeys(_width, RemoteMsg.NewNameOneLiteralServerPath()), tone: FrameTone.Muted);
            PutField(frame, _height - 5, RemoteMsg.NameFieldText);
            if (FieldText.Length > 0)
                PutTailFact(frame, _height - 4, RemoteMsg.TargetLabelText, Widest(RemoteMsg.TargetLabelText) + 1, TerminalEvidence.OutsideText(
                    _remote.Provider.GetDisplayPath(review.Location.WithPath(RemotePath.Combine(review.Location.Path, FieldText)))), FrameTone.Target);
        }
        LocalizedText? problem = !current ? RemoteMsg.ServerListingSelectionChangedEscRefreshText()
            : _remoteMutationProblem ?? RemoteMutationNameProblem(review);
        if (problem is not null)
            frame.Put(_height - 2, 0, problem, limit: _width, tone: FrameTone.Warning);
        frame.Put(_height - 1, 0, problem is null
            ? RemoteMsg.EnterSubmitReviewedChangeCtrlUClearText()
            : RemoteMsg.SubmitUnavailableCtrlUClearEscCancelText(), tone: FrameTone.Accent);
    }
}
