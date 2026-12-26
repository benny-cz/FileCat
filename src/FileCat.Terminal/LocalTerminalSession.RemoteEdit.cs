using FileCat.Core.Commands;
using System.Collections.Concurrent;
using FileCat.Core.Content;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Edits;
using FileCat.Remote.Sftp;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private enum RemoteEditStage { Preparing, Ready, ReadingWorking, ReadingServer, ConfirmCommit, Capturing, Committing, SaveCopy, SavingCopy, ConfirmDiscard, Discarding, Failed }

    private sealed class RemoteEditScreen(Location folder, ItemRef? item, string path)
    {
        internal Location Folder = folder;
        internal ItemRef? Item = item;
        internal string Path = path;
        internal CancellationTokenSource Stop = new();
        internal Task? Pending;
        internal List<Task> Tasks = [];
        internal volatile bool Closed;
        internal RemoteEditStage Stage = RemoteEditStage.Preparing;
        internal EditSessionRecord? Session;
        internal EditWorkingReview? Working;
        internal ContentRevision? ServerRevision;
        internal string? ServerSha256;
        internal CommitCheck ServerCheck;
        internal bool EditorOpen;
        internal readonly PageMessage Message = new();
        /// <summary>The page's message as raw text; <see cref="Message"/> also takes evidence, and escapes it once (H-17).</summary>
        internal LocalizedText? Problem { get => Message.Text; set => Message.Text = value; }
    }

    private RemoteEditScreen? _remoteEdit;
    private EditSessionStore? _editStore;
    private readonly object _editStoreGate = new();
    private readonly object _remoteCommitGate = new();
    private readonly EditCommitCustody<Job, EditCommitCopy, IDisposable> _remoteCommits = new();
    private readonly List<Task> _remoteAcknowledgments = [];
    private readonly ConcurrentDictionary<Task, byte> _remoteEditTasks = new();

    private bool RemoteEditWorkActive
    {
        get
        {
            if (!_remoteEditTasks.IsEmpty) return true;
            lock (_remoteCommitGate) return _remoteAcknowledgments.Any(task => !task.IsCompleted);
        }
    }

    private void TrackBackgroundEditTask(Task task)
    {
        _remoteEditTasks.TryAdd(task, 0);
        _ = task.ContinueWith(finished =>
        {
            _remoteEditTasks.TryRemove(finished, out _);
            if (Volatile.Read(ref _exitWhenIdle)) _owner.TryPost(Update);
        },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void TrackRemoteEditTask(RemoteEditScreen screen, Task task)
    {
        screen.Pending = task;
        screen.Tasks.Add(task);
        TrackBackgroundEditTask(task);
    }

    private EditSessionStore EditStore()
    {
        lock (_editStoreGate)
        {
            if (_editStore is not null) return _editStore;
            if (_paths is WindowsTerminalPaths windows)
                return _editStore = windows.CreateEditStore(_jobs.FileOperations);
            string state = Path.GetDirectoryName(_paths.Journals) ?? throw Fault.New<IOException>(RemoteMsg.NoPrivateEditStateDirectoryExistsText);
            return _editStore = EditSessionStore.OpenProductionUnix(Path.Join(state, "edit-sessions"),
                Path.Join(state, "edit-sessions-native"), _jobs.FileOperations);
        }
    }

    private void OpenRemoteEdit()
    {
        if (_remote is null || Active.Location is not { Scheme: Schemes.Sftp } folder ||
            !Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.File ||
            entry.Has(EntryFlags.Link | EntryFlags.Unavailable) || Active.Provider is not SftpProvider provider ||
            !_remote.Owns(folder))
        { _status = RemoteMsg.FocusAvailableOrdinaryServerFileF4Text(); return; }
        if (!CanHandOff(out var refusal)) { _status = refusal; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = RemoteMsg.WaitCompleteServerListingThenReviewText(); return; }
        var item = provider.GetItemRef(folder, entry);
        string path = provider.PathOf(item);
        CloseRemoteEdit();
        var screen = _remoteEdit = new RemoteEditScreen(folder, item, path);
        _page = Page.RemoteEdit;
        TrackRemoteEditTask(screen, PrepareRemoteEditAsync(screen, provider));
    }

    private async Task PrepareRemoteEditAsync(RemoteEditScreen screen, SftpProvider provider)
    {
        LocalizedText? kept = null;
        LocalizedText list = PanelKeyText(new KeyChord("E", KeyMods.None));
        try
        {
            using var read = ProviderReadLease.Capture(_providers, [screen.Folder]);
            var failure = RemoteEditCreationFailureForTests;
            var prepared = await _io.RunOwned(provider.GetDeviceKey(screen.Folder), IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                var store = EditStore();
                string id = screen.Folder.Session ?? throw Fault.New<IOException>(RemoteMsg.ServerConnectionLostText);
                try
                {
                    return EditSessionPreparation.Prepare(provider,
                        () => store.FindRemote(id, screen.Path),
                        (checkedProvider, stop) =>
                        {
                            if (failure?.Invoke() is { } failed) throw failed;
                            var selected = screen.Item ?? throw Fault.New<IOException>(RemoteMsg.SelectedServerFileLostText);
                            if (!provider.MatchesSelectedSources([selected], stop))
                                throw Fault.New<IOException>(RemoteMsg.ServerFileChangedSinceItsListingText());
                            // l10n: technical (stored with the edit in place of the server's name)
                            const string nameless = "server";
                            return store.CreateRemoteFrom(id, _remote?.Connections.Profile(id)?.Display ?? nameless, screen.Path,
                                checkedProvider, selected, provider.GetOriginMark(screen.Folder), stop);
                        },
                        () => _jobs.BeginDirectMutation(), ct.ThrowIfCancellationRequested, ct);
                }
                catch (Exception error) when (RetainedEditEvidence(error, list) is { } retained)
                { kept = retained; throw; }
            }, screen.Stop.Token).ConfigureAwait(false);
            if (prepared.Created)
            {
                _owner.TryPost(() =>
                {
                    if (!RemoteEditCurrent(screen)) return;
                    screen.Session = prepared.Session;
                    screen.Working = new EditWorkingReview(EditState.Unchanged, prepared.Session.BaseSha256);
                    screen.Stage = RemoteEditStage.Ready;
                    screen.Problem = RemoteMsg.PrivateCopyRetainedEnterOpensYourText();
                    Changed?.Invoke();
                });
            }
            else
            {
                _owner.TryPost(() =>
                {
                    if (!RemoteEditCurrent(screen)) return;
                    screen.Session = prepared.Session;
                    ReadRemoteEditWorking(screen);
                });
            }
        }
        catch (OperationCanceledException)
        {
            if (kept is not null)
                _owner.TryPost(() => { if (!_disposed) { _status = kept; Changed?.Invoke(); } });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException)
        {
            // What was kept, and where, in the terminal's words; the page's message area wraps it whole (M-74).
            var retained = kept ?? RetainedEditEvidence(error, list);
            _owner.TryPost(() =>
            {
                if (!RemoteEditCurrent(screen))
                {
                    if (!_disposed && retained is not null) { _status = retained; Changed?.Invoke(); }
                    return;
                }
                screen.Problem = Fmt.Sentences(ErrorText.ForPeople(error), retained);
                screen.Stage = RemoteEditStage.Failed;
                Changed?.Invoke();
            });
        }
    }

    /// <summary>
    /// What a failed edit creation kept, as evidence in the terminal's own words (M-74): the kept folder as path evidence,
    /// and E (<paramref name="list"/>) as the way to it, where the shared message named the desktop's "File → Edit sessions".
    /// Null when nothing was kept.
    /// </summary>
    internal static LocalizedText? RetainedEditEvidence(Exception error, LocalizedText list) =>
        RetainedEditCreation.Of(error) is { } kept
            ? Fmt.Sentences(TerminalEvidence.WithPath(kept.Note, kept.Folder), RemoteMsg.KeptEditWayText(kept.Kind, list)) : null;

    private bool RemoteEditCurrent(RemoteEditScreen screen) =>
        !_disposed && !screen.Closed && ReferenceEquals(_remoteEdit, screen) && _remote?.Owns(screen.Folder) == true;

    private void ReadRemoteEditWorking(RemoteEditScreen screen)
    {
        if (!RemoteEditCurrent(screen) || screen.Session is not { } record) return;
        screen.Stage = RemoteEditStage.ReadingWorking;
        screen.Problem = null;
        TrackRemoteEditTask(screen, ReadRemoteEditWorkingAsync(screen, record));
    }

    private async Task ReadRemoteEditWorkingAsync(RemoteEditScreen screen, EditSessionRecord record)
    {
        try
        {
            var local = Location.FileSystem(record.WorkingPath);
            var review = await _io.RunOwned(_providers.For(local).GetDeviceKey(local), IoPriority.Interactive, ct =>
                EditStore().ReviewWorking(record, _providers.For(local), ct.ThrowIfCancellationRequested),
                screen.Stop.Token).ConfigureAwait(false);
            _owner.TryPost(() =>
            {
                if (!RemoteEditCurrent(screen)) return;
                screen.Working = review;
                screen.Stage = RemoteEditStage.Ready;
                screen.Problem = review.State switch
                {
                    EditState.Modified => RemoteMsg.WorkingCopyDiffersFromItsServerText(),
                    EditState.Missing => RemoteMsg.WorkingCopyMissingThisRetainedSessionText,
                    EditState.Unavailable => RemoteMsg.WorkingCopyUnavailableNowCloseEditorText(),
                    _ => RemoteMsg.NoUncommittedChangesEnterOpensEditorText(),
                };
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            _owner.TryPost(() =>
            {
                if (!RemoteEditCurrent(screen)) return;
                screen.Stage = RemoteEditStage.Failed;
                screen.Problem = Fmt.Sentences(ErrorText.ForPeople(error), ArchivesMsg.PrivateEditKeptText);
                Changed?.Invoke();
            });
        }
    }

    private void StartRemoteEditor(RemoteEditScreen screen)
    {
        if (!RemoteEditCurrent(screen) || screen.Session is not { } record || screen.Stage != RemoteEditStage.Ready) return;
        if (!CanHandOff(out var refusal)) { screen.Problem = refusal; return; }
        if (TerminalHandoff.EditorCommand(out var problem) is not { } editor)
        { screen.Problem = problem; return; }
        if (screen.Working?.State is EditState.Missing or EditState.Unavailable)
        { screen.Problem = RemoteMsg.RetainedWorkingFileUnavailableReopenF4Text(); return; }
        screen.EditorOpen = true;
        _handoff = new TerminalHandoff(editor.Executable, [.. editor.Arguments, record.WorkingPath],
            Path.GetDirectoryName(record.WorkingPath)!,
            RemoteMsg.FilecatTuiPrivateEditNameFromText(TerminalEvidence.Name(record.DisplayName), TerminalEvidence.Path(record.ServerDisplay, TerminalText.PathStyle.Unix)),
            record.WorkingPath, null);
        HandoffRequested?.Invoke();
    }

    private void AfterRemoteEditor(TerminalHandoff handoff)
    {
        if (_remoteEdit is not { EditorOpen: true, Session: { } session } screen ||
            handoff.EditedPath != session.WorkingPath) return;
        screen.EditorOpen = false;
        ReadRemoteEditWorking(screen);
    }

    private void BeginRemoteCommitReview(RemoteEditScreen screen)
    {
        if (!RemoteEditCurrent(screen) || screen.Session is not { } record ||
            screen.Working?.State != EditState.Modified || screen.Stage != RemoteEditStage.Ready) return;
        screen.Stage = RemoteEditStage.ReadingServer;
        screen.Problem = null;
        TrackRemoteEditTask(screen, ReviewRemoteEditServerAsync(screen, record));
    }

    private async Task ReviewRemoteEditServerAsync(RemoteEditScreen screen, EditSessionRecord record)
    {
        try
        {
            using var read = ProviderReadLease.Capture(_providers, [screen.Folder]);
            var now = await _io.RunOwned(_remote!.Provider.GetDeviceKey(screen.Folder), IoPriority.Interactive,
                ct => RemoteEditRevision.Read(_remote.Provider, screen.Folder, record.RemotePath, ct),
                screen.Stop.Token).ConfigureAwait(false);
            _owner.TryPost(() =>
            {
                if (!RemoteEditCurrent(screen)) return;
                screen.ServerRevision = now.Revision;
                screen.ServerSha256 = now.Sha256;
                screen.ServerCheck = EditSessionStore.CheckRemote(record, now.Revision);
                if (screen.ServerCheck == CommitCheck.Ready &&
                    !string.Equals(now.Sha256, record.BaseSha256, StringComparison.OrdinalIgnoreCase))
                    screen.ServerCheck = CommitCheck.MemberChanged;
                screen.Stage = RemoteEditStage.ConfirmCommit;
                // The commit review's own field, also when Help or a server question covers it (H-07). Enter began this
                // review, and Enter commits it, so its Enter asks first (C-01).
                FieldOf(Page.RemoteEdit)?.Set("", 32);
                AskFirst(Page.RemoteEdit);
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            _owner.TryPost(() =>
            {
                if (!RemoteEditCurrent(screen)) return;
                screen.Stage = RemoteEditStage.Ready;
                screen.Problem = RemoteMsg.CannotReviewServerBytesText(ErrorText.ForPeople(error));
                Changed?.Invoke();
            });
        }
    }

    private void RemoteEditKey(FileCat.Core.Commands.KeyChord key, string? text)
    {
        if (_remoteEdit is not { } screen) return;
        if (key == new FileCat.Core.Commands.KeyChord("F12", FileCat.Core.Commands.KeyMods.None))
        {
            if (screen.Stage is RemoteEditStage.SavingCopy or RemoteEditStage.Discarding)
            { screen.Problem = RemoteMsg.WaitThisPrivateFileOperationToText; return; }
            CloseRemoteEdit(); OpenOperations(); return;
        }
        if (key == new FileCat.Core.Commands.KeyChord("Escape", FileCat.Core.Commands.KeyMods.None))
        {
            if (screen.Stage is RemoteEditStage.SavingCopy or RemoteEditStage.Discarding)
            { screen.Problem = RemoteMsg.WaitThisPrivateFileOperationToText; return; }
            if (screen.Stage == RemoteEditStage.Committing)
            {
                CloseRemoteEdit();
                _status = RemoteMsg.CommitJobContinuesOperationsF12ItsText();
                return;
            }
            if (screen.Stage is RemoteEditStage.ConfirmCommit or RemoteEditStage.ConfirmDiscard or RemoteEditStage.SaveCopy)
            { screen.Stage = RemoteEditStage.Ready; _field.Set(""); return; }
            // Leaving while the commit is sealed: a job submitted meanwhile is announced (L-62), and none is submitted after.
            if (screen.Stage == RemoteEditStage.Capturing)
            {
                CloseRemoteEdit();
                _status = RemoteMsg.LeftCommitReviewWhileItSealedText();
                return;
            }
            CloseRemoteEdit(); return;
        }
        // F3 shows the page's whole message, which its area may cut (M-74, as M-53 does on the archive pages).
        if (key == new FileCat.Core.Commands.KeyChord("F3", FileCat.Core.Commands.KeyMods.None) &&
            screen.Message.Shown is { } message)
        { OpenFullMessage(RemoteMsg.PrivateServerEditText, message); return; }
        if (screen.Stage == RemoteEditStage.Ready)
        {
            if (key.Mods != FileCat.Core.Commands.KeyMods.None) return;
            switch (key.Key)
            {
                case "F4": StartRemoteEditor(screen); return;
                case "F5": BeginRemoteEditSaveCopy(screen); return;
                case "F8": BeginRemoteEditDiscard(screen); return;
                case "Enter":
                    if (screen.Working?.State == EditState.Modified) BeginRemoteCommitReview(screen);
                    else StartRemoteEditor(screen);
                    return;
            }
        }
        else if (screen.Stage == RemoteEditStage.ConfirmCommit)
        {
            if (key == new FileCat.Core.Commands.KeyChord("Enter", FileCat.Core.Commands.KeyMods.None))
            { ConfirmRemoteEditCommit(screen); return; }
            // The field is shown, and fed, only where a word is needed: a changed or missing server file (M-73).
            if (screen.ServerCheck != CommitCheck.Ready) Edit(key, text);
        }
        else if (screen.Stage == RemoteEditStage.SaveCopy)
        {
            if (key == new FileCat.Core.Commands.KeyChord("Enter", FileCat.Core.Commands.KeyMods.None))
            { SaveRemoteEditCopy(screen); return; }
            Edit(key, text);
        }
        else if (screen.Stage == RemoteEditStage.ConfirmDiscard)
        {
            if (key == new FileCat.Core.Commands.KeyChord("Enter", FileCat.Core.Commands.KeyMods.None))
            { DiscardRemoteEdit(screen); return; }
            Edit(key, text);
        }
    }

    private void PasteRemoteEdit(string value)
    {
        // A paste goes where typing goes: the commit's field exists only where the server file changed or is missing (M-73).
        if (_remoteEdit is not { } screen || !(screen.Stage is RemoteEditStage.SaveCopy or RemoteEditStage.ConfirmDiscard ||
            screen.Stage == RemoteEditStage.ConfirmCommit && screen.ServerCheck != CommitCheck.Ready)) return;
        if (_field.PasteLine(value) is { } problem) _remoteEdit.Problem = problem;
        else _remoteEdit.Problem = null;
        Changed?.Invoke();
    }

    /// <summary>The word that a commit needs: none while the server still has the file that the edit began with.</summary>
    private static TypedWord? RemoteCommitWord(RemoteEditScreen screen) => screen.ServerCheck switch
    {
        CommitCheck.Ready => null,
        CommitCheck.ArchiveMissing => TypedWord.Create,
        _ => TypedWord.Overwrite,
    };

    private void ConfirmRemoteEditCommit(RemoteEditScreen screen)
    {
        if (!RemoteEditCurrent(screen) || screen.Session is not { } record ||
            screen.Stage != RemoteEditStage.ConfirmCommit || screen.Working?.State != EditState.Modified) return;
        var needed = RemoteCommitWord(screen);
        // Only a changed or missing server file asks for a word; an unchanged one commits on Enter, whatever a field that is
        // not shown might hold (M-73).
        if (needed is { } word && !Typed(FieldText, word))
        {
            screen.Problem = word == TypedWord.Create ? SessionMsg.TypeWordThenPressEnterToCreateText(WordToType(word))
                : SessionMsg.TypeWordThenPressEnterToReplaceServersText(WordToType(word));
            return;
        }
        var expected = screen.ServerCheck == CommitCheck.ArchiveMissing ? null : screen.ServerRevision;
        var expectedSha256 = screen.ServerCheck == CommitCheck.ArchiveMissing ? null : screen.ServerSha256;
        screen.Stage = RemoteEditStage.Capturing;
        screen.Problem = null;
        _field.Set("");
        TrackRemoteEditTask(screen, CaptureRemoteEditCommitAsync(screen, record, expected, expectedSha256));
    }

    private async Task CaptureRemoteEditCommitAsync(RemoteEditScreen screen, EditSessionRecord record,
        ContentRevision? expected, string? expectedSha256)
    {
        EditCommitCopy? copy = null;
        FileCat.Core.State.AccountMutationCoordinator.Lease? ownership = null;
        bool transferred = false;
        try
        {
            ownership = _jobs.BeginDirectMutation();
            var local = Location.FileSystem(record.WorkingPath);
            copy = await _io.RunOwned(_providers.For(local).GetDeviceKey(local), IoPriority.Interactive,
                ct => EditStore().PrepareCommit(record, _paths.Scratch, ct, ct.ThrowIfCancellationRequested),
                screen.Stop.Token).ConfigureAwait(false);
            lock (_admission)
            {
                if (!RemoteEditCurrent(screen)) return;
                Job? registered = null;
                try
                {
                    var destination = screen.Folder.WithPath(_remote!.Provider.Resolve(screen.Folder));
                    var request = EditStore().RemoteCommitRequest(record, copy, destination,
                        expected, expectedSha256, record.ServerDisplay,
                        recreateMissing: expected is null);
                    var job = _jobs.SubmitWithRegistration(request, accepted =>
                    {
                        registered = accepted;
                        lock (_remoteCommitGate) _remoteCommits.Register(accepted, record, copy);
                    });
                    transferred = true;
                    _owner.TryPost(() =>
                    {
                        if (_disposed) return;
                        // Esc may have closed the page while the commit was submitted: the job is announced all the same (L-62).
                        if (!RemoteEditCurrent(screen) || screen.Stage != RemoteEditStage.Capturing)
                        {
                            _status = RemoteMsg.JobCommitsEditText(job.ShortId, TerminalEvidence.Name(record.DisplayName));
                            Changed?.Invoke();
                            return;
                        }
                        screen.Stage = RemoteEditStage.Committing;
                        screen.Problem = RemoteMsg.IdAcceptedF12OpensItsOperationText(job.ShortId);
                        Changed?.Invoke();
                    });
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                    InvalidOperationException or ArgumentException)
                {
                    if (registered is not null)
                        lock (_remoteCommitGate) _remoteCommits.AbandonRegistration(registered);
                    _owner.TryPost(() =>
                    {
                        if (!RemoteEditCurrent(screen)) return;
                        screen.Stage = RemoteEditStage.Ready;
                        screen.Problem = ArchivesMsg.CommitNotAdmittedDetailPrivateEditText(ErrorText.ForPeople(error));
                        Changed?.Invoke();
                    });
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or InvalidOperationException)
        {
            _owner.TryPost(() =>
            {
                if (!RemoteEditCurrent(screen)) return;
                screen.Stage = RemoteEditStage.Ready;
                screen.Problem = RemoteMsg.CannotSealEditText(ErrorText.ForPeople(error));
                Changed?.Invoke();
            });
        }
        finally
        {
            try { if (!transferred) copy?.Dispose(); }
            finally { ownership?.Dispose(); }
        }
    }

    private void BeginRemoteEditAcknowledgment(Job job)
    {
        EditCommitCustody<Job, EditCommitCopy, IDisposable>.Pending? pending;
        lock (_remoteCommitGate)
        {
            if (!_remoteCommits.TryBeginFinish(job, job.State, out pending)) return;
            var task = Task.Run(() => FinishRemoteEditCommitAsync(job, pending!));
            _remoteAcknowledgments.Add(task);
            _ = task.ContinueWith(_ =>
            {
                if (Volatile.Read(ref _exitWhenIdle)) _owner.TryPost(Update);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private async Task FinishRemoteEditCommitAsync(Job job,
        EditCommitCustody<Job, EditCommitCopy, IDisposable>.Pending pending)
    {
        LocalizedText result;
        bool acknowledged = false;
        EditSessionRecord? updatedSession = null;
        try
        {
            if (!EditCommitCustody<Job, EditCommitCopy, IDisposable>.CanAcknowledge(pending.Session, job.State, false))
            {
                result = RemoteMsg.CommitNotConfirmedYourPrivateEditText();
            }
            else
            {
                var folder = job.Request.Destination ?? throw Fault.New<IOException>(RemoteMsg.CommittedServerFolderUnavailableText);
                var now = await _io.RunOwned(_remote!.Provider.GetDeviceKey(folder), IoPriority.Normal,
                    ct => RemoteEditRevision.Read(_remote.Provider, folder, pending.Session.RemotePath, ct),
                    CancellationToken.None).ConfigureAwait(false);
                if (now.Revision is not { } revision || revision.Length != pending.Copy.Length ||
                    !string.Equals(now.Sha256, pending.Copy.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw Fault.New<IOException>(RemoteMsg.CommittedServerBytesCouldNotVerifiedText);
                using var owner = _jobs.BeginDirectMutation();
                var local = Location.FileSystem(pending.Session.WorkingPath);
                updatedSession = await _io.RunOwned(_providers.For(local).GetDeviceKey(local), IoPriority.Normal,
                    _ => EditStore().CommittedRemote(pending.Session, pending.Copy.Sha256, revision),
                    CancellationToken.None).ConfigureAwait(false);
                acknowledged = true;
                result = RemoteMsg.CommittedAndVerifiedText(TerminalEvidence.Name(pending.Session.DisplayName),
                    TerminalEvidence.Path(pending.Session.ServerDisplay, TerminalText.PathStyle.Unix));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or InvalidOperationException or OperationCanceledException)
        { result = RemoteMsg.CommitNotAcknowledgedText(ErrorText.ForPeople(error)); }
        try
        {
            using var owner = _jobs.BeginDirectMutation();
            pending.Release(job.State);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        { result = Fmt.Sentences(result, ArchivesMsg.SealedCommitCopyNotRetiredText(ErrorText.ForPeople(error))); }
        finally
        {
            if (pending.IsReleased)
                lock (_remoteCommitGate) _remoteCommits.CompleteFinish(job, job.State);
        }
        _owner.TryPost(() =>
        {
            if (_disposed) return;
            _status = result;
            if (_remoteEdit is { } screen && screen.Session?.Id == pending.Session.Id)
            {
                screen.Stage = RemoteEditStage.Ready;
                screen.Problem = result;
                if (acknowledged)
                {
                    screen.Session = updatedSession;
                    ReadRemoteEditWorking(screen);
                }
            }
            Changed?.Invoke();
        });
    }

    private void DrainRemoteEditAcknowledgments()
    {
        Task[] tasks;
        lock (_remoteCommitGate) tasks = _remoteAcknowledgments.ToArray();
        if (tasks.Length != 0) Task.WhenAll(tasks).GetAwaiter().GetResult();
    }

    private void BeginRemoteEditSaveCopy(RemoteEditScreen screen)
    {
        if (!RemoteEditCurrent(screen) || screen.Session is not { } record || screen.Stage != RemoteEditStage.Ready) return;
        if (screen.Working?.State is EditState.Missing or EditState.Unavailable)
        { screen.Problem = RemoteMsg.PrivateFileUnavailableSaveCopyAfterText; return; }
        LocalizedText noTarget = RemoteMsg.OpenOrdinaryLocalFolderTargetPanelText;
        if (Target.Location is not { IsFileSystem: true } target) { screen.Problem = noTarget; return; }
        // The TARGET folder is checked off the loop (review round 2, #3); the path field opens when it answers.
        var paths = _paths;
        var checking = SessionMsg.CheckingPathText(TerminalEvidence.Path(target.Path));
        screen.Problem = checking;
        CheckOffLoop(target.Path, () => paths.Refusal(target.Path) is null && TerminalLocalFacts.IsOrdinaryDirectory(target.Path),
            () => RemoteEditCurrent(screen) && screen.Stage == RemoteEditStage.Ready && Equals(Target.Location, target),
            ordinary =>
            {
                if (!ordinary) { screen.Problem = noTarget; return; }
                // The page's own field, whatever covers the page as the answer lands: Help's or a question's field never
                // gets the path, and the page never offers another page's stale text (review round 3, M3).
                if (FieldOf(Page.RemoteEdit) is not { } field) return;
                field.Set(Path.Join(target.Path, record.DisplayName), 4096);
                screen.Stage = RemoteEditStage.SaveCopy;
                // The server's name is proposed only as a start: a control character in it is said at once, and Save copy
                // refuses it until it is changed (L-62).
                screen.Problem = TerminalText.ControlNameProblem(record.DisplayName) is { } control
                    ? RemoteMsg.DetailTypeAnotherNameCopyText(control) : null;
            }, late: problem => screen.Problem = problem.Shown, dropped: () => { if (screen.Problem == checking) screen.Problem = RemoteMsg.NothingDonePageChangedWhileFolderText; });
    }

    private void SaveRemoteEditCopy(RemoteEditScreen screen)
    {
        if (!RemoteEditCurrent(screen) || screen.Session is not { } record || screen.Stage != RemoteEditStage.SaveCopy) return;
        string typed = FieldText, destination;
        try { destination = Path.GetFullPath(typed); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { screen.Problem = RemoteMsg.LocalDestinationPathInvalidText; return; }
        string parent = Path.GetDirectoryName(destination)!;
        LocalizedText newName = RemoteMsg.ChooseNewFileUnderOrdinaryLocalText;
        if (!Path.IsPathFullyQualified(typed) || PathUtil.SafetyComparer.Equals(destination, Path.GetFullPath(record.WorkingPath)))
        { screen.Problem = newName; return; }
        // A name with a control character (the server's own, as proposed) is refused, as every new local name is (L-62).
        if (TerminalText.ControlNameProblem(Path.GetFileName(destination)) is { } control)
        { screen.Problem = RemoteMsg.DetailTypeAnotherNameCopyText(control); return; }
        // The destination is checked off the loop (review round 2, #3); Save copy starts when it answers, for this very path.
        var paths = _paths;
        var files = _jobs.FileOperations;
        var checking = SessionMsg.CheckingPathText(TerminalEvidence.Path(destination));
        screen.Problem = checking;
        CheckOffLoop(parent, () => paths.Refusal(destination) ??
                (!TerminalLocalFacts.IsOrdinaryDirectory(parent) || files.TryGetInfo(destination) is not null ? newName : null),
            () => RemoteEditCurrent(screen) && screen.Stage == RemoteEditStage.SaveCopy && FieldOf(Page.RemoteEdit)?.Text == typed,
            problem =>
            {
                if (problem is not null) { screen.Problem = problem; return; }
                screen.Stage = RemoteEditStage.SavingCopy;
                screen.Problem = null;
                FieldOf(Page.RemoteEdit)?.Set("");
                TrackRemoteEditTask(screen, SaveRemoteEditCopyAsync(screen, record, destination, parent));
            }, late: problem => screen.Problem = problem.Shown, dropped: () => { if (screen.Problem == checking) screen.Problem = RemoteMsg.NothingDonePageChangedWhileFolderText; });
    }

    private async Task SaveRemoteEditCopyAsync(RemoteEditScreen screen, EditSessionRecord record,
        string destination, string parent)
    {
        EditCommitCopy? copy = null;
        FileCat.Core.State.AccountMutationCoordinator.Lease? ownership = null;
        try
        {
            ownership = _jobs.BeginDirectMutation();
            var local = Location.FileSystem(record.WorkingPath);
            copy = await _io.RunOwned(_providers.For(local).GetDeviceKey(local), IoPriority.Interactive, ct =>
                EditStore().CaptureSaveCopy(record, _paths.Scratch, _providers.For(local), ct.ThrowIfCancellationRequested),
                screen.Stop.Token).ConfigureAwait(false);
            var sealedCopy = copy;
            var review = await _io.RunOwned(PathUtil.GetDeviceKey(parent), IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                if (_paths.Refusal(destination) is { } refusal) throw Fault.New<IOException>(refusal);
                if (!TerminalLocalFacts.IsOrdinaryDirectory(parent) || _jobs.FileOperations.TryGetInfo(destination) is not null)
                    throw Fault.New<IOException>(RemoteMsg.DestinationFolderNewNameChangedNoText);
                return DestinationPathReview.Capture(parent, _jobs.FileOperations, ct.ThrowIfCancellationRequested);
            }, screen.Stop.Token).ConfigureAwait(false);
            LocalizedText? lost = await _io.RunOwned(PathUtil.GetDeviceKey(parent), IoPriority.Interactive, ct =>
            {
                void Check()
                {
                    ct.ThrowIfCancellationRequested();
                    ownership?.Verify();
                    if (_paths.Refusal(destination) is { } refusal) throw Fault.New<IOException>(refusal);
                    if (!review.Matches(_jobs.FileOperations, ct.ThrowIfCancellationRequested))
                        throw Fault.New<IOException>(RemoteMsg.DestinationFolderChangedDuringSaveCopyText);
                }
                Check();
                return EditSessionStore.PublishSaveCopy(sealedCopy, destination, _jobs.FileOperations, Check,
                    replaceExisting: false);
            }, screen.Stop.Token).ConfigureAwait(false);
            _owner.TryPost(() =>
            {
                if (_disposed) return;
                _status = Fmt.Sentences(ArchivesMsg.SavedSeparateCopyToPathPrivateText(TerminalEvidence.Path(destination)), lost);
                if (RemoteEditCurrent(screen)) { screen.Stage = RemoteEditStage.Ready; screen.Message.Text = StatusShown; }
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or InvalidOperationException)
        {
            _owner.TryPost(() =>
            {
                if (!RemoteEditCurrent(screen)) return;
                screen.Stage = RemoteEditStage.Ready;
                screen.Problem = ArchivesMsg.SaveCopyNotConfirmedDetailPrivateText(ErrorText.ForPeople(error));
                Changed?.Invoke();
            });
        }
        finally
        {
            try { copy?.Dispose(); }
            finally { ownership?.Dispose(); }
        }
    }

    private void BeginRemoteEditDiscard(RemoteEditScreen screen)
    {
        if (!RemoteEditCurrent(screen) || screen.Session is null || screen.Stage != RemoteEditStage.Ready) return;
        if (screen.Working is not { } working || !new EditDiscardReview(screen.Session, working).CanConfirm)
        { screen.Problem = RemoteMsg.WorkingCopyCannotReviewedCompletelyItText; return; }
        screen.Stage = RemoteEditStage.ConfirmDiscard;
        screen.Problem = null;
        _field.Set("", 16);
    }

    private void DiscardRemoteEdit(RemoteEditScreen screen)
    {
        if (!RemoteEditCurrent(screen) || screen.Session is not { } record || screen.Working is not { } working ||
            screen.Stage != RemoteEditStage.ConfirmDiscard) return;
        if (!Typed(FieldText, TypedWord.Discard)) { screen.Problem = SessionMsg.TypeWordThenPressEnterToRemoveThisText(WordToType(TypedWord.Discard)); return; }
        screen.Stage = RemoteEditStage.Discarding;
        screen.Problem = null;
        _field.Set("");
        TrackRemoteEditTask(screen, DiscardRemoteEditAsync(screen, new EditDiscardReview(record, working)));
    }

    private async Task DiscardRemoteEditAsync(RemoteEditScreen screen, EditDiscardReview review)
    {
        try
        {
            using var owner = _jobs.BeginDirectMutation();
            var local = Location.FileSystem(review.Session.WorkingPath);
            var result = await _io.RunOwned(_providers.For(local).GetDeviceKey(local), IoPriority.Interactive, ct =>
                review.Execute(EditStore(), _providers.For(local), ct.ThrowIfCancellationRequested, ct),
                screen.Stop.Token).ConfigureAwait(false);
            _owner.TryPost(() =>
            {
                if (!RemoteEditCurrent(screen)) return;
                if (result is { Complete: true })
                {
                    CloseRemoteEdit();
                    _status = RemoteMsg.DiscardedPrivateEditServerFileNotText;
                }
                else
                {
                    screen.Stage = RemoteEditStage.Ready;
                    screen.Problem = result is null
                        ? RemoteMsg.WorkingCopyChangedAfterReviewF4Text()
                        : result.Issue ?? RemoteMsg.DiscardDidNotFinishRemainingFilesText;
                }
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            _owner.TryPost(() =>
            {
                if (!RemoteEditCurrent(screen)) return;
                screen.Stage = RemoteEditStage.Ready;
                screen.Problem = RemoteMsg.DiscardNotFinishedText(ErrorText.ForPeople(error));
                Changed?.Invoke();
            });
        }
    }

    private void CloseRemoteEdit()
    {
        lock (_admission)
        {
            if (_remoteEdit is { } screen)
            {
                screen.Closed = true;
                screen.Stop.Cancel();
                if (screen.Tasks.Count != 0)
                    _ = Task.WhenAll(screen.Tasks).ContinueWith(_ => screen.Stop.Dispose(), TaskScheduler.Default);
                else screen.Stop.Dispose();
            }
            _remoteEdit = null;
            // Returns to where it was opened (Operations' retained edits, or the panels), wherever it is on the stack.
            ClosePage(Page.RemoteEdit);
        }
    }

    private void DrainRemoteEditTasks()
    {
        var tasks = _remoteEditTasks.Keys.ToArray();
        if (tasks.Length != 0) Task.WhenAll(tasks).GetAwaiter().GetResult();
    }

    private sealed class RetainedEditList(Page returnPage)
    {
        internal Page ReturnPage = returnPage;
        internal CancellationTokenSource Stop = new();
        internal Task? Pending;
        internal IReadOnlyList<EditSessionRecord>? Rows;
        internal LocalizedText? Problem;
        internal int Index;
    }

    private RetainedEditList? _retainedEditList;

    private void OpenRetainedEdits()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        { _status = RemoteMsg.PrivateEditSessionsNeedUnixEditText; return; }
        if (_exitWhenIdle || _foregroundLost) { _status = RemoteMsg.TerminalClosingRetainedEditsCannotOpenedText; return; }
        // Retained edits already open under Operations are returned to as they were (H-07).
        if (UnwindTo(page => page == Page.RetainedEdits)) return;
        CloseRetainedEditsModel();
        var list = _retainedEditList = new RetainedEditList(IsOverlay(VisiblePage) ? Page.Panels : _page);
        ShowPage(Page.RetainedEdits);
        list.Pending = LoadRetainedEditsAsync(list);
        TrackBackgroundEditTask(list.Pending);
    }

    private async Task LoadRetainedEditsAsync(RetainedEditList list)
    {
        try
        {
            string state = Path.GetDirectoryName(_paths.Journals) ?? throw Fault.New<IOException>(RemoteMsg.NoPrivateEditStateDirectoryExistsText);
            var rows = await _io.RunOwned(PathUtil.GetDeviceKey(state), IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                return EditSessionStore.Active(EditStore().LoadAll()).OrderByDescending(row => row.CreatedUtc).ToArray();
            }, list.Stop.Token).ConfigureAwait(false);
            _owner.TryPost(() =>
            {
                if (_disposed || !ReferenceEquals(_retainedEditList, list)) return;
                list.Rows = rows;
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            _owner.TryPost(() =>
            {
                if (_disposed || !ReferenceEquals(_retainedEditList, list)) return;
                list.Problem = ErrorText.ForPeople(error);
                Changed?.Invoke();
            });
        }
    }

    private void RetainedEditsKey(FileCat.Core.Commands.KeyChord key)
    {
        if (_retainedEditList is not { } list || key.Mods != FileCat.Core.Commands.KeyMods.None) return;
        if (key.Key == "Escape") { CloseRetainedEdits(); return; }
        if (list.Rows is not { } rows || rows.Count == 0) return;
        list.Index = Math.Clamp(list.Index, 0, rows.Count - 1);
        int page = Math.Max(1, _height - 13);
        switch (key.Key)
        {
            case "Up": list.Index = Math.Max(0, list.Index - 1); return;
            case "Down": list.Index = Math.Min(rows.Count - 1, list.Index + 1); return;
            case "PageUp": list.Index = Math.Max(0, list.Index - page); return;
            case "PageDown": list.Index = Math.Min(rows.Count - 1, list.Index + page); return;
            case "Home": list.Index = 0; return;
            case "End": list.Index = rows.Count - 1; return;
            case "Enter": OpenRetainedEdit(rows[list.Index], list); return;
        }
    }

    private void OpenRetainedEdit(EditSessionRecord record, RetainedEditList list)
    {
        if (!record.IsSupported)
        { list.Problem = record.UnsupportedReason ?? RemoteMsg.ThisRetainedEditNeedsRecoveryReviewText; return; }
        if (record.IsNativeArchive)
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            { list.Problem = RemoteMsg.ThisRetainedArchiveEditNeedsUnixText; return; }
            // The edit takes the list's place on the stack: Esc returns to where E was pressed.
            CloseRetainedEditsModel();
            CloseRemoteEdit();
            CloseArchiveEdit();
            var archive = _archiveEdit = new ArchiveEditScreen(Location.FileSystem(record.ArchivePath), null,
                record.ArchivePath) { Session = record };
            Become(Page.RetainedEdits, Page.ArchiveEdit);
            ReadArchiveEditWorking(archive);
            return;
        }
        if (!record.IsRemote)
        { list.Problem = RemoteMsg.ThisOlderZipEditUsesDesktopText; return; }
        if (_remote?.Connections.Profile(record.ProfileId) is not { } profile)
        {
            list.Problem = CommandLineOn ? RemoteMsg.ReconnectThenPressText(PanelKeyText(new KeyChord("E", KeyMods.None)))
                : RemoteMsg.ReconnectThenReopenText();
            return;
        }
        string parent = RemotePath.Parent(record.RemotePath) ?? "/";
        var folder = SftpProvider.At(profile, parent);
        CloseRetainedEditsModel();
        CloseRemoteEdit();
        var screen = _remoteEdit = new RemoteEditScreen(folder, null, record.RemotePath) { Session = record };
        Become(Page.RetainedEdits, Page.RemoteEdit);
        ReadRemoteEditWorking(screen);
    }

    private void CloseRetainedEdits()
    {
        if (_retainedEditList is not { } list) return;
        CloseRetainedEditsModel();
        ClosePage(Page.RetainedEdits, list.ReturnPage);
    }

    private void CloseRetainedEditsModel()
    {
        if (_retainedEditList is not { } list) return;
        list.Stop.Cancel();
        if (list.Pending is { } pending)
            _ = pending.ContinueWith(_ => list.Stop.Dispose(), TaskScheduler.Default);
        else list.Stop.Dispose();
        _retainedEditList = null;
    }

    private void DrawRetainedEdits(TerminalFrame frame)
    {
        if (_retainedEditList is not { } list) return;
        frame.PutTitle(RemoteMsg.RetainedEditsTitleText);
        frame.Put(2, 0, FitKeys(_width, RemoteMsg.WorkingCopySurvivesNavigationRestartEnter()),
            limit: _width, tone: FrameTone.Muted);
        if (list.Rows is not { } rows)
            frame.Put(4, 0, list.Problem ?? RemoteMsg.ReadingRetainedEditRecordsText,
                limit: _width, tone: list.Problem is null ? FrameTone.Muted : FrameTone.Warning);
        else if (rows.Count == 0)
            frame.Put(4, 0, RemoteMsg.NoRetainedEditsThisFileCatStateText, tone: FrameTone.Success);
        else
        {
            int visible = Math.Max(1, _height - 13);
            int start = Math.Clamp(list.Index - visible / 2, 0, Math.Max(0, rows.Count - visible));
            int column = ValueColumn(RemoteMsg.ServerRowText, RemoteMsg.ArchiveRowText);
            for (int i = 0; i < visible && start + i < rows.Count; i++)
            {
                var row = rows[start + i];
                // A click chooses the edit; a double click resumes it, as Enter does (L-66).
                int clicked = start + i;
                ClickRow(4 + i, () => list.Index = clicked,
                    () => DispatchPageKey(new FileCat.Core.Commands.KeyChord("Enter", FileCat.Core.Commands.KeyMods.None), null));
                // The edited file's own name first, then where it lives: a cut row loses the end of the location, never
                // the name (L-64). Paths are path evidence.
                bool chosen = start + i == list.Index;
                var text = !row.IsSupported
                    ? HintRow.Marked(chosen, Fmt.Gap(RemoteMsg.RecoveryRowText, row.Id is { } id ? TerminalEvidence.OutsideText(id) : RemoteMsg.UnreadableRecordText))
                    : row.IsRemote
                        ? HintRow.Marked(chosen, RemoteMsg.ServerRowText, column, Fmt.Gap(TerminalEvidence.OutsideText(row.DisplayName), RemoteMsg.EditOnServerText(
                            TerminalEvidence.OutsideText(row.ServerDisplay), TerminalEvidence.Path(row.RemotePath, TerminalText.PathStyle.Unix))))
                        : HintRow.Marked(chosen, RemoteMsg.ArchiveRowText, column, Fmt.Gap(TerminalEvidence.OutsideText(row.MemberDisplay),
                            RemoteMsg.EditInArchiveText(TerminalEvidence.Path(row.ArchivePath))));
                frame.Put(4 + i, 0, text, limit: _width,
                    tone: chosen ? FrameTone.Target :
                    row.IsSupported ? FrameTone.Default : FrameTone.Warning);
            }
            var selected = rows[Math.Clamp(list.Index, 0, rows.Count - 1)];
            PutTailFact(frame, _height - 5, RemoteMsg.CopyLabelText, ValueColumn(RemoteMsg.CopyLabelText),
                selected.WorkingPath is { } copy ? TerminalEvidence.Path(copy) : RemoteMsg.UnknownPathText, FrameTone.Mark);
            frame.Put(_height - 4, 0, selected.IsSupported ? FitKeys(_width, RemoteMsg.RecordSupportedWorkingFileCheckedBefore())
                : RemoteMsg.RecordNeedsRecoveryItsPrivateFilesText, limit: _width,
                tone: selected.IsSupported ? FrameTone.Muted : FrameTone.Warning);
        }
        if (list.Problem is { } problem)
            frame.Put(_height - 3, 0, problem, limit: _width, tone: FrameTone.Warning);
        frame.Put(_height - 1, 0, RemoteMsg.UpDownSelectPgUpPgDnPageText(), tone: FrameTone.Accent);
    }

    private void DrawRemoteEdit(TerminalFrame frame)
    {
        if (_remoteEdit is not { } screen) return;
        frame.PutTitle(RemoteMsg.PrivateServerEditText);
        int column = ValueColumn(RemoteMsg.ServerLabelText, RemoteMsg.CopyLabelText);
        PutTailFact(frame, 2, RemoteMsg.ServerLabelText, column, TerminalEvidence.Path(screen.Path), FrameTone.Target);
        frame.Put(3, 0, FitKeys(_width, RemoteMsg.YourEditorChangesRetainedPrivateCopy()),
            limit: _width, tone: FrameTone.Muted);
        if (screen.Session is { } session)
        {
            PutTailFact(frame, 5, RemoteMsg.CopyLabelText, column, TerminalEvidence.Path(session.WorkingPath), FrameTone.Mark);
            string hash = session.BaseSha256[..Math.Min(16, session.BaseSha256.Length)] + "…";
            frame.Put(6, 0, TerminalText.InRow(4, screen.Working is { } working ? ArchivesMsg.WorkingCopyStateText(working.State)
                : ArchivesMsg.WorkingCopyBeingCheckedText, ArchivesMsg.BaseHashText(hash)),
                limit: _width, tone: screen.Working?.State == EditState.Modified ? FrameTone.Warning : FrameTone.Muted);
        }
        switch (screen.Stage)
        {
            case RemoteEditStage.ConfirmCommit:
                var decision = RemoteCommitWord(screen) switch
                {
                    null => RemoteMsg.ServerBytesStillMatchEditBaselineText(),
                    TypedWord.Create => SessionMsg.ServerNameMissingTypeWordThenText(WordToType(TypedWord.Create)),
                    { } needed => SessionMsg.ServerBytesChangedTypeWordThenText(WordToType(needed)),
                };
                // Whole, on the two rows above the field: it was cut at 80 columns (L-62).
                var decisionRows = TerminalText.WordWrap(decision, Math.Max(1, _width - 1), 2);
                for (int i = 0; i < decisionRows.Length; i++)
                    frame.Put(8 + i, 0, decisionRows[i], limit: _width, tone:
                        screen.ServerCheck == CommitCheck.Ready ? FrameTone.Success : FrameTone.Warning);
                if (RemoteCommitWord(screen) is { } word) PutField(frame, 10, TypeWordLabel(word), FrameTone.Warning);
                break;
            case RemoteEditStage.SaveCopy:
                frame.Put(8, 0, FitKeys(_width, RemoteMsg.SaveIndependentCopyToNewLocal()),
                    limit: _width, tone: FrameTone.Muted);
                PutField(frame, 10, ArchivesMsg.NewLocalPathLabelText);
                break;
            case RemoteEditStage.ConfirmDiscard:
                frame.Put(8, 0, FitKeys(_width, RemoteMsg.DiscardDeletesPrivateWorkingCopyIt()),
                    limit: _width, tone: FrameTone.Warning);
                PutField(frame, 10, TypeWordLabel(TypedWord.Discard), FrameTone.Warning);
                break;
            default:
                frame.Put(8, 0, screen.Stage switch
                {
                    RemoteEditStage.Preparing => RemoteMsg.CopyingServerBytesIntoPrivateEditText,
                    RemoteEditStage.ReadingWorking => RemoteMsg.CheckingCompletePrivateWorkingFileText,
                    RemoteEditStage.ReadingServer => RemoteMsg.ReadingCurrentServerBytesRevisionText,
                    RemoteEditStage.Capturing => RemoteMsg.SealingPrivateCommitSnapshotText,
                    RemoteEditStage.Committing => FitKeys(_width, RemoteMsg.CommitJobAcceptedF12ShowsIts()),
                    RemoteEditStage.SavingCopy => RemoteMsg.WritingSeparateLocalCopyText,
                    RemoteEditStage.Discarding => RemoteMsg.RemovingReviewedPrivateEditText,
                    RemoteEditStage.Failed => FitKeys(_width, RemoteMsg.ThisEditCouldNotOpenedIts()),
                    _ => FitKeys(_width, RemoteMsg.EnterOpensEditorReviewsModifiedCopy()),
                }, limit: _width, tone: screen.Stage == RemoteEditStage.Failed ? FrameTone.Warning : FrameTone.Default);
                break;
        }
        // The page's message wraps in its own area, with F3 for the rest (M-74): a kept edit's path was cut at 60 and 80
        // columns, and with it the way to the edit.
        if (screen.Problem is not null)
            PutMessage(frame, 11, _height - 12, screen.Message.Shown!,
                screen.Stage == RemoteEditStage.Failed ? FrameTone.Warning : FrameTone.Muted);
        frame.Put(_height - 1, 0, screen.Stage switch
        {
            RemoteEditStage.Ready => FitKeys(_width,
                RemoteMsg.EnterEditReviewCommitF4Editor()),
            RemoteEditStage.ConfirmCommit => RemoteMsg.EnterCommitAfterReviewEscKeepText(),
            RemoteEditStage.SaveCopy => RemoteMsg.EnterSaveNewCopyEscBackText(),
            RemoteEditStage.ConfirmDiscard => RemoteMsg.EnterDiscardAfterTypingEscBackText(),
            RemoteEditStage.Committing => RemoteMsg.F12OperationsEscLeaveReviewJobText(),
            RemoteEditStage.SavingCopy or RemoteEditStage.Discarding => RemoteMsg.WaitOutcomeF12OperationsText(),
            _ => RemoteMsg.EscKeepPrivateEditF12OperationsText(),
        }, limit: _width, tone: FrameTone.Accent);
    }
}
