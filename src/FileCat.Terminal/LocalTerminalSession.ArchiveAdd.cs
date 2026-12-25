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

/// <summary>F5/F6 from local roots into a qualified outer archive, with frozen selection and native target review.</summary>
internal sealed partial class LocalTerminalSession
{
    private enum ArchiveAddStage { Preparing, Password, Ready, Submitting, Failed }

    private sealed class ArchiveAddScreen(ListingModel origin, Location source, SelectionSnapshot roots, int visible,
        ListingModel target, Location destination, bool moveSources, bool standalone)
    {
        internal readonly ListingModel Origin = origin, Target = target;
        internal readonly Location Source = source, Destination = destination;
        internal readonly bool MoveSources = moveSources;
        internal readonly bool Standalone = standalone;
        internal readonly SelectionSnapshot Roots = roots;
        internal readonly int VisibleRoots = visible;
        internal readonly int SourceGeneration = origin.Generation;
        internal readonly long MarkRevision = origin.MarkRevision;
        internal readonly CancellationTokenSource Stop = new();
        internal readonly List<Task> Tasks = [];
        internal volatile bool Closed;
        internal bool IncludeHidden;
        internal bool PasswordRetry;
        internal bool OpenOperationsOnAccepted;
        internal int Offset;
        /// <summary>The roots the last frame listed: PgUp and PgDn step by them (L-47).</summary>
        internal int PageRows = 1;
        internal ArchiveAddConflictPolicy Conflicts = ArchiveAddConflictPolicy.Ask;
        internal ArchiveAddStage Stage = ArchiveAddStage.Preparing;
        internal bool Details;
        internal int InspectIndex;
        internal int DetailOffset;
        internal ArchiveMemberHost.Review? Review;
        internal ArchivePlan? Plan;
        internal LocalizedText? Problem;
        internal int EffectiveCount => IncludeHidden ? Roots.Count : VisibleRoots;
        internal ArchiveAddition Addition => Standalone ? ArchiveAddition.ReplacePayload : MoveSources ? ArchiveAddition.Move : ArchiveAddition.Add;
    }

    private ArchiveAddScreen? _archiveAdd;
    private readonly ConcurrentDictionary<Task, byte> _archiveAddTasks = new();
    private readonly TerminalSecretField _archiveAddSecret = new();
    private bool ArchiveAddWorkActive => !_archiveAddTasks.IsEmpty;

    private void TrackArchiveAdd(ArchiveAddScreen screen, Task task)
    {
        screen.Tasks.Add(task);
        _archiveAddTasks.TryAdd(task, 0);
        _ = task.ContinueWith(finished =>
        {
            _archiveAddTasks.TryRemove(finished, out _);
            if (Volatile.Read(ref _exitWhenIdle)) _owner.TryPost(Update);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private bool ArchiveAddCurrent(ArchiveAddScreen screen) =>
        !_disposed && !screen.Closed && ReferenceEquals(_archiveAdd, screen);

    private void OpenArchiveAdd(bool moveSources = false, bool pathChecked = false)
    {
        if (_foregroundLost || ExitPending()) return;
        if (WaitForListing(() => OpenArchiveAdd(moveSources))) return;
        if (Active.Location is not { IsFileSystem: true } source || Target.Location is not { } destination ||
            !InArchiveLocation(destination) || Active.State != ListingState.Complete || Active.IsRefreshing ||
            Active.Issues.Count != 0)
        { _status = ArchivesMsg.WaitCompleteLocalSourceListingBeforeText(); return; }
        // The archive file's refusal stats its path: read off the loop (review round 4, #7).
        if (!pathChecked) { WhenLocationAllowed(destination, PanelAsNow(), () => OpenArchiveAdd(moveSources, pathChecked: true)); return; }
        bool standalone = _archives?.IsStandaloneTarget(destination) == true;
        if (standalone && moveSources)
        { _status = ArchivesMsg.MovingIntoCompressedStreamUnavailableF5Text(); return; }
        var captured = Active.CaptureTransferRoots();
        if (captured is null || captured.Value.Roots.Count == 0)
        { captured?.Roots.Release(); _status = ArchivesMsg.FocusMarkOrdinaryLocalFilesFoldersText(); return; }
        if (captured.Value.Roots.Count > 4096)
        { captured.Value.Roots.Release(); _status = ArchivesMsg.ArchiveAdditionAcceptsUpToLimitText(4_096); return; }
        CloseArchiveAdd();
        var screen = _archiveAdd = new ArchiveAddScreen(Active, source, captured.Value.Roots,
            captured.Value.VisibleRoots, Target, destination, moveSources, standalone);
        _field.Set("", 16);
        _page = Page.ArchiveAdd;
        TrackArchiveAdd(screen, PrepareArchiveAddAsync(screen, null));
    }

    private async Task PrepareArchiveAddAsync(ArchiveAddScreen screen, ArchiveJobPassword? password)
    {
        bool triedPassword = password is not null;
        try
        {
            using var read = ProviderReadLease.Capture(_providers, [screen.Source, screen.Destination]);
            string path = screen.Destination.Container?.Path ?? throw Fault.New<IOException>(ArchivesMsg.NoOuterArchiveFileAvailableText);
            var prepared = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive, ct =>
            {
                var host = new ArchiveMemberHost(_jobs, _zip!, _archives!);
                var review = host.ReviewAsync(screen.Destination, password, ct).GetAwaiter().GetResult();
                try
                {
                    var plan = screen.Standalone
                        ? screen.EffectiveCount == 1 ? review.ReplaceStandalone(screen.Roots, 1, _jobs.FileOperations, ct) : null
                        : screen.EffectiveCount == 0 ? null : review.Add(screen.Roots, screen.EffectiveCount,
                            screen.Destination.Path, screen.Conflicts, _jobs.FileOperations, screen.MoveSources, ct);
                    return (Review: review, Plan: plan);
                }
                catch { review.Dispose(); throw; }
            }, screen.Stop.Token).ConfigureAwait(false);
            password = null;
            if (!_owner.TryPost(() =>
            {
                if (!ArchiveAddCurrent(screen)) { prepared.Review.Dispose(); return; }
                screen.Review = prepared.Review;
                screen.Plan = prepared.Plan;
                screen.Stage = ArchiveAddStage.Ready;
                screen.Problem = ArchiveAddReviewMessage(screen, prepared.Plan, replanned: false);
                Changed?.Invoke();
            }, prepared.Review.Dispose)) prepared.Review.Dispose();
        }
        catch (ArchiveWriteException error) when (error.Reason == ArchiveWriteReason.PasswordRequired ||
            triedPassword && error.Reason == ArchiveWriteReason.InvalidArchive)
        { _owner.TryPost(() => ShowArchiveAddPassword(screen, triedPassword)); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException or ArchiveWriteException)
        { _owner.TryPost(() => { if (ArchiveAddCurrent(screen)) { screen.Stage = ArchiveAddStage.Failed;
            screen.Problem = ArchivesMsg.CannotReviewArchiveAdditionDetailText(ArchiveEditError(error)); Changed?.Invoke(); } }); }
        finally { password?.Dispose(); }
    }

    private void ShowArchiveAddPassword(ArchiveAddScreen screen, bool retry)
    {
        if (!ArchiveAddCurrent(screen)) return;
        ClearArchiveAddSecret();
        screen.PasswordRetry = retry;
        screen.Stage = ArchiveAddStage.Password;
        screen.Problem = retry ? ArchivesMsg.ThatPasswordDidNotUnlockVerifiableText() :
            ArchivesMsg.EnterThisArchivesExistingPasswordCompleteText;
        Changed?.Invoke();
    }

    private void AcceptArchiveAddPassword(ArchiveAddScreen screen)
    {
        if (!ArchiveAddCurrent(screen) || screen.Stage != ArchiveAddStage.Password) return;
        if (_archiveAddSecret.Length == 0) { screen.Problem = ArchivesMsg.EnterExistingArchivePasswordEscToText(); return; }
        ArchiveJobPassword password;
        try { password = new ArchiveJobPassword(_archiveAddSecret.Span); }
        catch (ArgumentException error) { screen.Problem = ErrorText.ForPeople(error); return; }
        ClearArchiveAddSecret();
        screen.Stage = ArchiveAddStage.Preparing;
        screen.Problem = null;
        TrackArchiveAdd(screen, PrepareArchiveAddAsync(screen, password));
    }

    private void AppendArchiveAddSecret(ArchiveAddScreen screen, string value)
    {
        if (!_archiveAddSecret.Append(value))
        { screen.Problem = ArchivesMsg.PasswordInputMustOneLineAtText(1_024); return; }
        screen.Problem = null;
    }

    private void ClearArchiveAddSecret()
    {
        _archiveAddSecret.Clear();
    }

    private void ReplanArchiveAdd(ArchiveAddScreen screen)
    {
        if (!ArchiveAddCurrent(screen) || screen.Review is not { } review) return;
        screen.Stage = ArchiveAddStage.Preparing;
        screen.Plan = null;
        screen.Problem = null;
        _field.Set("", 16);
        int count = screen.EffectiveCount;
        var conflicts = screen.Conflicts;
        TrackArchiveAdd(screen, ReplanArchiveAddAsync(screen, review, count, conflicts));
    }

    private async Task ReplanArchiveAddAsync(ArchiveAddScreen screen, ArchiveMemberHost.Review review, int count,
        ArchiveAddConflictPolicy conflicts)
    {
        try
        {
            var plan = count == 0 || screen.Standalone && count != 1 ? null :
                await _io.RunOwned(PathUtil.GetDeviceKey(review.Path), IoPriority.Interactive, ct =>
                    screen.Standalone ? review.ReplaceStandalone(screen.Roots, count, _jobs.FileOperations, ct) :
                        review.Add(screen.Roots, count, screen.Destination.Path, conflicts,
                            _jobs.FileOperations, screen.MoveSources, ct), screen.Stop.Token).ConfigureAwait(false);
            _owner.TryPost(() =>
            {
                if (!ArchiveAddCurrent(screen)) return;
                screen.Plan = plan;
                screen.Stage = ArchiveAddStage.Ready;
                screen.Problem = ArchiveAddReviewMessage(screen, plan, replanned: true);
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException or ArchiveWriteException)
        { _owner.TryPost(() => { if (ArchiveAddCurrent(screen)) { screen.Stage = ArchiveAddStage.Failed;
            screen.Problem = ArchivesMsg.ArchiveAdditionRefusedDetailText(ArchiveEditError(error)); Changed?.Invoke(); } }); }
    }

    /// <summary>
    /// The word Enter needs on this review: Replace for a compressed payload, and for the REPLACE conflict policy, which then
    /// replaces without asking again (M-54); Move to remove the local originals; MoveAndReplace for both; else none.
    /// </summary>
    private static TypedWord? ArchiveAddWord(ArchiveAddScreen screen) =>
        screen.Standalone ? TypedWord.Replace
        : screen.MoveSources && screen.Conflicts == ArchiveAddConflictPolicy.Replace ? TypedWord.MoveAndReplace
        : screen.MoveSources ? TypedWord.Move
        : screen.Conflicts == ArchiveAddConflictPolicy.Replace ? TypedWord.Replace : null;

    private static LocalizedText ArchiveAddReviewMessage(ArchiveAddScreen screen, ArchivePlan? plan, bool replanned) =>
        screen.Standalone ? plan is null ? screen.EffectiveCount == 0
            ? ArchivesMsg.NoVisibleMarkedFileF4CanText()
            : ArchivesMsg.CompressedStreamHoldsExactlyOneFileText()
            : Fmt.Sentences(ArchivesMsg.OneLocalFileCompleteCompressedStreamText, TypeWordRule(TypedWord.Replace))
        : plan is null ? ArchivesMsg.NoVisibleMarkedRootsF4CanText()
        : replanned ? ArchiveAddWord(screen) is { } word
            ? SessionMsg.SourceRootsReviewedAgainTypeWordText(WordToType(word))
            : ArchivesMsg.SourceRootsReviewedAgainEnterStartsText()
        : ArchivesMsg.LocalRootsCompleteArchiveReviewedF2Text();

    private void ArchiveAddKey(KeyChord key, string? text)
    {
        if (_archiveAdd is not { } screen) return;
        if (screen.Stage == ArchiveAddStage.Submitting &&
            (key == new KeyChord("F12", KeyMods.None) || key == new KeyChord("J", KeyMods.Ctrl)))
        {
            screen.OpenOperationsOnAccepted = true;
            screen.Problem = ArchivesMsg.FinishingAdmissionOperationsOpensWhenThisText;
            return;
        }
        // F3 shows the whole message where the review has no path details to show it in (M-53).
        if (key == new KeyChord("F3", KeyMods.None) && screen.Problem is { } message &&
            (screen.Stage != ArchiveAddStage.Ready || screen.EffectiveCount == 0))
        {
            OpenFullMessage(ArchivesMsg.ArchiveAddTitleText(screen.Addition), message);
            return;
        }
        // Esc goes back one level (M-56): from the details to the review, which keeps its unlocked archive and typed word.
        if (key == new KeyChord("Escape", KeyMods.None) && screen.Details && screen.Stage == ArchiveAddStage.Ready)
        { screen.Details = false; return; }
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            bool submitting = screen.Stage == ArchiveAddStage.Submitting;
            CloseArchiveAdd();
            _status = submitting ? ArchivesMsg.SubmissionClosedCheckF12RegisteredArchiveText()
                : ArchivesMsg.ArchiveLocalSourcesUnchangedText;
            return;
        }
        if (screen.Stage == ArchiveAddStage.Password)
        {
            if (key == new KeyChord("Enter", KeyMods.None)) { AcceptArchiveAddPassword(screen); return; }
            // One secret field for every password prompt (H-06): Backspace ("Back"), Ctrl+U, and text typed with
            // Shift or AltGr (H-15); capitals arrive with Shift.
            switch (_archiveAddSecret.Key(key, text))
            {
                case TerminalSecretField.Outcome.Changed: screen.Problem = null; break;
                case TerminalSecretField.Outcome.Refused:
                    screen.Problem = ArchivesMsg.PasswordInputMustOneLineAtText(1_024); break;
            }
            return;
        }
        // The list scrolls in every other stage, by the rows the frame drew with PgUp/PgDn, so no root is passed unseen (L-47).
        if (!screen.Details)
        {
            if (key == new KeyChord("Up", KeyMods.None)) { screen.Offset = Math.Max(0, screen.Offset - 1); return; }
            if (key == new KeyChord("Down", KeyMods.None)) { screen.Offset++; return; }
            if (key == new KeyChord("PageUp", KeyMods.None)) { screen.Offset = Math.Max(0, screen.Offset - screen.PageRows); return; }
            if (key == new KeyChord("PageDown", KeyMods.None)) { screen.Offset += screen.PageRows; return; }
        }
        if (screen.Stage != ArchiveAddStage.Ready) return;
        if (key == new KeyChord("F3", KeyMods.None))
        {
            screen.Details = !screen.Details && screen.EffectiveCount > 0;
            screen.InspectIndex = Math.Clamp(screen.Offset, 0, Math.Max(0, screen.EffectiveCount - 1));
            screen.DetailOffset = 0;
            return;
        }
        if (screen.Details)
        {
            int page = Math.Max(1, _height - 5);
            if (key == new KeyChord("Left", KeyMods.None))
            { screen.InspectIndex = Math.Max(0, screen.InspectIndex - 1); screen.DetailOffset = 0; }
            else if (key == new KeyChord("Right", KeyMods.None))
            { screen.InspectIndex = Math.Min(screen.EffectiveCount - 1, screen.InspectIndex + 1); screen.DetailOffset = 0; }
            else if (key == new KeyChord("Up", KeyMods.None)) screen.DetailOffset = Math.Max(0, screen.DetailOffset - 1);
            else if (key == new KeyChord("Down", KeyMods.None)) screen.DetailOffset++;
            else if (key == new KeyChord("PageUp", KeyMods.None)) screen.DetailOffset = Math.Max(0, screen.DetailOffset - page);
            else if (key == new KeyChord("PageDown", KeyMods.None)) screen.DetailOffset += page;
            else if (key == new KeyChord("Enter", KeyMods.None)) screen.Details = false;
            return; // A path inspection cannot change the conflict rule or submit a job.
        }
        if (key == new KeyChord("F4", KeyMods.None))
        {
            if (screen.Roots.Count > screen.VisibleRoots)
            { screen.IncludeHidden = !screen.IncludeHidden; screen.Offset = 0; ReplanArchiveAdd(screen); }
            return;
        }
        if (!screen.Standalone && key == new KeyChord("F2", KeyMods.None))
        {
            screen.Conflicts = screen.Conflicts switch
            {
                ArchiveAddConflictPolicy.Ask => ArchiveAddConflictPolicy.Skip,
                ArchiveAddConflictPolicy.Skip => ArchiveAddConflictPolicy.Replace,
                _ => ArchiveAddConflictPolicy.Ask,
            };
            // The word asked for may change with the policy: one typed for the earlier policy never counts.
            _field.Set("", _field.Limit);
            ReplanArchiveAdd(screen);
            return;
        }
        if (key == new KeyChord("Enter", KeyMods.None) || key == new KeyChord("F9", KeyMods.None))
        {
            if (!CanAccept) { _sizeBlockedApproval = true; return; }
            if (screen.Plan is null) { screen.Problem = ArchiveAddReviewMessage(screen, null, replanned: false); return; }
            if (ArchiveAddWord(screen) is { } word && !Typed(FieldText, word))
            {
                var needed = WordToType(word);
                screen.Problem = screen.Standalone ? SessionMsg.TypeWordThenPressEnterToText(needed) : word switch
                {
                    TypedWord.MoveAndReplace => SessionMsg.TypeWordThenPressEnterToRemoveText(needed),
                    TypedWord.Move => SessionMsg.TypeWordThenPressEnterToRemoveLocalText(needed),
                    _ => SessionMsg.TypeWordThenPressEnterToReplaceText(needed),
                };
                return;
            }
            screen.Stage = ArchiveAddStage.Submitting;
            screen.Problem = null;
            TrackArchiveAdd(screen, SubmitArchiveAddAsync(screen,
                key.Key == "F9" ? QueueMode.Queue : QueueMode.Start));
            return;
        }
        if (ArchiveAddWord(screen) is not null)
        {
            string before = FieldText;
            Edit(key, text);
            if (FieldText != before) screen.Problem = null;
        }
    }

    private void PasteArchiveAdd(string value)
    {
        if (_archiveAdd is { Stage: ArchiveAddStage.Password } screen)
            AppendArchiveAddSecret(screen, value.TrimEnd('\r', '\n'));
        else if (_archiveAdd is { Stage: ArchiveAddStage.Ready } ready && ArchiveAddWord(ready) is not null)
            ready.Problem = _field.PasteLine(value);
    }

    private async Task SubmitArchiveAddAsync(ArchiveAddScreen screen, QueueMode mode)
    {
        bool submissionAttempted = false;
        try
        {
            var plan = screen.Plan ?? throw Fault.New<IOException>(ArchivesMsg.ExactSourceReviewLostText);
            var review = screen.Review ?? throw Fault.New<IOException>(ArchivesMsg.NativeArchiveReviewLostText);
            await _io.RunOwned(PathUtil.GetDeviceKey(review.Path), IoPriority.Interactive,
                ct => { ct.ThrowIfCancellationRequested(); return true; }, screen.Stop.Token).ConfigureAwait(false);
            lock (_admission)
            {
                if (!ArchiveAddCurrent(screen)) return;
                if (!ReferenceEquals(Active, screen.Origin) || Active.Location != screen.Source ||
                    Active.Generation != screen.SourceGeneration || Active.MarkRevision != screen.MarkRevision ||
                    !ReferenceEquals(Target, screen.Target) || Target.Location != screen.Destination)
                    throw Fault.New<IOException>(ArchivesMsg.PanelSelectionChangedPressEscReviewText());
                var availability = ArchiveMutationHost.Availability(_jobs, plan, fresh: true);
                if (!availability.Available)
                    throw Fault.New<IOException>(availability.Reason ?? ArchivesMsg.ThisArchiveWriterUnavailableNowText);
                submissionAttempted = true;
                int roots = screen.EffectiveCount;
                var job = new ArchiveMemberHost(_jobs, _zip!, _archives!).Submit(review, plan,
                    ArchiveAddJob(screen, roots, Path.GetFileName(review.Path)),
                    register: accepted => _origins.TryAdd(accepted, (screen.Origin, screen.Source, screen.MarkRevision)),
                    mode: mode);
                _owner.TryPost(() =>
                {
                    if (!ArchiveAddCurrent(screen)) return;
                    CloseArchiveAdd();
                    var archive = TerminalEvidence.Path(review.Path);
                    _status = (mode == QueueMode.Queue, screen.Addition) switch
                    {
                        (true, ArchiveAddition.ReplacePayload) => ArchivesMsg.PayloadReplacementQueuedText(job.ShortId, archive),
                        (true, _) => ArchivesMsg.RootsQueuedForArchiveText(job.ShortId, roots, archive),
                        (_, ArchiveAddition.ReplacePayload) => ArchivesMsg.PayloadReplacementStartedText(job.ShortId, archive),
                        (_, ArchiveAddition.Move) => ArchivesMsg.RootsMovedIntoArchiveText(job.ShortId, roots, archive),
                        _ => ArchivesMsg.RootsAddedToArchiveText(job.ShortId, roots, archive),
                    };
                    if (screen.OpenOperationsOnAccepted) OpenOperations();
                    Changed?.Invoke();
                });
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException or InvalidOperationException or ArchiveWriteException)
        { _owner.TryPost(() => { if (ArchiveAddCurrent(screen)) { screen.Stage = submissionAttempted ? ArchiveAddStage.Failed : ArchiveAddStage.Ready;
            screen.Problem = ArchivesMsg.ArchiveAdditionNotSubmittedDetailText(ArchiveEditError(error)); Changed?.Invoke(); } }); }
    }

    /// <summary>How many of the marked roots an archive job takes, whether hidden marks are among them, and the key that changes it.</summary>
    private void PutArchiveRoots(TerminalFrame frame, int row, int effective, int marked, bool includeHidden) =>
        frame.Put(row, 0, TerminalText.InRow(3, ArchivesMsg.RootsOfAllText(effective, marked),
            ArchivesMsg.HiddenMarksStateText(includeHidden ? HiddenMarks.Included : HiddenMarks.LeftOut), ArchivesMsg.ToggleHiddenMarksKeyText()),
            limit: _width, tone: includeHidden ? FrameTone.Warning : FrameTone.Muted);

    private static LocalizedText ArchiveAddJob(ArchiveAddScreen screen, int roots, string archive) => screen.Addition switch
    {
        ArchiveAddition.Move => ArchivesMsg.MoveIntoArchiveJobText(archive),
        ArchiveAddition.ReplacePayload => ArchivesMsg.ReplacePayloadJobText(archive),
        _ => ArchivesMsg.AddRootsToArchiveJobText(roots, archive),
    };

    private void CloseArchiveAdd()
    {
        lock (_admission)
        {
            if (_archiveAdd is { } screen)
            {
                screen.Closed = true;
                screen.Stop.Cancel();
                screen.Review?.Dispose(); screen.Review = null;
                if (screen.Tasks.Count != 0)
                    _ = Task.WhenAll(screen.Tasks).ContinueWith(_ => { screen.Roots.Release(); screen.Stop.Dispose(); },
                        CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                else { screen.Roots.Release(); screen.Stop.Dispose(); }
            }
            ClearArchiveAddSecret();
            _archiveAdd = null;
            ClosePage(Page.ArchiveAdd);
            _field.Set("");
        }
    }

    private void DrainArchiveAddTasks()
    {
        var tasks = _archiveAddTasks.Keys.ToArray();
        if (tasks.Length != 0) Task.WhenAll(tasks).GetAwaiter().GetResult();
    }

    private void DrawArchiveAdd(TerminalFrame frame)
    {
        if (_archiveAdd is not { } screen) return;
        if (screen.Details) { DrawArchiveAddPaths(frame, screen); return; }
        frame.PutTitle(ArchivesMsg.ArchiveAddTitleText(screen.Addition), ArchiveAddWord(screen) is not null ? FrameTone.Warning : FrameTone.Accent);
        // The label stays whole and only the path is cut, in its middle, as the copy review does (review round 2, #8), the
        // member path as well (review round 3, L11).
        LocalizedText from = ArchivesMsg.FromLabelText, archive = ArchivesMsg.ArchiveLabelText;
        var target = screen.Standalone ? ArchivesMsg.PayloadLabelText : ArchivesMsg.InsideLabelText;
        int column = ValueColumn(from, archive, target);
        PutPathFact(frame, 2, from, column, screen.Source.Path);
        PutPathFact(frame, 3, archive, column, screen.Destination.Container?.Path ?? "", FrameTone.Target);
        if (screen.Standalone) PutFact(frame, 4, target, column, ArchivesMsg.OneFileWillBeReplacedText, FrameTone.Target);
        else PutPathFact(frame, 4, target, column, screen.Destination.Path + "/", FrameTone.Target);
        PutArchiveRoots(frame, 6, screen.EffectiveCount, screen.Roots.Count, screen.IncludeHidden);
        if (screen.Standalone) frame.Put(7, 0, Fmt.Gap(ArchivesMsg.PolicyLabelText, ArchivesMsg.PayloadReplacedAfterVerificationText),
            limit: _width, tone: FrameTone.Warning);
        else frame.Put(7, 0, TerminalText.InRow(3, Fmt.Gap(ArchivesMsg.ConflictsLabelText, ArchivesMsg.ArchiveConflictWayText(screen.Conflicts)),
            ArchivesMsg.NextConflictWayKeyText()), limit: _width, tone: screen.Conflicts == ArchiveAddConflictPolicy.Replace ? FrameTone.Warning : FrameTone.Accent);
        // The rows from 9 down to the stage line list the roots (L-47): every row the page has, not at most six, with their
        // position above them and PgUp/PgDn where they do not all fit.
        int stageRow = _height - 6;
        int listBottom = stageRow - (screen.Stage == ArchiveAddStage.Password ? 2 : 1);
        screen.PageRows = PutRootList(frame, 9, listBottom, screen.EffectiveCount, ref screen.Offset, index =>
        {
            var item = screen.Roots[index];
            return (ListedItem(index, TerminalText.Evidence(item.Name + (item.IsContainer ? "/" : ""))),
                item.IsContainer ? FrameTone.Target : FrameTone.Default);
        });
        if (screen.Stage == ArchiveAddStage.Password)
        {
            frame.Put(stageRow - 1, 0, screen.PasswordRetry ? ArchivesMsg.WrongPasswordArchiveChangedTryAgainText() :
                FitKeys(_width, ArchivesMsg.ExistingArchivePasswordHeldOnlyThis()), limit: _width, tone: FrameTone.Warning);
            PutSecretField(frame, _height - 2, ArchivesMsg.ArchivePasswordLabelText, _archiveAddSecret);
        }
        // The word field takes typing only once the addition is reviewed (L-50): before and after, it shows no cursor.
        else if (ArchiveAddWord(screen) is { } word)
        {
            if (screen.Stage == ArchiveAddStage.Ready) PutField(frame, _height - 2, TypeWordLabel(word));
            else PutIdleField(frame, _height - 2, TypeWordLabel(word));
        }
        frame.Put(stageRow, 0, screen.Stage switch
        {
            ArchiveAddStage.Preparing => FitKeys(_width, ArchivesMsg.CheckingLocalRootIdentitiesCompleteNative()),
            ArchiveAddStage.Password => FitKeys(_width, ArchivesMsg.PasswordMaskedNeverStoredWorkspaceJournal()),
            ArchiveAddStage.Ready => screen.Standalone
                ? FitKeys(_width, ArchivesMsg.OldPayloadStaysUntilVerifiedReplacement())
                : screen.MoveSources
                ? FitKeys(_width, ArchivesMsg.OnlyVerifiedArchivedRootsRemovedLocally())
                : FitKeys(_width, ArchivesMsg.LocalRootsStayJobChecksThem()),
            ArchiveAddStage.Submitting => FitKeys(_width, ArchivesMsg.CheckingNativeWorkerSubmittingThisExact()),
            _ => FitKeys(_width, ArchivesMsg.ThisArchiveAdditionRefusedArchiveLocal()),
        }, limit: _width, tone: screen.Stage == ArchiveAddStage.Failed ? FrameTone.Warning : FrameTone.Muted);
        if (screen.Problem is { } problem)
            PutMessage(frame, _height - 5, 3, problem,
                screen.Stage == ArchiveAddStage.Failed ? FrameTone.Warning : FrameTone.Muted);
        frame.Put(_height - 1, 0, screen.Stage switch
        {
            ArchiveAddStage.Password => ArchivesMsg.EnterUnlockBackspaceEraseCtrlUClearText(),
            ArchiveAddStage.Preparing => ArchivesMsg.CheckingReviewedRootsArchiveEscCancelText(),
            ArchiveAddStage.Submitting => FitKeys(_width,
                ArchivesMsg.SubmittingF12OpensOperationsAfterAdmission()),
            ArchiveAddStage.Failed => ArchivesMsg.ArchiveAdditionRefusedEscBackText(),
            _ => ArchiveAddKeys(screen),
        }, tone: FrameTone.Accent);
    }

    /// <summary>
    /// The review's key row: the word Enter needs, named as the rule and the move need it (M-44), or the action Enter takes
    /// where none is needed.
    /// </summary>
    private LocalizedText ArchiveAddKeys(ArchiveAddScreen screen) =>
        // F9 stays while it fits: at 80 columns the move and Replace-rule reviews name it too (review round 2, #7).
        FitKeys(_width, ArchiveAddWord(screen) is not { } word ? SessionMsg.ArchiveAddKeys()
            : screen.Standalone ? SessionMsg.ReplacePayloadKeys(WordText(word)) : SessionMsg.ArchiveAddKeysWithWord(WordText(word)));

    private void DrawArchiveAddPaths(TerminalFrame frame, ArchiveAddScreen screen)
    {
        int count = screen.EffectiveCount;
        if (count < 1) return;
        screen.InspectIndex = Math.Clamp(screen.InspectIndex, 0, count - 1);
        var root = screen.Roots[screen.InspectIndex];
        string archive = screen.Destination.Container?.Path ?? "";
        string member = screen.Destination.Path.Length == 0 ? root.Name : screen.Destination.Path.TrimEnd('/') + "/" + root.Name;
        if (root.IsContainer) member += "/";
        frame.PutTitle(ArchivesMsg.ArchiveAddRootTitleText(screen.Addition, screen.InspectIndex + 1, count));
        frame.Put(1, 0, FitKeys(_width, ArchivesMsg.ExactSelectedSourceArchiveDestinationEnter()), tone: FrameTone.Muted);
        var details = new List<(TerminalLine Text, FrameTone Tone)>();
        void AddPath(LocalizedText shown, FrameTone tone) =>
            details.AddRange(TerminalText.Wrap((TerminalLine)shown, _width - 2).Select(line => (line, tone)));
        // The whole message comes first: F3 is where a message cut on the review is read (M-53).
        if (screen.Problem is { } notice)
        {
            details.Add((ArchivesMsg.NoticeHeadingText, FrameTone.Accent));
            details.AddRange(TerminalText.WordWrap(notice, Math.Max(1, _width - 2)).Select(line => (line, FrameTone.Warning)));
        }
        details.Add((root.IsContainer ? ArchivesMsg.FolderOfRootsText(screen.InspectIndex + 1, count)
            : ArchivesMsg.FileOfRootsText(screen.InspectIndex + 1, count), FrameTone.Mark));
        details.Add((ArchivesMsg.SourceSelectedOriginalText, FrameTone.Muted));
        AddPath(root.FileSystemPath is { } original ? TerminalEvidence.Path(original) : ArchivesMsg.UnavailableText, FrameTone.Default);
        details.Add((ArchivesMsg.ArchiveReviewedFileTargetText, FrameTone.Muted));
        AddPath(TerminalEvidence.Path(archive), FrameTone.Target);
        if (!screen.Standalone)
        {
            details.Add((ArchivesMsg.MemberExactNameInsideArchiveText, FrameTone.Muted));
            AddPath(TerminalEvidence.Path(member), FrameTone.Target);
        }
        details.Add((screen.MoveSources ? ArchivesMsg.LocalOriginalRemovedOnlyAfterVerifiedText :
            screen.Standalone ? ArchivesMsg.ExistingPayloadReplacedOnlyAfterNativeText :
            ArchivesMsg.LocalOriginalRemainsAfterVerifiedPublicationText, FrameTone.Muted));
        int rows = Math.Max(1, _height - 5);
        screen.DetailOffset = Math.Clamp(screen.DetailOffset, 0, Math.Max(0, details.Count - rows));
        for (int i = 0; i < rows && i + screen.DetailOffset < details.Count; i++)
        {
            var (line, tone) = details[i + screen.DetailOffset];
            frame.Put(2 + i, 2, line, limit: _width - 2, tone: tone);
        }
        frame.Put(_height - 2, 0, TerminalText.InRow(3, ArchivesMsg.RootPositionText(screen.InspectIndex + 1, count),
            ArchivesMsg.LinePositionsText(screen.DetailOffset + 1, Math.Min(details.Count, screen.DetailOffset + rows), details.Count)),
            tone: FrameTone.Muted);
        // Esc returns to the review from its details, as Enter and F3 do (M-56).
        frame.Put(_height - 1, 0, FitKeys(_width,
            ArchivesMsg.LeftRightRootUpDownPgUp()), tone: FrameTone.Accent);
    }
}
