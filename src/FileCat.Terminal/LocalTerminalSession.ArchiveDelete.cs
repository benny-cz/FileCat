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

/// <summary>F8 in an outer archive: frozen roots, complete native scope, typed irreversible consent.</summary>
internal sealed partial class LocalTerminalSession
{
    private enum ArchiveDeleteStage { Preparing, Password, Ready, Submitting, Failed }

    private sealed class ArchiveDeleteScreen(ListingModel listing, Location folder, SelectionSnapshot roots, int visible)
    {
        internal readonly ListingModel Listing = listing;
        internal readonly Location Folder = folder;
        internal readonly SelectionSnapshot Roots = roots;
        internal readonly int VisibleRoots = visible;
        internal readonly int Generation = listing.Generation;
        internal readonly long MarkRevision = listing.MarkRevision;
        internal readonly CancellationTokenSource Stop = new();
        internal readonly List<Task> Tasks = [];
        internal volatile bool Closed;
        internal bool IncludeHidden;
        internal int Offset;
        /// <summary>The roots the last frame listed: PgUp and PgDn step by them (L-47).</summary>
        internal int PageRows = 1;
        internal bool PasswordRetry;
        internal ArchiveDeleteStage Stage = ArchiveDeleteStage.Preparing;
        internal ArchiveMemberHost.Review? Review;
        internal ArchiveMemberHost.Deletion? Deletion;
        internal LocalizedText? Problem;
        internal int EffectiveCount => IncludeHidden ? Roots.Count : VisibleRoots;
    }

    private ArchiveDeleteScreen? _archiveDelete;
    private readonly ConcurrentDictionary<Task, byte> _archiveDeleteTasks = new();
    private readonly TerminalSecretField _archiveDeleteSecret = new();
    private bool ArchiveDeleteWorkActive => !_archiveDeleteTasks.IsEmpty;

    private void TrackArchiveDelete(ArchiveDeleteScreen screen, Task task)
    {
        screen.Tasks.Add(task);
        _archiveDeleteTasks.TryAdd(task, 0);
        _ = task.ContinueWith(finished =>
        {
            _archiveDeleteTasks.TryRemove(finished, out _);
            if (Volatile.Read(ref _exitWhenIdle)) _owner.TryPost(Update);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private bool ArchiveDeleteCurrent(ArchiveDeleteScreen screen) =>
        !_disposed && !screen.Closed && ReferenceEquals(_archiveDelete, screen);

    private void OpenArchiveDelete() => OpenArchiveDelete(pathChecked: false);

    private void OpenArchiveDelete(bool pathChecked)
    {
        if (_foregroundLost || ExitPending()) return;
        if (WaitForListing(OpenArchiveDelete)) return;
        if (Active.Location is not { } folder || !InArchiveLocation(folder) || Active.Provider is null ||
            Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = ArchivesMsg.WaitCompleteArchiveListingBeforeRemovingText; return; }
        // The archive file's refusal stats its path: read off the loop (review round 4, #7).
        if (!pathChecked) { WhenLocationAllowed(folder, PanelAsNow(), () => OpenArchiveDelete(pathChecked: true)); return; }
        var captured = Active.CaptureTransferRoots();
        if (captured is null || captured.Value.Roots.Count == 0)
        { captured?.Roots.Release(); _status = ArchivesMsg.FocusMarkOrdinaryArchiveMembersF8Text(); return; }
        CloseArchiveDelete();
        var screen = _archiveDelete = new ArchiveDeleteScreen(Active, folder, captured.Value.Roots, captured.Value.VisibleRoots);
        _field.Set("", 16);
        _page = Page.ArchiveDelete;
        TrackArchiveDelete(screen, PrepareArchiveDeleteAsync(screen, null));
    }

    private async Task PrepareArchiveDeleteAsync(ArchiveDeleteScreen screen, ArchiveJobPassword? password)
    {
        bool triedPassword = password is not null;
        try
        {
            using var read = ProviderReadLease.Capture(_providers, [screen.Folder]);
            string path = screen.Folder.Container?.Path ?? throw Fault.New<IOException>(ArchivesMsg.NoOuterArchiveFileAvailableText);
            var prepared = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive, ct =>
            {
                var host = new ArchiveMemberHost(_jobs, _zip!, _archives!);
                var review = host.ReviewItemAsync(screen.Roots[0], password, ct).GetAwaiter().GetResult();
                try
                {
                    var deletion = screen.EffectiveCount == 0 ? null : review.Delete(screen.Roots, screen.EffectiveCount, ct);
                    return (Review: review, Deletion: deletion);
                }
                catch { review.Dispose(); throw; }
            }, screen.Stop.Token).ConfigureAwait(false);
            password = null; // The native review owns the existing password until submission or cancellation.
            if (!_owner.TryPost(() =>
            {
                if (!ArchiveDeleteCurrent(screen)) { prepared.Review.Dispose(); return; }
                screen.Review = prepared.Review;
                screen.Deletion = prepared.Deletion;
                screen.Stage = ArchiveDeleteStage.Ready;
                screen.Problem = prepared.Deletion is null
                    ? ArchivesMsg.EveryMarkedRootHiddenByCurrentText()
                    : Fmt.Sentences(ArchivesMsg.CompleteArchiveSelectedMemberScopesReviewedText, TypeWordRule(TypedWord.Delete));
                Changed?.Invoke();
            }, prepared.Review.Dispose)) prepared.Review.Dispose();
        }
        catch (ArchiveWriteException error) when (error.Reason == ArchiveWriteReason.PasswordRequired ||
            triedPassword && error.Reason == ArchiveWriteReason.InvalidArchive)
        { _owner.TryPost(() => ShowArchiveDeletePassword(screen, triedPassword)); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException or ArchiveWriteException)
        { _owner.TryPost(() => { if (ArchiveDeleteCurrent(screen)) { screen.Stage = ArchiveDeleteStage.Failed;
            screen.Problem = ArchivesMsg.CannotReviewArchiveRemovalDetailText(ArchiveEditError(error)); Changed?.Invoke(); } }); }
        finally { password?.Dispose(); }
    }

    private void ShowArchiveDeletePassword(ArchiveDeleteScreen screen, bool retry)
    {
        if (!ArchiveDeleteCurrent(screen)) return;
        ClearArchiveDeleteSecret();
        screen.PasswordRetry = retry;
        screen.Stage = ArchiveDeleteStage.Password;
        screen.Problem = retry ? ArchivesMsg.ThatPasswordDidNotUnlockVerifiableText() :
            ArchivesMsg.EnterThisArchivesExistingPasswordCompleteText;
        Changed?.Invoke();
    }

    private void AcceptArchiveDeletePassword(ArchiveDeleteScreen screen)
    {
        if (!ArchiveDeleteCurrent(screen) || screen.Stage != ArchiveDeleteStage.Password) return;
        if (_archiveDeleteSecret.Length == 0) { screen.Problem = ArchivesMsg.EnterExistingArchivePasswordEscToText(); return; }
        ArchiveJobPassword password;
        try { password = new ArchiveJobPassword(_archiveDeleteSecret.Span); }
        catch (ArgumentException error) { screen.Problem = ErrorText.ForPeople(error); return; }
        ClearArchiveDeleteSecret();
        screen.Stage = ArchiveDeleteStage.Preparing;
        screen.Problem = null;
        TrackArchiveDelete(screen, PrepareArchiveDeleteAsync(screen, password));
    }

    private void AppendArchiveDeleteSecret(ArchiveDeleteScreen screen, string value)
    {
        if (!_archiveDeleteSecret.Append(value))
        { screen.Problem = ArchivesMsg.PasswordInputMustOneLineAtText(1_024); return; }
        screen.Problem = null;
    }

    private void ClearArchiveDeleteSecret()
    {
        _archiveDeleteSecret.Clear();
    }

    private void ReplanArchiveDelete(ArchiveDeleteScreen screen)
    {
        if (!ArchiveDeleteCurrent(screen) || screen.Review is not { } review) return;
        screen.Stage = ArchiveDeleteStage.Preparing;
        screen.Deletion = null;
        screen.Problem = null;
        _field.Set("", 16);
        int count = screen.EffectiveCount;
        TrackArchiveDelete(screen, ReplanArchiveDeleteAsync(screen, review, count));
    }

    private async Task ReplanArchiveDeleteAsync(ArchiveDeleteScreen screen, ArchiveMemberHost.Review review, int count)
    {
        try
        {
            var deletion = count == 0 ? null : await _io.RunOwned(PathUtil.GetDeviceKey(review.Path),
                IoPriority.Interactive, ct => review.Delete(screen.Roots, count, ct), screen.Stop.Token).ConfigureAwait(false);
            _owner.TryPost(() =>
            {
                if (!ArchiveDeleteCurrent(screen)) return;
                screen.Deletion = deletion;
                screen.Stage = ArchiveDeleteStage.Ready;
                screen.Problem = deletion is null ? ArchivesMsg.NoVisibleMarkedRootsF4CanIncludeText() :
                    Fmt.Sentences(ArchivesMsg.ScopeReviewedText, TypeWordRule(TypedWord.Delete));
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException or ArchiveWriteException)
        { _owner.TryPost(() => { if (ArchiveDeleteCurrent(screen)) { screen.Stage = ArchiveDeleteStage.Failed;
            screen.Problem = ArchivesMsg.ArchiveScopeRefusedDetailText(ArchiveEditError(error)); Changed?.Invoke(); } }); }
    }

    private void ArchiveDeleteKey(KeyChord key, string? text)
    {
        if (_archiveDelete is not { } screen) return;
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            // A submission may already have registered its job (L-50): the page does not claim the archive is unchanged.
            bool submitting = screen.Stage == ArchiveDeleteStage.Submitting;
            CloseArchiveDelete();
            _status = submitting ? ArchivesMsg.SubmissionClosedCheckF12RegisteredArchiveText() : ArchivesMsg.ArchiveUnchangedText;
            return;
        }
        // F3 shows the whole message, in every stage (M-53).
        if (key == new KeyChord("F3", KeyMods.None) && screen.Problem is { } message)
        { OpenFullMessage(ArchivesMsg.RemoveArchiveMembersText, message); return; }
        if (screen.Stage == ArchiveDeleteStage.Password)
        {
            if (key == new KeyChord("Enter", KeyMods.None)) { AcceptArchiveDeletePassword(screen); return; }
            // One secret field for every password prompt (H-06): Backspace ("Back"), Ctrl+U, and text typed with
            // Shift or AltGr (H-15); capitals arrive with Shift.
            switch (_archiveDeleteSecret.Key(key, text))
            {
                case TerminalSecretField.Outcome.Changed: screen.Problem = null; break;
                case TerminalSecretField.Outcome.Refused:
                    screen.Problem = ArchivesMsg.PasswordInputMustOneLineAtText(1_024); break;
            }
            return;
        }
        // The list scrolls in every other stage, by the rows the frame drew with PgUp/PgDn, so no root is passed unseen (L-47).
        if (key == new KeyChord("Up", KeyMods.None)) { screen.Offset = Math.Max(0, screen.Offset - 1); return; }
        if (key == new KeyChord("Down", KeyMods.None)) { screen.Offset++; return; }
        if (key == new KeyChord("PageUp", KeyMods.None)) { screen.Offset = Math.Max(0, screen.Offset - screen.PageRows); return; }
        if (key == new KeyChord("PageDown", KeyMods.None)) { screen.Offset += screen.PageRows; return; }
        if (screen.Stage != ArchiveDeleteStage.Ready) return;
        if (key == new KeyChord("F4", KeyMods.None))
        {
            if (screen.Roots.Count > screen.VisibleRoots)
            { screen.IncludeHidden = !screen.IncludeHidden; screen.Offset = 0; ReplanArchiveDelete(screen); }
            return;
        }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            if (!CanAccept) { _sizeBlockedApproval = true; return; }
            if (screen.Deletion is null) { screen.Problem = ArchivesMsg.NoEffectiveMemberRootsSelectedText; return; }
            if (!Typed(FieldText, TypedWord.Delete)) { screen.Problem = SessionMsg.TypeWordThenPressEnterToRemoveTheseText(WordToType(TypedWord.Delete)); return; }
            screen.Stage = ArchiveDeleteStage.Submitting;
            screen.Problem = null;
            TrackArchiveDelete(screen, SubmitArchiveDeleteAsync(screen));
            return;
        }
        string before = FieldText;
        Edit(key, text);
        if (FieldText != before) screen.Problem = null;
    }

    private void PasteArchiveDelete(string value)
    {
        if (_archiveDelete is not { } screen) return;
        if (screen.Stage == ArchiveDeleteStage.Password)
            AppendArchiveDeleteSecret(screen, value.TrimEnd('\r', '\n'));
        else if (screen.Stage == ArchiveDeleteStage.Ready)
            screen.Problem = _field.PasteLine(value);
    }

    private async Task SubmitArchiveDeleteAsync(ArchiveDeleteScreen screen)
    {
        bool submissionAttempted = false;
        try
        {
            var deletion = screen.Deletion ?? throw Fault.New<IOException>(ArchivesMsg.ExactArchiveScopeLostText);
            var review = screen.Review ?? throw Fault.New<IOException>(ArchivesMsg.NativeArchiveReviewLostText);
            await _io.RunOwned(PathUtil.GetDeviceKey(review.Path), IoPriority.Interactive,
                ct => { ct.ThrowIfCancellationRequested(); return true; }, screen.Stop.Token).ConfigureAwait(false);
            lock (_admission)
            {
                if (!ArchiveDeleteCurrent(screen)) return;
                if (!ReferenceEquals(Active, screen.Listing) || Active.Location != screen.Folder ||
                    Active.Generation != screen.Generation || Active.MarkRevision != screen.MarkRevision)
                    throw Fault.New<IOException>(ArchivesMsg.PanelMarksChangedPressEscReviewText());
                var availability = ArchiveMutationHost.Availability(_jobs, deletion.Plan, fresh: true);
                if (!availability.Available)
                    throw Fault.New<IOException>(availability.Reason ?? ArchivesMsg.ThisArchiveWriterUnavailableNowText);
                submissionAttempted = true;
                var job = new ArchiveMemberHost(_jobs, _zip!, _archives!).Submit(review, deletion.Plan,
                    ArchivesMsg.RemoveRootsFromArchiveJobText(screen.EffectiveCount, Path.GetFileName(review.Path)),
                    register: accepted => _origins.TryAdd(accepted, (screen.Listing, screen.Folder, screen.MarkRevision)));
                _owner.TryPost(() =>
                {
                    if (!ArchiveDeleteCurrent(screen)) return;
                    int roots = screen.EffectiveCount;
                    CloseArchiveDelete();
                    _status = ArchivesMsg.RootsRemovedFromArchiveText(job.ShortId, roots, TerminalEvidence.Path(review.Path));
                    Changed?.Invoke();
                });
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException or InvalidOperationException or ArchiveWriteException)
        { _owner.TryPost(() => { if (ArchiveDeleteCurrent(screen)) { screen.Stage = submissionAttempted ? ArchiveDeleteStage.Failed : ArchiveDeleteStage.Ready;
            screen.Problem = ArchivesMsg.ArchiveRemovalNotSubmittedDetailText(ArchiveEditError(error)); Changed?.Invoke(); } }); }
    }

    private void CloseArchiveDelete()
    {
        lock (_admission)
        {
            if (_archiveDelete is { } screen)
            {
                screen.Closed = true;
                screen.Stop.Cancel();
                screen.Review?.Dispose(); screen.Review = null;
                if (screen.Tasks.Count != 0)
                    _ = Task.WhenAll(screen.Tasks).ContinueWith(_ => { screen.Roots.Release(); screen.Stop.Dispose(); },
                        CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                else { screen.Roots.Release(); screen.Stop.Dispose(); }
            }
            ClearArchiveDeleteSecret();
            _archiveDelete = null;
            ClosePage(Page.ArchiveDelete);
            _field.Set("");
        }
    }

    private void DrainArchiveDeleteTasks()
    {
        var tasks = _archiveDeleteTasks.Keys.ToArray();
        if (tasks.Length != 0) Task.WhenAll(tasks).GetAwaiter().GetResult();
    }

    private void DrawArchiveDelete(TerminalFrame frame)
    {
        if (_archiveDelete is not { } screen) return;
        frame.PutTitle(ArchivesMsg.RemoveArchiveMembersText, FrameTone.Warning);
        LocalizedText archive = ArchivesMsg.ArchiveLabelText, inside = ArchivesMsg.InsideLabelText;
        int column = ValueColumn(archive, inside);
        PutTailFact(frame, 2, archive, column, TerminalEvidence.Path(screen.Folder.Container?.Path ?? ""), FrameTone.Target);
        PutTailFact(frame, 3, inside, column, TerminalEvidence.Path(screen.Folder.Path + "/"), FrameTone.Target);
        PutArchiveRoots(frame, 5, screen.EffectiveCount, screen.Roots.Count, screen.IncludeHidden);
        if (screen.Deletion is { } deletion)
            frame.Put(6, 0, TerminalText.InRow(3, Fmt.Gap(ArchivesMsg.ExactScopeLabelText, ArchivesMsg.StoredEntriesText(deletion.PhysicalEntries)),
                ArchivesMsg.LogicalBytesText(deletion.LogicalBytes)),
                limit: _width, tone: FrameTone.Warning);
        else frame.Put(6, 0, Fmt.Gap(ArchivesMsg.ExactScopeLabelText, ArchivesMsg.ScopeBeingReviewedText), limit: _width, tone: FrameTone.Muted);
        // The rows from 9 down to the stage line list the roots (L-47): every row the page has, not at most six, with their
        // position above them and PgUp/PgDn where they do not all fit.
        int stageRow = _height - 5;
        int listBottom = stageRow - (screen.Stage == ArchiveDeleteStage.Password ? 2 : 1);
        screen.PageRows = PutRootList(frame, 9, listBottom, screen.EffectiveCount, ref screen.Offset, index =>
        {
            var item = screen.Roots[index];
            string label = item.Kind == EntryKind.Directory ? item.Name + "/" : item.Name;
            if (item.Ordinal != 0) label += " #" + (item.Ordinal + 1);
            return (ListedItem(index, TerminalText.Evidence(label)), FrameTone.Default);
        });
        if (screen.Stage == ArchiveDeleteStage.Password)
        {
            frame.Put(stageRow - 1, 0, screen.PasswordRetry ? ArchivesMsg.WrongPasswordArchiveChangedTryAgainText() :
                FitKeys(_width, ArchivesMsg.ExistingArchivePasswordHeldOnlyThis()), limit: _width, tone: FrameTone.Warning);
            PutSecretField(frame, _height - 2, ArchivesMsg.ArchivePasswordLabelText, _archiveDeleteSecret);
        }
        // The word field takes typing only once the scope is reviewed (L-50): before and after, it shows no cursor.
        else if (screen.Stage == ArchiveDeleteStage.Ready) PutField(frame, _height - 2, TypeWordLabel(TypedWord.Delete));
        else PutIdleField(frame, _height - 2, TypeWordLabel(TypedWord.Delete));
        frame.Put(stageRow, 0, screen.Stage switch
        {
            ArchiveDeleteStage.Preparing => FitKeys(_width, ArchivesMsg.CheckingCompleteArchiveItsSelectedMember()),
            ArchiveDeleteStage.Password => FitKeys(_width, ArchivesMsg.PasswordMaskedNeverStoredWorkspaceJournal()),
            ArchiveDeleteStage.Ready => FitKeys(_width, ArchivesMsg.PermanentRemovalThereNoTrashMembers()),
            ArchiveDeleteStage.Submitting => ArchivesMsg.CheckingNativeWorkerSubmittingThisExactScopeText,
            _ => FitKeys(_width, ArchivesMsg.ThisArchiveCommandRefusedArchiveRemains()),
        }, limit: _width, tone: screen.Stage is ArchiveDeleteStage.Ready or ArchiveDeleteStage.Failed ? FrameTone.Warning : FrameTone.Muted);
        if (screen.Problem is { } problem)
            PutMessage(frame, _height - 4, 2, problem,
                screen.Stage == ArchiveDeleteStage.Failed ? FrameTone.Warning : FrameTone.Muted);
        // The keys of the stage on screen (L-50): no word to type while the scope is checked, submitted or refused.
        frame.Put(_height - 1, 0, screen.Stage switch
        {
            ArchiveDeleteStage.Password => ArchivesMsg.EnterUnlockBackspaceEraseCtrlUClearText(),
            ArchiveDeleteStage.Preparing => ArchivesMsg.CheckingArchiveEscKeepArchiveUnchangedText(),
            ArchiveDeleteStage.Submitting => ArchivesMsg.SubmittingEscCloseText(),
            ArchiveDeleteStage.Failed => ArchivesMsg.ArchiveRemovalRefusedEscBackText(),
            _ => FitKeys(_width, SessionMsg.ArchiveDeleteKeys(WordText(TypedWord.Delete))),
        }, tone: FrameTone.Accent);
    }
}
