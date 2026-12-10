using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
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
    private string? _remoteMutationProblem;

    /// <summary>Names to delete that look like another name in the server folder (H-12), and normalization twins (M-66).</summary>
    private Dictionary<string, string> _remoteLookAlikes = new(StringComparer.Ordinal);
    private IReadOnlySet<string> _remoteTwins = new HashSet<string>();

    /// <summary>What one selected server folder holds, counted off the loop for the permanent delete review (I-16).</summary>
    private sealed class RemoteDescendants
    {
        internal long Items;
        internal volatile bool Done, Partial;
        internal volatile string? Problem;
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
        public void ReportIssue(string message) => Issues++;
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
                    else { count.Problem = "not counted"; continue; }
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
                { count.Partial = true; count.Problem = "not wholly read"; }
                count.Done = true;
                Tell(now: true);
            }
            return true;
        }, stop.Token).ContinueWith(task => { _ = task.Exception; stop.Dispose(); }, TaskScheduler.Default);
    }

    /// <summary>All the selected folders hold, once every count is done (I-16): "1,234 items in all", else null.</summary>
    private string? RemoteDescendantTotal()
    {
        if (_remoteDescendants.Count == 0 || _remoteDescendants.Values.Any(count => !count.Done)) return null;
        long items = _remoteDescendants.Values.Sum(count => Interlocked.Read(ref count.Items));
        return (_remoteDescendants.Values.Any(count => count.Partial) ? "at least " : "") + Many(items, "item") + " inside them";
    }

    /// <summary>A folder's count on its review row (I-16): "(1,234 items inside)", "(at least …)", or how far it is.</summary>
    private string RemoteDescendantText(int index) => _remoteDescendants.TryGetValue(index, out var count)
        ? count.Done
            ? "  (" + (count.Partial ? "at least " : "") + Many(Interlocked.Read(ref count.Items), "item") + " inside" +
                (count.Problem is { } problem ? ", " + problem : "") + ")"
            : "  (counting… " + UiCount(Interlocked.Read(ref count.Items)) + ")"
        : "";

    private bool IsRemote(ListingModel listing) => listing.Location is { } location && _remote?.Owns(location) == true;

    private void OpenRemoteMutation(RemoteMutationKind kind)
    {
        if (_exitWhenIdle || _foregroundLost || _remote is null || Active.Location is not { } location ||
            !_remote.Owns(location)) return;
        if (Active.State == ListingState.Loading || Active.IsRefreshing)
        { _status = "Wait for the server listing to finish before reviewing a change."; return; }
        if (Active.State != ListingState.Complete || Active.Issues.Count != 0)
        { _status = "The server folder must be listed completely before a change. Refresh it with Ctrl+R."; return; }
        if (Active.MarkedCount > 4096)
        { _status = "Review at most 4,096 marked server items at once. Narrow the marks and retry."; return; }
        ItemRef[] sources = [];
        if (kind != RemoteMutationKind.CreateDirectory)
        {
            if (kind == RemoteMutationKind.Rename && Active.MarkedCount != 0)
            { _status = "Clear marks and focus one server item before renaming it."; return; }
            var selection = Active.GetSelection(includeHiddenMarks: false);
            try { sources = selection.ToArray(); }
            finally { ItemSources.Release(selection); }
            if (sources.Length == 0 || kind == RemoteMutationKind.Rename && sources.Length != 1 ||
                sources.Any(item => item.Parent != location || item.Kind is not (EntryKind.File or EntryKind.Directory)))
            { _status = kind == RemoteMutationKind.Rename ? "Focus one server file or folder to rename it."
                : "Mark or focus server files and folders to delete permanently."; return; }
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

    private string? RemoteMutationNameProblem(RemoteMutationReview review)
    {
        if (review.Kind == RemoteMutationKind.Delete)
            return Typed(FieldText, "delete") ? null : TypeWordRefusal("delete", "remove it from the server permanently");
        if (TerminalText.ControlNameProblem(FieldText) is { } control) return control;
        if (RemotePath.ProblemWithName(FieldText) is { } name) return name;
        if (review.Kind == RemoteMutationKind.Rename && FieldText == review.Sources[0].Name)
            return "Enter a different name, or Esc to keep the current one.";
        if (Active.FindStoreIndex(FieldText) >= 0)
            return "An item with that name is already in this server folder.";
        return null;
    }

    private void RemoteMutationKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseRemoteMutation(); return; }
        if (key == new KeyChord("Enter", KeyMods.None)) { SubmitRemoteMutation(); return; }
        // Every name to delete in full, with any look-alike (H-12).
        if (key == new KeyChord("F3", KeyMods.None) && _remoteMutation is { Kind: RemoteMutationKind.Delete } shown)
        {
            OpenFullNames("DELETE FROM SERVER PERMANENTLY", shown.Sources.Select((source, index) =>
                FullNameLine(source.Name, isPath: false, _remoteTwins.Contains(source.Name),
                    _remoteLookAlikes.GetValueOrDefault(source.Name)) + (source.IsContainer ? "/" : "") + RemoteDescendantText(index)));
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
            { _remoteMutationProblem = "The server listing or selection changed. Esc, refresh and review it again."; return; }
            string? refusal = LocationRefusal(review.Location);
            string? problem = RemoteMutationNameProblem(review);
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
                _status = $"{job.ShortId} accepted - F12 shows its journal and server outcome.";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _remoteMutationProblem = error.Message; }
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
        string title = review.Kind switch
        {
            RemoteMutationKind.CreateDirectory => "CREATE SERVER FOLDER",
            RemoteMutationKind.Rename => "RENAME SERVER ITEM",
            _ => "DELETE FROM SERVER PERMANENTLY",
        };
        frame.Put(0, 0, "=^.^=  REMOTE / " + title, true,
            tone: review.Kind == RemoteMutationKind.Delete ? FrameTone.Warning : FrameTone.Accent);
        // A server path separates names only by '/': a '\' in a server name is a name character (H-17).
        frame.Put(2, 0, TerminalText.TailCell(TerminalText.BarePathEvidence(_remote!.Provider.GetDisplayPath(review.Location),
            TerminalText.PathStyle.Unix), _width), tone: FrameTone.Target);
        bool current = RemoteMutationCurrent(review);
        if (review.Kind == RemoteMutationKind.Delete)
        {
            // How much the folders take with them, once counted (I-16).
            string inside = RemoteDescendantTotal() is { } total ? $": {total}." : _remoteDescendants.Count > 0 ? "; counting them…" : ".";
            frame.Put(4, 0, $"{Many(review.Sources.Length, "selected root")}; folders include all descendants" + inside,
                limit: _width, tone: FrameTone.Warning);
            // Names keep their ends (H-12): "...-export-part-01.tar.zst" and "...-part-02.tar.zst" no longer read the same.
            int listRows = Math.Max(0, _height - 12);
            var shownSources = review.Sources.Take(listRows).ToArray();
            var rows = ReviewRows(shownSources.Select((source, index) => new ReviewItem("  ", source.Name,
                (source.IsContainer ? "/" : "") + RemoteDescendantText(index),
                LooksLike: _remoteLookAlikes.GetValueOrDefault(source.Name))).ToArray(), _width, _remoteTwins, out bool alike, out bool cut);
            for (int i = 0; i < rows.Length; i++)
                frame.Put(6 + i, 0, rows[i], limit: _width,
                    tone: _remoteLookAlikes.ContainsKey(shownSources[i].Name) ? FrameTone.Warning : FrameTone.Default);
            // Rows that read alike and names not listed are both said: on a permanent deletion neither may hide the other
            // (review round 2, #11).
            int more = review.Sources.Length - listRows;
            string? listNote = alike && more > 0 ? FitKeys(_width - 2,
                    $"Names marked {AlikeMark} differ beyond the visible part; {UiCount(more)} more not listed; F3 lists every name.",
                    $"{AlikeMark} names differ; {UiCount(more)} more not listed; F3 lists all.")
                : alike ? AlikeNote
                : more > 0 ? $"… and {UiCount(more)} more; F3 lists every name."
                : cut ? CutNote : null;
            if (listNote is not null) frame.Put(_height - 6, 2, listNote, limit: _width - 2, tone: FrameTone.Muted);
            frame.Put(_height - 5, 0, FitKeys(_width, "No server Trash or Undo: the job records each removal in Operations.",
                "No server Trash or Undo; Operations records each removal."), tone: FrameTone.Warning);
            PutField(frame, _height - 3, TypeWordLabel("delete"));
        }
        else
        {
            if (review.Kind == RemoteMutationKind.Rename)
                frame.Put(4, 0, "Current " + TerminalText.NameEvidence(review.Sources[0].Name), tone: FrameTone.Muted);
            frame.Put(5, 0, FitKeys(_width, "New name is one literal server path component; existing names are kept.",
                "One literal server name; existing names are kept."), tone: FrameTone.Muted);
            PutField(frame, _height - 5, "Name > ");
            if (FieldText.Length > 0)
                frame.Put(_height - 4, 0, TerminalText.TailCell("Target " + TerminalText.Evidence(
                    _remote.Provider.GetDisplayPath(review.Location.WithPath(RemotePath.Combine(review.Location.Path, FieldText)))), _width),
                    tone: FrameTone.Target);
        }
        string? problem = !current ? "The server listing or selection changed. Esc, refresh and review it again."
            : _remoteMutationProblem ?? RemoteMutationNameProblem(review);
        if (problem is not null)
            frame.Put(_height - 2, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        frame.Put(_height - 1, 0, problem is null
            ? "Enter Submit reviewed change   Ctrl+U Clear   Esc Cancel"
            : "Submit unavailable   Ctrl+U Clear   Esc Cancel", tone: FrameTone.Accent);
    }
}
