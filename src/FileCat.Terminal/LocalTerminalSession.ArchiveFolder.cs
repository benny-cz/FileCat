using System.Collections.Concurrent;
using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Threading;

namespace FileCat.Terminal;

/// <summary>F7 inside a qualified outer archive: review the complete catalog, then create one exact folder entry.</summary>
internal sealed partial class LocalTerminalSession
{
    private enum ArchiveFolderStage { Preparing, Password, Ready, Submitting, Failed }

    private sealed class ArchiveFolderScreen(ListingModel listing, Location folder, ItemRef? item = null)
    {
        internal readonly ListingModel Listing = listing;
        internal readonly Location Folder = folder;
        internal readonly ItemRef? Item = item;
        internal bool Rename => Item is not null;
        internal readonly int Generation = listing.Generation;
        internal readonly long MarkRevision = listing.MarkRevision;
        internal readonly CancellationTokenSource Stop = new();
        internal readonly List<Task> Tasks = [];
        internal volatile bool Closed;
        internal ArchiveFolderStage Stage = ArchiveFolderStage.Preparing;
        internal ArchiveMemberHost.Review? Review;
        internal bool PasswordRetry;
        internal LocalizedText? Problem;
    }

    private ArchiveFolderScreen? _archiveFolder;
    private readonly ConcurrentDictionary<Task, byte> _archiveFolderTasks = new();
    private readonly TerminalSecretField _archiveFolderSecret = new();
    private bool ArchiveFolderWorkActive => !_archiveFolderTasks.IsEmpty;

    private void TrackArchiveFolder(ArchiveFolderScreen screen, Task task)
    {
        screen.Tasks.Add(task);
        _archiveFolderTasks.TryAdd(task, 0);
        _ = task.ContinueWith(finished =>
        {
            _archiveFolderTasks.TryRemove(finished, out _);
            if (Volatile.Read(ref _exitWhenIdle)) _owner.TryPost(Update);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private bool ArchiveFolderCurrent(ArchiveFolderScreen screen) =>
        !_disposed && !screen.Closed && ReferenceEquals(_archiveFolder, screen);

    private void OpenArchiveFolder() => OpenArchiveFolder(pathChecked: false);

    private void OpenArchiveFolder(bool pathChecked)
    {
        if (_foregroundLost || ExitPending()) return;
        if (WaitForListing(OpenArchiveFolder)) return;
        if (Active.Location is not { } folder || !InArchiveLocation(folder) ||
            Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = ArchivesMsg.WaitCompleteArchiveListingBeforeCreatingText; return; }
        // The archive file's refusal stats its path: read off the loop (review round 4, #7).
        if (!pathChecked) { WhenLocationAllowed(folder, PanelAsNow(), () => OpenArchiveFolder(pathChecked: true)); return; }
        CloseArchiveFolder();
        var screen = _archiveFolder = new ArchiveFolderScreen(Active, folder);
        _field.Set("", 255);
        _page = Page.ArchiveFolder;
        TrackArchiveFolder(screen, PrepareArchiveFolderAsync(screen, null));
    }

    private void OpenArchiveRename() => OpenArchiveRename(pathChecked: false);

    private void OpenArchiveRename(bool pathChecked)
    {
        if (_foregroundLost || ExitPending()) return;
        if (WaitForListing(OpenArchiveRename)) return;
        if (Active.Location is not { } folder || !InArchiveLocation(folder) || Active.Provider is null ||
            Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = ArchivesMsg.WaitCompleteArchiveListingBeforeRenamingText; return; }
        // The archive file's refusal stats its path: read off the loop (review round 4, #7).
        if (!pathChecked) { WhenLocationAllowed(folder, PanelAsNow(), () => OpenArchiveRename(pathChecked: true)); return; }
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) ||
            entry.Kind is not (EntryKind.File or EntryKind.Directory) || entry.Has(EntryFlags.Link | EntryFlags.Unavailable))
        { _status = ArchivesMsg.FocusOneOrdinaryArchiveMemberClearText; return; }
        var item = Active.Provider.GetItemRef(folder, entry);
        if (item.ArchiveRevision is null)
        { _status = item.ArchiveMutationProblem ?? ArchivesMsg.RefreshThisArchiveBeforeRenamingItsText; return; }
        CloseArchiveFolder();
        var screen = _archiveFolder = new ArchiveFolderScreen(Active, folder, item);
        // The current name with its stem selected, as every rename prompt opens (L-60): typing no longer appends.
        SetRenameField(_field, entry.Name, whole: entry.Kind == EntryKind.Directory);
        _page = Page.ArchiveFolder;
        TrackArchiveFolder(screen, PrepareArchiveFolderAsync(screen, null));
    }

    private async Task PrepareArchiveFolderAsync(ArchiveFolderScreen screen, ArchiveJobPassword? password)
    {
        bool triedPassword = password is not null;
        try
        {
            using var read = ProviderReadLease.Capture(_providers, [screen.Folder]);
            string path = screen.Folder.Container?.Path ?? throw Fault.New<IOException>(ArchivesMsg.NoOuterArchiveFileAvailableText);
            var review = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive, ct =>
            {
                var host = new ArchiveMemberHost(_jobs, _zip!, _archives!);
                return (screen.Item is { } item ? host.ReviewItemAsync(item, password, ct) :
                    host.ReviewAsync(screen.Folder, password, ct)).GetAwaiter().GetResult();
            }, screen.Stop.Token).ConfigureAwait(false);
            password = null; // The command review owns it until submission or cancellation.
            if (!_owner.TryPost(() =>
            {
                if (!ArchiveFolderCurrent(screen)) { review.Dispose(); return; }
                screen.Review = review;
                screen.Stage = ArchiveFolderStage.Ready;
                screen.Problem = screen.Rename
                    ? ArchivesMsg.CompleteArchiveExactMemberScopeCheckedText()
                    : ArchivesMsg.CompleteArchiveCheckedEnterCreatesThisText();
                Changed?.Invoke();
            }, review.Dispose)) review.Dispose();
        }
        catch (ArchiveWriteException error) when (error.Reason == ArchiveWriteReason.PasswordRequired ||
            triedPassword && error.Reason == ArchiveWriteReason.InvalidArchive)
        { _owner.TryPost(() => ShowArchiveFolderPassword(screen, triedPassword)); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException or ArchiveWriteException)
        { _owner.TryPost(() => { if (ArchiveFolderCurrent(screen)) { screen.Stage = ArchiveFolderStage.Failed; screen.Problem =
            screen.Rename
                ? ArchivesMsg.CannotRenameThisMemberDetailText(ArchiveEditError(error))
                : ArchivesMsg.CannotCreateFolderHereDetailText(ArchiveEditError(error)); Changed?.Invoke(); } }); }
        finally { password?.Dispose(); }
    }

    private void ShowArchiveFolderPassword(ArchiveFolderScreen screen, bool retry)
    {
        if (!ArchiveFolderCurrent(screen)) return;
        ClearArchiveFolderSecret();
        screen.PasswordRetry = retry;
        screen.Stage = ArchiveFolderStage.Password;
        screen.Problem = retry ? ArchivesMsg.ThatPasswordDidNotUnlockVerifiableArchiveTryText() :
            ArchivesMsg.EnterThisArchivesExistingPasswordToText;
        Changed?.Invoke();
    }

    private void AcceptArchiveFolderPassword(ArchiveFolderScreen screen)
    {
        if (!ArchiveFolderCurrent(screen) || screen.Stage != ArchiveFolderStage.Password) return;
        if (_archiveFolderSecret.Length == 0) { screen.Problem = ArchivesMsg.EnterExistingArchivePasswordEscToLeaveText(); return; }
        ArchiveJobPassword password;
        try { password = new ArchiveJobPassword(_archiveFolderSecret.Span); }
        catch (ArgumentException error) { screen.Problem = ErrorText.ForPeople(error); return; }
        ClearArchiveFolderSecret();
        screen.Stage = ArchiveFolderStage.Preparing;
        screen.Problem = null;
        TrackArchiveFolder(screen, PrepareArchiveFolderAsync(screen, password));
    }

    private void AppendArchiveFolderSecret(ArchiveFolderScreen screen, string value)
    {
        if (!_archiveFolderSecret.Append(value))
        { screen.Problem = ArchivesMsg.PasswordInputMustOneLineAtText(1_024); return; }
        screen.Problem = null;
    }

    private void ClearArchiveFolderSecret()
    {
        _archiveFolderSecret.Clear();
    }

    private void ArchiveFolderKey(KeyChord key, string? text)
    {
        if (_archiveFolder is not { } screen) return;
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            // A submission may already have registered its job (L-50): say where to find it.
            bool submitting = screen.Stage == ArchiveFolderStage.Submitting;
            CloseArchiveFolder();
            if (submitting) _status = ArchivesMsg.SubmissionClosedCheckF12RegisteredArchiveText();
            return;
        }
        // F3 shows the whole message, in every stage (M-53).
        if (key == new KeyChord("F3", KeyMods.None) && screen.Problem is { } message)
        {
            OpenFullMessage(screen.Rename ? ArchivesMsg.RenameArchiveMemberText : ArchivesMsg.NewArchiveFolderText, message);
            return;
        }
        if (screen.Stage == ArchiveFolderStage.Password)
        {
            if (key == new KeyChord("Enter", KeyMods.None)) { AcceptArchiveFolderPassword(screen); return; }
            // One secret field for every password prompt (H-06): Backspace ("Back"), Ctrl+U, and text typed with
            // Shift or AltGr (H-15); capitals arrive with Shift.
            switch (_archiveFolderSecret.Key(key, text))
            {
                case TerminalSecretField.Outcome.Changed: screen.Problem = null; break;
                case TerminalSecretField.Outcome.Refused:
                    screen.Problem = ArchivesMsg.PasswordInputMustOneLineAtText(1_024); break;
            }
            return;
        }
        if (screen.Stage is ArchiveFolderStage.Preparing or ArchiveFolderStage.Ready)
        {
            if (key == new KeyChord("Enter", KeyMods.None))
            {
                if (!CanAccept) { _sizeBlockedApproval = true; return; }
                if (screen.Stage == ArchiveFolderStage.Ready) SubmitArchiveFolder(screen);
                else screen.Problem = ArchivesMsg.CompleteArchiveReviewStillRunningWaitText;
                return;
            }
            string before = FieldText;
            Edit(key, text);
            if (FieldText != before) screen.Problem = null;
        }
    }

    private void PasteArchiveFolder(string value)
    {
        if (_archiveFolder is not { } screen) return;
        if (screen.Stage == ArchiveFolderStage.Password)
            AppendArchiveFolderSecret(screen, value.TrimEnd('\r', '\n'));
        else if (screen.Stage is ArchiveFolderStage.Preparing or ArchiveFolderStage.Ready)
            screen.Problem = _field.PasteLine(value);
    }

    private void SubmitArchiveFolder(ArchiveFolderScreen screen)
    {
        if (!ArchiveFolderCurrent(screen) || screen.Stage != ArchiveFolderStage.Ready || screen.Review is null) return;
        string draft = FieldText;
        if (draft.TrimEnd('/').Length == 0) { screen.Problem = screen.Rename ? ArchivesMsg.EnterNewMemberNameText : ArchivesMsg.EnterFolderNameText; return; }
        screen.Stage = ArchiveFolderStage.Submitting;
        screen.Problem = null;
        TrackArchiveFolder(screen, SubmitArchiveFolderAsync(screen, draft));
    }

    private async Task SubmitArchiveFolderAsync(ArchiveFolderScreen screen, string draft)
    {
        bool submissionAttempted = false;
        try
        {
            var review = screen.Review ?? throw Fault.New<IOException>(ArchivesMsg.ArchiveReviewLostText);
            var plan = await _io.RunOwned(PathUtil.GetDeviceKey(review.Path), IoPriority.Interactive,
                ct => screen.Rename ? review.Rename(screen.Folder.Path, draft, ct) :
                    review.CreateFolder(screen.Folder.Path, draft, ct), screen.Stop.Token).ConfigureAwait(false);
            lock (_admission)
            {
                if (!ArchiveFolderCurrent(screen)) return;
                if (!ReferenceEquals(Active, screen.Listing) || Active.Location != screen.Folder ||
                    Active.Generation != screen.Generation || Active.MarkRevision != screen.MarkRevision)
                    throw Fault.New<IOException>(ArchivesMsg.PanelSelectionChangedPressEscReviewThisText());
                var availability = ArchiveMutationHost.Availability(_jobs, plan, fresh: true);
                if (!availability.Available)
                    throw Fault.New<IOException>(availability.Reason ?? ArchivesMsg.ThisArchiveWriterUnavailableNowText);
                submissionAttempted = true; // Submit consumes the reviewed password, including on refusal.
                var job = new ArchiveMemberHost(_jobs, _zip!, _archives!).Submit(review, plan,
                    screen.Rename ? ArchivesMsg.RenameMemberJobText(screen.Item!.Name, draft, Path.GetFileName(review.Path))
                        : ArchivesMsg.CreateArchiveFolderJobText(draft, Path.GetFileName(review.Path)),
                    register: accepted => _origins.TryAdd(accepted, (screen.Listing, screen.Folder, screen.MarkRevision)));
                _owner.TryPost(() =>
                {
                    if (!ArchiveFolderCurrent(screen)) return;
                    CloseArchiveFolder();
                    LocalizedText name = TerminalEvidence.OutsideText(draft), archive = TerminalEvidence.Path(review.Path);
                    _status = screen.Rename ? ArchivesMsg.MemberBeingRenamedText(job.ShortId, name, archive)
                        : ArchivesMsg.ArchiveFolderBeingCreatedText(job.ShortId, name, archive);
                    Changed?.Invoke();
                });
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException or InvalidOperationException or ArchiveWriteException)
        { _owner.TryPost(() => { if (ArchiveFolderCurrent(screen)) { screen.Stage = submissionAttempted ? ArchiveFolderStage.Failed : ArchiveFolderStage.Ready; screen.Problem = screen.Rename
            ? ArchivesMsg.RenameNotSubmittedDetailText(ArchiveEditError(error))
            : ArchivesMsg.FolderNotSubmittedDetailText(ArchiveEditError(error)); Changed?.Invoke(); } }); }
    }

    private void CloseArchiveFolder()
    {
        lock (_admission)
        {
            if (_archiveFolder is { } screen)
            {
                screen.Closed = true;
                screen.Stop.Cancel();
                screen.Review?.Dispose(); screen.Review = null;
                if (screen.Tasks.Count != 0)
                    _ = Task.WhenAll(screen.Tasks).ContinueWith(_ => screen.Stop.Dispose(), TaskScheduler.Default);
                else screen.Stop.Dispose();
            }
            ClearArchiveFolderSecret();
            _archiveFolder = null;
            ClosePage(Page.ArchiveFolder);
            _field.Set("");
        }
    }

    private void DrainArchiveFolderTasks()
    {
        var tasks = _archiveFolderTasks.Keys.ToArray();
        if (tasks.Length != 0) Task.WhenAll(tasks).GetAwaiter().GetResult();
    }

    private void DrawArchiveFolder(TerminalFrame frame)
    {
        if (_archiveFolder is not { } screen) return;
        frame.PutTitle(screen.Rename ? ArchivesMsg.RenameArchiveMemberText : ArchivesMsg.NewArchiveFolderText);
        LocalizedText archive = ArchivesMsg.ArchiveLabelText, inside = ArchivesMsg.InsideLabelText;
        int column = ValueColumn(archive, inside);
        PutTailFact(frame, 2, archive, column, TerminalEvidence.Path(screen.Folder.Container?.Path ?? ""), FrameTone.Target);
        PutTailFact(frame, 3, inside, column, TerminalEvidence.Path(screen.Folder.Path + "/"), FrameTone.Target);
        frame.Put(5, 0, screen.Rename ?
            FitKeys(_width, ArchivesMsg.RenameOneExactMemberFolderTree()) :
            FitKeys(_width, ArchivesMsg.CreateOneStoredFolderEntryUse()),
            limit: _width, tone: FrameTone.Muted);
        if (screen.Stage == ArchiveFolderStage.Password)
        {
            frame.Put(7, 0, screen.PasswordRetry ? FitKeys(_width, ArchivesMsg.WrongPasswordArchiveChangedTryAgainEscTo()) :
                FitKeys(_width, ArchivesMsg.ExistingArchivePasswordHeldOnlyThis()), limit: _width,
                tone: screen.PasswordRetry ? FrameTone.Warning : FrameTone.Muted);
            PutSecretField(frame, 9, ArchivesMsg.ArchivePasswordLabelText, _archiveFolderSecret);
        }
        // The name takes typing while the archive is checked and once it is ready; while the job is submitted, or after it was
        // refused, the field shows no cursor (L-50).
        else if (screen.Stage is ArchiveFolderStage.Preparing or ArchiveFolderStage.Ready)
            PutField(frame, 8, screen.Rename ? ArchivesMsg.NewMemberNameLabelText : ArchivesMsg.ArchiveFolderNameLabelText);
        else PutIdleField(frame, 8, screen.Rename ? ArchivesMsg.NewMemberNameLabelText : ArchivesMsg.ArchiveFolderNameLabelText);
        frame.Put(11, 0, screen.Stage switch
        {
            ArchiveFolderStage.Preparing => ArchivesMsg.CheckingCompleteArchiveItsConfinedWriterText,
            ArchiveFolderStage.Password => FitKeys(_width, ArchivesMsg.PasswordMaskedNeverStoredWorkspaceJournal2()),
            ArchiveFolderStage.Ready => screen.Rename ? FitKeys(_width, ArchivesMsg.ReadyToReviewThisExactRename()) :
                FitKeys(_width, ArchivesMsg.ReadyToReviewThisExactNew()),
            ArchiveFolderStage.Submitting => ArchivesMsg.CheckingResultingMemberScopeSubmittingJobText,
            _ => FitKeys(_width, ArchivesMsg.ThisArchiveCommandRefusedArchiveRemains()),
        }, limit: _width, tone: screen.Stage == ArchiveFolderStage.Failed ? FrameTone.Warning : FrameTone.Muted);
        if (screen.Problem is { } problem)
            PutMessage(frame, _height - 6, 4, problem,
                screen.Stage == ArchiveFolderStage.Failed ? FrameTone.Warning : FrameTone.Muted);
        // The keys of the stage on screen (L-50): Enter is offered only where it submits.
        frame.Put(_height - 1, 0, screen.Stage switch
        {
            ArchiveFolderStage.Password => ArchivesMsg.EnterUnlockBackspaceEraseCtrlUClearText(),
            ArchiveFolderStage.Preparing => FitKeys(_width, ArchivesMsg.CheckingArchiveCtrlUClearEscKeep()),
            ArchiveFolderStage.Submitting => ArchivesMsg.SubmittingEscCloseText(),
            ArchiveFolderStage.Failed => screen.Rename ? ArchivesMsg.RenameRefusedEscBackText() : ArchivesMsg.FolderRefusedEscBackText(),
            _ => screen.Rename ? FitKeys(_width,
                ArchivesMsg.EnterRenameReviewedMemberCtrlUClear()) :
                FitKeys(_width, ArchivesMsg.EnterCreateReviewedFolderCtrlUClear()),
        }, tone: FrameTone.Accent);
    }
}
