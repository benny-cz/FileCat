using System.Collections.Concurrent;
using FileCat.Core.Content;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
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
        internal string? Problem { get => Message.Text; set => Message.Text = value; }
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
            string state = Path.GetDirectoryName(_paths.Journals) ?? throw new IOException("No private edit state directory exists.");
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
        { _status = "Focus an available ordinary server file for F4."; return; }
        if (!CanHandOff(out string refusal)) { _status = refusal; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = "Wait for a complete server listing, then review F4 again."; return; }
        var item = provider.GetItemRef(folder, entry);
        string path = provider.PathOf(item);
        CloseRemoteEdit();
        var screen = _remoteEdit = new RemoteEditScreen(folder, item, path);
        _page = Page.RemoteEdit;
        TrackRemoteEditTask(screen, PrepareRemoteEditAsync(screen, provider));
    }

    private async Task PrepareRemoteEditAsync(RemoteEditScreen screen, SftpProvider provider)
    {
        string? kept = null;
        try
        {
            using var read = ProviderReadLease.Capture(_providers, [screen.Folder]);
            var failure = RemoteEditCreationFailureForTests;
            var prepared = await _io.RunOwned(provider.GetDeviceKey(screen.Folder), IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                var store = EditStore();
                string id = screen.Folder.Session ?? throw new IOException("The server connection was lost.");
                try
                {
                    return EditSessionPreparation.Prepare(provider,
                        () => store.FindRemote(id, screen.Path),
                        (checkedProvider, stop) =>
                        {
                            if (failure?.Invoke() is { } failed) throw failed;
                            var selected = screen.Item ?? throw new IOException("The selected server file was lost.");
                            if (!provider.MatchesSelectedSources([selected], stop))
                                throw new IOException("The server file changed since its listing. Refresh the panel and review F4 again.");
                            return store.CreateRemoteFrom(id,
                                _remote?.Connections.Profile(id)?.Display ?? "server", screen.Path,
                                checkedProvider, selected, provider.GetOriginMark(screen.Folder), stop);
                        },
                        () => _jobs.BeginDirectMutation(), ct.ThrowIfCancellationRequested, ct);
                }
                catch (Exception error) when (RetainedEditEvidence(error) is { } retained)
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
                    screen.Problem = "Private copy retained. Enter opens your editor; F4 later reviews or resumes this edit.";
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
                _owner.TryPost(() => { if (!_disposed) { StatusEvidence(kept); Changed?.Invoke(); } });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException)
        {
            // What was kept, and where, in the terminal's words; the page's message area wraps it whole (M-74).
            string? retained = kept ?? RetainedEditEvidence(error);
            _owner.TryPost(() =>
            {
                if (!RemoteEditCurrent(screen))
                {
                    if (!_disposed && retained is not null) { StatusEvidence(retained); Changed?.Invoke(); }
                    return;
                }
                screen.Message.SetEvidence(TerminalText.Evidence(error.Message) + (retained is null ? "" : " " + retained));
                screen.Stage = RemoteEditStage.Failed;
                Changed?.Invoke();
            });
        }
    }

    /// <summary>
    /// What a failed edit creation kept, as evidence in the terminal's own words (M-74): the kept folder as path evidence,
    /// and E as the way to it, where the shared message named the desktop's "File → Edit sessions". Null when nothing was kept.
    /// </summary>
    internal static string? RetainedEditEvidence(Exception error)
    {
        if (error.Data[EditSessionStore.RetainedCreationPartsKey] is string[] { Length: 4 } parts)
            return TerminalText.Evidence(parts[0]) + TerminalText.PathEvidence(parts[1]) + TerminalText.Evidence(parts[2]) +
                parts[3] switch
                {
                    "maybe" => " If it was, E lists retained edits.",
                    "review" => " E lists retained edits; review it there.",
                    "copy" => " E lists retained edits; the copy there is yours to delete once you no longer need it.",
                    _ => " E lists retained edits.",
                };
        return error.Data[EditSessionStore.RetainedCreationKey] is string text ? TerminalText.Evidence(text) : null;
    }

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
                    EditState.Modified => "Working copy differs from its server baseline. Enter reviews an explicit commit.",
                    EditState.Missing => "The working copy is missing. This retained session needs recovery or discard.",
                    EditState.Unavailable => "The working copy is unavailable now. Close the editor and review F4 again.",
                    _ => "No uncommitted changes. Enter opens the editor again.",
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
                screen.Problem = error.Message + " The private edit is kept.";
                Changed?.Invoke();
            });
        }
    }

    private void StartRemoteEditor(RemoteEditScreen screen)
    {
        if (!RemoteEditCurrent(screen) || screen.Session is not { } record || screen.Stage != RemoteEditStage.Ready) return;
        if (!CanHandOff(out string refusal)) { screen.Problem = refusal; return; }
        if (TerminalHandoff.EditorCommand(out string problem) is not { } editor)
        { screen.Problem = problem; return; }
        if (screen.Working?.State is EditState.Missing or EditState.Unavailable)
        { screen.Problem = "The retained working file is unavailable. Reopen F4 after checking the edit session."; return; }
        screen.EditorOpen = true;
        _handoff = new TerminalHandoff(editor.Executable, [.. editor.Arguments, record.WorkingPath],
            Path.GetDirectoryName(record.WorkingPath)!,
            "filecat-tui: private edit of " + TerminalText.NameEvidence(record.DisplayName) +
            " from " + TerminalText.PathEvidence(record.ServerDisplay, TerminalText.PathStyle.Unix) +
            ". Saving in the editor changes only the private copy; return to FileCat to review Commit.",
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
                screen.Problem = "Cannot review the current server bytes: " + error.Message + " The private edit is kept.";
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
            { screen.Problem = "Wait for this private-file operation to finish before leaving its review."; return; }
            CloseRemoteEdit(); OpenOperations(); return;
        }
        if (key == new FileCat.Core.Commands.KeyChord("Escape", FileCat.Core.Commands.KeyMods.None))
        {
            if (screen.Stage is RemoteEditStage.SavingCopy or RemoteEditStage.Discarding)
            { screen.Problem = "Wait for this private-file operation to finish before leaving its review."; return; }
            if (screen.Stage == RemoteEditStage.Committing)
            {
                CloseRemoteEdit();
                _status = "The commit job continues in Operations (F12); its private edit is retained.";
                return;
            }
            if (screen.Stage is RemoteEditStage.ConfirmCommit or RemoteEditStage.ConfirmDiscard or RemoteEditStage.SaveCopy)
            { screen.Stage = RemoteEditStage.Ready; _field.Set(""); return; }
            // Leaving while the commit is sealed: a job submitted meanwhile is announced (L-62), and none is submitted after.
            if (screen.Stage == RemoteEditStage.Capturing)
            {
                CloseRemoteEdit();
                _status = "Left the commit review while it was sealed; nothing more is submitted. F12 shows a commit already accepted.";
                return;
            }
            CloseRemoteEdit(); return;
        }
        // F3 shows the page's whole message, which its area may cut (M-74, as M-53 does on the archive pages).
        if (key == new FileCat.Core.Commands.KeyChord("F3", FileCat.Core.Commands.KeyMods.None) &&
            screen.Message.Shown is { Length: > 0 } message)
        { OpenFullMessage("PRIVATE SERVER EDIT", message); return; }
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

    private void ConfirmRemoteEditCommit(RemoteEditScreen screen)
    {
        if (!RemoteEditCurrent(screen) || screen.Session is not { } record ||
            screen.Stage != RemoteEditStage.ConfirmCommit || screen.Working?.State != EditState.Modified) return;
        string needed = screen.ServerCheck switch
        {
            CommitCheck.Ready => "",
            CommitCheck.ArchiveMissing => "create",
            _ => "overwrite",
        };
        // Only a changed or missing server file asks for a word; an unchanged one commits on Enter, whatever a field that is
        // not shown might hold (M-73).
        if (needed.Length > 0 && !Typed(FieldText, needed))
        {
            screen.Problem = TypeWordRefusal(needed, needed == "create"
                ? "create the server file again from this edit" : "replace the server's changed file with this edit");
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
                            StatusEvidence(job.ShortId + " commits the private edit of " + TerminalText.NameEvidence(record.DisplayName) +
                                ". F12 opens its operation and journal.");
                            Changed?.Invoke();
                            return;
                        }
                        screen.Stage = RemoteEditStage.Committing;
                        screen.Problem = job.ShortId + " accepted. F12 opens its operation and journal.";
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
                        screen.Problem = "Commit was not admitted: " + error.Message + " The private edit is kept.";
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
                screen.Problem = "Cannot seal this edit for commit: " + error.Message + " The private edit is kept.";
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
        string result;
        bool acknowledged = false;
        EditSessionRecord? updatedSession = null;
        try
        {
            if (!EditCommitCustody<Job, EditCommitCopy, IDisposable>.CanAcknowledge(pending.Session, job.State, false))
            {
                result = "The commit was not confirmed. Your private edit and its previous baseline are kept; inspect F12.";
            }
            else
            {
                var folder = job.Request.Destination ?? throw new IOException("The committed server folder is unavailable.");
                var now = await _io.RunOwned(_remote!.Provider.GetDeviceKey(folder), IoPriority.Normal,
                    ct => RemoteEditRevision.Read(_remote.Provider, folder, pending.Session.RemotePath, ct),
                    CancellationToken.None).ConfigureAwait(false);
                if (now.Revision is not { } revision || revision.Length != pending.Copy.Length ||
                    !string.Equals(now.Sha256, pending.Copy.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The committed server bytes could not be verified; the previous edit baseline is kept.");
                using var owner = _jobs.BeginDirectMutation();
                var local = Location.FileSystem(pending.Session.WorkingPath);
                updatedSession = await _io.RunOwned(_providers.For(local).GetDeviceKey(local), IoPriority.Normal,
                    _ => EditStore().CommittedRemote(pending.Session, pending.Copy.Sha256, revision),
                    CancellationToken.None).ConfigureAwait(false);
                acknowledged = true;
                result = "Committed and verified " + TerminalText.NameEvidence(pending.Session.DisplayName) +
                    " on " + TerminalText.PathEvidence(pending.Session.ServerDisplay, TerminalText.PathStyle.Unix) + ". The private edit stays open.";
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or InvalidOperationException or OperationCanceledException)
        { result = "Commit finished, but its saved result was not acknowledged: " + TerminalText.Evidence(error.Message) + " The private edit is kept."; }
        try
        {
            using var owner = _jobs.BeginDirectMutation();
            pending.Release(job.State);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        { result += " The sealed commit copy could not be retired: " + TerminalText.Evidence(error.Message); }
        finally
        {
            if (pending.IsReleased)
                lock (_remoteCommitGate) _remoteCommits.CompleteFinish(job, job.State);
        }
        _owner.TryPost(() =>
        {
            if (_disposed) return;
            // Evidence: its names and paths, and any failure's text, were escaped as it was made (H-17).
            StatusEvidence(result);
            if (_remoteEdit is { } screen && screen.Session?.Id == pending.Session.Id)
            {
                screen.Stage = RemoteEditStage.Ready;
                screen.Message.SetEvidence(result);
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
        { screen.Problem = "The private file is unavailable; save a copy after it can be read completely."; return; }
        const string NoTarget = "Open an ordinary local folder in the TARGET panel for Save copy.";
        if (Target.Location is not { IsFileSystem: true } target) { screen.Problem = NoTarget; return; }
        // The TARGET folder is checked off the loop (review round 2, #3); the path field opens when it answers.
        var paths = _paths;
        string checking = "Checking " + TerminalText.PathEvidence(target.Path) + "…";
        screen.Message.SetEvidence(checking);
        CheckOffLoop(target.Path, () => paths.Refusal(target.Path) is null && TerminalLocalFacts.IsOrdinaryDirectory(target.Path),
            () => RemoteEditCurrent(screen) && screen.Stage == RemoteEditStage.Ready && Equals(Target.Location, target),
            ordinary =>
            {
                if (!ordinary) { screen.Problem = NoTarget; return; }
                // The page's own field, whatever covers the page as the answer lands: Help's or a question's field never
                // gets the path, and the page never offers another page's stale text (review round 3, M3).
                if (FieldOf(Page.RemoteEdit) is not { } field) return;
                field.Set(Path.Join(target.Path, record.DisplayName), 4096);
                screen.Stage = RemoteEditStage.SaveCopy;
                // The server's name is proposed only as a start: a control character in it is said at once, and Save copy
                // refuses it until it is changed (L-62).
                screen.Problem = TerminalText.ControlNameProblem(record.DisplayName) is { } control
                    ? control + " Type another name for the copy." : null;
            }, late: problem => screen.Message.SetEvidence(problem.Shown), dropped: () => { if (screen.Problem == checking) screen.Problem = "Nothing was done: the page changed while the folder was checked."; });
    }

    private void SaveRemoteEditCopy(RemoteEditScreen screen)
    {
        if (!RemoteEditCurrent(screen) || screen.Session is not { } record || screen.Stage != RemoteEditStage.SaveCopy) return;
        string typed = FieldText, destination;
        try { destination = Path.GetFullPath(typed); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { screen.Problem = "The local destination path is invalid."; return; }
        string parent = Path.GetDirectoryName(destination)!;
        const string NewName = "Choose a new file under an ordinary local folder. Existing names are never replaced by Save copy.";
        if (!Path.IsPathFullyQualified(typed) || PathUtil.SafetyComparer.Equals(destination, Path.GetFullPath(record.WorkingPath)))
        { screen.Problem = NewName; return; }
        // A name with a control character (the server's own, as proposed) is refused, as every new local name is (L-62).
        if (TerminalText.ControlNameProblem(Path.GetFileName(destination)) is { } control)
        { screen.Problem = control + " Type another name for the copy."; return; }
        // The destination is checked off the loop (review round 2, #3); Save copy starts when it answers, for this very path.
        var paths = _paths;
        var files = _jobs.FileOperations;
        string checking = "Checking " + TerminalText.PathEvidence(destination) + "…";
        screen.Message.SetEvidence(checking);
        CheckOffLoop(parent, () => paths.Refusal(destination) ??
                (!TerminalLocalFacts.IsOrdinaryDirectory(parent) || files.TryGetInfo(destination) is not null ? NewName : null),
            () => RemoteEditCurrent(screen) && screen.Stage == RemoteEditStage.SaveCopy && FieldOf(Page.RemoteEdit)?.Text == typed,
            problem =>
            {
                if (problem is not null) { screen.Problem = problem; return; }
                screen.Stage = RemoteEditStage.SavingCopy;
                screen.Problem = null;
                FieldOf(Page.RemoteEdit)?.Set("");
                TrackRemoteEditTask(screen, SaveRemoteEditCopyAsync(screen, record, destination, parent));
            }, late: problem => screen.Message.SetEvidence(problem.Shown), dropped: () => { if (screen.Problem == checking) screen.Problem = "Nothing was done: the page changed while the folder was checked."; });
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
                if (_paths.Refusal(destination) is { } refusal) throw new IOException(refusal);
                if (!TerminalLocalFacts.IsOrdinaryDirectory(parent) || _jobs.FileOperations.TryGetInfo(destination) is not null)
                    throw new IOException("The destination folder or new name changed; no copy was published.");
                return DestinationPathReview.Capture(parent, _jobs.FileOperations, ct.ThrowIfCancellationRequested);
            }, screen.Stop.Token).ConfigureAwait(false);
            string? lost = await _io.RunOwned(PathUtil.GetDeviceKey(parent), IoPriority.Interactive, ct =>
            {
                void Check()
                {
                    ct.ThrowIfCancellationRequested();
                    ownership?.Verify();
                    if (_paths.Refusal(destination) is { } refusal) throw new IOException(refusal);
                    if (!review.Matches(_jobs.FileOperations, ct.ThrowIfCancellationRequested))
                        throw new IOException("The destination folder changed during Save copy.");
                }
                Check();
                return EditSessionStore.PublishSaveCopy(sealedCopy, destination, _jobs.FileOperations, Check,
                    replaceExisting: false);
            }, screen.Stop.Token).ConfigureAwait(false);
            _owner.TryPost(() =>
            {
                if (_disposed) return;
                StatusEvidence("Saved a separate copy to " + TerminalText.PathEvidence(destination) +
                    ". The private edit stays open." + (lost is null ? "" : " " + TerminalText.Evidence(lost)));
                if (RemoteEditCurrent(screen)) { screen.Stage = RemoteEditStage.Ready; screen.Message.SetEvidence(StatusShown); }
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
                screen.Problem = "Save copy was not confirmed: " + error.Message + " The private edit is kept.";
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
        { screen.Problem = "The working copy cannot be reviewed completely. It is kept for recovery."; return; }
        screen.Stage = RemoteEditStage.ConfirmDiscard;
        screen.Problem = null;
        _field.Set("", 16);
    }

    private void DiscardRemoteEdit(RemoteEditScreen screen)
    {
        if (!RemoteEditCurrent(screen) || screen.Session is not { } record || screen.Working is not { } working ||
            screen.Stage != RemoteEditStage.ConfirmDiscard) return;
        if (!Typed(FieldText, "discard")) { screen.Problem = TypeWordRefusal("discard", "remove this private working copy"); return; }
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
                    _status = "Discarded the private edit. The server file was not changed.";
                }
                else
                {
                    screen.Stage = RemoteEditStage.Ready;
                    screen.Problem = result is null
                        ? "The working copy changed after review. F4 again before discarding; nothing was deleted."
                        : result.Issue ?? "Discard did not finish. The remaining files are kept for recovery.";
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
                screen.Problem = "Discard did not finish: " + error.Message + " The remaining files are kept.";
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
        internal string? Problem;
        internal int Index;
    }

    private RetainedEditList? _retainedEditList;

    private void OpenRetainedEdits()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        { _status = "Private edit sessions need the Unix edit-storage route in this terminal build."; return; }
        if (_exitWhenIdle || _foregroundLost) { _status = "The terminal is closing; retained edits cannot be opened."; return; }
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
            string state = Path.GetDirectoryName(_paths.Journals) ?? throw new IOException("No private edit state directory exists.");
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
                list.Problem = error.Message;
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
        { list.Problem = record.UnsupportedReason ?? "This retained edit needs a recovery review before it can be opened."; return; }
        if (record.IsNativeArchive)
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            { list.Problem = "This retained archive edit needs Unix private edit storage."; return; }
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
        { list.Problem = "This older ZIP edit uses a desktop-only route. Its private copy is retained for recovery."; return; }
        if (_remote?.Connections.Profile(record.ProfileId) is not { } profile)
        {
            list.Problem = "Reconnect to this exact server with Ctrl+L in a panel, then reopen E to resume its edit.";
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
        frame.Put(0, 0, "=^.^=  RETAINED EDITS / PRIVATE WORK", true, tone: FrameTone.Accent);
        frame.Put(2, 0, FitKeys(_width, "A working copy survives navigation and restart. Enter resumes an archive or connected server edit.",
                "Working copies survive restart; Enter resumes an edit."),
            limit: _width, tone: FrameTone.Muted);
        if (list.Rows is not { } rows)
            frame.Put(4, 0, list.Problem is null ? "Reading retained edit records…" : TerminalText.Evidence(list.Problem),
                limit: _width, tone: list.Problem is null ? FrameTone.Muted : FrameTone.Warning);
        else if (rows.Count == 0)
            frame.Put(4, 0, "No retained edits in this FileCat state profile.", tone: FrameTone.Success);
        else
        {
            int visible = Math.Max(1, _height - 13);
            int start = Math.Clamp(list.Index - visible / 2, 0, Math.Max(0, rows.Count - visible));
            for (int i = 0; i < visible && start + i < rows.Count; i++)
            {
                var row = rows[start + i];
                // A click chooses the edit; a double click resumes it, as Enter does (L-66).
                int clicked = start + i;
                ClickRow(4 + i, () => list.Index = clicked,
                    () => DispatchPageKey(new FileCat.Core.Commands.KeyChord("Enter", FileCat.Core.Commands.KeyMods.None), null));
                // The edited file's own name first, then where it lives: a cut row loses the end of the location, never
                // the name (L-64). Paths are path evidence.
                string text = !row.IsSupported ? "recovery  " + TerminalText.Evidence(row.Id ?? "unreadable record")
                    : row.IsRemote
                        ? "server   " + TerminalText.Evidence(row.DisplayName) + "  on " + TerminalText.Evidence(row.ServerDisplay) + ":" +
                            TerminalText.PathEvidence(row.RemotePath, TerminalText.PathStyle.Unix)
                        : "archive  " + TerminalText.Evidence(row.MemberDisplay) + "  in " + TerminalText.PathEvidence(row.ArchivePath);
                frame.Put(4 + i, 0, TerminalText.Cell((start + i == list.Index ? "> " : "  ") + text, _width),
                    tone: start + i == list.Index ? FrameTone.Target :
                    row.IsSupported ? FrameTone.Default : FrameTone.Warning);
            }
            var selected = rows[Math.Clamp(list.Index, 0, rows.Count - 1)];
            frame.Put(_height - 5, 0, TerminalText.TailCell("COPY  " + TerminalText.PathEvidence(selected.WorkingPath ?? "(unknown)"), _width),
                tone: FrameTone.Mark);
            frame.Put(_height - 4, 0, selected.IsSupported ? FitKeys(_width, "Record supported; the working file is checked before each action.",
                "Record supported; the working file is rechecked per action.")
                : "Record needs recovery; its private files are kept.", limit: _width,
                tone: selected.IsSupported ? FrameTone.Muted : FrameTone.Warning);
        }
        if (list.Problem is { Length: > 0 } problem)
            frame.Put(_height - 3, 0, TerminalText.Cell(TerminalText.Evidence(problem), _width), tone: FrameTone.Warning);
        frame.Put(_height - 1, 0, "Up/Down Select   PgUp/PgDn Page   Enter Resume   Esc Back", tone: FrameTone.Accent);
    }

    private void DrawRemoteEdit(TerminalFrame frame)
    {
        if (_remoteEdit is not { } screen) return;
        frame.Put(0, 0, "=^.^=  PRIVATE SERVER EDIT", true, tone: FrameTone.Accent);
        frame.Put(2, 0, TerminalText.TailCell("SERVER  " + TerminalText.PathEvidence(screen.Path), _width), tone: FrameTone.Target);
        frame.Put(3, 0, FitKeys(_width, "Your editor changes a retained private copy. FileCat writes to the server only after Commit.",
                "You edit a private copy; only Commit writes to the server."),
            limit: _width, tone: FrameTone.Muted);
        if (screen.Session is { } session)
        {
            frame.Put(5, 0, TerminalText.TailCell("COPY    " + TerminalText.PathEvidence(session.WorkingPath), _width),
                tone: FrameTone.Mark);
            frame.Put(6, 0, "Working copy: " + (screen.Working?.State.ToString() ?? "checking") +
                "    Base SHA-256 " + session.BaseSha256[..Math.Min(16, session.BaseSha256.Length)] + "…",
                limit: _width, tone: screen.Working?.State == EditState.Modified ? FrameTone.Warning : FrameTone.Muted);
        }
        switch (screen.Stage)
        {
            case RemoteEditStage.ConfirmCommit:
                string decision = screen.ServerCheck switch
                {
                    CommitCheck.Ready => "Server bytes still match the edit baseline. Enter commits the captured private copy.",
                    CommitCheck.ArchiveMissing => "Server name is missing. Type create, then press Enter, to create it again.",
                    _ => "Server bytes changed. Type overwrite, then press Enter, to replace that exact reviewed version.",
                };
                // Whole, on the two rows above the field: it was cut at 80 columns (L-62).
                var decisionRows = TerminalText.WordWrap(decision, Math.Max(1, _width - 1)).Take(2).ToArray();
                for (int i = 0; i < decisionRows.Length; i++)
                    frame.Put(8 + i, 0, decisionRows[i], limit: _width, tone:
                        screen.ServerCheck == CommitCheck.Ready ? FrameTone.Success : FrameTone.Warning);
                if (screen.ServerCheck != CommitCheck.Ready)
                    PutField(frame, 10, TypeWordLabel(screen.ServerCheck == CommitCheck.ArchiveMissing ? "create" : "overwrite"),
                        FrameTone.Warning);
                break;
            case RemoteEditStage.SaveCopy:
                frame.Put(8, 0, FitKeys(_width, "Save an independent copy to a new local file; the server and edit session stay as they are.",
                "Save a copy to a new local file; server and edit stay."),
                    limit: _width, tone: FrameTone.Muted);
                PutField(frame, 10, "New local path > ");
                break;
            case RemoteEditStage.ConfirmDiscard:
                frame.Put(8, 0, FitKeys(_width, "Discard deletes the private working copy. It does not change the server.",
                "Discard deletes the private copy; the server is unchanged."),
                    limit: _width, tone: FrameTone.Warning);
                PutField(frame, 10, TypeWordLabel("discard"), FrameTone.Warning);
                break;
            default:
                frame.Put(8, 0, screen.Stage switch
                {
                    RemoteEditStage.Preparing => "Copying server bytes into private edit storage…",
                    RemoteEditStage.ReadingWorking => "Checking the complete private working file…",
                    RemoteEditStage.ReadingServer => "Reading current server bytes and revision…",
                    RemoteEditStage.Capturing => "Sealing a private commit snapshot…",
                    RemoteEditStage.Committing => FitKeys(_width, "Commit job accepted. F12 shows its journal and server outcome.",
                "Commit job accepted; F12 shows its journal and outcome."),
                    RemoteEditStage.SavingCopy => "Writing a separate local copy…",
                    RemoteEditStage.Discarding => "Removing the reviewed private edit…",
                    RemoteEditStage.Failed => FitKeys(_width, "This edit could not be opened; its retained files remain available for recovery.",
                "This edit did not open; its files are kept for recovery."),
                    _ => FitKeys(_width, "Enter opens the editor or reviews a modified copy for commit.",
                "Enter opens the editor or reviews a changed copy."),
                }, limit: _width, tone: screen.Stage == RemoteEditStage.Failed ? FrameTone.Warning : FrameTone.Default);
                break;
        }
        // The page's message wraps in its own area, with F3 for the rest (M-74): a kept edit's path was cut at 60 and 80
        // columns, and with it the way to the edit.
        if (screen.Problem is { Length: > 0 })
            PutMessage(frame, 11, _height - 12, screen.Message.Shown!,
                screen.Stage == RemoteEditStage.Failed ? FrameTone.Warning : FrameTone.Muted);
        frame.Put(_height - 1, 0, screen.Stage switch
        {
            RemoteEditStage.Ready => FitKeys(_width,
                "Enter Edit/Review Commit   F4 Editor   F5 Save copy   F8 Discard   Esc Keep edit",
                "Enter Review  F4 Edit  F5 Copy  F8 Discard  Esc Keep"),
            RemoteEditStage.ConfirmCommit => "Enter Commit after review   Esc Keep edit",
            RemoteEditStage.SaveCopy => "Enter Save new copy   Esc Back",
            RemoteEditStage.ConfirmDiscard => "Enter Discard after typing   Esc Back",
            RemoteEditStage.Committing => "F12 Operations   Esc Leave review (job continues)",
            RemoteEditStage.SavingCopy or RemoteEditStage.Discarding => "Wait for outcome   F12 Operations",
            _ => "Esc Keep private edit   F12 Operations",
        }, limit: _width, tone: FrameTone.Accent);
    }
}
