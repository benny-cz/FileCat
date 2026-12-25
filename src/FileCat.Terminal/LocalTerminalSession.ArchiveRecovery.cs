using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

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
    private LocalizedText? _archiveRecoveryMessage;

    private bool ArchiveRecoveryWorkActive => _archiveRecoveryBusy || _archiveRecoveryTask is { IsCompleted: false };

    private void BeginArchiveRecoveryReview()
    {
        if (_archiveRecoveryBusy) return;
        if (_interrupted.ElementAtOrDefault(_interruptedIndex) is not { } job || !ArchiveCleanupQualifies(job))
        {
            _interruptedMessage = ArchivesMsg.NoQualifiedNativeArchiveCleanupAvailableText;
            return;
        }
        int generation = _interruptedGeneration;
        _archiveRecoveryBusy = true;
        _interruptedMessage = ArchivesMsg.OpeningCleanupReviewText;
        _archiveRecoveryTask = Task.Run(() =>
        {
            UnixArchiveRetainedRecoveryReview? review = null;
            LocalizedText? refusal = null;
            try
            {
                _paths.HeldJournals?.VerifyNamed();
                review = UnixArchiveRetainedRecoveryReview.Open(_jobs, job);
                _paths.HeldJournals?.VerifyNamed();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            { refusal = ErrorText.ForPeople(error); }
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
                        _interruptedMessage = ArchivesMsg.ArchiveCleanupRefusedDetailText(refusal ?? ArchivesMsg.NativeReviewUnavailableText);
                    else
                    {
                        _archiveRecoveryReview = prepared;
                        _archiveRecoveryBackupApproved = false;
                        _archiveRecoveryMessage = ArchivesMsg.NothingHasRemovedNativeCleanupRechecksText;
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
            { _archiveRecoveryBackupApproved = false; _archiveRecoveryMessage = ArchivesMsg.NothingRemovedEveryRecordedFileKeptText; return; }
            if (key != new KeyChord("Enter", KeyMods.None)) { Edit(key, text); return; }
            if (!Typed(FieldText, TypedWord.Delete))
            { _archiveRecoveryMessage = SessionMsg.TypeWordThenPressEnterToRemoveRetainedText(WordToType(TypedWord.Delete)); return; }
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
                    _archiveRecoveryMessage = Fmt.Sentences(ArchivesMsg.ThisRemovesRetainedPreviousVersionText, TypeWordRule(TypedWord.Delete));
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
                _archiveRecoveryMessage = ArchivesMsg.FinishingCleanupText;
                _archiveRecoveryTask = Task.Run(() =>
                {
                    LocalizedText outcome;
                    using (review)
                    {
                        try
                        {
                            _paths.HeldJournals?.VerifyNamed();
                            review.Execute();
                            review.Finish();
                            outcome = ArchivesMsg.ExactNativeArchiveCleanupFinishedPublicText;
                        }
                        catch (Exception error) when (error is not OutOfMemoryException)
                        { outcome = ArchivesMsg.ArchiveCleanupStoppedDetailInspectRetainedText(ErrorText.ForPeople(error)); }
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
            _interruptedMessage = ArchivesMsg.KeptEveryRecordedArchiveFileNoText;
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
        frame.PutTitle(ArchivesMsg.ExactArchiveRecoveryTitleText, FrameTone.Warning);
        if (_archiveRecoveryReview is not { } review) return;
        // The backup consequence must remain visible while long path evidence scrolls below it.
        if (review.RemovesBackup)
            frame.Put(1, 0, FitKeys(_width,
                ArchivesMsg.CautionBAcknowledgesThenDRemoves()), tone: FrameTone.Warning);
        var details = new List<(LocalizedText Text, FrameTone Tone)>
        {
            (Fmt.Gap(ArchivesMsg.PublicArchiveKeptText, TerminalEvidence.Path(review.ArchivePath)), FrameTone.Target),
            (Fmt.Gap(ArchivesMsg.ProtocolLabelText, ArchivesMsg.CleanupKindWordsText(review.Kind)), FrameTone.Accent),
            (review.TargetDescription, FrameTone.Default),
            (Fmt.Gap(ArchivesMsg.PrivateNamesPresentText, NumberAlone(review.Present.Count)), FrameTone.Warning),
        };
        details.AddRange(review.Present.Select(path => (Fmt.Gap(ArchivesMsg.RemovedAfterRecheckText, TerminalEvidence.Path(path)), FrameTone.Warning)));
        details.Add((Fmt.Gap(ArchivesMsg.AlreadyAbsentNamesText, NumberAlone(review.Absent.Count)), FrameTone.Muted));
        details.AddRange(review.Absent.Select(path => (Fmt.Gap(ArchivesMsg.AbsentLabelText, TerminalEvidence.Path(path)), FrameTone.Muted)));
        details.Add((ArchivesMsg.NativeProtocolChecksIdentitiesRecordedSealedText,
            FrameTone.Accent));
        bool asking = _archiveRecoveryBackupApproved && !_archiveRecoveryBusy;
        DrawDetails(frame, details, review.RemovesBackup ? 3 : 2, _height - (asking ? 4 : 3));
        if (asking) PutField(frame, _height - 3, TypeWordLabel(TypedWord.Delete), FrameTone.Warning);
        if (_archiveRecoveryMessage is { } said) frame.Put(_height - 2, 0, said, limit: _width, tone: FrameTone.Warning);
        if (asking) frame.Put(_height - 1, 0, SessionMsg.KeepAllKeysText(WordText(TypedWord.Delete)), tone: FrameTone.Accent);
        else frame.Put(_height - 1, 0, _archiveRecoveryBusy ? ArchivesMsg.NativeCleanupProgressWaitItsResultText
                : FitKeys(_width, ArchivesMsg.DRemoveExactPrivateFilesPgUp()), tone: FrameTone.Accent);
    }
}
