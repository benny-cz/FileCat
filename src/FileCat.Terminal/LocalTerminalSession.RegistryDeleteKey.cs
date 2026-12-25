using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Platform.Windows;

namespace FileCat.Terminal;

/// <summary>Deletes one bounded HKCU subtree only after an exact scope review and typed confirmation.</summary>
internal sealed partial class LocalTerminalSession
{
    private sealed record RegistryKeyDeleteDraft(ListingModel Listing, Location Parent, int Generation,
        int FocusedStore, string Name);
    private sealed record RegistryKeyDeleteEvidence(string Digest, int Keys, int Values, long Bytes, int Links);
    private RegistryKeyDeleteDraft? _registryDeleteKey;
    private RegistryKeyDeleteEvidence? _registryDeleteKeyEvidence;
    private LocalizedText? _registryDeleteKeyProblem;
    private CancellationTokenSource? _registryDeleteKeyStop;
    private int _registryDeleteKeyGeneration;
    private bool _registryDeleteKeyBusy;

    private bool RegistryKeyDeleteCurrent(RegistryKeyDeleteDraft draft) =>
        !_disposed && !_exitWhenIdle && !_foregroundLost && RegistryHkcuWritable(draft.Parent) &&
        ReferenceEquals(Active, draft.Listing) && Active.Location == draft.Parent &&
        Active.Generation == draft.Generation && Active.State == ListingState.Complete &&
        !Active.IsRefreshing && Active.Issues.Count == 0 && Active.MarkedCount == 0 &&
        Active.FocusedStoreIndex == draft.FocusedStore && Active.TryGetFocused(out var entry) &&
        entry.Kind == EntryKind.RegistryKey && entry.Name == draft.Name &&
        !entry.Has(EntryFlags.Link | EntryFlags.Unavailable);

    private void OpenRegistryDeleteKey()
    {
        if (!RegistryHkcuWritable(Active.Location))
        { _status = RegistryMsg.RegistryKeyDeletionAvailableUnderHkcuText; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = RegistryMsg.WaitToDeleteText(ReadAgainChord); return; }
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) ||
            entry.Kind != EntryKind.RegistryKey || entry.Has(EntryFlags.Link | EntryFlags.Unavailable))
        { _status = RegistryMsg.ClearMarksFocusExactlyOneOrdinaryHkcuText(); return; }
        CloseRegistryDeleteKey();
        var draft = _registryDeleteKey = new RegistryKeyDeleteDraft(Active, Active.Location!,
            Active.Generation, Active.FocusedStoreIndex, entry.Name);
        _field.Set("", 16);
        _detailOffset = 0;
        _registryDeleteKeyBusy = true;
        _page = Page.RegistryDeleteKeyReview;
        int generation = ++_registryDeleteKeyGeneration;
        var stop = _registryDeleteKeyStop = new CancellationTokenSource();
        _ = CaptureRegistryDeleteKeyAsync(draft, generation, stop);
    }

    private async Task CaptureRegistryDeleteKeyAsync(RegistryKeyDeleteDraft draft, int generation,
        CancellationTokenSource stop)
    {
        RegistryKeyDeleteEvidence? captured = null;
        LocalizedText? problem = null;
        try
        {
            captured = await _io.RunOwned("registry:" + draft.Parent.Session, IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                var target = draft.Parent.WithPath(draft.Parent.Path + "\\" + draft.Name);
                var scope = RegistryTree.Scan(target, ct);
                if (scope.Keys.Count == 0 || scope.Keys[0].IsLink)
                    throw Fault.New<NotSupportedException>(RegistryMsg.RegistryLinksCannotDeletedAsOrdinaryText);
                return new RegistryKeyDeleteEvidence(RegistryTree.Digest(scope), scope.KeyCount,
                    scope.ValueCount, scope.DataBytes, scope.LinkCount);
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
        var result = captured;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.RegistryDeleteKeyReview) ||
                generation != _registryDeleteKeyGeneration || !ReferenceEquals(_registryDeleteKey, draft))
            { stop.Dispose(); return; }
            _registryDeleteKeyEvidence = result;
            _registryDeleteKeyProblem = problem ?? (result is null ? RegistryMsg.SubtreeCouldNotCapturedText : null);
            _registryDeleteKeyBusy = false;
            if (ReferenceEquals(_registryDeleteKeyStop, stop)) _registryDeleteKeyStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, stop.Dispose)) stop.Dispose();
    }

    private void RegistryDeleteKeyKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseRegistryDeleteKey(); return; }
        if (key.Mods == KeyMods.None)
        {
            int step = DetailStep(_height - 8);
            switch (key.Key)
            {
                case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); return;
                case "Down": _detailOffset++; return;
                case "PageUp": _detailOffset = Math.Max(0, _detailOffset - step); return;
                case "PageDown": _detailOffset += step; return;
                case "Home": _detailOffset = 0; return;
                case "End": _detailOffset = int.MaxValue; return;
                case "Enter": SubmitRegistryDeleteKey(); return;
            }
        }
        if (_registryDeleteKeyBusy || _registryDeleteKeyEvidence is null) return;
        if (Edit(key, text)) _registryDeleteKeyProblem = null;
    }

    private void SubmitRegistryDeleteKey()
    {
        if (!CanAccept) { _sizeBlockedApproval = true; return; }
        lock (_admission)
        {
            if (_registryDeleteKey is not { } draft || _registryDeleteKeyEvidence is not { } evidence ||
                _registryDeleteKeyBusy) return;
            if (!RegistryKeyDeleteCurrent(draft))
            { _registryDeleteKeyProblem = RegistryMsg.RegistryListingFocusChangedEscReadText(); return; }
            if (!Typed(FieldText, TypedWord.Delete))
            { _registryDeleteKeyProblem = SessionMsg.TypeWordThenPressEnterToRemoveThisWholeText(WordToType(TypedWord.Delete)); return; }
            var change = new RegistryChange(RegistryAction.DeleteKey, draft.Parent, draft.Name,
                TreeDigest: evidence.Digest);
            try
            {
                var job = _jobs.Submit(new JobRequest
                {
                    Kind = JobKind.Registry, Registry = change, Destination = draft.Parent,
                    Description = RegistryChangeRunner.Describe(change),
                });
                CloseRegistryDeleteKey();
                _status = RegistryMsg.IdRegistrySubtreeDeletionAcceptedF12Text(job.ShortId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryDeleteKeyProblem = RegistryMsg.DeletionNotAdmittedText(ErrorText.ForPeople(ex)); }
        }
    }

    private void CloseRegistryDeleteKey()
    {
        ++_registryDeleteKeyGeneration;
        CancelWork(_registryDeleteKeyStop);
        _registryDeleteKeyStop = null;
        _registryDeleteKey = null;
        _registryDeleteKeyEvidence = null;
        _registryDeleteKeyProblem = null;
        _registryDeleteKeyBusy = false;
        ClosePage(Page.RegistryDeleteKeyReview);
        _field.Set("");
    }

    private void DrawRegistryDeleteKey(TerminalFrame frame)
    {
        if (_registryDeleteKey is not { } draft) return;
        frame.PutTitle(RegistryMsg.DeleteKeyTitleText, FrameTone.Warning);
        PutRegistryView(frame, draft.Parent);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(LocalizedText Text, FrameTone Tone)>
        {
            (Fmt.Gap(RegistryMsg.ParentKeyLabelText, TerminalEvidence.Path(draft.Parent.Path)), FrameTone.Target),
            (Fmt.Gap(RegistryMsg.TargetKeyLabelText, TerminalEvidence.Path(draft.Parent.Path + "\\" + draft.Name)), FrameTone.Warning),
        };
        if (_registryDeleteKeyEvidence is { } evidence)
        {
            details.Add((Fmt.Gap(RegistryMsg.TreeScopeLabelText, RegistryKeyScope(evidence.Keys, evidence.Values, evidence.Bytes)), FrameTone.Default));
            details.Add((Fmt.Gap(RegistryMsg.LinksLabelText, RegistryMsg.NestedLinksText(evidence.Links)), FrameTone.Muted));
            details.Add((Fmt.Gap(RegistryMsg.SubtreeDigestLabelText, TerminalText.Code(evidence.Digest)), FrameTone.Default));
        }
        else details.Add((_registryDeleteKeyBusy ? RegistryMsg.ScanningBoundedSubtreeItsExactValuesText :
            RegistryMsg.NoCompleteSubtreeFingerprintAvailableText, FrameTone.Muted));
        details.Add(EmptyRow);
        details.Add((Fmt.Gap(RegistryMsg.ScopeLabelText, RegistryMsg.DeleteKeyScopeText), FrameTone.Warning));
        details.Add((Fmt.Gap(RegistryMsg.ConflictLabelText, RegistryMsg.DeleteKeyConflictText), FrameTone.Warning));
        details.Add((Fmt.Gap(RegistryMsg.PartialLabelText, RegistryMsg.DeleteKeyPartialText), FrameTone.Warning));
        details.Add((Fmt.Gap(RegistryMsg.OutcomeLabelText, RegistryMsg.DeleteKeyOutcomeText), FrameTone.Warning));
        DrawDetails(frame, details, 3, _height - 5);
        if (!_registryDeleteKeyBusy && _registryDeleteKeyEvidence is not null)
            PutField(frame, _height - 4, TypeWordLabel(TypedWord.Delete));
        else frame.Put(_height - 4, 0, RegistryMsg.ReviewUnavailableUntilWholeScopeCapturedText,
            tone: FrameTone.Muted);
        if (_registryDeleteKeyProblem is { } problem)
            frame.Put(_height - 3, 0, problem, limit: _width, tone: FrameTone.Warning);
        else if (!RegistryKeyDeleteCurrent(draft))
            frame.Put(_height - 3, 0, RegistryMsg.ListingFocusChangedCancelReviewAgainText, tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, TypeWordRule(TypedWord.Delete), limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 2, 0, RegistryMsg.UpDownPgUpPgDnScrollExactText(), tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, SessionMsg.KeepSubtreeKeysText(WordText(TypedWord.Delete)), tone: FrameTone.Accent);
    }
}
