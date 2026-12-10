using System.Collections.Concurrent;
using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Edits;

namespace FileCat.Terminal;

/// <summary>F4 in a writable outer archive: private edit, complete native review, explicit commit and retained recovery.</summary>
internal sealed partial class LocalTerminalSession
{
    private enum ArchiveEditStage
    {
        Preparing, Password, ReadingWorking, Ready, ReadingArchive, ConfirmCommit, Capturing, Committing,
        SaveCopy, SavingCopy, ConfirmDiscard, Discarding, Failed,
    }

    private sealed class ArchiveEditScreen(Location folder, ItemRef? item, string path)
    {
        internal readonly Location Folder = folder;
        internal readonly ItemRef? Item = item;
        internal readonly string Path = path;
        internal readonly CancellationTokenSource Stop = new();
        internal readonly List<Task> Tasks = [];
        internal volatile bool Closed;
        internal ArchiveEditStage Stage = ArchiveEditStage.Preparing;
        internal EditSessionRecord? Session;
        internal EditWorkingReview? Working;
        internal CommitCheck ArchiveCheck;
        internal string? ReviewedSha256;
        internal ArchiveJobPassword? Secret;
        internal bool PasswordForCommit;
        internal bool PasswordRetry;
        internal bool EditorOpen;
        internal bool PathsOpen;
        internal int PathsOffset;
        // A commit's outcome, evidence already (H-17), shown once the working copy is read again.
        internal string? CompletionNotice;
        internal readonly PageMessage Message = new();
        /// <summary>The page's message as raw text; <see cref="Message"/> also takes evidence, and escapes it once (H-17).</summary>
        internal string? Problem { get => Message.Text; set => Message.Text = value; }
    }

    private ArchiveEditScreen? _archiveEdit;
    private readonly ConcurrentDictionary<Task, byte> _archiveEditTasks = new();
    private readonly object _archiveCommitGate = new();
    private readonly EditCommitCustody<Job, EditCommitCopy, ArchiveJobPassword> _archiveCommits = new();
    private readonly List<Task> _archiveAcknowledgments = [];
    private readonly TerminalSecretField _archiveEditSecret = new();

    private ArchiveEditHost ArchiveEdits() => new(_jobs, EditStore(), _zip ?? throw new IOException("ZIP reader is unavailable."),
        _archives ?? throw new IOException("Archive reader is unavailable."));

    private bool ArchiveEditWorkActive
    {
        get
        {
            if (!_archiveEditTasks.IsEmpty) return true;
            lock (_archiveCommitGate) return _archiveAcknowledgments.Any(task => !task.IsCompleted);
        }
    }

    private void TrackArchiveEdit(ArchiveEditScreen screen, Task task)
    {
        screen.Tasks.Add(task);
        _archiveEditTasks.TryAdd(task, 0);
        _ = task.ContinueWith(finished =>
        {
            _archiveEditTasks.TryRemove(finished, out _);
            if (Volatile.Read(ref _exitWhenIdle)) _owner.TryPost(Update);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private bool ArchiveEditCurrent(ArchiveEditScreen screen) =>
        !_disposed && !screen.Closed && ReferenceEquals(_archiveEdit, screen);

    private void OpenArchiveEdit() => OpenArchiveEdit(pathChecked: false);

    private void OpenArchiveEdit(bool pathChecked)
    {
        if (!CanHandOff(out string refusal)) { _status = refusal; return; }
        if (!Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.File ||
            entry.Has(EntryFlags.Link | EntryFlags.Unavailable) || Active.Location is not { } folder ||
            !InArchiveLocation(folder) || Active.Provider is null)
        { _status = "Focus one ordinary archive file member for F4."; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = "Wait for a complete archive listing, then review F4 again."; return; }
        // The archive file's refusal stats its path: read off the loop (review round 4, #7).
        if (!pathChecked) { WhenLocationAllowed(folder, PanelAsNow(), () => OpenArchiveEdit(pathChecked: true)); return; }
        var item = Active.Provider.GetItemRef(folder, entry);
        if (item.ArchiveRevision is null)
        { _status = item.ArchiveMutationProblem ?? "This member needs a fresh writable archive listing."; return; }
        CloseArchiveEdit();
        string path = folder.Container?.Path ?? "";
        var screen = _archiveEdit = new ArchiveEditScreen(folder, item, path);
        _page = Page.ArchiveEdit;
        TrackArchiveEdit(screen, PrepareArchiveEditAsync(screen, null));
    }

    /// <summary>A failure a test makes the direct edit's preparation meet, as the archive reader or the store raises one.</summary>
    internal Func<Exception>? ArchiveEditFailureForTests { get; set; }

    private async Task PrepareArchiveEditAsync(ArchiveEditScreen screen, ArchiveJobPassword? password)
    {
        bool triedPassword = password is not null;
        try
        {
            if (ArchiveEditFailureForTests?.Invoke() is { } injected) throw injected;
            using var read = ProviderReadLease.Capture(_providers, [screen.Folder]);
            var prepared = await _io.RunOwned(PathUtil.GetDeviceKey(screen.Path), IoPriority.Interactive, ct =>
            {
                var host = ArchiveEdits();
                using var review = host.ReviewSelectionAsync(screen.Item ?? throw new IOException("The selected member was lost."),
                    password, ct).GetAwaiter().GetResult();
                return EditSessionPreparation.Prepare(_providers.For(screen.Folder),
                    () => host.Find(review), (_, stop) => host.Create(review, screen.Item!.Name, stop),
                    () => _jobs.BeginDirectMutation(), ct.ThrowIfCancellationRequested, ct);
            }, screen.Stop.Token).ConfigureAwait(false);
            _owner.TryPost(() =>
            {
                if (!ArchiveEditCurrent(screen)) return;
                screen.Session = prepared.Session;
                if (prepared.Created)
                {
                    screen.Working = new(EditState.Unchanged, prepared.Session.BaseSha256);
                    screen.Stage = ArchiveEditStage.Ready;
                    screen.Problem = "A private copy is retained. Enter opens your editor; F4 later resumes it.";
                }
                else ReadArchiveEditWorking(screen);
                Changed?.Invoke();
            });
        }
        catch (ArchiveWriteException error) when (error.Reason == ArchiveWriteReason.PasswordRequired ||
            triedPassword && error.Reason == ArchiveWriteReason.InvalidArchive)
        { _owner.TryPost(() => ShowArchiveEditPassword(screen, forCommit: false, retry: triedPassword)); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException or ArchiveWriteException)
        {
            _owner.TryPost(() =>
            {
                if (!ArchiveEditCurrent(screen)) return;
                screen.Stage = ArchiveEditStage.Failed;
                // What was kept, and where, in the terminal's words (M-74), not the desktop's "File → Edit sessions".
                screen.Message.SetEvidence(TerminalText.Evidence("Direct edit was refused: " + ArchiveEditError(error)) +
                    (RetainedEditEvidence(error) is { } retained ? " " + retained :
                        TerminalText.Evidence(" Extract with F5 to edit a separate copy.")));
                Changed?.Invoke();
            });
        }
        finally { password?.Dispose(); }
    }

    private void ReadArchiveEditWorking(ArchiveEditScreen screen)
    {
        if (!ArchiveEditCurrent(screen) || screen.Session is not { } record) return;
        screen.Stage = ArchiveEditStage.ReadingWorking;
        screen.Problem = null;
        TrackArchiveEdit(screen, ReadArchiveEditWorkingAsync(screen, record));
    }

    private async Task ReadArchiveEditWorkingAsync(ArchiveEditScreen screen, EditSessionRecord record)
    {
        try
        {
            var local = Location.FileSystem(record.WorkingPath);
            var review = await _io.RunOwned(_providers.For(local).GetDeviceKey(local), IoPriority.Interactive,
                ct => EditStore().ReviewWorking(record, _providers.For(local), ct.ThrowIfCancellationRequested),
                screen.Stop.Token).ConfigureAwait(false);
            _owner.TryPost(() =>
            {
                if (!ArchiveEditCurrent(screen)) return;
                screen.Working = review;
                screen.Stage = ArchiveEditStage.Ready;
                if (screen.CompletionNotice is { } notice) screen.Message.SetEvidence(notice);
                else screen.Problem = review.State switch
                {
                    EditState.Modified => "Working copy differs from its archive baseline. Enter reviews Commit.",
                    EditState.Missing => "The working file is missing. This retained edit needs recovery or discard.",
                    EditState.Unavailable => "The working file is unavailable now. Close the editor and review again.",
                    _ => "No uncommitted changes. Enter opens the editor again.",
                };
                screen.CompletionNotice = null;
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        { _owner.TryPost(() => { if (ArchiveEditCurrent(screen)) { screen.Stage = ArchiveEditStage.Failed; screen.Problem = error.Message + " The private edit is kept."; Changed?.Invoke(); } }); }
    }

    private void StartArchiveEditor(ArchiveEditScreen screen)
    {
        if (!ArchiveEditCurrent(screen) || screen.Session is not { } record || screen.Stage != ArchiveEditStage.Ready) return;
        if (!CanHandOff(out string refusal)) { screen.Problem = refusal; return; }
        if (screen.Working?.State is EditState.Missing or EditState.Unavailable)
        { screen.Problem = "The retained working file is unavailable; reopen F4 after checking it."; return; }
        if (TerminalHandoff.EditorCommand(out string problem) is not { } editor)
        { screen.Problem = problem; return; }
        screen.EditorOpen = true;
        _handoff = new TerminalHandoff(editor.Executable, [.. editor.Arguments, record.WorkingPath],
            Path.GetDirectoryName(record.WorkingPath)!,
            "filecat-tui: private edit of " + TerminalText.PathEvidence(record.MemberDisplay, TerminalText.PathStyle.Unix) +
            " in " + TerminalText.PathEvidence(record.ArchivePath) +
            ". Saving in the editor changes only the private copy; return to FileCat to review Commit.",
            record.WorkingPath, null);
        HandoffRequested?.Invoke();
    }

    private void AfterArchiveEditor(TerminalHandoff handoff)
    {
        if (_archiveEdit is not { EditorOpen: true, Session: { } session } screen ||
            handoff.EditedPath != session.WorkingPath) return;
        screen.EditorOpen = false;
        ReadArchiveEditWorking(screen);
    }

    private void BeginArchiveCommitReview(ArchiveEditScreen screen)
    {
        if (!ArchiveEditCurrent(screen) || screen.Session is not { } record || screen.Stage != ArchiveEditStage.Ready ||
            screen.Working?.State != EditState.Modified) return;
        screen.Stage = ArchiveEditStage.ReadingArchive;
        screen.Problem = null;
        TrackArchiveEdit(screen, ReviewArchiveEditCommitAsync(screen, record, CloneArchivePassword(screen.Secret)));
    }

    private async Task ReviewArchiveEditCommitAsync(ArchiveEditScreen screen, EditSessionRecord record,
        ArchiveJobPassword? password)
    {
        bool triedPassword = password is not null;
        try
        {
            var result = await _io.RunOwned(PathUtil.GetDeviceKey(record.ArchivePath), IoPriority.Interactive, ct =>
            {
                using var review = ArchiveEdits().ReviewRetainedAsync(record, password, ct).GetAwaiter().GetResult();
                return (Check: ArchiveEdits().Check(record, review), Sha: review.SourceSha256);
            }, screen.Stop.Token).ConfigureAwait(false);
            _owner.TryPost(() =>
            {
                if (!ArchiveEditCurrent(screen)) return;
                screen.ArchiveCheck = result.Check;
                screen.ReviewedSha256 = result.Sha;
                if (result.Check == CommitCheck.MemberChanged)
                {
                    screen.Stage = ArchiveEditStage.Ready;
                    screen.Problem = "The original member changed, vanished or became ambiguous. Save a separate copy with F5.";
                }
                else
                {
                    screen.Stage = ArchiveEditStage.ConfirmCommit;
                    screen.Problem = null;
                    // The commit review's own field, also when Help covers it (H-07); Enter began it and commits it (C-01).
                    FieldOf(Page.ArchiveEdit)?.Set("", 16);
                    AskFirst(Page.ArchiveEdit);
                }
                Changed?.Invoke();
            });
        }
        catch (ArchiveWriteException error) when (error.Reason == ArchiveWriteReason.PasswordRequired ||
            triedPassword && error.Reason == ArchiveWriteReason.InvalidArchive)
        { _owner.TryPost(() => ShowArchiveEditPassword(screen, forCommit: true, retry: triedPassword)); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException or ArchiveWriteException)
        { _owner.TryPost(() => { if (ArchiveEditCurrent(screen)) { screen.Stage = ArchiveEditStage.Ready; screen.Problem = "Cannot review this archive for Commit: " + ArchiveEditError(error) + " The private edit is kept."; Changed?.Invoke(); } }); }
        finally { password?.Dispose(); }
    }

    private void ConfirmArchiveEditCommit(ArchiveEditScreen screen)
    {
        if (!ArchiveEditCurrent(screen) || screen.Session is not { } record ||
            screen.Stage != ArchiveEditStage.ConfirmCommit || screen.Working?.State != EditState.Modified) return;
        // Only a changed archive asks for a word, and only then is the field shown and fed: an unchanged one commits on
        // Enter, whatever a hidden field might hold.
        if (screen.ArchiveCheck == CommitCheck.ArchiveChanged && !Typed(FieldText, "rebase"))
        { screen.Problem = TypeWordRefusal("rebase", "apply this edit to the reviewed changed archive"); return; }
        screen.Stage = ArchiveEditStage.Capturing;
        screen.Problem = null;
        _field.Set("");
        TrackArchiveEdit(screen, CaptureArchiveEditCommitAsync(screen, record, CloneArchivePassword(screen.Secret)));
    }

    private async Task CaptureArchiveEditCommitAsync(ArchiveEditScreen screen, EditSessionRecord record,
        ArchiveJobPassword? password)
    {
        EditCommitCopy? copy = null;
        ArchiveJobPassword? readback = null;
        ArchiveEditHost.Review? reviewForSubmit = null;
        FileCat.Core.State.AccountMutationCoordinator.Lease? ownership = null;
        bool transferred = false;
        try
        {
            ownership = _jobs.BeginDirectMutation();
            var result = await _io.RunOwned(PathUtil.GetDeviceKey(record.ArchivePath), IoPriority.Interactive, ct =>
            {
                var host = ArchiveEdits();
                // The review's secret is transferred to the job at submission. The UI review owns a separate clone,
                // so releasing this task's input cannot dispose the worker's password after registration.
                var reviewPassword = CloneArchivePassword(password);
                try { reviewForSubmit = host.ReviewRetainedAsync(record, reviewPassword, ct).GetAwaiter().GetResult(); }
                catch { reviewPassword?.Dispose(); throw; }
                if (reviewForSubmit.SourceSha256 != screen.ReviewedSha256 ||
                    host.Check(record, reviewForSubmit) != screen.ArchiveCheck)
                    throw new IOException("The archive changed after review. Return to F4 and review Commit again.");
                copy = EditStore().PrepareCommit(record, _paths.Scratch, ct, ct.ThrowIfCancellationRequested);
                var plan = host.Plan(record, reviewForSubmit, copy, screen.ArchiveCheck == CommitCheck.ArchiveChanged);
                readback = reviewForSubmit.CopyPassword();
                return (Host: host, Plan: plan);
            }, screen.Stop.Token).ConfigureAwait(false);
            lock (_admission)
            {
                if (!ArchiveEditCurrent(screen)) return;
                Job? registered = null;
                try
                {
                    var sealedCopy = copy ?? throw new IOException("No sealed edit copy exists.");
                    var retainedPassword = readback;
                    var job = result.Host.Submit(result.Plan, reviewForSubmit!, accepted =>
                    {
                        registered = accepted;
                        lock (_archiveCommitGate) _archiveCommits.Register(accepted, record, sealedCopy, retainedPassword);
                    }, "Commit " + record.MemberDisplay + " in " + Path.GetFileName(record.ArchivePath));
                    transferred = true;
                    readback = null;
                    screen.Secret?.Dispose(); screen.Secret = null;
                    _owner.TryPost(() =>
                    {
                        if (!ArchiveEditCurrent(screen) || screen.Stage != ArchiveEditStage.Capturing) return;
                        screen.Stage = ArchiveEditStage.Committing;
                        screen.Problem = job.ShortId + " accepted. F12 opens its operation and journal.";
                        Changed?.Invoke();
                    });
                }
                catch
                {
                    if (registered is not null)
                        lock (_archiveCommitGate) _archiveCommits.AbandonRegistration(registered);
                    throw;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or InvalidOperationException or ArgumentException or ArchiveWriteException)
        { _owner.TryPost(() => { if (ArchiveEditCurrent(screen)) { screen.Stage = ArchiveEditStage.Ready; screen.Problem = "Commit was not admitted: " + ArchiveEditError(error) + " The private edit is kept."; Changed?.Invoke(); } }); }
        finally
        {
            try { if (!transferred) copy?.Dispose(); }
            finally { readback?.Dispose(); reviewForSubmit?.Dispose(); password?.Dispose(); ownership?.Dispose(); }
        }
    }

    private void BeginArchiveEditAcknowledgment(Job job)
    {
        EditCommitCustody<Job, EditCommitCopy, ArchiveJobPassword>.Pending? pending;
        lock (_archiveCommitGate)
        {
            if (!_archiveCommits.TryBeginFinish(job, job.State, out pending)) return;
            var task = Task.Run(() => FinishArchiveEditCommitAsync(job, pending!));
            _archiveAcknowledgments.Add(task);
            _ = task.ContinueWith(_ => { if (Volatile.Read(ref _exitWhenIdle)) _owner.TryPost(Update); },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private async Task FinishArchiveEditCommitAsync(Job job,
        EditCommitCustody<Job, EditCommitCopy, ArchiveJobPassword>.Pending pending)
    {
        string result;
        EditSessionRecord? updated = null;
        try
        {
            if (EditCommitCustody<Job, EditCommitCopy, ArchiveJobPassword>.CanAcknowledge(pending.Session,
                job.State, ArchiveEditHost.HasPublication(job)))
            {
                updated = await _io.RunOwned(PathUtil.GetDeviceKey(pending.Session.ArchivePath), IoPriority.Normal,
                    ct => ArchiveEdits().AcknowledgeAsync(job, pending.Session, pending.Copy,
                        pending.ReadbackPassword, ct).GetAwaiter().GetResult(), CancellationToken.None).ConfigureAwait(false);
                result = "Committed and verified " + TerminalText.PathEvidence(pending.Session.MemberDisplay, TerminalText.PathStyle.Unix) +
                    " in " + TerminalText.PathEvidence(pending.Session.ArchivePath) + ". The private edit stays open.";
            }
            else result = "The archive commit was not confirmed. The previous edit baseline and private copy are kept; inspect F12.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or InvalidOperationException or ArchiveWriteException)
        { result = "Commit finished, but the saved member was not acknowledged: " + TerminalText.Evidence(ArchiveEditError(error)) + " The private edit is kept."; }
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
                lock (_archiveCommitGate) _archiveCommits.CompleteFinish(job, job.State);
        }
        _owner.TryPost(() =>
        {
            if (_disposed) return;
            // Evidence: its names and paths, and any failure's text, were escaped as it was made (H-17).
            StatusEvidence(result);
            if (_archiveEdit is { } screen && screen.Session?.Id == pending.Session.Id)
            {
                screen.Stage = ArchiveEditStage.Ready;
                screen.Message.SetEvidence(result);
                if (updated is not null)
                {
                    screen.Session = updated;
                    screen.CompletionNotice = result;
                    ReadArchiveEditWorking(screen);
                }
            }
            Changed?.Invoke();
        });
    }

    private static string ArchiveEditError(Exception error) => error is ArchiveWriteException write
        ? ArchiveWriteMessages.ForUser(write, null, null) : error.Message;

    private static ArchiveJobPassword? CloneArchivePassword(ArchiveJobPassword? secret)
    {
        if (secret is null) return null;
        using var grant = secret.CreateGrant();
        return grant.UseOnce(value => new ArchiveJobPassword(value));
    }

    private void ShowArchiveEditPassword(ArchiveEditScreen screen, bool forCommit, bool retry)
    {
        if (!ArchiveEditCurrent(screen)) return;
        ClearArchiveEditSecret();
        screen.Secret?.Dispose(); screen.Secret = null;
        screen.PasswordForCommit = forCommit;
        screen.PasswordRetry = retry;
        screen.Stage = ArchiveEditStage.Password;
        screen.Problem = retry ? "That password did not unlock a verifiable archive. Try again or Esc to keep the edit." :
            "Enter this archive's existing password to review its complete member set.";
        Changed?.Invoke();
    }

    private void AcceptArchiveEditPassword(ArchiveEditScreen screen)
    {
        if (!ArchiveEditCurrent(screen) || screen.Stage != ArchiveEditStage.Password) return;
        if (_archiveEditSecret.Length == 0) { screen.Problem = "Enter the existing archive password, or Esc to keep the private edit."; return; }
        ArchiveJobPassword password;
        try { password = new ArchiveJobPassword(_archiveEditSecret.Span); }
        catch (ArgumentException error) { screen.Problem = error.Message; return; }
        ClearArchiveEditSecret();
        if (screen.PasswordForCommit && screen.Session is { } record)
        {
            screen.Secret = password;
            screen.Stage = ArchiveEditStage.ReadingArchive;
            screen.Problem = null;
            TrackArchiveEdit(screen, ReviewArchiveEditCommitAsync(screen, record, CloneArchivePassword(password)));
        }
        else
        {
            screen.Stage = ArchiveEditStage.Preparing;
            screen.Problem = null;
            TrackArchiveEdit(screen, PrepareArchiveEditAsync(screen, password));
        }
    }

    private void AppendArchiveEditSecret(ArchiveEditScreen screen, string value)
    {
        if (!_archiveEditSecret.Append(value))
        { screen.Problem = "Password input must be one line of at most 1,024 characters."; return; }
        screen.Problem = null;
    }

    private void ClearArchiveEditSecret()
    {
        _archiveEditSecret.Clear();
    }

    private void ArchiveEditKey(KeyChord key, string? text)
    {
        if (_archiveEdit is not { } screen) return;
        if (screen.PathsOpen)
        {
            if (key == new KeyChord("Escape", KeyMods.None) || key == new KeyChord("F3", KeyMods.None))
            { screen.PathsOpen = false; return; }
            if (key.Mods == KeyMods.None)
            {
                int page = Math.Max(1, _height - 6);
                screen.PathsOffset = key.Key switch
                {
                    "Up" => Math.Max(0, screen.PathsOffset - 1),
                    "Down" => screen.PathsOffset + 1,
                    "PageUp" => Math.Max(0, screen.PathsOffset - page),
                    "PageDown" => screen.PathsOffset + page,
                    "Home" => 0,
                    "End" => int.MaxValue,
                    _ => screen.PathsOffset,
                };
            }
            return;
        }
        // F3 shows the paths and the whole message, in every stage that has a message (M-53).
        if (key == new KeyChord("F3", KeyMods.None) && (screen.Problem is { Length: > 0 } ||
            screen.Session is not null && screen.Stage is ArchiveEditStage.Ready or ArchiveEditStage.ConfirmCommit))
        { screen.PathsOpen = true; screen.PathsOffset = 0; return; }
        if (key == new KeyChord("F12", KeyMods.None))
        {
            if (screen.Stage is ArchiveEditStage.SavingCopy or ArchiveEditStage.Discarding)
            { screen.Problem = "Wait for this private-file operation to finish."; return; }
            CloseArchiveEdit(); OpenOperations(); return;
        }
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            if (screen.Stage is ArchiveEditStage.SavingCopy or ArchiveEditStage.Discarding)
            { screen.Problem = "Wait for this private-file operation to finish."; return; }
            if (screen.Stage == ArchiveEditStage.Password && screen.PasswordForCommit)
            {
                ClearArchiveEditSecret(); screen.Stage = ArchiveEditStage.Ready;
                screen.Problem = "Commit review canceled. The private edit is kept."; return;
            }
            if (screen.Stage is ArchiveEditStage.ConfirmCommit or ArchiveEditStage.SaveCopy or ArchiveEditStage.ConfirmDiscard)
            { screen.Stage = ArchiveEditStage.Ready; _field.Set(""); return; }
            CloseArchiveEdit(); return;
        }
        if (screen.Stage == ArchiveEditStage.Password)
        {
            if (key == new KeyChord("Enter", KeyMods.None)) { AcceptArchiveEditPassword(screen); return; }
            // One secret field for every password prompt (H-06): Backspace ("Back"), Ctrl+U, and text typed with
            // Shift or AltGr (H-15); capitals arrive with Shift.
            switch (_archiveEditSecret.Key(key, text))
            {
                case TerminalSecretField.Outcome.Changed: screen.Problem = null; break;
                case TerminalSecretField.Outcome.Refused:
                    screen.Problem = "Password input must be one line of at most 1,024 characters."; break;
            }
            return;
        }
        if (screen.Stage == ArchiveEditStage.Ready && key.Mods == KeyMods.None)
        {
            switch (key.Key)
            {
                case "F4": StartArchiveEditor(screen); return;
                case "F5": BeginArchiveEditSaveCopy(screen); return;
                case "F8": BeginArchiveEditDiscard(screen); return;
                case "Enter":
                    if (screen.Working?.State == EditState.Modified) BeginArchiveCommitReview(screen);
                    else StartArchiveEditor(screen);
                    return;
            }
        }
        else if (screen.Stage == ArchiveEditStage.ConfirmCommit)
        {
            if (key == new KeyChord("Enter", KeyMods.None)) { ConfirmArchiveEditCommit(screen); return; }
            if (screen.ArchiveCheck == CommitCheck.ArchiveChanged) Edit(key, text);
        }
        else if (screen.Stage == ArchiveEditStage.SaveCopy)
        {
            if (key == new KeyChord("Enter", KeyMods.None)) { SaveArchiveEditCopy(screen); return; }
            Edit(key, text);
        }
        else if (screen.Stage == ArchiveEditStage.ConfirmDiscard)
        {
            if (key == new KeyChord("Enter", KeyMods.None)) { DiscardArchiveEdit(screen); return; }
            Edit(key, text);
        }
    }

    private void PasteArchiveEdit(string value)
    {
        if (_archiveEdit is not { } screen) return;
        if (screen.Stage == ArchiveEditStage.Password)
        {
            string line = value.TrimEnd('\r', '\n');
            AppendArchiveEditSecret(screen, line);
        }
        // A paste goes where typing goes: the commit's field exists only for a changed archive.
        else if (screen.Stage is ArchiveEditStage.SaveCopy or ArchiveEditStage.ConfirmDiscard ||
            screen.Stage == ArchiveEditStage.ConfirmCommit && screen.ArchiveCheck == CommitCheck.ArchiveChanged)
            screen.Problem = _field.PasteLine(value);
    }

    private void BeginArchiveEditSaveCopy(ArchiveEditScreen screen)
    {
        if (!ArchiveEditCurrent(screen) || screen.Session is not { } record || screen.Stage != ArchiveEditStage.Ready) return;
        if (screen.Working?.State is EditState.Missing or EditState.Unavailable)
        { screen.Problem = "The private file cannot be read completely; check it before Save copy."; return; }
        const string NoTarget = "Open an ordinary local folder in the TARGET panel for Save copy.";
        if (Target.Location is not { IsFileSystem: true } target) { screen.Problem = NoTarget; return; }
        // The TARGET folder is checked off the loop (review round 2, #3); the path field opens when it answers.
        var paths = _paths;
        string checking = "Checking " + TerminalText.PathEvidence(target.Path) + "…";
        screen.Message.SetEvidence(checking);
        CheckOffLoop(target.Path, () => paths.Refusal(target.Path) is null && TerminalLocalFacts.IsOrdinaryDirectory(target.Path),
            () => ArchiveEditCurrent(screen) && screen.Stage == ArchiveEditStage.Ready && Equals(Target.Location, target),
            ordinary =>
            {
                if (!ordinary) { screen.Problem = NoTarget; return; }
                // The page's own field, whatever covers the page as the answer lands: Help's or a question's field never
                // gets the path, and the page never offers another page's stale text (review round 3, M3).
                if (FieldOf(Page.ArchiveEdit) is not { } field) return;
                field.Set(Path.Join(target.Path, record.DisplayName), 4096);
                screen.Stage = ArchiveEditStage.SaveCopy;
                screen.Problem = null;
            }, late: problem => screen.Message.SetEvidence(problem.Shown), dropped: () => { if (screen.Problem == checking) screen.Problem = "Nothing was done: the page changed while the folder was checked."; });
    }

    private void SaveArchiveEditCopy(ArchiveEditScreen screen)
    {
        if (!ArchiveEditCurrent(screen) || screen.Session is not { } record || screen.Stage != ArchiveEditStage.SaveCopy) return;
        string typed = FieldText, destination;
        try { destination = Path.GetFullPath(typed); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { screen.Problem = "The local destination path is invalid."; return; }
        string parent = Path.GetDirectoryName(destination)!;
        const string NewName = "Choose a new file under an ordinary local folder. Save copy never replaces an existing name.";
        if (!Path.IsPathFullyQualified(typed) || PathUtil.SafetyComparer.Equals(destination, Path.GetFullPath(record.WorkingPath)))
        { screen.Problem = NewName; return; }
        // The destination is checked off the loop (review round 2, #3); Save copy starts when it answers, for this very path.
        var paths = _paths;
        var files = _jobs.FileOperations;
        string checking = "Checking " + TerminalText.PathEvidence(destination) + "…";
        screen.Message.SetEvidence(checking);
        CheckOffLoop(parent, () => paths.Refusal(destination) ??
                (!TerminalLocalFacts.IsOrdinaryDirectory(parent) || files.TryGetInfo(destination) is not null ? NewName : null),
            () => ArchiveEditCurrent(screen) && screen.Stage == ArchiveEditStage.SaveCopy && FieldOf(Page.ArchiveEdit)?.Text == typed,
            problem =>
            {
                if (problem is not null) { screen.Problem = problem; return; }
                screen.Stage = ArchiveEditStage.SavingCopy;
                screen.Problem = null;
                FieldOf(Page.ArchiveEdit)?.Set("");
                TrackArchiveEdit(screen, SaveArchiveEditCopyAsync(screen, record, destination, parent));
            }, late: problem => screen.Message.SetEvidence(problem.Shown), dropped: () => { if (screen.Problem == checking) screen.Problem = "Nothing was done: the page changed while the folder was checked."; });
    }

    private async Task SaveArchiveEditCopyAsync(ArchiveEditScreen screen, EditSessionRecord record,
        string destination, string parent)
    {
        EditCommitCopy? copy = null;
        FileCat.Core.State.AccountMutationCoordinator.Lease? ownership = null;
        try
        {
            ownership = _jobs.BeginDirectMutation();
            var local = Location.FileSystem(record.WorkingPath);
            copy = await _io.RunOwned(_providers.For(local).GetDeviceKey(local), IoPriority.Interactive,
                ct => EditStore().CaptureSaveCopy(record, _paths.Scratch, _providers.For(local), ct.ThrowIfCancellationRequested),
                screen.Stop.Token).ConfigureAwait(false);
            var sealedCopy = copy;
            var folder = await _io.RunOwned(PathUtil.GetDeviceKey(parent), IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                if (_paths.Refusal(destination) is { } pathProblem) throw new IOException(pathProblem);
                if (!TerminalLocalFacts.IsOrdinaryDirectory(parent) || _jobs.FileOperations.TryGetInfo(destination) is not null)
                    throw new IOException("The destination folder or new name changed; no copy was published.");
                return DestinationPathReview.Capture(parent, _jobs.FileOperations, ct.ThrowIfCancellationRequested);
            }, screen.Stop.Token).ConfigureAwait(false);
            string? lost = await _io.RunOwned(PathUtil.GetDeviceKey(parent), IoPriority.Interactive, ct =>
            {
                void Check()
                {
                    ct.ThrowIfCancellationRequested(); ownership?.Verify();
                    if (_paths.Refusal(destination) is { } pathProblem) throw new IOException(pathProblem);
                    if (!folder.Matches(_jobs.FileOperations, ct.ThrowIfCancellationRequested))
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
                if (ArchiveEditCurrent(screen)) { screen.Stage = ArchiveEditStage.Ready; screen.Message.SetEvidence(StatusShown); }
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or InvalidOperationException)
        { _owner.TryPost(() => { if (ArchiveEditCurrent(screen)) { screen.Stage = ArchiveEditStage.Ready; screen.Problem = "Save copy was not confirmed: " + error.Message + " The private edit is kept."; Changed?.Invoke(); } }); }
        finally { try { copy?.Dispose(); } finally { ownership?.Dispose(); } }
    }

    private void BeginArchiveEditDiscard(ArchiveEditScreen screen)
    {
        if (!ArchiveEditCurrent(screen) || screen.Session is not { } record || screen.Stage != ArchiveEditStage.Ready) return;
        lock (_archiveCommitGate)
            if (_archiveCommits.AnyForSession(record.Id))
            { screen.Problem = "A commit still owns this private edit; inspect F12 before discarding."; return; }
        if (screen.Working is not { } working || !new EditDiscardReview(record, working).CanConfirm)
        { screen.Problem = "The working copy cannot be reviewed completely. It is kept for recovery."; return; }
        screen.Stage = ArchiveEditStage.ConfirmDiscard;
        screen.Problem = null;
        _field.Set("", 16);
    }

    private void DiscardArchiveEdit(ArchiveEditScreen screen)
    {
        if (!ArchiveEditCurrent(screen) || screen.Session is not { } record || screen.Working is not { } working ||
            screen.Stage != ArchiveEditStage.ConfirmDiscard) return;
        if (!Typed(FieldText, "discard")) { screen.Problem = TypeWordRefusal("discard", "remove this private working copy"); return; }
        screen.Stage = ArchiveEditStage.Discarding;
        screen.Problem = null;
        _field.Set("");
        TrackArchiveEdit(screen, DiscardArchiveEditAsync(screen, new EditDiscardReview(record, working)));
    }

    private async Task DiscardArchiveEditAsync(ArchiveEditScreen screen, EditDiscardReview review)
    {
        try
        {
            using var owner = _jobs.BeginDirectMutation();
            var local = Location.FileSystem(review.Session.WorkingPath);
            var result = await _io.RunOwned(_providers.For(local).GetDeviceKey(local), IoPriority.Interactive,
                ct => review.Execute(EditStore(), _providers.For(local), ct.ThrowIfCancellationRequested, ct),
                screen.Stop.Token).ConfigureAwait(false);
            _owner.TryPost(() =>
            {
                if (!ArchiveEditCurrent(screen)) return;
                if (result is { Complete: true })
                {
                    CloseArchiveEdit();
                    _status = "Discarded the private edit. The archive was not changed.";
                }
                else
                {
                    screen.Stage = ArchiveEditStage.Ready;
                    screen.Problem = result is null
                        ? "The working copy changed after review. F4 again before discarding; nothing was deleted."
                        : result.Issue ?? "Discard did not finish. The remaining files are kept for recovery.";
                }
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        { _owner.TryPost(() => { if (ArchiveEditCurrent(screen)) { screen.Stage = ArchiveEditStage.Ready; screen.Problem = "Discard did not finish: " + error.Message + " The private edit is kept."; Changed?.Invoke(); } }); }
    }

    private void CloseArchiveEdit()
    {
        lock (_admission)
        {
            if (_archiveEdit is { } screen)
            {
                screen.Closed = true;
                screen.Stop.Cancel();
                screen.Secret?.Dispose(); screen.Secret = null;
                if (screen.Tasks.Count != 0)
                    _ = Task.WhenAll(screen.Tasks).ContinueWith(_ => screen.Stop.Dispose(), TaskScheduler.Default);
                else screen.Stop.Dispose();
            }
            ClearArchiveEditSecret();
            _archiveEdit = null;
            ClosePage(Page.ArchiveEdit);
        }
    }

    private void DrainArchiveEditTasks()
    {
        var tasks = _archiveEditTasks.Keys.ToArray();
        if (tasks.Length != 0) Task.WhenAll(tasks).GetAwaiter().GetResult();
    }

    private void DrainArchiveEditAcknowledgments()
    {
        Task[] tasks;
        lock (_archiveCommitGate) tasks = _archiveAcknowledgments.ToArray();
        if (tasks.Length != 0) Task.WhenAll(tasks).GetAwaiter().GetResult();
    }

    private void DrawArchiveEdit(TerminalFrame frame)
    {
        if (_archiveEdit is not { } screen) return;
        if (screen.PathsOpen) { DrawArchiveEditPaths(frame, screen); return; }
        frame.Put(0, 0, "=^.^=  PRIVATE ARCHIVE EDIT", true, tone: FrameTone.Accent);
        frame.Put(2, 0, TerminalText.TailCell("ARCHIVE  " + TerminalText.PathEvidence(screen.Path), _width), tone: FrameTone.Target);
        PutArchiveEditNote(frame, 3,
            "Your editor changes a retained private copy. FileCat writes the archive only after Commit.", FrameTone.Muted);
        if (screen.Session is { } session)
        {
            frame.Put(5, 0, TerminalText.TailCell("MEMBER   " + TerminalText.PathEvidence(session.MemberDisplay, TerminalText.PathStyle.Unix), _width),
                tone: FrameTone.Target);
            frame.Put(6, 0, TerminalText.TailCell("COPY     " + TerminalText.PathEvidence(session.WorkingPath), _width),
                tone: FrameTone.Mark);
            frame.Put(7, 0, "Working copy: " + (screen.Working?.State.ToString() ?? "checking") +
                "    Base SHA-256 " + session.BaseSha256[..Math.Min(16, session.BaseSha256.Length)] + "…",
                limit: _width, tone: screen.Working?.State == EditState.Modified ? FrameTone.Warning : FrameTone.Muted);
        }
        switch (screen.Stage)
        {
            case ArchiveEditStage.Password:
                PutArchiveEditNote(frame, 9, screen.PasswordRetry
                    ? "Wrong password or archive changed. Try again or Esc to keep the edit."
                    : "Existing archive password; held only for this review and the verified Commit.",
                    screen.PasswordRetry ? FrameTone.Warning : FrameTone.Muted);
                const string label = "Password > ";
                frame.Put(11, 0, TerminalText.PadCell(label, _width), true, tone: FrameTone.Target);
                int shown = Math.Min(_archiveEditSecret.Length, Math.Max(0, _width - label.Length - 2));
                frame.Put(11, label.Length, new string('•', shown), true, tone: FrameTone.Target);
                frame.Cursor = (Math.Min(_width - 1, label.Length + shown), 11);
                break;
            case ArchiveEditStage.ConfirmCommit:
                PutArchiveEditNote(frame, 9, screen.ArchiveCheck == CommitCheck.ArchiveChanged
                    ? "Archive changed; this member's bytes and metadata still match. Type rebase, then press Enter, to apply to the current archive."
                    : "The complete archive and member match the baseline. Enter commits the sealed private copy.",
                    screen.ArchiveCheck == CommitCheck.ArchiveChanged ? FrameTone.Warning : FrameTone.Success);
                if (screen.ArchiveCheck == CommitCheck.ArchiveChanged) PutField(frame, 11, TypeWordLabel("rebase"), FrameTone.Warning);
                break;
            case ArchiveEditStage.SaveCopy:
                PutArchiveEditNote(frame, 9,
                    "Save an independent new local file; the archive and edit session stay as they are.", FrameTone.Muted);
                PutField(frame, 11, "New local path > ");
                break;
            case ArchiveEditStage.ConfirmDiscard:
                PutArchiveEditNote(frame, 9,
                    "Discard deletes the reviewed private working file. It does not change the archive.", FrameTone.Warning);
                PutField(frame, 11, TypeWordLabel("discard"), FrameTone.Warning);
                break;
            default:
                PutArchiveEditNote(frame, 9, screen.Stage switch
                {
                    ArchiveEditStage.Preparing => "Checking the complete archive and making a private member copy…",
                    ArchiveEditStage.ReadingWorking => "Checking the complete private working file…",
                    ArchiveEditStage.ReadingArchive => "Reading the complete current archive and its member metadata…",
                    ArchiveEditStage.Capturing => "Rechecking the archive and sealing a private commit snapshot…",
                    ArchiveEditStage.Committing => "Commit job accepted. F12 shows its journal and archive outcome.",
                    ArchiveEditStage.SavingCopy => "Writing a separate local copy…",
                    ArchiveEditStage.Discarding => "Removing the reviewed private edit…",
                    ArchiveEditStage.Failed => "This edit could not be opened; retained private files remain for recovery.",
                    _ => "Enter opens the editor or reviews a modified copy for Commit.",
                }, screen.Stage == ArchiveEditStage.Failed ? FrameTone.Warning : FrameTone.Default);
                break;
        }
        // Wrapped and, when cut, ending in a mark that names F3, which shows it whole in every stage (M-53).
        if (screen.Problem is { Length: > 0 })
            PutMessage(frame, _height - 4, 2, screen.Message.Shown!,
                screen.Stage == ArchiveEditStage.Failed ? FrameTone.Warning : FrameTone.Muted);
        if (screen.Session is not null && (screen.Stage is ArchiveEditStage.Ready or ArchiveEditStage.ConfirmCommit))
            frame.Put(_height - 2, 0, "F3 Paths: full archive, member, copy and SHA-256 evidence",
                tone: FrameTone.Target);
        frame.Put(_height - 1, 0, screen.Stage switch
        {
            ArchiveEditStage.Ready => FitKeys(_width,
                "Enter Edit/Review Commit   F4 Editor   F5 Save copy   F8 Discard   Esc Keep edit",
                "Enter Review  F4 Edit  F5 Copy  F8 Discard  Esc Keep"),
            ArchiveEditStage.Password => FitKeys(_width,
                "Enter Unlock   Backspace Erase   Ctrl+U Clear   Esc Keep edit",
                "Enter Unlock  Bksp Erase  Ctrl+U Clear  Esc Keep"),
            ArchiveEditStage.ConfirmCommit => "Enter Commit after review   Esc Keep edit",
            ArchiveEditStage.SaveCopy => "Enter Save new copy   Esc Back",
            ArchiveEditStage.ConfirmDiscard => "Enter Discard after typing   Esc Back",
            ArchiveEditStage.Committing => "F12 Operations   Esc Leave review (job continues)",
            _ => "F12 Operations   Esc Keep private edit",
        }, tone: FrameTone.Accent);
    }

    private void PutArchiveEditNote(TerminalFrame frame, int row, string text, FrameTone tone)
    {
        int index = 0;
        foreach (string line in TerminalText.WordWrap(text, Math.Max(1, _width - 1)).Take(2))
            frame.Put(row + index++, 0, line, tone: tone);
    }

    private void DrawArchiveEditPaths(TerminalFrame frame, ArchiveEditScreen screen)
    {
        frame.Put(0, 0, "=^.^=  PRIVATE ARCHIVE / PATHS", true, tone: FrameTone.Accent);
        frame.Put(2, 0, "Read-only evidence. Enter cannot commit from this page.", tone: FrameTone.Muted);
        var lines = new List<(string Text, FrameTone Tone)>();
        void Add(string label, string value, FrameTone tone)
        {
            lines.Add((label, FrameTone.Accent));
            lines.AddRange(TerminalText.WordWrap(TerminalText.PathEvidence(value), Math.Max(1, _width - 2))
                .Select(line => (line, tone)));
            lines.Add(("", FrameTone.Default));
        }
        void AddHash(string label, string hash, FrameTone tone)
        {
            lines.Add((label, FrameTone.Accent));
            lines.AddRange(TerminalText.Wrap(hash, 32).Select(line => (line, tone)));
            lines.Add(("", FrameTone.Default));
        }
        // The whole message comes first: F3 is where a message cut on the page is read (M-53).
        if (screen.Problem is { Length: > 0 })
        {
            lines.Add(("NOTICE", FrameTone.Accent));
            lines.AddRange(TerminalText.WordWrap(screen.Message.Shown!, Math.Max(1, _width - 2))
                .Select(line => (line, FrameTone.Warning)));
            lines.Add(("", FrameTone.Default));
        }
        Add("ARCHIVE (Commit writes this file)", screen.Path, FrameTone.Target);
        if (screen.Session is { } session)
        {
            Add("MEMBER (inside archive)", session.MemberDisplay, FrameTone.Target);
            Add("PRIVATE COPY (Commit reads this file)", session.WorkingPath, FrameTone.Mark);
            AddHash("BASE MEMBER SHA-256", session.BaseSha256, FrameTone.Muted);
        }
        if (screen.ReviewedSha256 is { } reviewed)
            AddHash("REVIEWED ARCHIVE SHA-256", reviewed, FrameTone.Success);
        int visible = Math.Max(1, _height - 6);
        screen.PathsOffset = Math.Clamp(screen.PathsOffset, 0, Math.Max(0, lines.Count - visible));
        for (int i = screen.PathsOffset; i < Math.Min(lines.Count, screen.PathsOffset + visible); i++)
            frame.Put(3 + i - screen.PathsOffset, 0, lines[i].Text, tone: lines[i].Tone);
        frame.Put(_height - 2, 0, $"Evidence lines {UiCount(screen.PathsOffset + 1)}-" +
            $"{UiCount(Math.Min(lines.Count, screen.PathsOffset + visible))}/{UiCount(lines.Count)}", tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Up/Down PgUp/PgDn Scroll  Home/End Jump  Esc/F3 Review", tone: FrameTone.Accent);
    }
}
