using System.ComponentModel;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Platform.Windows;

namespace FileCat.Terminal;

/// <summary>Copies one fingerprinted Registry subtree to the other panel's HKCU key.</summary>
internal sealed partial class LocalTerminalSession
{
    private sealed record RegistryKeyCopyDraft(ListingModel SourceListing, ListingModel TargetListing,
        Location SourceParent, Location TargetParent, int SourceGeneration, int TargetGeneration,
        int FocusedStore, string Name);
    private sealed record RegistryKeyCopyEvidence(string Digest, int Keys, int Values, long Bytes);
    private RegistryKeyCopyDraft? _registryCopyKey;
    private RegistryKeyCopyEvidence? _registryCopyKeyEvidence;
    private LocalizedText? _registryCopyKeyProblem;
    private CancellationTokenSource? _registryCopyKeyStop;
    private int _registryCopyKeyGeneration;
    private bool _registryCopyKeyBusy;

    private bool RegistryKeyCopyCurrent(RegistryKeyCopyDraft draft) =>
        !_disposed && !_exitWhenIdle && !_foregroundLost && RegistryHkcuWritable(draft.TargetParent) &&
        ReferenceEquals(Active, draft.SourceListing) && Active.Location == draft.SourceParent &&
        Active.Generation == draft.SourceGeneration && Active.State == ListingState.Complete &&
        !Active.IsRefreshing && Active.Issues.Count == 0 && Active.MarkedCount == 0 &&
        Active.FocusedStoreIndex == draft.FocusedStore && Active.TryGetFocused(out var entry) &&
        entry.Kind == EntryKind.RegistryKey && entry.Name == draft.Name &&
        !entry.Has(EntryFlags.Link | EntryFlags.Unavailable) &&
        ReferenceEquals(Target, draft.TargetListing) && Target.Location == draft.TargetParent &&
        Target.Generation == draft.TargetGeneration && Target.State == ListingState.Complete &&
        !Target.IsRefreshing && Target.Issues.Count == 0;

    private static bool RegistryTargetWithinSource(Location sourceParent, string name, Location targetParent)
        => RegistryChangeRunner.CopyTargetWithinSource(sourceParent, name, targetParent);

    private void OpenRegistryCopyKey()
    {
        if (Active.Location is not { Scheme: Schemes.Registry } source ||
            !RegistryHkcuWritable(Target.Location))
        { _status = RegistryMsg.F5RegistryCopyNeedsRegistrySourceText(); return; }
        if (RegistryAliases.IsAliasPath(source.Path))
        { _status = RegistryMsg.MergedRegistryAliasSourcesNeedExplicitText; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0 ||
            Target.State != ListingState.Complete || Target.IsRefreshing || Target.Issues.Count != 0)
        { _status = RegistryMsg.WaitCompleteSourceTargetRegistryListingsText(); return; }
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) ||
            entry.Kind != EntryKind.RegistryKey || entry.Has(EntryFlags.Link | EntryFlags.Unavailable))
        { _status = RegistryMsg.ClearMarksFocusExactlyOneOrdinaryText(); return; }
        if (RegistryTargetWithinSource(source, entry.Name, Target.Location!))
        { _status = RegistryMsg.TargetInsideSourceSubtreeChooseSeparateText; return; }
        CloseRegistryCopyKey();
        var draft = _registryCopyKey = new RegistryKeyCopyDraft(Active, Target, source, Target.Location!,
            Active.Generation, Target.Generation, Active.FocusedStoreIndex, entry.Name);
        _detailOffset = 0;
        _registryCopyKeyBusy = true;
        _page = Page.RegistryCopyKeyReview;
        int generation = ++_registryCopyKeyGeneration;
        var stop = _registryCopyKeyStop = new CancellationTokenSource();
        _ = CaptureRegistryCopyKeyAsync(draft, generation, stop);
    }

    private async Task CaptureRegistryCopyKeyAsync(RegistryKeyCopyDraft draft, int generation,
        CancellationTokenSource stop)
    {
        RegistryKeyCopyEvidence? captured = null;
        LocalizedText? problem = null;
        try
        {
            captured = await _io.RunOwned("registry:" + draft.SourceParent.Session, IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                var source = draft.SourceParent.WithPath(draft.SourceParent.Path + "\\" + draft.Name);
                var scope = RegistryTree.Scan(source, ct);
                if (scope.LinkCount != 0)
                    throw Fault.New<NotSupportedException>(RegistryMsg.ThisSubtreeContainsRegistryLinksF5Text());
                return new RegistryKeyCopyEvidence(RegistryTree.Digest(scope), scope.KeyCount,
                    scope.ValueCount, scope.DataBytes);
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
        var result = captured;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.RegistryCopyKeyReview) ||
                generation != _registryCopyKeyGeneration || !ReferenceEquals(_registryCopyKey, draft))
            { stop.Dispose(); return; }
            _registryCopyKeyEvidence = result;
            _registryCopyKeyProblem = problem ?? (result is null ? RegistryMsg.SourceSubtreeCouldNotCapturedText :
                RegistryCopyKeyTargetProblem(draft));
            _registryCopyKeyBusy = false;
            if (ReferenceEquals(_registryCopyKeyStop, stop)) _registryCopyKeyStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, stop.Dispose)) stop.Dispose();
    }

    private static LocalizedText? RegistryCopyKeyTargetProblem(RegistryKeyCopyDraft draft)
    {
        if (RegistryTargetWithinSource(draft.SourceParent, draft.Name, draft.TargetParent))
            return RegistryMsg.TargetInsideSourceSubtreeChooseAnotherText;
        try
        {
            using var target = WindowsRegistryProvider.Open(draft.TargetParent, writable: false);
            return RegistryRaw.SubKeyExists(target, draft.Name) ?
                RegistryMsg.AKeyWithThisNameExistsText() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or
                                   InvalidOperationException or ArgumentException or System.Security.SecurityException)
        { return RegistryMsg.TargetKeyNotCheckedText(ErrorText.ForPeople(ex)); }
    }

    private void RegistryCopyKeyReviewKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape") { CloseRegistryCopyKey(); return; }
        int step = DetailStep(_height - 7);
        switch (key.Key)
        {
            case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); return;
            case "Down": _detailOffset++; return;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - step); return;
            case "PageDown": _detailOffset += step; return;
            case "Home": _detailOffset = 0; return;
            case "End": _detailOffset = int.MaxValue; return;
        }
        if (key.Key != "Y") return;
        if (!CanAccept) { _sizeBlockedApproval = true; return; }
        lock (_admission)
        {
            if (_registryCopyKey is not { } draft || _registryCopyKeyEvidence is not { } evidence ||
                _registryCopyKeyBusy) return;
            if (!RegistryKeyCopyCurrent(draft))
            { _registryCopyKeyProblem = RegistryMsg.SourceTargetListingChangedEscReadText(); return; }
            _registryCopyKeyProblem = RegistryCopyKeyTargetProblem(draft);
            if (_registryCopyKeyProblem is not null) return;
            var change = new RegistryChange(RegistryAction.CopyKey, draft.SourceParent, draft.Name,
                TargetKey: draft.TargetParent, TargetName: draft.Name, TreeDigest: evidence.Digest);
            try
            {
                var job = _jobs.Submit(new JobRequest
                {
                    Kind = JobKind.Registry, Registry = change, Destination = draft.TargetParent,
                    Description = RegistryChangeRunner.Describe(change),
                });
                CloseRegistryCopyKey();
                _status = RegistryMsg.IdRegistrySubtreeCopyAcceptedF12Text(job.ShortId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryCopyKeyProblem = RegistryMsg.CopyNotAdmittedText(ErrorText.ForPeople(ex)); }
        }
    }

    private void CloseRegistryCopyKey()
    {
        ++_registryCopyKeyGeneration;
        CancelWork(_registryCopyKeyStop);
        _registryCopyKeyStop = null;
        _registryCopyKey = null;
        _registryCopyKeyEvidence = null;
        _registryCopyKeyProblem = null;
        _registryCopyKeyBusy = false;
        ClosePage(Page.RegistryCopyKeyReview);
    }

    private void DrawRegistryCopyKeyReview(TerminalFrame frame)
    {
        if (_registryCopyKey is not { } draft) return;
        frame.PutTitle(RegistryMsg.CopyKeyTitleText);
        PutRegistryViews(frame, draft.SourceParent, draft.TargetParent);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(LocalizedText Text, FrameTone Tone)>
        {
            (Fmt.Gap(RegistryMsg.SourceKeyLabelText, TerminalEvidence.Path(draft.SourceParent.Path + "\\" + draft.Name)), FrameTone.Warning),
            (Fmt.Gap(RegistryMsg.TargetKeyLabelText, TerminalEvidence.Path(draft.TargetParent.Path + "\\" + draft.Name)), FrameTone.Target),
        };
        if (_registryCopyKeyEvidence is { } evidence)
        {
            details.Add((Fmt.Gap(RegistryMsg.TreeScopeLabelText, RegistryKeyScope(evidence.Keys, evidence.Values, evidence.Bytes)), FrameTone.Default));
            details.Add((Fmt.Gap(RegistryMsg.SubtreeDigestLabelText, TerminalText.Code(evidence.Digest)), FrameTone.Default));
        }
        else details.Add((_registryCopyKeyBusy ? RegistryMsg.ScanningBoundedSourceTreeExactValuesText :
            RegistryMsg.NoCompleteSourceSubtreeFingerprintAvailableText, FrameTone.Muted));
        details.Add(EmptyRow);
        details.Add((Fmt.Gap(RegistryMsg.ScopeLabelText, RegistryMsg.CopyKeyScopeText), FrameTone.Default));
        details.Add((Fmt.Gap(RegistryMsg.LinksLabelText, RegistryMsg.CopyKeyLinksText), FrameTone.Muted));
        details.Add((Fmt.Gap(RegistryMsg.ConflictLabelText, RegistryMsg.CopyConflictText), FrameTone.Warning));
        details.Add((Fmt.Gap(RegistryMsg.PartialLabelText, RegistryMsg.CopyKeyPartialText), FrameTone.Warning));
        details.Add((Fmt.Gap(RegistryMsg.OutcomeLabelText, RegistryMsg.CopyKeyOutcomeText), FrameTone.Muted));
        DrawDetails(frame, details, 3, _height - 3);
        if (_registryCopyKeyProblem is { } problem)
            frame.Put(_height - 3, 0, problem, limit: _width, tone: FrameTone.Warning);
        else if (!RegistryKeyCopyCurrent(draft))
            frame.Put(_height - 3, 0, RegistryMsg.SourceTargetChangedCancelReviewAgainText, tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, RegistryMsg.YSubmitsThisCopyJobRechecksText(), tone: FrameTone.Success);
        frame.Put(_height - 2, 0, RegistryMsg.UpDownPgUpPgDnScrollApprovalText(), tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, RegistryMsg.YCopyKeyToTargetEscText(), tone: FrameTone.Accent);
    }
}
