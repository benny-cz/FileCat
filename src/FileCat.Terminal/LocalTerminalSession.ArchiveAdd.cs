using System.Collections.Concurrent;
using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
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
        internal string? Problem;
        internal int EffectiveCount => IncludeHidden ? Roots.Count : VisibleRoots;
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
        { _status = "Wait for a complete local source listing before F5."; return; }
        // The archive file's refusal stats its path: read off the loop (review round 4, #7).
        if (!pathChecked) { WhenLocationAllowed(destination, PanelAsNow(), () => OpenArchiveAdd(moveSources, pathChecked: true)); return; }
        bool standalone = _archives?.IsStandaloneTarget(destination) == true;
        if (standalone && moveSources)
        { _status = "Moving into a compressed stream is unavailable. F5 reviews replacement of its one payload."; return; }
        var captured = Active.CaptureTransferRoots();
        if (captured is null || captured.Value.Roots.Count == 0)
        { captured?.Roots.Release(); _status = "Focus or mark ordinary local files and folders for F5."; return; }
        if (captured.Value.Roots.Count > 4096)
        { captured.Value.Roots.Release(); _status = "Archive addition accepts up to 4,096 marked roots at once. Narrow the marks and retry."; return; }
        CloseArchiveAdd();
        var screen = _archiveAdd = new ArchiveAddScreen(Active, source, captured.Value.Roots,
            captured.Value.VisibleRoots, Target, destination, moveSources, standalone);
        _field.Set("", 8);
        _page = Page.ArchiveAdd;
        TrackArchiveAdd(screen, PrepareArchiveAddAsync(screen, null));
    }

    private async Task PrepareArchiveAddAsync(ArchiveAddScreen screen, ArchiveJobPassword? password)
    {
        bool triedPassword = password is not null;
        try
        {
            using var read = ProviderReadLease.Capture(_providers, [screen.Source, screen.Destination]);
            string path = screen.Destination.Container?.Path ?? throw new IOException("No outer archive file is available.");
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
            screen.Problem = "Cannot review archive addition: " + ArchiveEditError(error); Changed?.Invoke(); } }); }
        finally { password?.Dispose(); }
    }

    private void ShowArchiveAddPassword(ArchiveAddScreen screen, bool retry)
    {
        if (!ArchiveAddCurrent(screen)) return;
        ClearArchiveAddSecret();
        screen.PasswordRetry = retry;
        screen.Stage = ArchiveAddStage.Password;
        screen.Problem = retry ? "That password did not unlock a verifiable archive. Try again or Esc to keep it." :
            "Enter this archive's existing password for a complete native review.";
        Changed?.Invoke();
    }

    private void AcceptArchiveAddPassword(ArchiveAddScreen screen)
    {
        if (!ArchiveAddCurrent(screen) || screen.Stage != ArchiveAddStage.Password) return;
        if (_archiveAddSecret.Length == 0) { screen.Problem = "Enter the existing archive password or Esc to keep it."; return; }
        ArchiveJobPassword password;
        try { password = new ArchiveJobPassword(_archiveAddSecret.Span); }
        catch (ArgumentException error) { screen.Problem = error.Message; return; }
        ClearArchiveAddSecret();
        screen.Stage = ArchiveAddStage.Preparing;
        screen.Problem = null;
        TrackArchiveAdd(screen, PrepareArchiveAddAsync(screen, password));
    }

    private void AppendArchiveAddSecret(ArchiveAddScreen screen, string value)
    {
        if (!_archiveAddSecret.Append(value))
        { screen.Problem = "Password input must be one line of at most 1,024 characters."; return; }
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
        _field.Set("", 8);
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
            screen.Problem = "Archive addition was refused: " + ArchiveEditError(error); Changed?.Invoke(); } }); }
    }

    /// <summary>
    /// The word Enter needs on this review: "replace" for a compressed payload, and for the REPLACE conflict policy, which then
    /// replaces without asking again (M-54); "move" to remove the local originals; "move and replace" for both; else none.
    /// </summary>
    private static string? ArchiveAddWord(ArchiveAddScreen screen) =>
        screen.Standalone ? "replace"
        : screen.MoveSources && screen.Conflicts == ArchiveAddConflictPolicy.Replace ? "move and replace"
        : screen.MoveSources ? "move"
        : screen.Conflicts == ArchiveAddConflictPolicy.Replace ? "replace" : null;

    private static string ArchiveAddReviewMessage(ArchiveAddScreen screen, ArchivePlan? plan, bool replanned) =>
        screen.Standalone ? plan is null ? screen.EffectiveCount == 0
            ? "No visible marked file. F4 can include hidden marks."
            : "A compressed stream holds exactly one file. Narrow the marks or choose TAR with Alt+F5."
            : "One local file and the complete compressed stream are reviewed. " + TypeWordRule("replace")
        : plan is null ? "No visible marked roots. F4 can include hidden marks."
        : replanned ? ArchiveAddWord(screen) is { } word
            ? $"Source roots reviewed again. Type {word}, then Enter starts or F9 queues this exact selection."
            : "Source roots reviewed again. Enter starts; F9 queues this exact selection."
        : "Local roots and the complete archive are reviewed. F2 chooses the conflict decision.";

    private void ArchiveAddKey(KeyChord key, string? text)
    {
        if (_archiveAdd is not { } screen) return;
        if (screen.Stage == ArchiveAddStage.Submitting &&
            (key == new KeyChord("F12", KeyMods.None) || key == new KeyChord("J", KeyMods.Ctrl)))
        {
            screen.OpenOperationsOnAccepted = true;
            screen.Problem = "Finishing admission; Operations opens when this job is registered.";
            return;
        }
        // F3 shows the whole message where the review has no path details to show it in (M-53).
        if (key == new KeyChord("F3", KeyMods.None) && screen.Problem is { Length: > 0 } message &&
            (screen.Stage != ArchiveAddStage.Ready || screen.EffectiveCount == 0))
        {
            OpenFullMessage(screen.Standalone ? "REPLACE COMPRESSED PAYLOAD" : screen.MoveSources ? "MOVE INTO ARCHIVE" : "ADD TO ARCHIVE",
                TerminalText.Evidence(message));
            return;
        }
        // Esc goes back one level (M-56): from the details to the review, which keeps its unlocked archive and typed word.
        if (key == new KeyChord("Escape", KeyMods.None) && screen.Details && screen.Stage == ArchiveAddStage.Ready)
        { screen.Details = false; return; }
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            bool submitting = screen.Stage == ArchiveAddStage.Submitting;
            CloseArchiveAdd();
            _status = submitting ? "Submission closed; check F12 for a registered archive job."
                : "Archive and local sources unchanged.";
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
                    screen.Problem = "Password input must be one line of at most 1,024 characters."; break;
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
                screen.Problem = TypeWordRefusal(word, screen.Standalone ? "change this compressed payload"
                    : screen.MoveSources && screen.Conflicts == ArchiveAddConflictPolicy.Replace
                        ? "remove the local originals and replace the archive members of the same names"
                    : screen.MoveSources ? "remove the local originals after they are added"
                    : "replace the archive members of the same names without being asked again");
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
            var plan = screen.Plan ?? throw new IOException("The exact source review was lost.");
            var review = screen.Review ?? throw new IOException("The native archive review was lost.");
            await _io.RunOwned(PathUtil.GetDeviceKey(review.Path), IoPriority.Interactive,
                ct => { ct.ThrowIfCancellationRequested(); return true; }, screen.Stop.Token).ConfigureAwait(false);
            lock (_admission)
            {
                if (!ArchiveAddCurrent(screen)) return;
                if (!ReferenceEquals(Active, screen.Origin) || Active.Location != screen.Source ||
                    Active.Generation != screen.SourceGeneration || Active.MarkRevision != screen.MarkRevision ||
                    !ReferenceEquals(Target, screen.Target) || Target.Location != screen.Destination)
                    throw new IOException("A panel or selection changed. Press Esc and review this archive addition again.");
                var availability = ArchiveMutationHost.Availability(_jobs, plan, fresh: true);
                if (!availability.Available)
                    throw new IOException(availability.Reason ?? "This archive writer is unavailable now.");
                submissionAttempted = true;
                int roots = screen.EffectiveCount;
                var job = new ArchiveMemberHost(_jobs, _zip!, _archives!).Submit(review, plan,
                    (screen.MoveSources ? "Move " : screen.Standalone ? "Replace payload of " : "Add " + Many(roots, "local root") + " to ") +
                    Path.GetFileName(review.Path),
                    register: accepted => _origins.TryAdd(accepted, (screen.Origin, screen.Source, screen.MarkRevision)),
                    mode: mode);
                _owner.TryPost(() =>
                {
                    if (!ArchiveAddCurrent(screen)) return;
                    CloseArchiveAdd();
                    StatusEvidence(job.ShortId + (mode == QueueMode.Queue ? " queues " : screen.Standalone ? " replaces payload in " :
                        screen.MoveSources ? " moves " : " adds ") + (screen.Standalone ? "" : Many(roots, "local root") + " in ") +
                        TerminalText.PathEvidence(review.Path) + ". F12 shows its journal.");
                    if (screen.OpenOperationsOnAccepted) OpenOperations();
                    Changed?.Invoke();
                });
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException or InvalidOperationException or ArchiveWriteException)
        { _owner.TryPost(() => { if (ArchiveAddCurrent(screen)) { screen.Stage = submissionAttempted ? ArchiveAddStage.Failed : ArchiveAddStage.Ready;
            screen.Problem = "Archive addition was not submitted: " + ArchiveEditError(error); Changed?.Invoke(); } }); }
    }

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
        frame.Put(0, 0, screen.Standalone ? "=^.^=  REPLACE COMPRESSED PAYLOAD" :
            screen.MoveSources ? "=^.^=  MOVE INTO ARCHIVE" : "=^.^=  ADD TO ARCHIVE",
            true, tone: ArchiveAddWord(screen) is not null ? FrameTone.Warning : FrameTone.Accent);
        // The label stays whole and only the path is cut, in its middle, as the copy review does (review round 2, #8).
        int pathWidth = Math.Max(1, _width - 1 - "ARCHIVE  ".Length);
        frame.Put(2, 0, "FROM     " + TerminalText.ReviewCell(TerminalText.PathEvidence(screen.Source.Path), pathWidth));
        frame.Put(3, 0, "ARCHIVE  " + TerminalText.ReviewCell(TerminalText.PathEvidence(screen.Destination.Container?.Path ?? ""),
            pathWidth), tone: FrameTone.Target);
        frame.Put(4, 0, screen.Standalone ? "PAYLOAD  one file; existing contents will be replaced" :
            // The label stays whole as FROM's and ARCHIVE's do; the member path is cut in its middle (review round 3, L11).
            "INSIDE   " + TerminalText.ReviewCell(TerminalText.PathEvidence(screen.Destination.Path.Length == 0 ? "/"
                : screen.Destination.Path + "/"), pathWidth),
            tone: FrameTone.Target);
        frame.Put(6, 0, $"ROOTS {UiCount(screen.EffectiveCount)} of {UiCount(screen.Roots.Count)}   HIDDEN " +
            (screen.IncludeHidden ? "INCLUDED" : "EXCLUDED") + "   F4 toggles hidden marks", limit: _width,
            tone: screen.IncludeHidden ? FrameTone.Warning : FrameTone.Muted);
        if (screen.Standalone) frame.Put(7, 0, "POLICY  full payload replacement after native verification", limit: _width,
            tone: FrameTone.Warning);
        else frame.Put(7, 0, "CONFLICTS  " + screen.Conflicts.ToString().ToUpperInvariant() +
            screen.Conflicts switch
            {
                ArchiveAddConflictPolicy.Skip => " (keep existing)",
                ArchiveAddConflictPolicy.Replace => " (replace existing, no question)",
                _ => " (decide in Operations)",
            } + "   F2 cycles",
            limit: _width, tone: screen.Conflicts == ArchiveAddConflictPolicy.Replace ? FrameTone.Warning : FrameTone.Accent);
        // The rows from 9 down to the stage line list the roots (L-47): every row the page has, not at most six, with their
        // position above them and PgUp/PgDn where they do not all fit.
        int stageRow = _height - 6;
        int listBottom = stageRow - (screen.Stage == ArchiveAddStage.Password ? 2 : 1);
        screen.PageRows = PutRootList(frame, 9, listBottom, screen.EffectiveCount, ref screen.Offset, index =>
        {
            var item = screen.Roots[index];
            return ($" {UiCount(index + 1),4}  " + TerminalText.Evidence(item.Name + (item.IsContainer ? "/" : "")),
                item.IsContainer ? FrameTone.Target : FrameTone.Default);
        });
        if (screen.Stage == ArchiveAddStage.Password)
        {
            frame.Put(stageRow - 1, 0, screen.PasswordRetry ? "Wrong password or archive changed. Try again or Esc." :
                FitKeys(_width, "Existing archive password; held only for this reviewed command.",
                "Archive password; held only for this reviewed command."), limit: _width, tone: FrameTone.Warning);
            const string label = "Password > ";
            frame.Put(_height - 2, 0, TerminalText.PadCell(label, _width), true, tone: FrameTone.Target);
            int shown = Math.Min(_archiveAddSecret.Length, Math.Max(0, _width - label.Length - 2));
            frame.Put(_height - 2, label.Length, new string('•', shown), true, tone: FrameTone.Target);
            frame.Cursor = (Math.Min(_width - 1, label.Length + shown), _height - 2);
        }
        // The word field takes typing only once the addition is reviewed (L-50): before and after, it shows no cursor.
        else if (ArchiveAddWord(screen) is { } word)
        {
            if (screen.Stage == ArchiveAddStage.Ready) PutField(frame, _height - 2, TypeWordLabel(word));
            else PutIdleField(frame, _height - 2, TypeWordLabel(word));
        }
        frame.Put(stageRow, 0, screen.Stage switch
        {
            ArchiveAddStage.Preparing => FitKeys(_width, "Checking local root identities and the complete native archive…",
                "Checking local roots and the whole native archive…"),
            ArchiveAddStage.Password => FitKeys(_width, "Password is masked and never stored in the workspace or journal.",
                "The password is masked; no workspace or journal keeps it."),
            ArchiveAddStage.Ready => screen.Standalone
                ? FitKeys(_width, "The old payload stays until a verified replacement is published. Local input stays.",
                "Old payload stays until a verified swap; local input stays.")
                : screen.MoveSources
                ? FitKeys(_width, "Only verified archived roots are removed locally; skipped or failed roots stay. No Trash.",
                "Removes only verified local roots; the rest stay. No Trash.")
                : FitKeys(_width, "Local roots stay. The job checks them again, then stages and verifies the archive.",
                "Local roots stay; the job rechecks, stages and verifies."),
            ArchiveAddStage.Submitting => FitKeys(_width, "Checking the native worker and submitting this exact selection…",
                "Checking the worker; submitting this exact selection…"),
            _ => FitKeys(_width, "This archive addition was refused; the archive and local roots stay available.",
                "This addition was refused; archive and local roots stay."),
        }, limit: _width, tone: screen.Stage == ArchiveAddStage.Failed ? FrameTone.Warning : FrameTone.Muted);
        if (screen.Problem is { Length: > 0 } problem)
            PutMessage(frame, _height - 5, 3, TerminalText.Evidence(problem),
                screen.Stage == ArchiveAddStage.Failed ? FrameTone.Warning : FrameTone.Muted);
        frame.Put(_height - 1, 0, screen.Stage switch
        {
            ArchiveAddStage.Password => "Enter Unlock   Backspace Erase   Ctrl+U Clear   Esc Cancel",
            ArchiveAddStage.Preparing => "Checking reviewed roots and archive…   Esc Cancel",
            ArchiveAddStage.Submitting => FitKeys(_width,
                "Submitting…   F12 opens Operations after admission   Esc Close",
                "Submitting…  F12 Operations  Esc Close"),
            ArchiveAddStage.Failed => "Archive addition refused   Esc Back",
            _ => ArchiveAddKeys(screen),
        }, tone: FrameTone.Accent);
    }

    /// <summary>
    /// The review's key row: the word Enter needs, named as the rule and the move need it (M-44), or the action Enter takes
    /// where none is needed.
    /// </summary>
    private string ArchiveAddKeys(ArchiveAddScreen screen)
    {
        string action = screen.Standalone ? "Replace" : screen.MoveSources ? "Move" : "Add";
        string? word = ArchiveAddWord(screen);
        string lead = word is null ? "Enter " + action : $"Type {word}, then Enter";
        string compact = word is null ? "Enter " + action : $"Type {word}, Enter";
        string rule = screen.Standalone ? "" : "   F2 Conflicts", shortRule = screen.Standalone ? "" : "  F2 Rule";
        // F9 stays while it fits: at 80 columns the move and Replace-rule reviews name it too (review round 2, #7).
        return FitKeys(_width,
            lead + "   F9 Queue" + rule + "   F3 Paths   F4 Hidden   Esc Keep",
            compact + "  F9 Queue" + shortRule + "  F3 Paths  F4 Hidden  Esc Keep",
            compact + "  F9 Queue" + shortRule + "  F3 Paths  Esc Keep",
            compact + "  F9 Queue  F3 Paths  Esc Keep",
            compact + "  Esc Keep");
    }

    private void DrawArchiveAddPaths(TerminalFrame frame, ArchiveAddScreen screen)
    {
        int count = screen.EffectiveCount;
        if (count < 1) return;
        screen.InspectIndex = Math.Clamp(screen.InspectIndex, 0, count - 1);
        var root = screen.Roots[screen.InspectIndex];
        string archive = screen.Destination.Container?.Path ?? "";
        string member = screen.Destination.Path.Length == 0 ? root.Name : screen.Destination.Path.TrimEnd('/') + "/" + root.Name;
        if (root.IsContainer) member += "/";
        string title = screen.Standalone ? "REPLACE PAYLOAD" : screen.MoveSources ? "MOVE INTO ARCHIVE" : "ADD TO ARCHIVE";
        frame.Put(0, 0, $"=^.^=  {title} / ROOT " +
            $"{UiCount(screen.InspectIndex + 1)}/{UiCount(count)}", true, tone: FrameTone.Accent);
        frame.Put(1, 0, FitKeys(_width, "Exact selected source and archive destination; Enter/Esc returns to review.",
            "Exact source and archive target. Enter/F3/Esc returns."), tone: FrameTone.Muted);
        var details = new List<(string Text, FrameTone Tone)>();
        // The whole message comes first: F3 is where a message cut on the review is read (M-53).
        if (screen.Problem is { Length: > 0 } notice)
        {
            details.Add(("NOTICE", FrameTone.Accent));
            details.AddRange(TerminalText.WordWrap(TerminalText.Evidence(notice), Math.Max(1, _width - 2))
                .Select(line => (line, FrameTone.Warning)));
        }
        details.Add(($"{(root.IsContainer ? "Folder" : "File")} {UiCount(screen.InspectIndex + 1)}/{UiCount(count)}", FrameTone.Mark));
        details.Add(("SOURCE · selected original", FrameTone.Muted));
        details.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(root.FileSystemPath ?? "(unavailable)"), _width - 2)
            .Select(line => (line, FrameTone.Default)));
        details.Add(("ARCHIVE · reviewed file in TARGET", FrameTone.Muted));
        details.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(archive), _width - 2)
            .Select(line => (line, FrameTone.Target)));
        if (!screen.Standalone)
        {
            details.Add(("MEMBER · exact name inside archive", FrameTone.Muted));
            details.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(member), _width - 2)
                .Select(line => (line, FrameTone.Target)));
        }
        details.Add((screen.MoveSources ? "Local original is removed only after verified publication." :
            screen.Standalone ? "The existing payload is replaced only after native verification." :
            "Local original remains after verified publication.", FrameTone.Muted));
        int rows = Math.Max(1, _height - 5);
        screen.DetailOffset = Math.Clamp(screen.DetailOffset, 0, Math.Max(0, details.Count - rows));
        for (int i = 0; i < rows && i + screen.DetailOffset < details.Count; i++)
        {
            var (line, tone) = details[i + screen.DetailOffset];
            frame.Put(2 + i, 2, line, limit: _width - 2, tone: tone);
        }
        frame.Put(_height - 2, 0, $"Root {UiCount(screen.InspectIndex + 1)}/{UiCount(count)}   Lines " +
            $"{UiCount(screen.DetailOffset + 1)}-{UiCount(Math.Min(details.Count, screen.DetailOffset + rows))}/{UiCount(details.Count)}",
            tone: FrameTone.Muted);
        // Esc returns to the review from its details, as Enter and F3 do (M-56).
        frame.Put(_height - 1, 0, FitKeys(_width,
            "Left/Right Root  Up/Down/PgUp/PgDn Scroll  Enter/F3/Esc Review",
            "Arrows Root/Scroll  F3/Esc Review"), tone: FrameTone.Accent);
    }
}
