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
        internal string? Problem;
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
        { _status = "Wait for a complete archive listing before removing members."; return; }
        // The archive file's refusal stats its path: read off the loop (review round 4, #7).
        if (!pathChecked) { WhenLocationAllowed(folder, PanelAsNow(), () => OpenArchiveDelete(pathChecked: true)); return; }
        var captured = Active.CaptureTransferRoots();
        if (captured is null || captured.Value.Roots.Count == 0)
        { captured?.Roots.Release(); _status = "Focus or mark ordinary archive members for F8."; return; }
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
            string path = screen.Folder.Container?.Path ?? throw new IOException("No outer archive file is available.");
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
                    ? "Every marked root is hidden by the current filter. F4 includes them after a fresh scope review."
                    : "The complete archive and selected member scopes are reviewed. " + TypeWordRule("delete");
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
            screen.Problem = "Cannot review archive removal: " + ArchiveEditError(error); Changed?.Invoke(); } }); }
        finally { password?.Dispose(); }
    }

    private void ShowArchiveDeletePassword(ArchiveDeleteScreen screen, bool retry)
    {
        if (!ArchiveDeleteCurrent(screen)) return;
        ClearArchiveDeleteSecret();
        screen.PasswordRetry = retry;
        screen.Stage = ArchiveDeleteStage.Password;
        screen.Problem = retry ? "That password did not unlock a verifiable archive. Try again or Esc to keep it." :
            "Enter this archive's existing password for a complete native review.";
        Changed?.Invoke();
    }

    private void AcceptArchiveDeletePassword(ArchiveDeleteScreen screen)
    {
        if (!ArchiveDeleteCurrent(screen) || screen.Stage != ArchiveDeleteStage.Password) return;
        if (_archiveDeleteSecret.Length == 0) { screen.Problem = "Enter the existing archive password or Esc to keep it."; return; }
        ArchiveJobPassword password;
        try { password = new ArchiveJobPassword(_archiveDeleteSecret.Span); }
        catch (ArgumentException error) { screen.Problem = error.Message; return; }
        ClearArchiveDeleteSecret();
        screen.Stage = ArchiveDeleteStage.Preparing;
        screen.Problem = null;
        TrackArchiveDelete(screen, PrepareArchiveDeleteAsync(screen, password));
    }

    private void AppendArchiveDeleteSecret(ArchiveDeleteScreen screen, string value)
    {
        if (!_archiveDeleteSecret.Append(value))
        { screen.Problem = "Password input must be one line of at most 1,024 characters."; return; }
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
                screen.Problem = deletion is null ? "No visible marked roots. F4 can include hidden marks." :
                    "Scope reviewed. " + TypeWordRule("delete");
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException or ArchiveWriteException)
        { _owner.TryPost(() => { if (ArchiveDeleteCurrent(screen)) { screen.Stage = ArchiveDeleteStage.Failed;
            screen.Problem = "Archive scope was refused: " + ArchiveEditError(error); Changed?.Invoke(); } }); }
    }

    private void ArchiveDeleteKey(KeyChord key, string? text)
    {
        if (_archiveDelete is not { } screen) return;
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            // A submission may already have registered its job (L-50): the page does not claim the archive is unchanged.
            bool submitting = screen.Stage == ArchiveDeleteStage.Submitting;
            CloseArchiveDelete();
            _status = submitting ? "Submission closed; check F12 for a registered archive job." : "Archive unchanged.";
            return;
        }
        // F3 shows the whole message, in every stage (M-53).
        if (key == new KeyChord("F3", KeyMods.None) && screen.Problem is { Length: > 0 } message)
        { OpenFullMessage("REMOVE ARCHIVE MEMBERS", TerminalText.Evidence(message)); return; }
        if (screen.Stage == ArchiveDeleteStage.Password)
        {
            if (key == new KeyChord("Enter", KeyMods.None)) { AcceptArchiveDeletePassword(screen); return; }
            // One secret field for every password prompt (H-06): Backspace ("Back"), Ctrl+U, and text typed with
            // Shift or AltGr (H-15); capitals arrive with Shift.
            switch (_archiveDeleteSecret.Key(key, text))
            {
                case TerminalSecretField.Outcome.Changed: screen.Problem = null; break;
                case TerminalSecretField.Outcome.Refused:
                    screen.Problem = "Password input must be one line of at most 1,024 characters."; break;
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
            if (screen.Deletion is null) { screen.Problem = "No effective member roots are selected."; return; }
            if (!Typed(FieldText, "delete")) { screen.Problem = TypeWordRefusal("delete", "remove these archive members permanently"); return; }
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
            var deletion = screen.Deletion ?? throw new IOException("The exact archive scope was lost.");
            var review = screen.Review ?? throw new IOException("The native archive review was lost.");
            await _io.RunOwned(PathUtil.GetDeviceKey(review.Path), IoPriority.Interactive,
                ct => { ct.ThrowIfCancellationRequested(); return true; }, screen.Stop.Token).ConfigureAwait(false);
            lock (_admission)
            {
                if (!ArchiveDeleteCurrent(screen)) return;
                if (!ReferenceEquals(Active, screen.Listing) || Active.Location != screen.Folder ||
                    Active.Generation != screen.Generation || Active.MarkRevision != screen.MarkRevision)
                    throw new IOException("The panel or marks changed. Press Esc and review this archive again.");
                var availability = ArchiveMutationHost.Availability(_jobs, deletion.Plan, fresh: true);
                if (!availability.Available)
                    throw new IOException(availability.Reason ?? "This archive writer is unavailable now.");
                submissionAttempted = true;
                var job = new ArchiveMemberHost(_jobs, _zip!, _archives!).Submit(review, deletion.Plan,
                    "Remove " + Many(screen.EffectiveCount, "archive root") + " from " + Path.GetFileName(review.Path),
                    register: accepted => _origins.TryAdd(accepted, (screen.Listing, screen.Folder, screen.MarkRevision)));
                _owner.TryPost(() =>
                {
                    if (!ArchiveDeleteCurrent(screen)) return;
                    int roots = screen.EffectiveCount;
                    CloseArchiveDelete();
                    StatusEvidence(job.ShortId + " removes " + Many(roots, "reviewed archive root") + " from " +
                        TerminalText.PathEvidence(review.Path) + ". F12 shows its journal.");
                    Changed?.Invoke();
                });
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException or InvalidOperationException or ArchiveWriteException)
        { _owner.TryPost(() => { if (ArchiveDeleteCurrent(screen)) { screen.Stage = submissionAttempted ? ArchiveDeleteStage.Failed : ArchiveDeleteStage.Ready;
            screen.Problem = "Archive removal was not submitted: " + ArchiveEditError(error); Changed?.Invoke(); } }); }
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
        frame.Put(0, 0, "=^.^=  REMOVE ARCHIVE MEMBERS", true, tone: FrameTone.Warning);
        frame.Put(2, 0, TerminalText.TailCell("ARCHIVE  " + TerminalText.PathEvidence(screen.Folder.Container?.Path ?? ""), _width),
            tone: FrameTone.Target);
        frame.Put(3, 0, TerminalText.TailCell("INSIDE   " + TerminalText.PathEvidence(screen.Folder.Path.Length == 0 ? "/" : screen.Folder.Path + "/"), _width),
            tone: FrameTone.Target);
        frame.Put(5, 0, $"ROOTS {UiCount(screen.EffectiveCount)} of {UiCount(screen.Roots.Count)}   HIDDEN " +
            (screen.IncludeHidden ? "INCLUDED" : "EXCLUDED") + "   F4 toggles hidden marks", limit: _width,
            tone: screen.IncludeHidden ? FrameTone.Warning : FrameTone.Muted);
        if (screen.Deletion is { } deletion)
            frame.Put(6, 0, $"EXACT SCOPE  {UiCount(deletion.PhysicalEntries)} stored entries   {UiCount(deletion.LogicalBytes)} logical bytes",
                limit: _width, tone: FrameTone.Warning);
        else frame.Put(6, 0, "EXACT SCOPE  reviewing complete native catalog…", limit: _width, tone: FrameTone.Muted);
        // The rows from 9 down to the stage line list the roots (L-47): every row the page has, not at most six, with their
        // position above them and PgUp/PgDn where they do not all fit.
        int stageRow = _height - 5;
        int listBottom = stageRow - (screen.Stage == ArchiveDeleteStage.Password ? 2 : 1);
        screen.PageRows = PutRootList(frame, 9, listBottom, screen.EffectiveCount, ref screen.Offset, index =>
        {
            var item = screen.Roots[index];
            string label = item.Kind == EntryKind.Directory ? item.Name + "/" : item.Name;
            if (item.Ordinal != 0) label += " #" + (item.Ordinal + 1);
            return ($" {UiCount(index + 1),4}  " + TerminalText.Evidence(label), FrameTone.Default);
        });
        if (screen.Stage == ArchiveDeleteStage.Password)
        {
            frame.Put(stageRow - 1, 0, screen.PasswordRetry ? "Wrong password or archive changed. Try again or Esc." :
                FitKeys(_width, "Existing archive password; held only for this reviewed command.",
                "Archive password; held only for this reviewed command."), limit: _width, tone: FrameTone.Warning);
            const string label = "Password > ";
            frame.Put(_height - 2, 0, TerminalText.PadCell(label, _width), true, tone: FrameTone.Target);
            int shown = Math.Min(_archiveDeleteSecret.Length, Math.Max(0, _width - label.Length - 2));
            frame.Put(_height - 2, label.Length, new string('•', shown), true, tone: FrameTone.Target);
            frame.Cursor = (Math.Min(_width - 1, label.Length + shown), _height - 2);
        }
        // The word field takes typing only once the scope is reviewed (L-50): before and after, it shows no cursor.
        else if (screen.Stage == ArchiveDeleteStage.Ready) PutField(frame, _height - 2, TypeWordLabel("delete"));
        else PutIdleField(frame, _height - 2, TypeWordLabel("delete"));
        frame.Put(stageRow, 0, screen.Stage switch
        {
            ArchiveDeleteStage.Preparing => FitKeys(_width, "Checking the complete archive and its selected member scopes…",
                "Checking the whole archive and the selected members…"),
            ArchiveDeleteStage.Password => FitKeys(_width, "Password is masked and never stored in the workspace or journal.",
                "The password is masked; no workspace or journal keeps it."),
            ArchiveDeleteStage.Ready => FitKeys(_width, "Permanent removal. There is no Trash for members inside an archive.",
                "Permanent removal: archive members have no Trash."),
            ArchiveDeleteStage.Submitting => "Checking the native worker and submitting this exact scope…",
            _ => FitKeys(_width, "This archive command was refused; the archive remains available for reading and extraction.",
                "This command was refused; the archive stays readable."),
        }, limit: _width, tone: screen.Stage is ArchiveDeleteStage.Ready or ArchiveDeleteStage.Failed ? FrameTone.Warning : FrameTone.Muted);
        if (screen.Problem is { Length: > 0 } problem)
            PutMessage(frame, _height - 4, 2, TerminalText.Evidence(problem),
                screen.Stage == ArchiveDeleteStage.Failed ? FrameTone.Warning : FrameTone.Muted);
        // The keys of the stage on screen (L-50): no word to type while the scope is checked, submitted or refused.
        frame.Put(_height - 1, 0, screen.Stage switch
        {
            ArchiveDeleteStage.Password => "Enter Unlock   Backspace Erase   Ctrl+U Clear   Esc Cancel",
            ArchiveDeleteStage.Preparing => "Checking the archive…   Esc Keep archive unchanged",
            ArchiveDeleteStage.Submitting => "Submitting…   Esc Close",
            ArchiveDeleteStage.Failed => "Archive removal refused   Esc Back",
            _ => FitKeys(_width, "F4 Hidden marks   PgUp/PgDn Roots   Type delete, then Enter   Esc Keep archive unchanged",
                "F4 Hidden marks   Type delete, then Enter   Esc Keep archive unchanged",
                "F4 Hidden  Type delete, then Enter  Esc Keep"),
        }, tone: FrameTone.Accent);
    }
}
