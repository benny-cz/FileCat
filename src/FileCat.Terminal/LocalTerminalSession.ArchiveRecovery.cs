using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Commands;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private readonly object _archiveRecoveryGate = new();
    private UnixArchiveRetainedRecoveryReview? _archiveRecoveryReview;
    private UnixArchiveRetainedRecoveryReview? _archiveRecoveryPending;
    private Task? _archiveRecoveryTask;
    private volatile bool _archiveRecoveryBusy;
    /// <summary>
    /// D on a review that removes the retained previous version asks for "delete" typed, then Enter (M-44; it was B, then
    /// D): that version is the only copy of the archive before the interrupted change.
    /// </summary>
    private bool _archiveRecoveryBackupApproved;
    private string _archiveRecoveryMessage = "";

    private bool ArchiveRecoveryWorkActive => _archiveRecoveryBusy || _archiveRecoveryTask is { IsCompleted: false };

    private void BeginArchiveRecoveryReview()
    {
        if (_archiveRecoveryBusy) return;
        if (_interrupted.ElementAtOrDefault(_interruptedIndex) is not { } job || !ArchiveCleanupQualifies(job))
        {
            _interruptedMessage = "No qualified native archive cleanup is available. No file was removed; keep the records.";
            return;
        }
        int generation = _interruptedGeneration;
        _archiveRecoveryBusy = true;
        _interruptedMessage = "Opening the identity-bound native archive and journal review" + TerminalGlyphs.Ellipsis;
        _archiveRecoveryTask = Task.Run(() =>
        {
            UnixArchiveRetainedRecoveryReview? review = null;
            string? refusal = null;
            try
            {
                _paths.HeldJournals?.VerifyNamed();
                review = UnixArchiveRetainedRecoveryReview.Open(_jobs, job);
                _paths.HeldJournals?.VerifyNamed();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            { refusal = TerminalText.Reason(error); }
            if (review is not null)
            {
                lock (_archiveRecoveryGate)
                {
                    if (_disposed) { review.Dispose(); review = null; }
                    else _archiveRecoveryPending = review;
                }
            }
            var prepared = review;
            if (!_owner.TryPost(() =>
                {
                    lock (_archiveRecoveryGate)
                    {
                        if (ReferenceEquals(_archiveRecoveryPending, prepared)) _archiveRecoveryPending = null;
                    }
                    if (_disposed || !IsLive(Page.Interrupted) || generation != _interruptedGeneration)
                    { prepared?.Dispose(); _archiveRecoveryBusy = false; return; }
                    _archiveRecoveryBusy = false;
                    if (prepared is null)
                        _interruptedMessage = "Archive cleanup refused: " + (refusal ?? "The native review was unavailable.");
                    else
                    {
                        _archiveRecoveryReview = prepared;
                        _archiveRecoveryBackupApproved = false;
                        _archiveRecoveryMessage = "Nothing has been removed. Native cleanup rechecks identities and recorded sealed bytes.";
                        if (EntryOf(Page.Interrupted) is { } entry) entry.DetailOffset = 0;
                        Become(Page.Interrupted, Page.ArchiveRecovery);
                    }
                    Changed?.Invoke();
                }, () =>
                {
                    lock (_archiveRecoveryGate)
                    {
                        if (ReferenceEquals(_archiveRecoveryPending, prepared)) _archiveRecoveryPending = null;
                    }
                    prepared?.Dispose();
                }))
                prepared?.Dispose();
        });
    }

    private void ArchiveRecoveryKey(KeyChord key, string? text)
    {
        if (_archiveRecoveryBusy) return;
        if (_archiveRecoveryBackupApproved)
        {
            if (key == new KeyChord("Escape", KeyMods.None))
            { _archiveRecoveryBackupApproved = false; _archiveRecoveryMessage = "Nothing was removed; every recorded file is kept."; return; }
            if (key != new KeyChord("Enter", KeyMods.None)) { Edit(key, text); return; }
            if (!Typed(FieldText, "delete"))
            { _archiveRecoveryMessage = TypeWordRefusal("delete", "remove the retained previous version"); return; }
            if (_archiveRecoveryReview is { } approved) ApplyArchiveRecovery(approved);
            return;
        }
        if (key.Mods != KeyMods.None) return;
        switch (key.Key)
        {
            case "Escape": CloseArchiveRecoveryReview(); break;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - 4); break;
            case "PageDown": _detailOffset += 4; break;
            case "D" when _archiveRecoveryReview is { } review:
                if (review.RemovesBackup)
                {
                    _archiveRecoveryBackupApproved = true;
                    _field.Set("", 16);
                    _archiveRecoveryMessage = "This removes the retained previous version. " + TypeWordRule("delete");
                    break;
                }
                ApplyArchiveRecovery(review);
                break;
        }
    }

    private void ApplyArchiveRecovery(UnixArchiveRetainedRecoveryReview review)
    {
                _archiveRecoveryBackupApproved = false;
                _archiveRecoveryReview = null;
                _archiveRecoveryBusy = true;
                _archiveRecoveryMessage = "Rechecking identities and bytes, then finishing the journal" + TerminalGlyphs.Ellipsis;
                _archiveRecoveryTask = Task.Run(() =>
                {
                    string outcome;
                    using (review)
                    {
                        try
                        {
                            _paths.HeldJournals?.VerifyNamed();
                            review.Execute();
                            review.Finish();
                            outcome = "Exact native archive cleanup finished; the public archive was kept and its journal closed.";
                        }
                        catch (Exception error) when (error is not OutOfMemoryException)
                        { outcome = "Archive cleanup stopped: " + TerminalText.Reason(error) + " Inspect the retained journal and files."; }
                    }
                    _owner.TryPost(() =>
                    {
                        _archiveRecoveryBusy = false;
                        if (_disposed) return;
                        // The outcome shows on the Interrupted page in the review's place, wherever it is (H-07).
                        if (Become(Page.ArchiveRecovery, Page.Interrupted) || IsLive(Page.Interrupted))
                            ScanInterrupted(outcome);
                        Changed?.Invoke();
                    });
                });
    }

    private void CloseArchiveRecoveryReview()
    {
        if (_archiveRecoveryBusy) return;
        _archiveRecoveryReview?.Dispose();
        _archiveRecoveryReview = null;
        _archiveRecoveryBackupApproved = false;
        if (EntryOf(Page.ArchiveRecovery) is { } entry)
        {
            entry.Page = Page.Interrupted;
            _interruptedMessage = "Kept every recorded archive file; no cleanup was approved.";
            entry.DetailOffset = 0;
        }
    }

    private void DrainArchiveRecoveryReview()
    {
        _archiveRecoveryTask?.GetAwaiter().GetResult();
        lock (_archiveRecoveryGate)
        {
            _archiveRecoveryPending?.Dispose();
            _archiveRecoveryPending = null;
        }
        _archiveRecoveryReview?.Dispose();
        _archiveRecoveryReview = null;
    }

    private void DrawArchiveRecovery(TerminalFrame frame)
    {
        frame.Put(0, 0, "=^.^=  Exact archive recovery", true, tone: FrameTone.Warning);
        if (_archiveRecoveryReview is not { } review) return;
        // The backup consequence must remain visible while long path evidence scrolls below it.
        if (review.RemovesBackup)
            frame.Put(1, 0, FitKeys(_width,
                "CAUTION · B acknowledges, then D removes the retained previous archive version.",
                "CAUTION · B acknowledges; D removes previous version"), tone: FrameTone.Warning);
        var details = new List<(string Text, FrameTone Tone)>
        {
            ("PUBLIC ARCHIVE · KEEP  " + TerminalText.PathEvidence(review.ArchivePath), FrameTone.Target),
            ("PROTOCOL  " + review.Kind, FrameTone.Accent),
            (review.TargetDescription, FrameTone.Default),
            ($"RECORDED PRIVATE NAMES PRESENT  {UiCount(review.Present.Count)}", FrameTone.Warning),
        };
        details.AddRange(review.Present.Select(path => ("REMOVE AFTER RECHECK  " + TerminalText.PathEvidence(path), FrameTone.Warning)));
        details.Add(($"ALREADY ABSENT  {UiCount(review.Absent.Count)}", FrameTone.Muted));
        details.AddRange(review.Absent.Select(path => ("ABSENT  " + TerminalText.PathEvidence(path), FrameTone.Muted)));
        details.Add(("The native protocol checks identities, recorded sealed bytes and journal state after approval. A changed object is retained.",
            FrameTone.Accent));
        bool asking = _archiveRecoveryBackupApproved && !_archiveRecoveryBusy;
        DrawDetails(frame, details, review.RemovesBackup ? 3 : 2, _height - (asking ? 4 : 3));
        if (asking) PutField(frame, _height - 3, TypeWordLabel("delete"), FrameTone.Warning);
        frame.Put(_height - 2, 0, TerminalText.Evidence(_archiveRecoveryMessage), limit: _width, tone: FrameTone.Warning);
        frame.Put(_height - 1, 0, _archiveRecoveryBusy ? "Native cleanup in progress · wait for its result" :
            asking ? "Type delete, then Enter   Esc Keep all"
                : FitKeys(_width, "D Remove exact private files  PgUp/PgDn Inspect  Esc Keep all",
                    "D Remove reviewed files  PgUp/Dn Inspect  Esc Keep"), tone: FrameTone.Accent);
    }
}
