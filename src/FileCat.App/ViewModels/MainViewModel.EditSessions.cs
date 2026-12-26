using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Localization;
using FileCat.Edits;
using FileCat.Core.Archives;
using FileCat.Core.Edit;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Core.Threading;
using FileCat.Remote.Sftp;
using Location = FileCat.Core.Resources.Location;
using ResourceProvider = FileCat.Core.Resources.ResourceProvider;
using SessionCommit = FileCat.Edits.EditCommitCustody<FileCat.Core.Jobs.Job, FileCat.Core.Edit.EditCommitCopy, FileCat.Core.Archives.ArchiveJobPassword>.Pending;

namespace FileCat.App.ViewModels;

/// <summary>
/// External edit sessions for archive members and files on servers (plan §14.2, NET-003): F4 edits a private copy in
/// the configured editor; nothing is written back until an explicit Commit, which is guarded by the version the edit
/// started from. Sessions survive navigation, tab closing, and restarts; conflicts keep the edit and offer Save copy or
/// an explicit overwrite.
/// </summary>
public sealed partial class MainViewModel
{
    private sealed class SessionWatch
    {
        public SessionWatch(EditSessionRecord session) { Session = session; Token = Stop.Token; }
        public EditSessionRecord Session { get; }
        public FileSystemWatcher? Watcher;
        public readonly CancellationTokenSource Stop = new();
        public readonly CancellationToken Token;
        public bool Running, Pending;
    }
    private readonly Dictionary<string, SessionWatch> _sessionWatchers = new(StringComparer.Ordinal);
    private volatile bool _editSessionsStopped;
    internal bool EditSessionsActive => !_editSessionsStopped && !Services.Io.IsStopped;

    internal void StopEditSessions()
    {
        _editSessionsStopped = true;
        _storageHistoryReading?.Cancel();
        _storageAccounting?.Dispose();
        foreach (var review in _recoveryReviews.Values.ToArray()) review.Stop();
        foreach (string id in _sessionWatchers.Keys.ToArray()) Unwatch(id);
    }
    private readonly HashSet<string> _announcedEdits = new(StringComparer.Ordinal);
    private readonly EditCommitCustody<Job, EditCommitCopy, ArchiveJobPassword> _sessionCommits = new();
    internal int PendingEditCommitCount => _sessionCommits.Count;
    internal bool HasPendingEditCommit(Job job) => _sessionCommits.Contains(job);
    // Bounded checkpoints for diagnosing a completed upload whose session was not acknowledged.
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _editCommitTrace = new();
    [Technical] internal string EditCommitTrace => string.Join("; ", _editCommitTrace.ToArray());
    private void TraceEditCommit([Technical] string checkpoint)
    {
        _editCommitTrace.Enqueue(checkpoint);
        while (_editCommitTrace.Count > 24) _editCommitTrace.TryDequeue(out _);
    }
    // What the list says above its rows, with the storage FileCat could not open named when there is one: the rows
    // themselves do not show those edits, so the hint is where the list says they exist.
    private static LocalizedText EditSessionsListHint(LocalizedText? unopened) => Fmt.Sentences(EditSessionsMsg.ListHintText(), unopened);

    /// <summary>Reads <see cref="UnopenedNativeStorage"/> on the owned route this view model uses for its files.</summary>
    private Task<LocalizedText?> UnopenedNativeStorageAsync() =>
        MutationIoAsync(Services.EditSessions.Root, UnopenedNativeStorage, CheckSessionAction);

    /// <summary>
    /// What to add to a list of edits when FileCat's own edit storage holds something it could not open. Startup keeps
    /// the legacy folder when that storage cannot be held privately without following links - a profile restored or
    /// copied from elsewhere, a data folder reached through a junction, one written by another account - and edits kept
    /// there are then not listed at all. Saying there are none would be untrue; nothing of them is touched either way.
    /// </summary>
    private LocalizedText? UnopenedNativeStorage()
    {
        if (Services.EditSessions.SupportsRetainedCaptureRemoval) return null; // That storage is open: its edits are listed.
        string native = Services.Paths.NativeEditSessionsDirectory;
        try
        {
            // An edit of the user's is a folder named by its own id, which is all that storage holds of theirs: its
            // admission gate is there from the first edit ever made and is never removed, and the desktop may have left
            // a file of its own. Saying that edits are kept there because of either would be untrue.
            if (!Directory.Exists(native) || !Directory.EnumerateDirectories(native)
                .Any(folder => Guid.TryParseExact(Path.GetFileName(folder), "N", out _))) return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        return EditSessionsMsg.StorageNotOpenedText(PathValue.Local(native));
    }

    private readonly HashSet<string> _sessionActions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _sessionCopyActions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _preparingEdits = new(StringComparer.Ordinal);

    /// <summary>Starts watching the saved sessions; returns a startup message when some have uncommitted changes.</summary>
    public async Task<LocalizedText?> RestoreEditSessionsAsync()
    {
        try
        {
            var sessions = await LoadEditSessionsAsync();
            int modified = 0, unavailable = 0, retained = 0, retainedUnknown = 0, adopted = 0, interrupted = 0, notChecked = 0, incomplete = 0;
            foreach (var session in sessions)
            {
                // Adoption currently retains the native copy while the old session remains the commit route.
                if (session.LegacyAdoption is not null) { adopted++; continue; }
                if (Interrupted(session)) { interrupted++; continue; }
                if (InUse(session)) continue; // In use for now (another FileCat window may still be copying it).
                if (NotChecked(session)) { notChecked++; continue; }
                if (IncompleteStorage(session)) { incomplete++; continue; }
                var state = await ReadEditStateAsync(session); CheckSessionAction();
                if (state == EditState.Modified) modified++;
                if (state == EditState.Unavailable) unavailable++;
                if (session.IsSupported && session.StorageRootIdentity.Length != 0)
                {
                    try { if (await HasRetainedCaptureHintAsync(session)) retained++; }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
                    { retainedUnknown++; }
                }
                if (session.IsSupported) Watch(session);
            }
            var unopened = await UnopenedNativeStorageAsync();
            if (modified == 0 && unavailable == 0 && retained == 0 && retainedUnknown == 0 && adopted == 0 && interrupted == 0 && notChecked == 0 &&
                incomplete == 0) return unopened;
            return Fmt.Sentences(
                modified == 0 ? null : EditSessionsMsg.UncommittedEditsText(modified),
                unavailable == 0 ? null : EditSessionsMsg.UnreadableWorkingCopiesText(unavailable),
                interrupted == 0 ? null : EditSessionsMsg.IncompleteEditsText(interrupted),
                notChecked == 0 ? null : EditSessionsMsg.UncheckedEditsText(notChecked),
                incomplete == 0 ? null : EditSessionsMsg.FoldersWithoutRecordText(incomplete),
                retained == 0 ? null : EditSessionsMsg.EditsWithRetainedCopiesText(retained),
                retainedUnknown == 0 ? null : EditSessionsMsg.EditsWithUnknownCopiesText(retainedUnknown),
                adopted == 0 ? null : EditSessionsMsg.AdoptedCopiesText(adopted),
                EditSessionsMsg.ReviewInEditSessionsText, unopened);
        }
        catch (OperationCanceledException) { return null; }
    }

    // An old record whose adopted copy is retiring its folder is no longer the edit (the copy is).
    private Task<IReadOnlyList<EditSessionRecord>> LoadEditSessionsAsync(Action? check = null) =>
        MutationIoAsync(Services.EditSessions.Root, () => EditSessionStore.Active(Services.EditSessions.LoadAll()), check ?? CheckSessionAction);

    private Task<bool> HasRetainedCaptureHintAsync(EditSessionRecord session) =>
        MutationIoAsync(Services.EditSessions.Root,
            () => Services.EditSessions.HasRetainedNativeCaptures(session), CheckSessionAction);

    private async Task<EditState> ReadEditStateAsync(EditSessionRecord session, Action? check = null) =>
        (await ReadEditReviewAsync(session, check)).State;

    private async Task<EditWorkingReview> ReadEditReviewAsync(EditSessionRecord session, Action? check = null)
    {
        check ??= CheckSessionAction; check();
        if (!session.IsSupported) return new(EditState.Unavailable, null);
        var location = Location.FileSystem(session.WorkingPath); var provider = Services.Providers.For(location);
        var state = await Services.Io.Run(provider.GetDeviceKey(location), IoPriority.Normal,
            _ => Services.EditSessions.ReviewWorking(session, provider, check));
        check(); return state;
    }

    private async Task EditArchiveMemberAsync(ItemRef item)
    {
        var folder = item.Parent;
        string member = MemberPath(item);
        if (Services.Zip.WhyReadOnly(folder) is { } reason)
        {
            Notify(Fmt.Sentences(reason, EditSessionsMsg.ViewOrExtractInsteadText()), true);
            return;
        }
        string archive = ArchiveFile(folder);
        await PrepareEditSessionAsync(item, "zip:" + archive + "/" + member,
            () => Services.EditSessions.Find(archive, member),
            (provider, ct) => Services.EditSessions.Create(provider, item, ct),
            EditSessionsMsg.ExtractingForEditingText(item.Name));
    }

    /// <summary>F4 on a file on a server: a private copy, read once, edited in the configured editor.</summary>
    private async Task EditRemoteFileAsync(ItemRef item)
    {
        if (item.Parent.Session is not { } profileId || Services.FindRemoteProfile(profileId) is not { } profile) return;
        string remotePath = Services.SftpProvider.PathOf(item);
        await PrepareEditSessionAsync(item, "sftp:" + profileId + ":" + remotePath,
            () => Services.EditSessions.FindRemote(profileId, remotePath),
            (provider, ct) =>
            {
                return Services.EditSessions.CreateRemoteFrom(profileId, profile.Display, remotePath, provider, item,
                    Services.SftpProvider.GetOriginMark(item.Parent), ct);
            }, EditSessionsMsg.CopyingFromServerForEditingText(item.Name, profile.Display));
    }

    private async Task PrepareEditSessionAsync(ItemRef item, string key, Func<EditSessionRecord?> find,
        Func<ResourceProvider, CancellationToken, EditSessionRecord> create, LocalizedText progress, LocalizedText? openingNotice = null)
    {
        if (ActiveTab is not { } tab || !EditSessionsActive || !_preparingEdits.Add(key)) return;
        using var scope = new PreparationScope(tab, Services.Io);
        // What a stopped or failed creation had to keep. The scheduler completes a stopped call as cancelled with an
        // exception of its own, so the creation's text is taken from its exception inside the call.
        LocalizedText? kept = null; bool said = false;
        try
        {
            Notify(progress);
            var provider = Services.Providers.For(item.Parent);
            // Queued cancellation is immediate; a started call retains all borrowed owners until it returns.
            using var readLease = ProviderReadLease.Capture(Services.Providers, [item.Parent]);
            var prepared = await Services.Io.RunOwned(provider.GetDeviceKey(item.Parent), IoPriority.Normal, _ =>
            {
                try
                {
                    return EditSessionPreparation.Prepare(provider, find, create,
                        () => Services.Jobs.BeginDirectMutation(), scope.Check, scope.Stop.Token);
                }
                catch (Exception error) when (RetainedEditCreation.Of(error) is { } retained) { kept = retained.DesktopText; throw; }
            }, scope.Stop.Token);
            if (!scope.Current) return;
            var session = prepared.Session;
            if (session.LegacyAdoption is not null) { await ShowSessionAsync(session); return; }
            void Check() { scope.Check(); CheckSessionAction(); }
            var state = prepared.Created ? EditState.Unchanged : await ReadEditStateAsync(session, Check);
            Check();
            if (!prepared.Created && state == EditState.Modified) { await ShowSessionAsync(session); return; }
            if (state == EditState.Missing) { Notify(EditSessionsMsg.WorkingCopyGoneText, true); return; }
            if (state == EditState.Unavailable) { Notify(EditSessionsMsg.WorkingCopyUnreadableText, true); return; }
            Watch(session); OpenSessionEditor(session);
            if (prepared.Created) Notify(Fmt.Sentences(EditSessionsMsg.EditingCopyText(item.Name, session.DisplayTarget), openingNotice));
            else if (openingNotice is not null) Notify(openingNotice);
        }
        // A stopped or failed F4 removes the copy it was making; what it could not remove exactly is kept, logged, shown in
        // File → Edit sessions as an incomplete edit, and said here (unless FileCat is closing), whatever the failure was.
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or
            System.ComponentModel.Win32Exception)
        {
            // The member's own name and anything a failure quotes of it are the archive's text: shown as such.
            if (scope.Current)
            { Notify(Fmt.Sentences(EditSessionsMsg.CannotEditText(item.Name, ErrorText.ForPeople(ex)), kept), true); said = true; }
        }
        finally
        {
            _preparingEdits.Remove(key);
            if (!said && kept is not null && EditSessionsActive) Notify(kept, true);
        }
    }

    // The caller has just completed a worker-owned state read; do not probe the path again on the UI.
    private void OpenSessionEditor(EditSessionRecord session)
    {
        if (EditSessionsActive) LaunchEditor(session.WorkingPath);
    }

    /// <summary>
    /// Watches the working copy by path, not by handle: many editors save by writing a new file and renaming it. A change
    /// is announced once per edit, not on every save.
    /// </summary>
    private void Watch(EditSessionRecord session)
    {
        if (!EditSessionsActive || _sessionWatchers.ContainsKey(session.Id)) return;
        var owner = new SessionWatch(session); _sessionWatchers[session.Id] = owner;
        _ = StartSessionWatchAsync(owner);
    }

    private bool Current(SessionWatch owner) => EditSessionsActive && !owner.Token.IsCancellationRequested &&
        _sessionWatchers.TryGetValue(owner.Session.Id, out var current) && ReferenceEquals(current, owner);

    private void CheckWatch(SessionWatch owner)
    { CheckSessionAction(); owner.Token.ThrowIfCancellationRequested(); }

    private async Task StartSessionWatchAsync(SessionWatch owner)
    {
        FileSystemWatcher? created = null;
        try
        {
            var location = Location.FileSystem(owner.Session.WorkingPath);
            created = await Services.Io.Run(Services.Providers.For(location).GetDeviceKey(location), IoPriority.Normal, _ =>
            {
                CheckWatch(owner);
                var watcher = new FileSystemWatcher(Path.GetDirectoryName(owner.Session.WorkingPath)!, Path.GetFileName(owner.Session.WorkingPath))
                { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
                try
                {
                    void Changed(object? sender, FileSystemEventArgs e) => Services.Ui.Post(() => QueueSessionProbe(owner));
                    watcher.Changed += Changed; watcher.Created += Changed; watcher.Renamed += (s, e) => Changed(s, e);
                    CheckWatch(owner); watcher.EnableRaisingEvents = true; return watcher;
                }
                catch { watcher.Dispose(); throw; }
            }); // No scheduler cancellation: retain ownership until native creation returns.
            if (Current(owner)) { owner.Watcher = created; created = null; }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { if (Current(owner)) Unwatch(owner.Session.Id); }
        finally { created?.Dispose(); }
    }

    private void QueueSessionProbe(SessionWatch owner)
    {
        if (!Current(owner) || _announcedEdits.Contains(owner.Session.Id)) return;
        owner.Pending = true;
        if (!owner.Running) { owner.Running = true; _ = ProbeEditSessionAsync(owner); }
    }

    private async Task ProbeEditSessionAsync(SessionWatch owner)
    {
        try
        {
            while (Current(owner) && owner.Pending && !_announcedEdits.Contains(owner.Session.Id))
            {
                owner.Pending = false;
                await Task.Delay(750, owner.Token); // One delayed owner, even during a burst of editor saves.
                CheckWatch(owner);
                var current = (await LoadEditSessionsAsync(() => CheckWatch(owner))).FirstOrDefault(s => s.Id == owner.Session.Id);
                if (current is null) return;
                var state = await ReadEditStateAsync(current, () => CheckWatch(owner));
                if (!Current(owner)) return;
                if (state == EditState.Modified && _announcedEdits.Add(current.Id))
                    Notify(EditSessionsMsg.ChangedInEditorText(current.DisplayName, current.DisplayTarget));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException) { }
        finally { owner.Running = false; }
    }

    private void Unwatch(string id)
    {
        if (_sessionWatchers.Remove(id, out var owner)) { owner.Stop.Cancel(); owner.Stop.Dispose(); owner.Watcher?.Dispose(); }
        _announcedEdits.Remove(id);
    }

    /// <summary>File → Edit sessions: every open edit with its state.</summary>
    private async Task ShowEditSessionsAsync()
    {
        try
        {
            var sessions = await LoadEditSessionsAsync();
            var unopened = await UnopenedNativeStorageAsync();
            if (sessions.Count == 0)
            {
                Notify(Fmt.Sentences(EditSessionsMsg.NoEditsOpenText(), unopened));
                return;
            }
            var items = new List<ChoiceItem>();
            foreach (var session in sessions)
            {
                var detail = Interrupted(session) ? Fmt.Parts(EditSessionsMsg.IncompleteStateText, EditSessionsMsg.KeptForReviewStateText)
                    : InUse(session) ? EditSessionsMsg.InUseStateText
                    : NotChecked(session) ? EditSessionsMsg.NotCheckedStateText
                    : IncompleteStorage(session) ? Fmt.Parts(EditSessionsMsg.WithoutRecordStateText, EditSessionsMsg.KeptForReviewStateText)
                    : session.LegacyAdoption is not null
                    ? Fmt.Parts(EditSessionsMsg.AdoptedStateText, EditSessionsMsg.ReviewBeforeUseStateText, session.DisplayContainer)
                    : Fmt.Parts(EditSessionsMsg.StateText(await ReadEditStateAsync(session)), session.DisplayContainer);
                if (session.IsSupported && session.StorageRootIdentity.Length != 0)
                {
                    try { if (await HasRetainedCaptureHintAsync(session)) detail = Fmt.Parts(detail, EditSessionsMsg.RetainedCopyFoldersStateText); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
                    { detail = Fmt.Parts(detail, EditSessionsMsg.RetainedCopyUnknownStateText); }
                }
                items.Add(new ChoiceItem(session.DisplayName, detail));
            }
            CheckSessionAction();
            var pick = await Dialogs.ChooseAsync(new ChoiceOptions(EditSessionsMsg.ListTitle, items)
            {
                Hint = EditSessionsListHint(unopened),
            });
            CheckSessionAction();
            if (pick.Index >= 0) await ShowSessionAsync(sessions[pick.Index]);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { if (EditSessionsActive) Notify(EditSessionsMsg.CannotReviewSessionsText(ErrorText.ForPeople(ex)), true); }
    }

    /// <summary>True for a refusal to save a copy that itself says what to choose instead: it is shown as it stands.</summary>
    internal static bool SaysHowToSave(Exception error) => Fault.Reason<EditSaveProblem>(error) != EditSaveProblem.None;

    // A native edit left incomplete (FileCat ended while it made or removed it, or kept what it could not remove exactly).
    private static bool Interrupted(EditSessionRecord session) =>
        !session.IsSupported && session.UnsupportedKind == EditUnsupportedKind.InterruptedCreation;

    // A native edit whose folder is in use for now: another FileCat process (sharing this data folder) may still be copying it.
    private static bool InUse(EditSessionRecord session) =>
        !session.IsSupported && session.UnsupportedKind == EditUnsupportedKind.CopyingElsewhere;

    // A native edit without its record that could not be judged just now (the edit storage was busy, or its folder could not
    // be read).
    private static bool NotChecked(EditSessionRecord session) =>
        !session.IsSupported && session.UnsupportedKind == EditUnsupportedKind.Unchecked;

    // A folder that holds an edit's files without the record that speaks for them: kept whole, for the user to review.
    private static bool IncompleteStorage(EditSessionRecord session) =>
        !session.IsSupported && session.UnsupportedKind == EditUnsupportedKind.IncompleteEdit;

    private async Task ShowSessionAsync(EditSessionRecord session)
    {
        try
        {
            if (!session.IsSupported)
            {
                string directory = Services.EditSessions.SessionDirectory(session);
                bool interrupted = Interrupted(session);
                var unsupportedActions = new List<DialogButton> { new(DialogContractsMsg.Close, "close", IsCancel: true, IsDefault: true), new(EditSessionsMsg.OpenWorkingFolder, "folder") };
                if (interrupted && Services.EditSessions.SupportsInterruptedCopyRemoval)
                    unsupportedActions.Add(new(EditSessionsMsg.RemoveUnfinishedCopy, "remove", IsDanger: true));
                var unsupportedAnswer = await Dialogs.ShowCustomAsync(interrupted ? EditSessionsMsg.IncompleteEditTitle
                    : InUse(session) ? EditSessionsMsg.EditInUseTitle : NotChecked(session) ? EditSessionsMsg.EditNotCheckedTitle
                    : IncompleteStorage(session) ? EditSessionsMsg.EditWithoutRecordTitle : EditSessionsMsg.UnsupportedSessionTitle, new TextBlock
                {
                    Text = Fmt.Lines(session.UnsupportedReason ?? EditSessionsMsg.OtherVersionNeededText,
                        EditSessionsMsg.WorkingCopyLineText(PathValue.Local(session.WorkingPath)), EditSessionsMsg.WorkingFolderLineText(PathValue.Local(directory))),
                    TextWrapping = TextWrapping.Wrap, MaxWidth = 640,
                }, unsupportedActions);
                CheckSessionAction();
                if (unsupportedAnswer as string == "folder") Services.Shell.Open(directory);
                else if (unsupportedAnswer as string == "remove") await RemoveInterruptedCopyAsync(session);
                return;
            }
            if (session.LegacyAdoption is not null)
            {
                EditLegacyAdoptionCatalogEntry? relation = null;
                try
                {
                    relation = await MutationIoAsync(Services.EditSessions.Root,
                        () => Services.EditSessions.ReviewLegacyAdoptions(OpenLegacyAdoptionSource)
                            .FirstOrDefault(row => row.Native.Id == session.Id), CheckSessionAction);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
                { /* An unavailable source is a retained recovery state, not permission to use the copy. */ }
                CheckSessionAction();
                bool linked = relation?.State == EditLegacyAdoptionCatalogState.LinkedRetainedCopy;
                var relationText = session.LegacyRetiring ? EditSessionsMsg.CopyIsTheEditText
                    : linked ? EditSessionsMsg.OldEditIsActiveText
                    : EditSessionsMsg.LinkNeedsReviewText(relation?.Reason ?? EditSessionsMsg.OriginalNotReviewedText);
                string directory = Services.EditSessions.SessionDirectory(session);
                string? oldDirectory = relation?.ActiveLegacy is { } active
                    ? Services.EditSessions.SessionDirectory(active) : null;
                var actions = new List<DialogButton>
                {
                    new(DialogContractsMsg.Close, "close", IsCancel: true, IsDefault: true),
                    new(EditSessionsMsg.OpenWorkingFolder, "folder")
                };
                if (oldDirectory is not null) actions.Add(new(EditSessionsMsg.OpenOriginalFolder, "original"));
                if (session.LegacyRetiring) { actions.Add(new(EditSessionsMsg.FinishRetiring, "retire")); actions.Add(new(EditSessionsMsg.CancelRetiring, "unretire")); }
                else if (linked) actions.Add(new(EditSessionsMsg.RetireOriginal, "retire"));
                var retainedAnswer = await Dialogs.ShowCustomAsync(EditSessionsMsg.RetainedAdoptedEditTitle, new TextBlock
                {
                    Text = Fmt.Lines(relationText, EditSessionsMsg.WorkingCopyLineText(PathValue.Local(session.WorkingPath)),
                        EditSessionsMsg.WorkingFolderLineText(PathValue.Local(directory)),
                        oldDirectory is null ? null : EditSessionsMsg.OriginalFolderLineText(PathValue.Local(oldDirectory))),
                    TextWrapping = TextWrapping.Wrap, MaxWidth = 640,
                }, actions);
                CheckSessionAction();
                if (retainedAnswer as string == "folder") Services.Shell.Open(directory);
                if (retainedAnswer as string == "original" && oldDirectory is not null) Services.Shell.Open(oldDirectory);
                if (retainedAnswer as string == "retire") await RetireOriginalFolderAsync(session);
                if (retainedAnswer as string == "unretire") await CancelRetirementAsync(session);
                return;
            }
            var state = await ReadEditStateAsync(session);
            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(new TextBlock { HorizontalAlignment = HorizontalAlignment.Left, TextWrapping = TextWrapping.Wrap, MaxWidth = 640, Text = session.DisplayContainer });
            body.Children.Add(new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                TextWrapping = TextWrapping.Wrap, MaxWidth = 640, Classes = { "muted" },
                Text = Fmt.Sentences(EditSessionsMsg.WorkingCopyInStateText(EditSessionsMsg.StateText(state), PathValue.Local(session.WorkingPath)),
                    session.LastCommitUtc is { } at ? EditSessionsMsg.LastCommittedText(at.ToLocalTime()) : null),
            });
            var buttons = new List<DialogButton> { new(DialogContractsMsg.Close, "close", IsCancel: true), new(EditSessionsMsg.DiscardEdit, "discard", IsDanger: true), new(EditSessionsMsg.SaveCopy, "copy") };
            if (session.StorageRootIdentity.Length != 0) buttons.Add(new DialogButton(EditSessionsMsg.ReviewRetainedCopies, "retained"));
            if (state is EditState.Unchanged or EditState.Modified) buttons.Add(new DialogButton(EditSessionsMsg.ReopenEditor, "reopen", IsDefault: state != EditState.Modified));
            if (state == EditState.Modified) buttons.Add(new DialogButton(EditSessionsMsg.Commit, "commit", IsDefault: true));
            var answer = await Dialogs.ShowCustomAsync(session.IsRemote ? EditSessionsMsg.ServerFileEditTitle : EditSessionsMsg.ArchiveEditTitle, body, buttons);
            CheckSessionAction();
            switch (answer as string)
            {
                case "commit": await CommitSessionAsync(session); break;
                case "reopen":
                    var now = await ReadEditStateAsync(session); CheckSessionAction();
                    if (now is EditState.Unchanged or EditState.Modified) OpenSessionEditor(session);
                    else Notify(EditSessionsMsg.StateAndEditKeptText(EditSessionsMsg.StateText(now)), true);
                    break;
                case "copy": await SaveSessionCopyAsync(session); break;
                case "retained": await ReviewSessionRetainedCopiesAsync(session); break;
                case "discard": await DiscardSessionAsync(session, state); break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { if (EditSessionsActive) Notify(EditSessionsMsg.CannotReviewEditText(ErrorText.ForPeople(ex)), true); }
    }

    private static ILegacyEditSource OpenLegacyAdoptionSource(string root, EditSessionRecord old, CancellationToken ct) =>
        OperatingSystem.IsWindows()
            ? FileCat.Platform.Windows.Archives.WindowsLegacyEditSource.Open(root, old, ct)
            : UnixLegacyEditSource.Open(root, old, ct);

    private async Task ReviewSessionRetainedCopiesAsync(EditSessionRecord session)
    {
        try
        {
            CheckSessionAction();
            var reviews = await MutationIoAsync(Services.EditSessions.Root,
                () => Services.EditSessions.ReviewRetainedCaptures(session), CheckSessionAction);
            CheckSessionAction();
            if (reviews.Count == 0) { Notify(EditSessionsMsg.NoRetainedCopiesText); return; }
            var items = reviews.Select(copy => new ChoiceItem(Path.GetFileName(copy.Directory),
                EditSessionsMsg.CopyStateText(copy.State))).ToList();
            var choice = await Dialogs.ChooseAsync(new ChoiceOptions(EditSessionsMsg.RetainedCopiesTitle, items)
            {
                Hint = EditSessionsMsg.RetainedCopiesHint,
            });
            CheckSessionAction();
            if (choice.Index < 0 || choice.Index >= reviews.Count) return;
            var selected = reviews[choice.Index];
            // A reason may now name what that folder holds, so it is shown as a name from the store is shown
            // everywhere else here: a file name is the archive's or the desktop's text, not FileCat's.
            var detail = Fmt.Lines(selected.Reason, EditSessionsMsg.RetainedFolderLineText(PathValue.Local(selected.Directory)),
                selected.Length is { } length ? EditSessionsMsg.VerifiedBytesLineText(length) : null,
                selected.Sha256 is { } digest ? EditSessionsMsg.Sha256LineText(digest) : null,
                selected.SavedCopy is { } saved ? EditSessionsMsg.SavedCopyLineText(PathValue.Local(saved.Destination)) : null,
                selected.SavedCopy is { } copyOutside ? EditSessionsMsg.SavedCopyStateText(copyOutside.State, copyOutside.Reason) : null);
            var actions = new List<DialogButton> { new(DialogContractsMsg.Close, "close", IsCancel: true, IsDefault: true),
                new(EditSessionsMsg.OpenRetainedFolder, "folder") };
            // Saving a copy out needs the folder as FileCat finished it: a stage of its own, or a name an interrupted
            // removal set aside, is refused by that save itself, so it is not offered. Removing the copy still is.
            if (selected.State == EditCaptureRecoveryState.Complete && selected.SavedCopy is null && !selected.Unfinished &&
                Services.EditSessions.SupportsRecoveredNativeCopy)
                actions.Add(new(EditSessionsMsg.SaveVerifiedCopy, "save"));
            // A copy that a saved copy refers to is that copy's recovery evidence; anything unverified stays for review.
            if (selected.State is EditCaptureRecoveryState.Complete or EditCaptureRecoveryState.Interrupted && selected.SavedCopy is null &&
                Services.EditSessions.SupportsRetainedCaptureRemoval)
                actions.Add(new(EditSessionsMsg.RemoveRetainedCopy, "remove"));
            var answer = await Dialogs.ShowCustomAsync(EditSessionsMsg.RetainedCopyTitle, new TextBlock
            {
                Text = detail, TextWrapping = TextWrapping.Wrap, MaxWidth = 640,
            }, actions);
            CheckSessionAction();
            if (answer as string == "folder") Services.Shell.Open(selected.Directory);
            else if (answer as string == "save") await SaveRecoveredSessionCopyAsync(session, selected);
            else if (answer as string == "remove") await RemoveRetainedSessionCopyAsync(session, selected);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        { if (EditSessionsActive) Notify(EditSessionsMsg.CopiesNotReviewedText(ErrorText.ForPeople(error)), true); }
    }

    private static LocalizedText? RemoveLegacyFolder(EditLegacyRemoval request, bool probe, CancellationToken ct) =>
        OperatingSystem.IsWindows()
            ? FileCat.Platform.Windows.Archives.WindowsLegacyEditRemoval.Remove(request, probe, ct)
            : UnixLegacyEditRemoval.Remove(request, probe, ct);

    /// <summary>
    /// Plan §12.1: the adopted copy becomes the edit and its original folder is removed, object by object, after FileCat
    /// checks it again. Anything changed or unexpected in the original folder is kept and named.
    /// </summary>
    private async Task RetireOriginalFolderAsync(EditSessionRecord session)
    {
        // The original edit must not commit (rewriting its record) while its folder is retired: both ids are held.
        string? original = session.LegacyAdoption?.SourceId;
        if (!EditSessionsActive || original is null) return;
        if (_sessionActions.Contains(original) || _sessionCommits.AnyForSession(original))
        {
            Notify(EditSessionsMsg.OriginalEditBusyText, true);
            return;
        }
        if (!_sessionActions.Add(session.Id)) return;
        _sessionActions.Add(original);
        try
        {
            if (!session.LegacyRetiring && !await Dialogs.ConfirmAsync(EditSessionsMsg.RetireTitle, EditSessionsMsg.RetireQuestion(session.DisplayName), EditSessionsMsg.Retire, danger: true))
                return;
            CheckSessionAction();
            var result = await OwnedMutationIoAsync(Services.EditSessions.Root,
                () => Services.EditSessions.RetireLegacyFolder(session, OpenLegacyAdoptionSource, RemoveLegacyFolder, check: CheckSessionAction),
                CheckSessionAction);
            if (!EditSessionsActive) return;
            if (result.Complete) Notify(EditSessionsMsg.OriginalFolderRemovedText);
            else Notify(result.Issue ?? EditSessionsMsg.OriginalFolderKeptText, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        { if (EditSessionsActive) Notify(EditSessionsMsg.OriginalFolderKeptWhyText(ErrorText.ForPeople(error)), true); }
        finally { _sessionActions.Remove(session.Id); _sessionActions.Remove(original); }
    }

    /// <summary>
    /// A retirement whose original folder could not be removed (the original working copy was saved again, its record
    /// replaced) can be stopped while the original edit is intact: the original is the edit again; nothing is removed.
    /// </summary>
    private async Task CancelRetirementAsync(EditSessionRecord session)
    {
        if (!EditSessionsActive || !_sessionActions.Add(session.Id)) return;
        try
        {
            if (!await Dialogs.ConfirmAsync(EditSessionsMsg.CancelRetirementTitle, EditSessionsMsg.CancelRetirementQuestion(session.DisplayName), EditSessionsMsg.UseOriginal))
                return;
            CheckSessionAction();
            await OwnedMutationIoAsync(Services.EditSessions.Root, () => Services.EditSessions.CancelLegacyRetirement(session), CheckSessionAction);
            if (EditSessionsActive) Notify(EditSessionsMsg.OriginalIsTheEditAgainText);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        { if (EditSessionsActive) Notify(EditSessionsMsg.RetirementContinuesText(ErrorText.ForPeople(error)), true); }
        finally { _sessionActions.Remove(session.Id); }
    }

    /// <summary>
    /// The review action for an interrupted copy (FileCat ended while it made the edit): FileCat reviews its folder again and
    /// removes exactly what the unfinished copy consists of. Anything else in the folder keeps it all.
    /// </summary>
    private async Task RemoveInterruptedCopyAsync(EditSessionRecord session)
    {
        if (!EditSessionsActive || !_sessionActions.Add(session.Id)) return;
        try
        {
            // A copy that never got as far as its name is named by its folder's id: it is then "this unfinished copy".
            if (!await Dialogs.ConfirmAsync(EditSessionsMsg.RemoveUnfinishedTitle, session.DisplayName == session.Id
                    ? EditSessionsMsg.RemoveThisUnfinishedCopyQuestion : EditSessionsMsg.RemoveUnfinishedCopyQuestion(session.DisplayName),
                DialogContractsMsg.Remove, danger: true))
                return;
            CheckSessionAction();
            var result = await OwnedMutationIoAsync(Services.EditSessions.Root,
                () => Services.EditSessions.RemoveInterruptedCopy(session, check: CheckSessionAction), CheckSessionAction);
            if (!EditSessionsActive) return;
            if (result.Complete) Notify(result.MayHaveRemovedFiles ? EditSessionsMsg.UnfinishedCopyRemovedText : EditSessionsMsg.UnfinishedCopyAlreadyGoneText);
            else Notify(result.Issue ?? EditSessionsMsg.UnfinishedCopyKeptText, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or
            System.ComponentModel.Win32Exception)
        { if (EditSessionsActive) Notify(EditSessionsMsg.UnfinishedCopyKeptWhyText(ErrorText.ForPeople(error)), true); }
        finally { _sessionActions.Remove(session.Id); }
    }

    /// <summary>
    /// The restart recovery action for one retained copy: FileCat reviews it again and removes only that copy. The edit,
    /// its working copy and its other retained copies stay.
    /// </summary>
    private async Task RemoveRetainedSessionCopyAsync(EditSessionRecord session, EditCaptureRecovery selected)
    {
        if (!EditSessionsActive || !_sessionActions.Add(session.Id)) return;
        try
        {
            if (!await Dialogs.ConfirmAsync(EditSessionsMsg.RemoveRetainedTitle, selected.State == EditCaptureRecoveryState.Complete
                    ? EditSessionsMsg.RemoveVerifiedCopyQuestion(session.DisplayName) : EditSessionsMsg.RemoveInterruptedCopyQuestion(session.DisplayName),
                DialogContractsMsg.Remove, danger: true))
                return;
            CheckSessionAction();
            var result = await OwnedMutationIoAsync(Services.EditSessions.Root,
                () => Services.EditSessions.RemoveRetainedCapture(session, selected.Directory, check: CheckSessionAction), CheckSessionAction);
            if (!EditSessionsActive) return;
            if (result.Complete) Notify(EditSessionsMsg.RetainedCopyRemovedText);
            else Notify(result.Issue ?? EditSessionsMsg.RetainedCopyKeptText, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        { if (EditSessionsActive) Notify(EditSessionsMsg.RetainedCopyKeptWhyText(ErrorText.ForPeople(error)), true); }
        finally { _sessionActions.Remove(session.Id); }
    }

    private async Task SaveRecoveredSessionCopyAsync(EditSessionRecord session, EditCaptureRecovery selected)
    {
        if (selected.State != EditCaptureRecoveryState.Complete || selected.SavedCopy is not null ||
            !EditSessionsActive || View.TopLevel is not { } top || !_sessionCopyActions.Add(session.Id)) return;
        try
        {
            CheckSessionAction();
            using var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = EditSessionsMsg.SaveVerifiedTitle,
                SuggestedFileName = Path.GetFileName(session.WorkingPath),
            });
            CheckSessionAction();
            string? destination = file?.TryGetLocalPath();
            if (destination is null) return;
            destination = Path.GetFullPath(destination);
            // Publication may succeed just before shutdown/navigation. Retain the running IO owner and return its
            // outcome without a post-publication action check, so the result is always disposed and reported.
            var location = Location.FileSystem(destination);
            var result = await Services.Io.RunOwned(Services.Providers.For(location).GetDeviceKey(location), IoPriority.Normal,
                _ =>
                {
                    CheckSessionAction();
                    using var owner = Services.Jobs.BeginDirectMutation();
                    var saved = Services.EditSessions.SaveRecoveredNativeCopy(session, selected.Directory, destination,
                        check: CheckSessionAction);
                    var published = saved.Published;
                    var issue = saved.Issue;
                    bool recorded = saved.OutcomeRecorded;
                    try { saved.Dispose(); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    { issue = issue is null ? error : new AggregateException(issue, error); }
                    return (published, issue, recorded);
                });
            var (published, issue, recorded) = result;
            if (!EditSessionsActive) return;
            if (published is not null)
            {
                if (issue is null && recorded)
                    Notify(EditSessionsMsg.VerifiedCopySavedText(PathValue.Local(destination)));
                else Notify(EditSessionsMsg.PublishedCopyNeedsReviewText(PathValue.Local(destination),
                    issue is null ? EditSessionsMsg.FinalReceiptMissingText : ErrorText.ForPeople(issue)), true);
            }
            else Notify(EditSessionsMsg.SavedCopyOutcomeNeedsReviewText(PathValue.Local(destination),
                issue is null ? EditSessionsMsg.PublicationNotConfirmedText : ErrorText.ForPeople(issue)), true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException)
        { if (EditSessionsActive) Notify(EditSessionsMsg.RetainedCopyNotSavedText(ErrorText.ForPeople(error)), true); }
        finally { _sessionCopyActions.Remove(session.Id); }
    }

    private async Task CommitSessionAsync(EditSessionRecord session)
    {
        if (!session.IsSupported) { await ShowSessionAsync(session); return; }
        if (session.LegacyAdoption is not null) { await ShowSessionAsync(session); return; }
        if (!EditSessionsActive || !_sessionActions.Add(session.Id)) return;
        var origin = ActiveTab;
        try
        {
            if (session.IsNativeArchive) await CommitNativeArchiveSessionAsync(session, origin);
            else if (session.IsRemote) await CommitRemoteAsync(session, origin);
            else await CommitArchiveSessionAsync(session, origin);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            if (EditSessionsActive) Notify(EditSessionsMsg.CannotCommitText(ErrorText.ForPeople(ex)), true);
        }
        finally
        {
            if (!_sessionCommits.AnyForSession(session.Id)) _sessionActions.Remove(session.Id);
        }
    }

    private void CheckSessionAction() { if (!EditSessionsActive) throw new OperationCanceledException(); }

    private async Task<EditCommitCopy> PrepareEditCommitAsync(EditSessionRecord session)
    {
        CheckSessionAction(); var local = Location.FileSystem(session.WorkingPath);
        var copy = await Services.Io.Run(Services.Providers.For(local).GetDeviceKey(local), IoPriority.Normal, _ =>
        {
            // The capture's copy of a large member asks this between its reads, so a shutdown is not held up by one:
            // what it leaves is charged, listed as a retained copy and removable, instead of blocking the close.
            CheckSessionAction();
            return Services.EditSessions.PrepareCommit(session, Services.Paths.TempDirectory, check: CheckSessionAction);
        }); // Own active synchronous work until it returns, even during shutdown.
        if (!EditSessionsActive) { copy.Dispose(); throw new OperationCanceledException(); }
        return copy;
    }

    private void SubmitEditCommit(EditSessionRecord session, EditCommitCopy copy, JobRequest request, TabViewModel? origin)
    {
        Job? registered = null;
        try
        {
            TraceEditCommit("submit-start");
            CheckSessionAction(); _ = Operations; // Register the finish observer before a fast job can return.
            var job = Services.Jobs.SubmitWithRegistration(request, admitted =>
            {
                registered = admitted;
                _sessionCommits.Register(admitted, session, copy);
                TraceEditCommit($"owner-registered:{admitted.ShortId}:{admitted.State}");
            });
            if (origin is not null) Track(job, origin);
        }
        catch
        {
            if (registered is not null) _sessionCommits.AbandonRegistration(registered);
            TraceEditCommit("submit-error"); copy.Dispose(); throw;
        }
    }

    private async Task CommitArchiveSessionAsync(EditSessionRecord session, TabViewModel? origin)
    {
        var review = await MutationIoAsync(session.ArchivePath, () => Services.EditSessions.ReviewCommit(session), CheckSessionAction);
        switch (review.Check)
        {
            case CommitCheck.ArchiveProtectedByEfs:
                Notify(ArchiveOuterEfs.UpdateUnavailable, true);
                return;
            case CommitCheck.ArchiveMissing:
                if (await Dialogs.ConfirmAsync(EditSessionsMsg.ArchiveNotFoundTitle, EditSessionsMsg.ArchiveNotFoundQuestion(PathValue.Local(session.ArchivePath)), EditSessionsMsg.SaveCopy))
                    await SaveSessionCopyAsync(session);
                return;
            case CommitCheck.ArchiveChanged:
                if (!await Dialogs.ConfirmAsync(EditSessionsMsg.ArchiveChangedTitle,
                        EditSessionsMsg.ArchiveChangedQuestion(Path.GetFileName(session.ArchivePath), new PathValue(session.MemberPath, PathSyntax.Slash)),
                        EditSessionsMsg.CommitIntoCurrentArchive))
                    return;
                CheckSessionAction();
                break;
            case CommitCheck.MemberChanged:
                var answer = await Dialogs.ShowCustomAsync(EditSessionsMsg.EditConflictTitle,
                    new TextBlock
                    {
                        HorizontalAlignment = HorizontalAlignment.Left,
                        TextWrapping = TextWrapping.Wrap, MaxWidth = 640,
                        Text = EditSessionsMsg.MemberChangedQuestion(new PathValue(session.MemberPath, PathSyntax.Slash), Path.GetFileName(session.ArchivePath)),
                    },
                    [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(EditSessionsMsg.OverwriteTheirChange, "overwrite", IsDanger: true),
                     new DialogButton(EditSessionsMsg.SaveMyCopy, "copy", IsDefault: true)]);
                if (answer as string == "copy") await SaveSessionCopyAsync(session);
                if (answer as string != "overwrite") return;
                CheckSessionAction();
                break;
        }
        CheckSessionAction();
        using var owner = Services.Jobs.BeginDirectMutation();
        var copy = await PrepareEditCommitAsync(session);
        SubmitEditCommit(session, copy, new JobRequest
        {
            Kind = JobKind.ArchiveUpdate,
            Archive = Services.EditSessions.CommitPlan(session, review, copy),
            Description = EditSessionsMsg.CommitMemberText(Path.GetFileName(session.MemberPath), Path.GetFileName(session.ArchivePath)),
            IsEditSessionCommit = true,
        }, origin);
    }

    /// <summary>
    /// Commits to the server: the file must still be the version the edit started from (checked now, and again by the
    /// job just before it replaces the file). A changed or missing file asks first and never overwrites silently.
    /// </summary>
    private async Task CommitRemoteAsync(EditSessionRecord session, TabViewModel? origin)
    {
        if (Services.FindRemoteProfile(session.ProfileId) is not { } profile)
        {
            if (await Dialogs.ConfirmAsync(EditSessionsMsg.ConnectionNotFoundTitle, EditSessionsMsg.ConnectionRemovedQuestion(session.ServerDisplay), EditSessionsMsg.SaveCopy))
                await SaveSessionCopyAsync(session);
            return;
        }
        var folder = SftpProvider.At(profile, RemotePath.Parent(session.RemotePath) ?? "/");
        (ContentRevision? Revision, string? Sha256) now;
        try
        {
            CheckSessionAction();
            now = await Services.Io.Run(Services.Providers.For(folder).GetDeviceKey(folder), IoPriority.Normal, ct =>
            { CheckSessionAction(); return RemoteRevisionAndHash(folder, session.RemotePath, ct); });
            CheckSessionAction();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (EditSessionsActive) Notify(EditSessionsMsg.CannotReachServerText(profile.Display, ErrorText.ForPeople(ex)), true);
            return;
        }
        ContentRevision? expected = session.RemoteBaseline;
        string? expectedSha256 = session.BaseSha256;
        bool recreateMissing = false;
        var check = EditSessionStore.CheckRemote(session, now.Revision);
        if (check == CommitCheck.Ready && !string.Equals(now.Sha256, session.BaseSha256, StringComparison.OrdinalIgnoreCase))
            check = CommitCheck.MemberChanged;
        switch (check)
        {
            case CommitCheck.ArchiveMissing:
                var gone = await Dialogs.ShowCustomAsync(EditSessionsMsg.FileNotOnServerTitle,
                    new TextBlock { HorizontalAlignment = HorizontalAlignment.Left, TextWrapping = TextWrapping.Wrap, MaxWidth = 640, Text = EditSessionsMsg.FileGoneFromServer(new PathValue(session.RemotePath, PathSyntax.Slash), profile.Display) },
                    [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(EditSessionsMsg.SaveMyCopy, "copy"), new DialogButton(EditSessionsMsg.CreateItAgain, "create", IsDefault: true)]);
                if (gone as string == "copy") await SaveSessionCopyAsync(session);
                if (gone as string != "create") return;
                expected = null;
                expectedSha256 = null;
                recreateMissing = true;
                break;
            case CommitCheck.MemberChanged:
                var answer = await Dialogs.ShowCustomAsync(EditSessionsMsg.EditConflictTitle,
                    new TextBlock
                    {
                        HorizontalAlignment = HorizontalAlignment.Left,
                        TextWrapping = TextWrapping.Wrap, MaxWidth = 640,
                        Text = EditSessionsMsg.RemoteFileChanged(new PathValue(session.RemotePath, PathSyntax.Slash), profile.Display),
                    },
                    [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(EditSessionsMsg.OverwriteTheirChange, "overwrite", IsDanger: true),
                     new DialogButton(EditSessionsMsg.SaveMyCopy, "copy", IsDefault: true)]);
                if (answer as string == "copy") await SaveSessionCopyAsync(session);
                if (answer as string != "overwrite") return;
                expected = now.Revision;
                expectedSha256 = now.Sha256;
                break;
        }
        CheckSessionAction();
        using var owner = Services.Jobs.BeginDirectMutation();
        var copy = await PrepareEditCommitAsync(session);
        SubmitEditCommit(session, copy,
            Services.EditSessions.RemoteCommitRequest(session, copy, folder, expected, expectedSha256, profile.Display,
                recreateMissing), origin);
    }

    /// <summary>Read the current ordinary server file and its bytes before a conflict decision or commit acknowledgment.</summary>
    private (ContentRevision? Revision, string? Sha256) RemoteRevisionAndHash(Location folder, string path, CancellationToken ct)
    {
        return RemoteEditRevision.Read(Services.SftpProvider, folder, path, ct, CheckSessionAction);
    }

    private void OnEditCommitFinished(Job job)
    {
        if (!_sessionCommits.TryBeginFinish(job, job.State, out var commit))
        {
            if (!_sessionCommits.Contains(job) && job.Request.IsEditSessionCommit)
                TraceEditCommit($"completion-without-owner:{job.ShortId}:{job.State}");
            return;
        }
        TraceEditCommit($"completion-observed:{job.ShortId}:{job.State}");
        _ = FinishEditCommitAsync(job, commit!);
    }

    private async Task FinishEditCommitAsync(Job job, SessionCommit commit)
    {
        var session = commit.Session;
        try
        {
            CheckSessionAction();
            if (!EditCommitCustody<Job, EditCommitCopy, ArchiveJobPassword>.CanAcknowledge(
                    session, job.State, job.ArchiveEditPublication is not null))
            {
                Notify(job.ArchiveEditPublication is not null
                    ? EditSessionsMsg.PublicationNotAcknowledgedText(session.DisplayName) : EditSessionsMsg.CommitNotConfirmedText(session.DisplayName), true);
                return;
            }
            if (session.IsNativeArchive) await AcknowledgeNativeArchiveEditAsync(job, commit);
            else if (session.IsRemote)
            {
                var folder = job.Request.Destination!;
                TraceEditCommit("remote-revision-start");
                var saved = await Services.Io.Run(Services.Providers.For(folder).GetDeviceKey(folder), IoPriority.Normal, ct =>
                { CheckSessionAction(); return RemoteRevisionAndHash(folder, session.RemotePath, ct); });
                TraceEditCommit($"remote-revision-read:{saved.Revision?.Length}");
                CheckSessionAction();
                if (saved.Revision is not { } r || r.Length != commit.Copy.Length ||
                    !string.Equals(saved.Sha256, commit.Copy.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw Fault.New<IOException>(EditSessionsMsg.CommittedFileDiffersText);
                TraceEditCommit("baseline-save-start");
                await OwnedMutationIoAsync(session.WorkingPath, () => Services.EditSessions.CommittedRemote(session, commit.Copy.Sha256, r), CheckSessionAction);
                TraceEditCommit("baseline-saved");
            }
            else
                await OwnedMutationIoAsync(session.ArchivePath, () => Services.EditSessions.Committed(session, commit.Copy), CheckSessionAction);
            CheckSessionAction();
            _announcedEdits.Remove(session.Id);
            Notify(EditSessionsMsg.CommittedText(session.DisplayName, session.DisplayTarget));
        }
        catch (OperationCanceledException)
        {
            TraceEditCommit($"ack-canceled:active={EditSessionsActive}");
            // Plan §12.2: the commit itself happened; say so, and that its new state was not confirmed (never silent).
            bool committed = EditCommitCustody<Job, EditCommitCopy, ArchiveJobPassword>.CanAcknowledge(
                session, job.State, job.ArchiveEditPublication is not null);
            if (EditSessionsActive && committed)
                Notify(EditSessionsMsg.CommittedCheckCanceledText(session.DisplayName, session.DisplayTarget), true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            TraceEditCommit($"ack-error:{ex.GetType().Name}");
            if (EditSessionsActive) Notify(EditSessionsMsg.SessionNotUpdatedText(ErrorText.ForPeople(ex)), true);
        }
        finally
        {
            // JobFinished is delivered only after the executor and journal have returned. Failed/canceled jobs
            // release their snapshots too. Shutdown can suppress acknowledgment, never snapshot ownership.
            try
            {
                try { await Task.Run(() =>
                {
                    using var owner = Services.Jobs.BeginDirectMutation();
                    commit.Release(job.State);
                }); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { if (EditSessionsActive) Notify(EditSessionsMsg.CommitCopyNotRemovedText(ErrorText.ForPeople(ex)), true); }
            }
            finally
            {
                if (commit.IsReleased)
                {
                    _sessionCommits.CompleteFinish(job, job.State);
                    _sessionActions.Remove(session.Id);
                }
                else if (EditSessionsActive)
                    Notify(EditSessionsMsg.CommitSnapshotKeptText, true);
            }
        }
    }

    private async Task SaveSessionCopyAsync(EditSessionRecord session)
    {
        // A conflict dialog can call this while its commit owner is held; copies have their own one-per-session owner.
        if (!EditSessionsActive || View.TopLevel is not { } top || !_sessionCopyActions.Add(session.Id)) return;
        EditCommitCopy? copy = null;
        AccountMutationCoordinator.Lease? mutationOwner = null;
        try
        {
            CheckSessionAction();
            using var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = EditSessionsMsg.SaveCopyTitle,
                SuggestedFileName = Path.GetFileName(session.WorkingPath),
            });
            CheckSessionAction();
            string? path = file?.TryGetLocalPath();
            if (path is null) return;
            path = Path.GetFullPath(path);
            if (Core.FileSystem.PathUtil.SafetyComparer.Equals(path, Path.GetFullPath(session.WorkingPath)))
            { Notify(EditSessionsMsg.ChooseAnotherDestinationText, true); return; }

            mutationOwner = Services.Jobs.BeginDirectMutation();
            var local = Location.FileSystem(session.WorkingPath); var provider = Services.Providers.For(local);
            copy = await Services.Io.Run(provider.GetDeviceKey(local), IoPriority.Normal,
                _ => Services.EditSessions.CaptureSaveCopy(session, Services.Paths.TempDirectory, provider, CheckSessionAction));
            // Do not pass scheduler cancellation: an active source/copy keeps its owner until the call returns.
            CheckSessionAction();
            mutationOwner?.Verify();
            var lost = await MutationIoAsync(path,
                () =>
                {
                    mutationOwner?.Verify();
                    return EditSessionStore.PublishSaveCopy(copy, path, Services.Platform.FileOperations, CheckSessionAction,
                        replaceExisting: session.ArchiveFormat != ArchiveWriteFormat.Cab);
                }, CheckSessionAction);
            CheckSessionAction();
            Notify(Fmt.Sentences(EditSessionsMsg.SavedCopyToText(PathValue.Local(path)), lost,
                session.ArchiveFormat == ArchiveWriteFormat.Cab ? EditSessionsMsg.CabinetNotChangedText : null), lost is not null);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            if (EditSessionsActive) Notify(session.ArchiveFormat == ArchiveWriteFormat.Cab && SaysHowToSave(ex)
                ? ErrorText.ForPeople(ex) : EditSessionsMsg.CannotSaveCopyText(ErrorText.ForPeople(ex)), true);
        }
        finally
        {
            try
            {
                try { if (copy is not null) await Task.Run(() => { mutationOwner?.Verify(); copy.Dispose(); }); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { if (EditSessionsActive) Notify(EditSessionsMsg.SaveCopyNotRemovedText(ErrorText.ForPeople(ex)), true); }
            }
            finally { mutationOwner?.Dispose(); _sessionCopyActions.Remove(session.Id); }
        }
    }

    private async Task DiscardSessionAsync(EditSessionRecord session, EditState state)
    {
        if (!EditSessionsActive || !_sessionActions.Add(session.Id)) return;
        try
        {
            var reviewed = await ReadEditReviewAsync(session);
            state = reviewed.State;
            var draft = new EditDiscardReview(session, reviewed);
            if (!draft.CanConfirm) { Notify(EditSessionsMsg.WorkingCopyNotReadableText, true); return; }
            if (!await Dialogs.ConfirmAsync(EditSessionsMsg.DiscardTitle, Fmt.Sentences(
                    state == EditState.Modified ? EditSessionsMsg.DiscardChangesQuestionText(session.DisplayName, session.DisplayTarget)
                        : EditSessionsMsg.CloseEditQuestionText(session.DisplayName),
                    session.StorageRootIdentity.Length == 0 ? null : EditSessionsMsg.TemporaryCopiesDeletedTooText),
                DialogContractsMsg.Discard, danger: state == EditState.Modified || session.StorageRootIdentity.Length != 0))
                return;
            CheckSessionAction();
            EditDiscardResult? result = await OwnedMutationIoAsync(session.WorkingPath, () =>
            {
                // Recheck after device admission, without another queued gap between review and deletion.
                var local = Location.FileSystem(session.WorkingPath);
                return draft.Execute(Services.EditSessions, Services.Providers.For(local), CheckSessionAction);
            }, CheckSessionAction);
            if (result is null)
            {
                Notify(EditSessionsMsg.ChangedDuringDiscardText, true);
                return;
            }
            if (result is not { Complete: true })
            {
                if (EditSessionsActive) Notify(result?.Issue ?? EditSessionsMsg.DiscardDidNotFinishText, true);
                return;
            }
            Unwatch(session.Id);
            Notify(EditSessionsMsg.EditDiscardedText);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // A refusal already says what FileCat will not do and what it keeps; only a failed deletion suggests the
            // editor. Both carry a path from FileCat's own folder, which holds the member's name, so both are sanitized.
            if (EditSessionsActive)
                Notify(ex is NotSupportedException ? ErrorText.ForPeople(ex) : EditSessionsMsg.WorkingCopyNotDeletedText(ErrorText.ForPeople(ex)), true);
        }
        finally { _sessionActions.Remove(session.Id); }
    }
}
