using FileCat.Core.Commands;
using FileCat.Core.Edit;
using FileCat.Core.Jobs;

namespace FileCat.Terminal;

/// <summary>
/// Asking first (C-01). A held key cannot be told from repeated presses (without the kitty protocol a terminal reports no
/// key release, and a keyboard's first repeat comes after whatever delay its user set), so instead of timing keys, a page
/// asks for one more, deliberate key when its submitting key may be a repeat, or meant for another page. That is when the
/// page became current, or ready to submit, after a wait or a switch, and
/// <list type="number">
/// <item>the key that started the wait is one of its own submitting keys (the compare's Enter before the Sync review, the
/// Enter that begins an edit's commit review, F or B before hex recovery's detail page after a failed apply);</item>
/// <item>no key of the user's started it: an overlay closing onto it (Help, Quit, Key capture, the Actions menu, a
/// server question, Operations); or</item>
/// <item>one of its submitting keys arrived during the wait (a capture, a preparation, a review's checks, a terminal
/// smaller than 60×18).</item>
/// </list>
/// Then its submitting key opens a question on the status row that names the action, answered only by a key that cannot
/// have opened it: Y when Enter or an F-key opened it, Enter when a letter did. Pressing the opening key again leaves the
/// question open; any other key closes it without acting. For its first 250 ms such a page ignores every key but Esc.
/// Where approval asks for a typed word, the word is asked instead, and a word field is cleared whenever its page becomes
/// ready or an overlay closes onto it, so a word typed for an earlier state never counts. The Decision page asks no
/// question: Enter there takes its safe default.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private const int AskFirstGuardMilliseconds = 250;

    /// <summary>The clock of the 250 ms guard; tests replace it.</summary>
    internal Func<long> Clock { get; set; } = () => Environment.TickCount64;

    private sealed record Question(PageEntry Entry, Page Page, KeyChord Opener, bool AnswerIsEnter, string Text);

    private Question? _question;

    /// <summary>The open question's text, for tests; null when none is open.</summary>
    internal string? OpenQuestionForTests => _question?.Text;

    /// <summary>For tests: whether the page in front is past its wait (its capture or preparation landed).</summary>
    internal bool PageReadyForTests => ReadyToSubmit(_entries[^1].Page);

    private static readonly KeyChord EnterKey = new("Enter", KeyMods.None), EscapeKey = new("Escape", KeyMods.None);

    /// <summary>
    /// The keys that submit <paramref name="page"/>, or the page it waits to become (a capture becomes a review, a form
    /// becomes its review, the Interrupted page's cleanup check becomes the cleanup confirmation).
    /// </summary>
    private static bool IsSubmittingKey(Page page, KeyChord key)
    {
        if (key.Mods is not (KeyMods.None or KeyMods.Shift)) return false;
        bool plain = key.Mods == KeyMods.None;
        return page switch
        {
            Page.Review or Page.Capturing or Page.RemoteTransferReview => plain && key.Key is "Enter" or "F8" or "F9",
            Page.MtpUploadReview or Page.ArchiveAdd => plain && key.Key is "Enter" or "F9",
            Page.DeleteReview or Page.SyncReview or Page.Comparing or Page.UndoReview or Page.ExtractReview or Page.PackReview or
                Page.BulkRename or Page.ArchiveFolder or Page.ArchiveDelete or Page.RemoteMutationReview or
                Page.MtpCreateReview or Page.MtpRenameReview or Page.MtpDeleteReview or Page.HexSaveReview or
                Page.HexSaveAsReview or Page.RemoteEdit or Page.ArchiveEdit or Page.RegistryDeleteValueReview or
                Page.RegistryDeleteKeyReview or Page.CleanupConfirm or Page.HexRecoveryDetail or Page.HexInterrupted or
                Page.LinkReview or Page.DiskUsageExportReview => key == EnterKey,
            Page.PermissionGrantForm or Page.PermissionGrantReview or Page.PosixAclInspect or Page.PosixAclGrantForm or
                Page.PosixAclGrantReview or Page.PermissionModeEdit or Page.PermissionModeReview or Page.RegistryCreateReview or
                Page.RegistryNewValueReview or Page.RegistryEditValueReview or Page.RegistryRenameValueReview or
                Page.RegistryRenameKeyReview or Page.RegistryCopyValueReview or Page.RegistryCopyKeyReview => key.Key == "Y",
            Page.ArchiveRecovery => key.Key == "D",
            _ => false,
        };
    }

    /// <summary>Pages that submit (a review or a confirmation), as against pages that only wait to become one.</summary>
    private static bool Submits(Page page) => page is Page.Review or Page.RemoteTransferReview or Page.MtpUploadReview or
        Page.ArchiveAdd or Page.DeleteReview or Page.SyncReview or Page.UndoReview or Page.ExtractReview or Page.PackReview or
        Page.BulkRename or Page.ArchiveFolder or Page.ArchiveDelete or Page.RemoteMutationReview or Page.MtpCreateReview or
        Page.MtpRenameReview or Page.MtpDeleteReview or Page.HexSaveReview or Page.HexSaveAsReview or Page.RemoteEdit or
        Page.ArchiveEdit or Page.PermissionGrantReview or Page.PosixAclGrantReview or Page.PermissionModeReview or
        Page.RegistryCreateReview or Page.RegistryNewValueReview or Page.RegistryEditValueReview or
        Page.RegistryRenameValueReview or Page.RegistryRenameKeyReview or Page.RegistryCopyValueReview or
        Page.RegistryCopyKeyReview or Page.RegistryDeleteValueReview or Page.RegistryDeleteKeyReview or
        Page.DiskUsageExportReview or Page.CleanupConfirm or Page.ArchiveRecovery or Page.HexRecoveryDetail or
        Page.HexInterrupted or Page.LinkReview;

    /// <summary>Pages whose submitting key is a letter (Y, D, F or B): their question is answered with Enter.</summary>
    private static bool SubmitsWithLetter(Page page) => page is Page.PermissionGrantReview or Page.PosixAclGrantReview or
        Page.PermissionModeReview or Page.RegistryCreateReview or Page.RegistryNewValueReview or
        Page.RegistryEditValueReview or Page.RegistryRenameValueReview or Page.RegistryRenameKeyReview or
        Page.RegistryCopyValueReview or Page.RegistryCopyKeyReview or Page.ArchiveRecovery;

    /// <summary>
    /// Whether <paramref name="page"/> is past its wait: not capturing, preparing or checking, and the terminal is large
    /// enough. While it waits it ignores its submitting key, as before, and one arriving meanwhile makes it ask first once
    /// the wait ends. A review that finished preparing with a refusal is not waiting: its key, pressed there, is deliberate.
    /// </summary>
    private bool ReadyToSubmit(Page page)
    {
        if (!CanAccept) return false;
        return page switch
        {
            Page.Capturing or Page.Comparing or Page.HexSaving or Page.HexRecoveryApplying => false,
            Page.Review => _review is not null,
            Page.DeleteReview => _deleteReview is not null,
            Page.RemoteTransferReview => _remoteTransfer is not { Prepared: false, Problem: null },
            Page.PermissionGrantForm or Page.PermissionGrantReview => !_windowsGrantBusy,
            Page.PosixAclInspect or Page.PosixAclGrantForm or Page.PosixAclGrantReview => !_linuxAclBusy,
            Page.PermissionModeEdit or Page.PermissionModeReview => !_permissionBusy,
            Page.Interrupted => !_cleanupBusy && !_archiveRecoveryBusy,
            Page.CleanupConfirm => !_cleanupBusy,
            Page.ArchiveRecovery => !_archiveRecoveryBusy,
            Page.HexRecoveryDetail => _hexRecovery is not { Busy: true },
            // Pages that open first and then capture or prepare in place (core review round 2, #1): until their evidence
            // lands, a submitting key is one that arrived during the wait, and a word typed meanwhile never counts.
            Page.MtpUploadReview => _mtpUpload is not { Mappings: null, Problem: null },
            Page.MtpDeleteReview => _mtpDelete is not { ParentIdentity: null, Problem: null },
            Page.MtpRenameReview => _mtpRename is not { ParentIdentity: null, Problem: null },
            Page.MtpCreateReview => _mtpCreateIdentity is not null || _mtpCreateProblem is not null,
            Page.PackReview => _pack is not { Probe: null, Problem: null },
            Page.HexSaveAsReview => _hex?.DestinationReview is not null,
            Page.RegistryDeleteValueReview => !_registryDeleteBusy,
            Page.RegistryDeleteKeyReview => !_registryDeleteKeyBusy,
            Page.RegistryEditValueReview => !_registryEditBusy,
            Page.RegistryRenameValueReview => !_registryRenameBusy,
            Page.RegistryRenameKeyReview => !_registryKeyRenameBusy,
            Page.RegistryCopyValueReview => !_registryCopyBusy,
            Page.RegistryCopyKeyReview => !_registryCopyKeyBusy,
            Page.ArchiveAdd => _archiveAdd is not { Stage: ArchiveAddStage.Preparing },
            Page.ArchiveDelete => _archiveDelete is not { Stage: ArchiveDeleteStage.Preparing },
            Page.ArchiveFolder => _archiveFolder is not { Stage: ArchiveFolderStage.Preparing },
            Page.ArchiveEdit => _archiveEdit is not { Stage: ArchiveEditStage.Preparing or ArchiveEditStage.ReadingWorking or
                ArchiveEditStage.ReadingArchive },
            Page.RemoteEdit => _remoteEdit is not { Stage: RemoteEditStage.Preparing or RemoteEditStage.ReadingWorking or
                RemoteEditStage.ReadingServer },
            // Two more pages that check after they open (review round 3, M1).
            Page.ExtractReview => _extract is not { Checked: false },
            Page.BulkRename => _rename is not { Computing: true },
            Page.LinkReview => _link is not { Computing: true },
            _ => true,
        };
    }

    /// <summary>
    /// Whether the entry's field holds a typed confirmation word now (as against a destination or a name): such a word
    /// typed before its page was ready, or before an overlay closed onto it, never counts, and the word is asked instead of
    /// a question. The one rule for word pages: leaving for the panels (G) is refused while one holds a typed word too.
    /// </summary>
    private bool HoldsWord(Page page) => page switch
    {
        Page.DeleteReview => _deletePermanent,
        Page.SyncReview => _sync is { Confirming: true },
        Page.MtpDeleteReview or Page.RegistryDeleteValueReview or Page.RegistryDeleteKeyReview or Page.ArchiveDelete => true,
        Page.ArchiveAdd => _archiveAdd is { } add && ArchiveAddWord(add) is not null,
        Page.RemoteMutationReview => _remoteMutation?.Kind == RemoteMutationKind.Delete,
        // The words of M-44 on the pages that had a bare letter or no word at all.
        Page.CleanupConfirm => true,
        Page.HexRecoveryDetail => _hexRecovery?.Word is not null,
        Page.HexInterrupted => _hex?.RecoveryWord is not null,
        Page.ArchiveRecovery => _archiveRecoveryBackupApproved,
        Page.Decision => _decisionAsking,
        Page.RemoteTransferReview => _remoteTransfer is { } transfer && TransferNeedsReplaceWord(transfer),
        Page.RemoteEdit => _remoteEdit is { Stage: RemoteEditStage.ConfirmDiscard } or
            { Stage: RemoteEditStage.ConfirmCommit, ServerCheck: not CommitCheck.Ready },
        Page.ArchiveEdit => _archiveEdit is { Stage: ArchiveEditStage.ConfirmDiscard } or
            { Stage: ArchiveEditStage.ConfirmCommit, ArchiveCheck: CommitCheck.ArchiveChanged },
        _ => false,
    };

    /// <summary>A sub-view that takes Enter for itself: the paths of an edit, an archive's or a pack's details.</summary>
    private bool SubViewTakesEnter(Page page) => page switch
    {
        Page.ArchiveEdit => _archiveEdit is { PathsOpen: true },
        Page.PackReview => _pack is { Details: true },
        Page.ArchiveAdd => _archiveAdd is { Details: true },
        _ => false,
    };

    /// <summary>
    /// Whether the submitting key would act now: a question opens only then. A review that refuses (a problem shown, an
    /// overlap, nothing to do) takes the key itself, which says why, or ignores it, as before.
    /// </summary>
    private bool CanSubmitNow(Page page) => page switch
    {
        Page.Review => _review is { IsPrepared: true },
        Page.DeleteReview => _deleteReview is { IsPrepared: true },
        // A submit that waits for its check is the page's own: no question opens over it, whose Esc would close only the
        // question while the submit still ran (review round 5, #1). The page takes the key, and its Esc cancels the submit.
        Page.SyncReview => _sync is { Overlap: null, Comparison.Complete: true, SubmitPending: 0 } plan &&
            plan.Items.Any(item => item.Include && item.CanInclude),
        Page.DiskUsageExportReview => _usageExport is { Checking: false },
        Page.RemoteTransferReview => _remoteTransfer is { Prepared: true, Problem: null },
        Page.PermissionGrantReview => _windowsGrant is { IsPrepared: true },
        Page.PosixAclGrantReview => _linuxAcl is { IsPrepared: true },
        Page.PermissionModeReview => _permissionReview is { IsPrepared: true },
        Page.ArchiveRecovery => _archiveRecoveryReview is { RemovesBackup: false },
        // Pages whose approval is a typed word take their own Enter (M-44).
        Page.CleanupConfirm or Page.HexRecoveryDetail or Page.HexInterrupted => false,
        // A sub-view that takes Enter for itself (the paths of an edit, an archive's or pack's details) is not asked over.
        Page.RemoteEdit => _remoteEdit is { Stage: RemoteEditStage.ConfirmCommit },
        Page.ArchiveEdit => _archiveEdit is { Stage: ArchiveEditStage.ConfirmCommit, PathsOpen: false },
        Page.PackReview => _pack is { Details: false },
        Page.ArchiveAdd => _archiveAdd is { Details: false },
        Page.LinkReview => LinksReady,
        _ => true,
    };

    /// <summary>
    /// What the submitting key of <paramref name="page"/> would do, for the question that names it; null where approval
    /// asks for a typed word instead (a held key cannot type it).
    /// </summary>
    private (string Action, string Does)? SubmittingAction(Page page, KeyChord key) => SubmittingActionCore(page, key) is { } action
        ? (action.Action, action.Does) : null;

    private (string Action, string Does)? SubmittingActionCore(Page page, KeyChord key)
    {
        if (HoldsWord(page) || page == Page.SyncReview && _sync is { } plan && SyncWords(plan).Length > 0) return null;
        if (page == Page.RemoteEdit && _remoteEdit?.ServerCheck is not CommitCheck.Ready) return null;
        bool queue = key.Key == "F9";
        string noun = _renameReview ? "rename" : _duplicateReview ? "duplicate" : _transferKind == JobKind.Move ? "move" : "copy";
        return page switch
        {
            Page.Review => queue ? ($"Queue the {noun}", "queues it") : ($"Start the {noun}", "starts it"),
            Page.RemoteTransferReview => queue ? ("Queue the server transfer", "queues it") : ("Start the server transfer", "starts it"),
            Page.MtpUploadReview => queue ? ("Queue the device upload", "queues it") : ("Start the device upload", "starts it"),
            Page.ArchiveAdd => queue ? ("Queue the archive change", "queues it") : ("Start the archive change", "starts it"),
            Page.DeleteReview => ("Move the reviewed items to " + RecycleText.BareDestination, "moves them"),
            Page.SyncReview => ("Start the synchronization", "starts it"),
            Page.UndoReview => ("Start the Undo", "starts it"),
            Page.ExtractReview => ("Start the extraction", "starts it"),
            Page.PackReview => ("Create the archive", "creates it"),
            Page.BulkRename => ("Rename the items", "renames them"),
            Page.LinkReview => ("Create the links", "creates them"),
            Page.ArchiveFolder => ("Create the folder in the archive", "creates it"),
            Page.RemoteMutationReview => ("Apply this server change", "applies it"),
            Page.MtpCreateReview => ("Create the folder on the device", "creates it"),
            Page.MtpRenameReview => ("Rename it on the device", "renames it"),
            Page.HexSaveReview => ("Save the reviewed bytes into the file", "saves them"),
            Page.HexSaveAsReview => ("Create the edited copy", "creates it"),
            Page.RemoteEdit => ("Commit the edit to the server", "commits it"),
            Page.ArchiveEdit => ("Commit the edit to the archive", "commits it"),
            Page.PermissionGrantReview or Page.PosixAclGrantReview => ("Apply the access rule change", "applies it"),
            Page.PermissionModeReview => ("Apply the mode change", "applies it"),
            Page.RegistryCreateReview => ("Create the Registry key", "creates it"),
            Page.RegistryNewValueReview => ("Create the Registry value", "creates it"),
            Page.RegistryEditValueReview => ("Change the Registry value", "changes it"),
            Page.RegistryRenameValueReview or Page.RegistryRenameKeyReview => ("Rename it in the Registry", "renames it"),
            Page.RegistryCopyValueReview or Page.RegistryCopyKeyReview => ("Copy it in the Registry", "copies it"),
            Page.DiskUsageExportReview => ("Write the report", "writes it"),
            Page.CleanupConfirm => ("Delete the incomplete copy artifact", "deletes it"),
            Page.ArchiveRecovery => ("Apply the archive cleanup", "applies it"),
            Page.HexRecoveryDetail or Page.HexInterrupted => key.Key == "B"
                ? ("Roll the file back to its journaled original bytes", "rolls it back")
                : ("Finish the interrupted save", "finishes it"),
            _ => ((string, string)?)null,
        };
    }

    /// <summary>
    /// A page asks first from now on (condition 1, or 3 once ready). Shown now, it ignores every key but Esc for 250 ms;
    /// under an overlay, that starts when the overlay closes onto it.
    /// </summary>
    private void AskFirst(PageEntry entry)
    {
        if (!Submits(entry.Page)) return;
        entry.AskFirst = true;
        if (ReferenceEquals(entry, _entries[^1])) entry.GuardUntil = Clock() + AskFirstGuardMilliseconds;
    }

    private void AskFirst(Page page)
    {
        if (EntryOf(page) is { } entry) AskFirst(entry);
    }

    /// <summary>
    /// An overlay closed onto <paramref name="entry"/> (condition 2): no key of the user's chose it, so its submitting key
    /// asks first, and the key that closed the overlay may still repeat; a typed word is cleared.
    /// </summary>
    private void OverlayClosedOnto(PageEntry entry)
    {
        _question = null;
        if (IsOverlay(entry.Page)) return;
        if (HoldsWord(entry.Page)) entry.Field.Set("", entry.Field.Limit);
        if (!Submits(entry.Page)) return;
        entry.AskFirst = true;
        entry.GuardUntil = Clock() + AskFirstGuardMilliseconds;
    }

    /// <summary>
    /// Follow the shown page becoming ready to submit: a word typed meanwhile is cleared, and a submitting key that arrived
    /// during the wait makes it ask first (condition 3). Runs before each key and each frame.
    /// </summary>
    private void NoteReadiness()
    {
        var entry = _entries[^1];
        if (IsOverlay(entry.Page)) return;
        bool ready = ReadyToSubmit(entry.Page);
        if (entry.Page != entry.ReadyPage)
        {
            // A page reached through a wait (Capturing becoming the review) starts as not ready, so its readiness is a
            // transition; one opened by its own key starts from what it is.
            bool waited = entry.SubmitDuringWait || !entry.WasReady;
            entry.ReadyPage = entry.Page;
            entry.WasReady = !waited && ready;
        }
        if (ready && !entry.WasReady)
        {
            if (HoldsWord(entry.Page)) entry.Field.Set("", entry.Field.Limit);
            if (entry.SubmitDuringWait)
            {
                entry.SubmitDuringWait = false;
                AskFirst(entry);
                if (entry.SubViewEnter) entry.GuardUntil = 0;
            }
            entry.SubViewEnter = false;
        }
        entry.WasReady = ready;
    }

    /// <summary>
    /// The guard in front of every page's own keys: the open question, the 250 ms after a switch, and submitting keys that
    /// may be repeats. True when the key was taken here.
    /// </summary>
    private bool GuardSubmittingKey(KeyChord key)
    {
        var entry = _entries[^1];
        if (IsOverlay(entry.Page)) { _question = null; return false; }
        if (_question is { } question)
        {
            if (!ReferenceEquals(question.Entry, entry) || question.Page != entry.Page) _question = null;
            else
            {
                bool answer = question.AnswerIsEnter ? key == EnterKey
                    : key.Key == "Y" && key.Mods is KeyMods.None or KeyMods.Shift;
                if (answer)
                {
                    // The deliberate answer: the page's own key handler runs with the key that asked, and all of its own
                    // readiness checks still apply.
                    _question = null;
                    entry.AskFirst = false;
                    DispatchPageKey(question.Opener, null);
                    return true;
                }
                // The same key again (a held or repeating key) leaves the question open; any other closes it unacted.
                if (key == question.Opener) return true;
                _question = null;
                return true;
            }
        }
        if (entry.GuardUntil != 0)
        {
            if (Clock() < entry.GuardUntil && key != EscapeKey) return true;
            entry.GuardUntil = 0;
        }
        if (!IsSubmittingKey(entry.Page, key)) return false;
        if (!ReadyToSubmit(entry.Page))
        {
            // The page ignores it while it waits, as before; once ready, it asks first. A sub-view's own Enter (closing a
            // pack's or an archive's details, an edit's paths) counts too, as its repeats would submit (review round 3, M2);
            // only the 250 ms swallow is spared it, so the keys typed after it are not lost.
            entry.SubmitDuringWait = true;
            if (SubViewTakesEnter(entry.Page)) entry.SubViewEnter = true;
            return false;
        }
        if (!entry.AskFirst || !CanSubmitNow(entry.Page) || SubmittingAction(entry.Page, key) is not { } action) return false;
        bool letter = key.Key.Length == 1;
        string answerKey = letter ? "Enter" : "Y";
        _question = new Question(entry, entry.Page, key, letter, $"{action.Action}? {answerKey} {action.Does}, Esc goes back.");
        return true;
    }

    /// <summary>Whether the page's submitting key would open its question now (C-01).</summary>
    private bool WouldAsk(PageEntry entry) => entry.AskFirst && Submits(entry.Page) && CanSubmitNow(entry.Page) &&
        SubmittingAction(entry.Page, entry.Page == Page.ArchiveRecovery ? new KeyChord("D", KeyMods.None)
            : SubmitsWithLetter(entry.Page) ? new KeyChord("Y", KeyMods.None) : EnterKey) is not null;

    /// <summary>The question on the status row, over the page's own key hints while it is open.</summary>
    private void DrawQuestion(TerminalFrame frame)
    {
        var entry = _entries[^1];
        if (_question is { } question && ReferenceEquals(question.Entry, entry) && question.Page == entry.Page)
        {
            frame.Put(_height - 1, 0, TerminalText.PadCell(TerminalText.Cell(question.Text, _width), _width), true,
                tone: FrameTone.Warning);
            return;
        }
        // While a page asks first its hints say so, on the row above them where that row is free: only where its key would
        // open the question now, not on a page that asks for a typed word or would refuse the key.
        if (!IsOverlay(entry.Page) && WouldAsk(entry) && _height >= 2 &&
            !frame.Runs.Any(run => run.Y == _height - 2 && run.Text.Trim().Length > 0))
            frame.Put(_height - 2, 0, TerminalText.Cell(SubmitsWithLetter(entry.Page)
                ? "Its key asks first here: Enter then confirms." : "Its key asks first here: Y then confirms.", _width),
                tone: FrameTone.Muted);
    }
}
