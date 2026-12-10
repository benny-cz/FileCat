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
        internal string? Problem;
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
        { _status = "Wait for a complete archive listing before creating a folder."; return; }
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
        { _status = "Wait for a complete archive listing before renaming a member."; return; }
        // The archive file's refusal stats its path: read off the loop (review round 4, #7).
        if (!pathChecked) { WhenLocationAllowed(folder, PanelAsNow(), () => OpenArchiveRename(pathChecked: true)); return; }
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) ||
            entry.Kind is not (EntryKind.File or EntryKind.Directory) || entry.Has(EntryFlags.Link | EntryFlags.Unavailable))
        { _status = "Focus one ordinary archive member and clear marks before renaming it."; return; }
        var item = Active.Provider.GetItemRef(folder, entry);
        if (item.ArchiveRevision is null)
        { _status = item.ArchiveMutationProblem ?? "Refresh this archive before renaming its member."; return; }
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
            string path = screen.Folder.Container?.Path ?? throw new IOException("No outer archive file is available.");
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
                    ? "The complete archive and exact member scope are checked. Enter reviews the new name."
                    : "The complete archive is checked. Enter creates this exact folder after one final plan review.";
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
            (screen.Rename ? "Cannot rename this member: " : "Cannot create a folder here: ") + ArchiveEditError(error); Changed?.Invoke(); } }); }
        finally { password?.Dispose(); }
    }

    private void ShowArchiveFolderPassword(ArchiveFolderScreen screen, bool retry)
    {
        if (!ArchiveFolderCurrent(screen)) return;
        ClearArchiveFolderSecret();
        screen.PasswordRetry = retry;
        screen.Stage = ArchiveFolderStage.Password;
        screen.Problem = retry ? "That password did not unlock a verifiable archive. Try again or Esc to leave it unchanged." :
            "Enter this archive's existing password to review its complete member set.";
        Changed?.Invoke();
    }

    private void AcceptArchiveFolderPassword(ArchiveFolderScreen screen)
    {
        if (!ArchiveFolderCurrent(screen) || screen.Stage != ArchiveFolderStage.Password) return;
        if (_archiveFolderSecret.Length == 0) { screen.Problem = "Enter the existing archive password or Esc to leave it unchanged."; return; }
        ArchiveJobPassword password;
        try { password = new ArchiveJobPassword(_archiveFolderSecret.Span); }
        catch (ArgumentException error) { screen.Problem = error.Message; return; }
        ClearArchiveFolderSecret();
        screen.Stage = ArchiveFolderStage.Preparing;
        screen.Problem = null;
        TrackArchiveFolder(screen, PrepareArchiveFolderAsync(screen, password));
    }

    private void AppendArchiveFolderSecret(ArchiveFolderScreen screen, string value)
    {
        if (!_archiveFolderSecret.Append(value))
        { screen.Problem = "Password input must be one line of at most 1,024 characters."; return; }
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
            if (submitting) _status = "Submission closed; check F12 for a registered archive job.";
            return;
        }
        // F3 shows the whole message, in every stage (M-53).
        if (key == new KeyChord("F3", KeyMods.None) && screen.Problem is { Length: > 0 } message)
        {
            OpenFullMessage(screen.Rename ? "RENAME ARCHIVE MEMBER" : "NEW ARCHIVE FOLDER", TerminalText.Evidence(message));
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
                    screen.Problem = "Password input must be one line of at most 1,024 characters."; break;
            }
            return;
        }
        if (screen.Stage is ArchiveFolderStage.Preparing or ArchiveFolderStage.Ready)
        {
            if (key == new KeyChord("Enter", KeyMods.None))
            {
                if (!CanAccept) { _sizeBlockedApproval = true; return; }
                if (screen.Stage == ArchiveFolderStage.Ready) SubmitArchiveFolder(screen);
                else screen.Problem = "The complete archive review is still running; wait before creating a folder.";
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
        if (draft.TrimEnd('/').Length == 0) { screen.Problem = screen.Rename ? "Enter a new member name." : "Enter a folder name."; return; }
        screen.Stage = ArchiveFolderStage.Submitting;
        screen.Problem = null;
        TrackArchiveFolder(screen, SubmitArchiveFolderAsync(screen, draft));
    }

    private async Task SubmitArchiveFolderAsync(ArchiveFolderScreen screen, string draft)
    {
        bool submissionAttempted = false;
        try
        {
            var review = screen.Review ?? throw new IOException("The archive review was lost.");
            var plan = await _io.RunOwned(PathUtil.GetDeviceKey(review.Path), IoPriority.Interactive,
                ct => screen.Rename ? review.Rename(screen.Folder.Path, draft, ct) :
                    review.CreateFolder(screen.Folder.Path, draft, ct), screen.Stop.Token).ConfigureAwait(false);
            lock (_admission)
            {
                if (!ArchiveFolderCurrent(screen)) return;
                if (!ReferenceEquals(Active, screen.Listing) || Active.Location != screen.Folder ||
                    Active.Generation != screen.Generation || Active.MarkRevision != screen.MarkRevision)
                    throw new IOException("The panel or selection changed. Press Esc and review this archive again.");
                var availability = ArchiveMutationHost.Availability(_jobs, plan, fresh: true);
                if (!availability.Available)
                    throw new IOException(availability.Reason ?? "This archive writer is unavailable now.");
                submissionAttempted = true; // Submit consumes the reviewed password, including on refusal.
                var job = new ArchiveMemberHost(_jobs, _zip!, _archives!).Submit(review, plan,
                    (screen.Rename ? "Rename " + screen.Item!.Name + " to " : "Create folder ") + draft +
                        " in " + Path.GetFileName(review.Path),
                    register: accepted => _origins.TryAdd(accepted, (screen.Listing, screen.Folder, screen.MarkRevision)));
                _owner.TryPost(() =>
                {
                    if (!ArchiveFolderCurrent(screen)) return;
                    CloseArchiveFolder();
                    StatusEvidence(job.ShortId + (screen.Rename ? " renames to " : " creates ") + TerminalText.Evidence(draft) +
                        " in " + TerminalText.PathEvidence(review.Path) + ". F12 shows its journal.");
                    Changed?.Invoke();
                });
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException or InvalidOperationException or ArchiveWriteException)
        { _owner.TryPost(() => { if (ArchiveFolderCurrent(screen)) { screen.Stage = submissionAttempted ? ArchiveFolderStage.Failed : ArchiveFolderStage.Ready; screen.Problem = (screen.Rename ? "Rename" : "Folder") + " was not submitted: " + ArchiveEditError(error); Changed?.Invoke(); } }); }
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
        frame.Put(0, 0, screen.Rename ? "=^.^=  RENAME ARCHIVE MEMBER" : "=^.^=  NEW ARCHIVE FOLDER", true, tone: FrameTone.Accent);
        frame.Put(2, 0, TerminalText.TailCell("ARCHIVE  " + TerminalText.PathEvidence(screen.Folder.Container?.Path ?? ""), _width),
            tone: FrameTone.Target);
        frame.Put(3, 0, TerminalText.TailCell("INSIDE   " + TerminalText.PathEvidence(screen.Folder.Path.Length == 0 ? "/" : screen.Folder.Path + "/"), _width),
            tone: FrameTone.Target);
        frame.Put(5, 0, screen.Rename ?
            FitKeys(_width, "Rename one exact member or folder tree. Siblings remain; an occupied name is refused.",
                "Rename one member or tree; an occupied name is refused.") :
            FitKeys(_width, "Create one stored folder entry. Use / for nested folders; existing files and folders stay.",
                "Create one folder entry (a/b nests); existing items stay."),
            limit: _width, tone: FrameTone.Muted);
        if (screen.Stage == ArchiveFolderStage.Password)
        {
            frame.Put(7, 0, screen.PasswordRetry ? FitKeys(_width, "Wrong password or archive changed. Try again or Esc to leave it unchanged.",
                "Wrong password or archive changed. Try again or Esc.") :
                FitKeys(_width, "Existing archive password; held only for this reviewed command.",
                "Archive password; held only for this reviewed command."), limit: _width,
                tone: screen.PasswordRetry ? FrameTone.Warning : FrameTone.Muted);
            const string label = "Password > ";
            frame.Put(9, 0, TerminalText.PadCell(label, _width), true, tone: FrameTone.Target);
            int shown = Math.Min(_archiveFolderSecret.Length, Math.Max(0, _width - label.Length - 2));
            frame.Put(9, label.Length, new string('•', shown), true, tone: FrameTone.Target);
            frame.Cursor = (Math.Min(_width - 1, label.Length + shown), 9);
        }
        // The name takes typing while the archive is checked and once it is ready; while the job is submitted, or after it was
        // refused, the field shows no cursor (L-50).
        else if (screen.Stage is ArchiveFolderStage.Preparing or ArchiveFolderStage.Ready)
            PutField(frame, 8, screen.Rename ? "New name > " : "Name > ");
        else PutIdleField(frame, 8, screen.Rename ? "New name > " : "Name > ");
        frame.Put(11, 0, screen.Stage switch
        {
            ArchiveFolderStage.Preparing => "Checking the complete archive and its confined writer…",
            ArchiveFolderStage.Password => FitKeys(_width, "The password is masked and never stored in the workspace or journal.",
                "The password is masked; no workspace or journal keeps it."),
            ArchiveFolderStage.Ready => screen.Rename ? FitKeys(_width, "Ready to review this exact rename; Enter submits its native job.",
                "Ready: Enter submits this exact rename as a native job.") :
                FitKeys(_width, "Ready to review this exact new folder; Enter submits its native job.",
                "Ready: Enter submits this exact new folder as a native job."),
            ArchiveFolderStage.Submitting => "Checking the resulting member scope and submitting the job…",
            _ => FitKeys(_width, "This archive command was refused; the archive remains available for reading and extraction.",
                "This command was refused; the archive stays readable."),
        }, limit: _width, tone: screen.Stage == ArchiveFolderStage.Failed ? FrameTone.Warning : FrameTone.Muted);
        if (screen.Problem is { Length: > 0 } problem)
            PutMessage(frame, _height - 6, 4, TerminalText.Evidence(problem),
                screen.Stage == ArchiveFolderStage.Failed ? FrameTone.Warning : FrameTone.Muted);
        // The keys of the stage on screen (L-50): Enter is offered only where it submits.
        frame.Put(_height - 1, 0, screen.Stage switch
        {
            ArchiveFolderStage.Password => "Enter Unlock   Backspace Erase   Ctrl+U Clear   Esc Cancel",
            ArchiveFolderStage.Preparing => FitKeys(_width, "Checking the archive…   Ctrl+U Clear   Esc Keep archive unchanged",
                "Checking…  Ctrl+U Clear  Esc Keep"),
            ArchiveFolderStage.Submitting => "Submitting…   Esc Close",
            ArchiveFolderStage.Failed => (screen.Rename ? "Rename refused" : "Folder refused") + "   Esc Back",
            _ => screen.Rename ? FitKeys(_width,
                "Enter Rename reviewed member   Ctrl+U Clear   Esc Keep archive unchanged",
                "Enter Rename member  Ctrl+U Clear  Esc Keep") :
                FitKeys(_width, "Enter Create reviewed folder   Ctrl+U Clear   Esc Keep archive unchanged",
                    "Enter Create folder  Ctrl+U Clear  Esc Keep"),
        }, tone: FrameTone.Accent);
    }
}
