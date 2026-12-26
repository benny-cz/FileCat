using System.Collections.Concurrent;
using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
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
        internal LocalizedText? CompletionNotice;
        internal readonly PageMessage Message = new();
        /// <summary>The page's message as raw text; <see cref="Message"/> also takes evidence, and escapes it once (H-17).</summary>
        internal LocalizedText? Problem { get => Message.Text; set => Message.Text = value; }
    }

    private ArchiveEditScreen? _archiveEdit;
    private readonly ConcurrentDictionary<Task, byte> _archiveEditTasks = new();
    private readonly object _archiveCommitGate = new();
    private readonly EditCommitCustody<Job, EditCommitCopy, ArchiveJobPassword> _archiveCommits = new();
    private readonly List<Task> _archiveAcknowledgments = [];
    private readonly TerminalSecretField _archiveEditSecret = new();

    private ArchiveEditHost ArchiveEdits() => new(_jobs, EditStore(), _zip ?? throw Fault.New<IOException>(ArchivesMsg.ZipReaderUnavailableText),
        _archives ?? throw Fault.New<IOException>(ArchivesMsg.ArchiveReaderUnavailableText));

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
        if (!CanHandOff(out var refusal)) { _status = refusal; return; }
        if (!Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.File ||
            entry.Has(EntryFlags.Link | EntryFlags.Unavailable) || Active.Location is not { } folder ||
            !InArchiveLocation(folder) || Active.Provider is null)
        { _status = ArchivesMsg.FocusOneOrdinaryArchiveFileMemberText(); return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = ArchivesMsg.WaitCompleteArchiveListingThenReviewText(); return; }
        // The archive file's refusal stats its path: read off the loop (review round 4, #7).
        if (!pathChecked) { WhenLocationAllowed(folder, PanelAsNow(), () => OpenArchiveEdit(pathChecked: true)); return; }
        var item = Active.Provider.GetItemRef(folder, entry);
        if (item.ArchiveRevision is null)
        { _status = item.ArchiveMutationProblem ?? ArchivesMsg.ThisMemberNeedsFreshWritableArchiveText; return; }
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
                using var review = host.ReviewSelectionAsync(screen.Item ?? throw Fault.New<IOException>(ArchivesMsg.SelectedMemberLostText),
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
                    screen.Problem = ArchivesMsg.PrivateCopyRetainedEnterOpensYourText();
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
                screen.Problem = Fmt.Sentences(ArchivesMsg.DirectEditRefusedText(ArchiveEditError(error)),
                    RetainedEditEvidence(error, PanelKeyText(new KeyChord("E", KeyMods.None))) ?? ArchivesMsg.ExtractToEditSeparateCopyText());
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
                if (screen.CompletionNotice is { } notice) screen.Problem = notice;
                else screen.Problem = review.State switch
                {
                    EditState.Modified => ArchivesMsg.WorkingCopyDiffersFromItsArchiveText(),
                    EditState.Missing => ArchivesMsg.WorkingFileMissingThisRetainedEditText,
                    EditState.Unavailable => ArchivesMsg.WorkingFileUnavailableNowCloseEditorText,
                    _ => ArchivesMsg.NoUncommittedChangesEnterOpensEditorText(),
                };
                screen.CompletionNotice = null;
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        { _owner.TryPost(() => { if (ArchiveEditCurrent(screen)) { screen.Stage = ArchiveEditStage.Failed; screen.Problem = Fmt.Sentences(ErrorText.ForPeople(error), ArchivesMsg.PrivateEditKeptText); Changed?.Invoke(); } }); }
    }

    private void StartArchiveEditor(ArchiveEditScreen screen)
    {
        if (!ArchiveEditCurrent(screen) || screen.Session is not { } record || screen.Stage != ArchiveEditStage.Ready) return;
        if (!CanHandOff(out var refusal)) { screen.Problem = refusal; return; }
        if (screen.Working?.State is EditState.Missing or EditState.Unavailable)
        { screen.Problem = ArchivesMsg.RetainedWorkingFileUnavailableReopenF4Text(); return; }
        if (TerminalHandoff.EditorCommand(out var problem) is not { } editor)
        { screen.Problem = problem; return; }
        screen.EditorOpen = true;
        _handoff = new TerminalHandoff(editor.Executable, [.. editor.Arguments, record.WorkingPath],
            Path.GetDirectoryName(record.WorkingPath)!,
            ArchivesMsg.FilecatTuiPrivateEditMemberDisplayArchivePathText(TerminalEvidence.Path(record.MemberDisplay, TerminalText.PathStyle.Unix), TerminalEvidence.Path(record.ArchivePath)),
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
                    screen.Problem = ArchivesMsg.OriginalMemberChangedVanishedBecameAmbiguousText();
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
        { _owner.TryPost(() => { if (ArchiveEditCurrent(screen)) { screen.Stage = ArchiveEditStage.Ready; screen.Problem = ArchivesMsg.CannotReviewThisArchiveCommitDetailText(ArchiveEditError(error)); Changed?.Invoke(); } }); }
        finally { password?.Dispose(); }
    }

    private void ConfirmArchiveEditCommit(ArchiveEditScreen screen)
    {
        if (!ArchiveEditCurrent(screen) || screen.Session is not { } record ||
            screen.Stage != ArchiveEditStage.ConfirmCommit || screen.Working?.State != EditState.Modified) return;
        // Only a changed archive asks for a word, and only then is the field shown and fed: an unchanged one commits on
        // Enter, whatever a hidden field might hold.
        if (screen.ArchiveCheck == CommitCheck.ArchiveChanged && !Typed(FieldText, TypedWord.Rebase))
        { screen.Problem = SessionMsg.TypeWordThenPressEnterToApplyText(WordToType(TypedWord.Rebase)); return; }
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
                    throw Fault.New<IOException>(ArchivesMsg.ArchiveChangedAfterReviewReturnToText());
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
                    var sealedCopy = copy ?? throw Fault.New<IOException>(ArchivesMsg.NoSealedEditCopyExistsText);
                    var retainedPassword = readback;
                    var job = result.Host.Submit(result.Plan, reviewForSubmit!, accepted =>
                    {
                        registered = accepted;
                        lock (_archiveCommitGate) _archiveCommits.Register(accepted, record, sealedCopy, retainedPassword);
                    }, ArchivesMsg.CommitMemberJobText(new PathValue(record.MemberDisplay, PathSyntax.Slash), Path.GetFileName(record.ArchivePath)));
                    transferred = true;
                    readback = null;
                    screen.Secret?.Dispose(); screen.Secret = null;
                    _owner.TryPost(() =>
                    {
                        if (!ArchiveEditCurrent(screen) || screen.Stage != ArchiveEditStage.Capturing) return;
                        screen.Stage = ArchiveEditStage.Committing;
                        screen.Problem = ArchivesMsg.IdAcceptedF12OpensItsOperationText(job.ShortId);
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
        { _owner.TryPost(() => { if (ArchiveEditCurrent(screen)) { screen.Stage = ArchiveEditStage.Ready; screen.Problem = ArchivesMsg.CommitNotAdmittedDetailPrivateEditText(ArchiveEditError(error)); Changed?.Invoke(); } }); }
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
        LocalizedText result;
        EditSessionRecord? updated = null;
        try
        {
            if (EditCommitCustody<Job, EditCommitCopy, ArchiveJobPassword>.CanAcknowledge(pending.Session,
                job.State, ArchiveEditHost.HasPublication(job)))
            {
                updated = await _io.RunOwned(PathUtil.GetDeviceKey(pending.Session.ArchivePath), IoPriority.Normal,
                    ct => ArchiveEdits().AcknowledgeAsync(job, pending.Session, pending.Copy,
                        pending.ReadbackPassword, ct).GetAwaiter().GetResult(), CancellationToken.None).ConfigureAwait(false);
                result = ArchivesMsg.CommittedVerifiedMemberDisplayArchivePathPrivateText(TerminalEvidence.Path(pending.Session.MemberDisplay, TerminalText.PathStyle.Unix), TerminalEvidence.Path(pending.Session.ArchivePath));
            }
            else result = ArchivesMsg.ArchiveCommitNotConfirmedPreviousEditText();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or InvalidOperationException or ArchiveWriteException)
        { result = ArchivesMsg.CommitFinishedButSavedMemberNotText(ArchiveEditError(error)); }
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
                lock (_archiveCommitGate) _archiveCommits.CompleteFinish(job, job.State);
        }
        _owner.TryPost(() =>
        {
            if (_disposed) return;
            // Evidence: its names and paths, and any failure's text, were escaped as it was made (H-17).
            _status = result;
            if (_archiveEdit is { } screen && screen.Session?.Id == pending.Session.Id)
            {
                screen.Stage = ArchiveEditStage.Ready;
                screen.Problem = result;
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

    private static LocalizedText ArchiveEditError(Exception error) => error is ArchiveWriteException write
        ? ArchiveWriteMessages.ForUser(write, null, null) : ErrorText.ForPeople(error);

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
        screen.Problem = retry ? ArchivesMsg.ThatPasswordDidNotUnlockVerifiableArchiveText() :
            ArchivesMsg.EnterThisArchivesExistingPasswordToText;
        Changed?.Invoke();
    }

    private void AcceptArchiveEditPassword(ArchiveEditScreen screen)
    {
        if (!ArchiveEditCurrent(screen) || screen.Stage != ArchiveEditStage.Password) return;
        if (_archiveEditSecret.Length == 0) { screen.Problem = ArchivesMsg.EnterExistingArchivePasswordEscToKeepText(); return; }
        ArchiveJobPassword password;
        try { password = new ArchiveJobPassword(_archiveEditSecret.Span); }
        catch (ArgumentException error) { screen.Problem = ErrorText.ForPeople(error); return; }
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
        { screen.Problem = ArchivesMsg.PasswordInputMustOneLineAtText(1_024); return; }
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
        if (key == new KeyChord("F3", KeyMods.None) && (screen.Problem is not null ||
            screen.Session is not null && screen.Stage is ArchiveEditStage.Ready or ArchiveEditStage.ConfirmCommit))
        { screen.PathsOpen = true; screen.PathsOffset = 0; return; }
        if (key == new KeyChord("F12", KeyMods.None))
        {
            if (screen.Stage is ArchiveEditStage.SavingCopy or ArchiveEditStage.Discarding)
            { screen.Problem = ArchivesMsg.WaitThisPrivateFileOperationToText; return; }
            CloseArchiveEdit(); OpenOperations(); return;
        }
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            if (screen.Stage is ArchiveEditStage.SavingCopy or ArchiveEditStage.Discarding)
            { screen.Problem = ArchivesMsg.WaitThisPrivateFileOperationToText; return; }
            if (screen.Stage == ArchiveEditStage.Password && screen.PasswordForCommit)
            {
                ClearArchiveEditSecret(); screen.Stage = ArchiveEditStage.Ready;
                screen.Problem = ArchivesMsg.CommitReviewCanceledPrivateEditKeptText; return;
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
                    screen.Problem = ArchivesMsg.PasswordInputMustOneLineAtText(1_024); break;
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
        { screen.Problem = ArchivesMsg.PrivateFileCannotReadCompletelyCheckText; return; }
        LocalizedText noTarget = ArchivesMsg.OpenOrdinaryLocalFolderTargetPanelText;
        if (Target.Location is not { IsFileSystem: true } target) { screen.Problem = noTarget; return; }
        // The TARGET folder is checked off the loop (review round 2, #3); the path field opens when it answers.
        var paths = _paths;
        var checking = SessionMsg.CheckingPathText(TerminalEvidence.Path(target.Path));
        screen.Problem = checking;
        CheckOffLoop(target.Path, () => paths.Refusal(target.Path) is null && TerminalLocalFacts.IsOrdinaryDirectory(target.Path),
            () => ArchiveEditCurrent(screen) && screen.Stage == ArchiveEditStage.Ready && Equals(Target.Location, target),
            ordinary =>
            {
                if (!ordinary) { screen.Problem = noTarget; return; }
                // The page's own field, whatever covers the page as the answer lands: Help's or a question's field never
                // gets the path, and the page never offers another page's stale text (review round 3, M3).
                if (FieldOf(Page.ArchiveEdit) is not { } field) return;
                field.Set(Path.Join(target.Path, record.DisplayName), 4096);
                screen.Stage = ArchiveEditStage.SaveCopy;
                screen.Problem = null;
            }, late: problem => screen.Problem = problem.Shown, dropped: () => { if (screen.Problem == checking) screen.Problem = ArchivesMsg.NothingDonePageChangedWhileFolderText; });
    }

    private void SaveArchiveEditCopy(ArchiveEditScreen screen)
    {
        if (!ArchiveEditCurrent(screen) || screen.Session is not { } record || screen.Stage != ArchiveEditStage.SaveCopy) return;
        string typed = FieldText, destination;
        try { destination = Path.GetFullPath(typed); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { screen.Problem = ArchivesMsg.LocalDestinationPathInvalidText; return; }
        string parent = Path.GetDirectoryName(destination)!;
        LocalizedText newName = ArchivesMsg.ChooseNewFileUnderOrdinaryLocalText;
        if (!Path.IsPathFullyQualified(typed) || PathUtil.SafetyComparer.Equals(destination, Path.GetFullPath(record.WorkingPath)))
        { screen.Problem = newName; return; }
        // The destination is checked off the loop (review round 2, #3); Save copy starts when it answers, for this very path.
        var paths = _paths;
        var files = _jobs.FileOperations;
        var checking = SessionMsg.CheckingPathText(TerminalEvidence.Path(destination));
        screen.Problem = checking;
        CheckOffLoop(parent, () => paths.Refusal(destination) ??
                (!TerminalLocalFacts.IsOrdinaryDirectory(parent) || files.TryGetInfo(destination) is not null ? newName : null),
            () => ArchiveEditCurrent(screen) && screen.Stage == ArchiveEditStage.SaveCopy && FieldOf(Page.ArchiveEdit)?.Text == typed,
            problem =>
            {
                if (problem is not null) { screen.Problem = problem; return; }
                screen.Stage = ArchiveEditStage.SavingCopy;
                screen.Problem = null;
                FieldOf(Page.ArchiveEdit)?.Set("");
                TrackArchiveEdit(screen, SaveArchiveEditCopyAsync(screen, record, destination, parent));
            }, late: problem => screen.Problem = problem.Shown, dropped: () => { if (screen.Problem == checking) screen.Problem = ArchivesMsg.NothingDonePageChangedWhileFolderText; });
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
                if (_paths.Refusal(destination) is { } pathProblem) throw Fault.New<IOException>(pathProblem);
                if (!TerminalLocalFacts.IsOrdinaryDirectory(parent) || _jobs.FileOperations.TryGetInfo(destination) is not null)
                    throw Fault.New<IOException>(ArchivesMsg.DestinationFolderNewNameChangedNoText);
                return DestinationPathReview.Capture(parent, _jobs.FileOperations, ct.ThrowIfCancellationRequested);
            }, screen.Stop.Token).ConfigureAwait(false);
            LocalizedText? lost = await _io.RunOwned(PathUtil.GetDeviceKey(parent), IoPriority.Interactive, ct =>
            {
                void Check()
                {
                    ct.ThrowIfCancellationRequested(); ownership?.Verify();
                    if (_paths.Refusal(destination) is { } pathProblem) throw Fault.New<IOException>(pathProblem);
                    if (!folder.Matches(_jobs.FileOperations, ct.ThrowIfCancellationRequested))
                        throw Fault.New<IOException>(ArchivesMsg.DestinationFolderChangedDuringSaveCopyText);
                }
                Check();
                return EditSessionStore.PublishSaveCopy(sealedCopy, destination, _jobs.FileOperations, Check,
                    replaceExisting: false);
            }, screen.Stop.Token).ConfigureAwait(false);
            _owner.TryPost(() =>
            {
                if (_disposed) return;
                _status = Fmt.Sentences(ArchivesMsg.SavedSeparateCopyToPathPrivateText(TerminalEvidence.Path(destination)), lost);
                if (ArchiveEditCurrent(screen)) { screen.Stage = ArchiveEditStage.Ready; screen.Message.Text = StatusShown; }
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or InvalidOperationException)
        { _owner.TryPost(() => { if (ArchiveEditCurrent(screen)) { screen.Stage = ArchiveEditStage.Ready; screen.Problem = ArchivesMsg.SaveCopyNotConfirmedDetailPrivateText(ErrorText.ForPeople(error)); Changed?.Invoke(); } }); }
        finally { try { copy?.Dispose(); } finally { ownership?.Dispose(); } }
    }

    private void BeginArchiveEditDiscard(ArchiveEditScreen screen)
    {
        if (!ArchiveEditCurrent(screen) || screen.Session is not { } record || screen.Stage != ArchiveEditStage.Ready) return;
        lock (_archiveCommitGate)
            if (_archiveCommits.AnyForSession(record.Id))
            { screen.Problem = ArchivesMsg.CommitStillOwnsThisPrivateEditText(); return; }
        if (screen.Working is not { } working || !new EditDiscardReview(record, working).CanConfirm)
        { screen.Problem = ArchivesMsg.WorkingCopyCannotReviewedCompletelyItText; return; }
        screen.Stage = ArchiveEditStage.ConfirmDiscard;
        screen.Problem = null;
        _field.Set("", 16);
    }

    private void DiscardArchiveEdit(ArchiveEditScreen screen)
    {
        if (!ArchiveEditCurrent(screen) || screen.Session is not { } record || screen.Working is not { } working ||
            screen.Stage != ArchiveEditStage.ConfirmDiscard) return;
        if (!Typed(FieldText, TypedWord.Discard)) { screen.Problem = SessionMsg.TypeWordThenPressEnterToRemoveThisText(WordToType(TypedWord.Discard)); return; }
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
                    _status = ArchivesMsg.DiscardedPrivateEditArchiveNotChangedText;
                }
                else
                {
                    screen.Stage = ArchiveEditStage.Ready;
                    screen.Problem = result is null
                        ? ArchivesMsg.WorkingCopyChangedAfterReviewF4Text()
                        : result.Issue ?? ArchivesMsg.DiscardDidNotFinishRemainingFilesText;
                }
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        { _owner.TryPost(() => { if (ArchiveEditCurrent(screen)) { screen.Stage = ArchiveEditStage.Ready; screen.Problem = ArchivesMsg.DiscardDidNotFinishDetailPrivateText(ErrorText.ForPeople(error)); Changed?.Invoke(); } }); }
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
        frame.PutTitle(ArchivesMsg.PrivateArchiveEditTitleText);
        LocalizedText archive = ArchivesMsg.ArchiveLabelText, member = ArchivesMsg.MemberLabelText, copy = ArchivesMsg.CopyLabelText;
        int column = ValueColumn(archive, member, copy);
        PutTailFact(frame, 2, archive, column, TerminalEvidence.Path(screen.Path), FrameTone.Target);
        PutArchiveEditNote(frame, 3,
            ArchivesMsg.YourEditorChangesRetainedPrivateCopyText, FrameTone.Muted);
        if (screen.Session is { } session)
        {
            PutTailFact(frame, 5, member, column, TerminalEvidence.Path(session.MemberDisplay, TerminalText.PathStyle.Unix), FrameTone.Target);
            PutTailFact(frame, 6, copy, column, TerminalEvidence.Path(session.WorkingPath), FrameTone.Mark);
            string hash = session.BaseSha256[..Math.Min(16, session.BaseSha256.Length)] + "…";
            frame.Put(7, 0, TerminalText.InRow(4, screen.Working is { } working ? ArchivesMsg.WorkingCopyStateText(working.State)
                : ArchivesMsg.WorkingCopyBeingCheckedText, ArchivesMsg.BaseHashText(hash)),
                limit: _width, tone: screen.Working?.State == EditState.Modified ? FrameTone.Warning : FrameTone.Muted);
        }
        switch (screen.Stage)
        {
            case ArchiveEditStage.Password:
                PutArchiveEditNote(frame, 9, screen.PasswordRetry
                    ? ArchivesMsg.WrongPasswordArchiveChangedTryAgainEscText()
                    : ArchivesMsg.ExistingArchivePasswordHeldOnlyThisReviewText,
                    screen.PasswordRetry ? FrameTone.Warning : FrameTone.Muted);
                PutSecretField(frame, 11, ArchivesMsg.ArchivePasswordLabelText, _archiveEditSecret);
                break;
            case ArchiveEditStage.ConfirmCommit:
                PutArchiveEditNote(frame, 9, screen.ArchiveCheck == CommitCheck.ArchiveChanged
                    ? SessionMsg.ArchiveChangedThisMembersBytesMetadataText(WordToType(TypedWord.Rebase))
                    : ArchivesMsg.CompleteArchiveMemberMatchBaselineEnterText(),
                    screen.ArchiveCheck == CommitCheck.ArchiveChanged ? FrameTone.Warning : FrameTone.Success);
                if (screen.ArchiveCheck == CommitCheck.ArchiveChanged) PutField(frame, 11, TypeWordLabel(TypedWord.Rebase), FrameTone.Warning);
                break;
            case ArchiveEditStage.SaveCopy:
                PutArchiveEditNote(frame, 9,
                    ArchivesMsg.SaveIndependentNewLocalFileArchiveText, FrameTone.Muted);
                PutField(frame, 11, ArchivesMsg.NewLocalPathLabelText);
                break;
            case ArchiveEditStage.ConfirmDiscard:
                PutArchiveEditNote(frame, 9,
                    ArchivesMsg.DiscardDeletesReviewedPrivateWorkingFileText, FrameTone.Warning);
                PutField(frame, 11, TypeWordLabel(TypedWord.Discard), FrameTone.Warning);
                break;
            default:
                PutArchiveEditNote(frame, 9, screen.Stage switch
                {
                    ArchiveEditStage.Preparing => ArchivesMsg.CheckingCompleteArchiveMakingPrivateMemberText,
                    ArchiveEditStage.ReadingWorking => ArchivesMsg.CheckingCompletePrivateWorkingFileText,
                    ArchiveEditStage.ReadingArchive => ArchivesMsg.ReadingCompleteCurrentArchiveItsMemberText,
                    ArchiveEditStage.Capturing => ArchivesMsg.RecheckingArchiveSealingPrivateCommitSnapshotText,
                    ArchiveEditStage.Committing => ArchivesMsg.CommitJobAcceptedF12ShowsItsText(),
                    ArchiveEditStage.SavingCopy => ArchivesMsg.WritingSeparateLocalCopyText,
                    ArchiveEditStage.Discarding => ArchivesMsg.RemovingReviewedPrivateEditText,
                    ArchiveEditStage.Failed => ArchivesMsg.ThisEditCouldNotOpenedRetainedText,
                    _ => ArchivesMsg.EnterOpensEditorReviewsModifiedCopyText(),
                }, screen.Stage == ArchiveEditStage.Failed ? FrameTone.Warning : FrameTone.Default);
                break;
        }
        // Wrapped and, when cut, ending in a mark that names F3, which shows it whole in every stage (M-53).
        if (screen.Problem is not null)
            PutMessage(frame, _height - 4, 2, screen.Message.Shown!,
                screen.Stage == ArchiveEditStage.Failed ? FrameTone.Warning : FrameTone.Muted);
        if (screen.Session is not null && (screen.Stage is ArchiveEditStage.Ready or ArchiveEditStage.ConfirmCommit))
            frame.Put(_height - 2, 0, ArchivesMsg.F3PathsFullArchiveMemberCopyText(),
                tone: FrameTone.Target);
        frame.Put(_height - 1, 0, screen.Stage switch
        {
            ArchiveEditStage.Ready => FitKeys(_width, ArchivesMsg.PrivateEditKeys()),
            ArchiveEditStage.Password => FitKeys(_width, ArchivesMsg.PrivateEditPasswordKeys()),
            ArchiveEditStage.ConfirmCommit => ArchivesMsg.CommitAfterReviewKeysText(),
            ArchiveEditStage.SaveCopy => ArchivesMsg.SaveNewCopyKeysText(),
            ArchiveEditStage.ConfirmDiscard => ArchivesMsg.DiscardAfterTypingKeysText(),
            ArchiveEditStage.Committing => ArchivesMsg.CommitRunsKeysText(),
            _ => ArchivesMsg.KeepPrivateEditKeysText(),
        }, tone: FrameTone.Accent);
    }

    private void PutArchiveEditNote(TerminalFrame frame, int row, LocalizedText text, FrameTone tone)
    {
        int index = 0;
        foreach (var line in TerminalText.WordWrap(text, Math.Max(1, _width - 1), 2))
            frame.Put(row + index++, 0, line, tone: tone);
    }

    private void DrawArchiveEditPaths(TerminalFrame frame, ArchiveEditScreen screen)
    {
        frame.PutTitle(ArchivesMsg.PrivateArchivePathsTitleText);
        frame.Put(2, 0, ArchivesMsg.ReadOnlyEvidenceEnterCannotCommitText(), tone: FrameTone.Muted);
        var lines = new List<(TerminalLine Text, FrameTone Tone)>();
        void Add(LocalizedText label, string value, FrameTone tone)
        {
            lines.Add((label, FrameTone.Accent));
            lines.AddRange(TerminalText.WordWrap(TerminalEvidence.Path(value), Math.Max(1, _width - 2))
                .Select(line => (line, tone)));
            lines.Add(("", FrameTone.Default));
        }
        void AddHash(LocalizedText label, string hash, FrameTone tone)
        {
            lines.Add((label, FrameTone.Accent));
            lines.AddRange(TerminalText.Wrap(hash, 32).Select(line => ((TerminalLine)line, tone)));
            lines.Add(("", FrameTone.Default));
        }
        // The whole message comes first: F3 is where a message cut on the page is read (M-53).
        if (screen.Problem is not null)
        {
            lines.Add((ArchivesMsg.NoticeHeadingText, FrameTone.Accent));
            lines.AddRange(TerminalText.WordWrap(screen.Message.Shown!, Math.Max(1, _width - 2))
                .Select(line => (line, FrameTone.Warning)));
            lines.Add(("", FrameTone.Default));
        }
        Add(ArchivesMsg.ArchiveCommitWritesThisFileText, screen.Path, FrameTone.Target);
        if (screen.Session is { } session)
        {
            Add(ArchivesMsg.MemberInsideArchiveText, session.MemberDisplay, FrameTone.Target);
            Add(ArchivesMsg.PrivateCopyCommitReadsThisFileText, session.WorkingPath, FrameTone.Mark);
            AddHash(ArchivesMsg.BaseMemberSha256Text, session.BaseSha256, FrameTone.Muted);
        }
        if (screen.ReviewedSha256 is { } reviewed)
            AddHash(ArchivesMsg.ReviewedArchiveSha256Text, reviewed, FrameTone.Success);
        int visible = Math.Max(1, _height - 6);
        screen.PathsOffset = Math.Clamp(screen.PathsOffset, 0, Math.Max(0, lines.Count - visible));
        for (int i = screen.PathsOffset; i < Math.Min(lines.Count, screen.PathsOffset + visible); i++)
            frame.Put(3 + i - screen.PathsOffset, 0, lines[i].Text, tone: lines[i].Tone);
        frame.Put(_height - 2, 0, ArchivesMsg.EvidenceLinesShownText(screen.PathsOffset + 1, Math.Min(lines.Count, screen.PathsOffset + visible),
            lines.Count), tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, ArchivesMsg.UpDownPgUpPgDnScrollHomeText(), tone: FrameTone.Accent);
    }
}
