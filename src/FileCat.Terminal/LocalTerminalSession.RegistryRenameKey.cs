using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Platform.Windows;

namespace FileCat.Terminal;

/// <summary>Renames one HKCU key only after a bounded subtree fingerprint is reviewed.</summary>
internal sealed partial class LocalTerminalSession
{
    private sealed record RegistryKeyRenameDraft(ListingModel Listing, Location Parent, int Generation,
        int FocusedStore, string SourceName, string TargetName);
    private sealed record RegistryKeyRenameEvidence(string Digest, int Keys, int Values, long Bytes, int Links);
    private RegistryKeyRenameDraft? _registryKeyRename;
    private RegistryKeyRenameEvidence? _registryKeyRenameEvidence;
    private LocalizedText? _registryKeyRenameProblem;
    private CancellationTokenSource? _registryKeyRenameStop;
    private int _registryKeyRenameGeneration;
    private bool _registryKeyRenameBusy;

    private bool RegistryKeyRenameCurrent(RegistryKeyRenameDraft draft) =>
        !_disposed && !_exitWhenIdle && !_foregroundLost && RegistryHkcuWritable(draft.Parent) &&
        ReferenceEquals(Active, draft.Listing) && Active.Location == draft.Parent &&
        Active.Generation == draft.Generation && Active.State == ListingState.Complete &&
        !Active.IsRefreshing && Active.Issues.Count == 0 && Active.MarkedCount == 0 &&
        Active.FocusedStoreIndex == draft.FocusedStore && Active.TryGetFocused(out var entry) &&
        entry.Kind == EntryKind.RegistryKey && entry.Name == draft.SourceName &&
        !entry.Has(EntryFlags.Link | EntryFlags.Unavailable);

    private void OpenRegistryRenameKey()
    {
        if (!RegistryHkcuWritable(Active.Location))
        { _status = RegistryMsg.RegistryKeyRenameAvailableUnderHkcuText; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = RegistryMsg.WaitToRenameText(ReadAgainChord); return; }
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) ||
            entry.Kind != EntryKind.RegistryKey || entry.Has(EntryFlags.Link | EntryFlags.Unavailable))
        { _status = RegistryMsg.ClearMarksFocusExactlyOneOrdinaryHkcuKeyText(); return; }
        CloseRegistryRenameKey();
        var draft = _registryKeyRename = new RegistryKeyRenameDraft(Active, Active.Location!,
            Active.Generation, Active.FocusedStoreIndex, entry.Name, "");
        _field.Set("", 255);
        _registryKeyRenameBusy = true;
        _page = Page.RegistryRenameKeyName;
        int generation = ++_registryKeyRenameGeneration;
        var stop = _registryKeyRenameStop = new CancellationTokenSource();
        _ = CaptureRegistryRenameKeyAsync(draft, generation, stop);
    }

    private async Task CaptureRegistryRenameKeyAsync(RegistryKeyRenameDraft draft, int generation,
        CancellationTokenSource stop)
    {
        RegistryKeyRenameEvidence? captured = null;
        LocalizedText? problem = null;
        try
        {
            captured = await _io.RunOwned("registry:" + draft.Parent.Session, IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                var source = draft.Parent.WithPath(draft.Parent.Path + "\\" + draft.SourceName);
                var scope = RegistryTree.Scan(source, ct);
                if (scope.Keys.Count == 0 || scope.Keys[0].IsLink)
                    throw Fault.New<NotSupportedException>(RegistryMsg.RegistryLinksCannotRenamedAsOrdinaryText);
                return new RegistryKeyRenameEvidence(RegistryTree.Digest(scope), scope.KeyCount,
                    scope.ValueCount, scope.DataBytes, scope.LinkCount);
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
        var result = captured;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.RegistryRenameKeyName) ||
                generation != _registryKeyRenameGeneration || !ReferenceEquals(_registryKeyRename, draft))
            { stop.Dispose(); return; }
            _registryKeyRenameEvidence = result;
            _registryKeyRenameProblem = problem ?? (result is null ? RegistryMsg.SubtreeCouldNotCapturedText : null);
            _registryKeyRenameBusy = false;
            // The prompt starts from the current name, selected, as every rename prompt does (L-60): it started empty.
            if (result is not null && FieldOf(Page.RegistryRenameKeyName) is { } field)
                SetRenameField(field, draft.SourceName, whole: true);
            if (ReferenceEquals(_registryKeyRenameStop, stop)) _registryKeyRenameStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, stop.Dispose)) stop.Dispose();
    }

    private static LocalizedText? RegistryRenameKeyTargetProblem(Location parent, string source, string target)
    {
        if (source.Equals(target, StringComparison.OrdinalIgnoreCase))
            return RegistryMsg.DestinationNameSameKeyChooseDifferentText;
        return RegistryCreateTargetProblem(parent, target);
    }

    private void RegistryRenameKeyNameKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseRegistryRenameKey(); return; }
        if (_registryKeyRenameBusy || _registryKeyRenameEvidence is null) return;
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            if (_registryKeyRename is not { } draft) return;
            if (!RegistryKeyRenameCurrent(draft))
            { _registryKeyRenameProblem = RegistryMsg.RegistryListingFocusChangedEscReadText(); return; }
            string target = FieldText;
            _registryKeyRenameProblem = RegistryCreateNameProblem(target) ??
                RegistryRenameKeyTargetProblem(draft.Parent, draft.SourceName, target);
            if (_registryKeyRenameProblem is not null) return;
            _registryKeyRename = draft with { TargetName = target };
            _detailOffset = 0;
            _page = Page.RegistryRenameKeyReview;
            return;
        }
        if (Edit(key, text)) _registryKeyRenameProblem = null;
    }

    private void RegistryRenameKeyReviewKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape") { _registryKeyRenameProblem = null; _page = Page.RegistryRenameKeyName; return; }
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
        if (key.Key != "Y" || !CanAccept) return;
        lock (_admission)
        {
            if (_registryKeyRename is not { } draft || _registryKeyRenameEvidence is not { } evidence) return;
            if (!RegistryKeyRenameCurrent(draft))
            { _registryKeyRenameProblem = RegistryMsg.RegistryListingFocusChangedEscReadText(); return; }
            _registryKeyRenameProblem = RegistryCreateNameProblem(draft.TargetName) ??
                RegistryRenameKeyTargetProblem(draft.Parent, draft.SourceName, draft.TargetName);
            if (_registryKeyRenameProblem is not null) return;
            var change = new RegistryChange(RegistryAction.RenameKey, draft.Parent, draft.SourceName,
                TargetName: draft.TargetName, TreeDigest: evidence.Digest);
            try
            {
                var job = _jobs.Submit(new JobRequest
                {
                    Kind = JobKind.Registry, Registry = change, Destination = draft.Parent,
                    Description = RegistryChangeRunner.Describe(change),
                });
                CloseRegistryRenameKey();
                _status = RegistryMsg.IdRegistryKeyRenameAcceptedF12Text(job.ShortId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryKeyRenameProblem = RegistryMsg.RenameNotAdmittedText(ErrorText.ForPeople(ex)); }
        }
    }

    private void CloseRegistryRenameKey()
    {
        ++_registryKeyRenameGeneration;
        CancelWork(_registryKeyRenameStop);
        _registryKeyRenameStop = null;
        _registryKeyRename = null;
        _registryKeyRenameEvidence = null;
        _registryKeyRenameProblem = null;
        _registryKeyRenameBusy = false;
        ClosePage(page => page is Page.RegistryRenameKeyName or Page.RegistryRenameKeyReview);
        _field.Set("");
    }

    private void DrawRegistryRenameKeyName(TerminalFrame frame)
    {
        if (_registryKeyRename is not { } draft) return;
        frame.PutTitle(RegistryMsg.RenameKeyTitleText);
        PutRegistryView(frame, draft.Parent);
        PutPathEnd(frame, 2, RegistryMsg.ParentLabelText, TerminalText.PathEvidence(draft.Parent.Path), FrameTone.Target);
        PutPathEnd(frame, 4, RegistryMsg.FromLabelText, TerminalText.NameEvidence(draft.SourceName), FrameTone.Warning);
        if (_registryKeyRenameEvidence is { } evidence)
        {
            frame.Put(5, 0, Fmt.Gap(RegistryMsg.TreeLabelText, RegistryKeyScope(evidence.Keys, evidence.Values, evidence.Bytes)), limit: _width, tone: FrameTone.Muted);
            PutField(frame, 7, RegistryMsg.NewKeyNameFieldText);
            if (FieldText.Length > 0) PutPathEnd(frame, 9, RegistryMsg.ToLabelText, TerminalText.PathEvidence(FieldText), FrameTone.Target);
        }
        else frame.Put(6, 0, _registryKeyRenameBusy ? RegistryMsg.ScanningBoundedSubtreeItsExactValuesText :
            RegistryMsg.NoCompleteSubtreeFingerprintAvailableText, tone: FrameTone.Muted);
        frame.Put(_height - 3, 0, _registryKeyRenameProblem ??
            (RegistryKeyRenameCurrent(draft) ? RegistryMsg.EnterChecksThatNewKeyNameText() :
                RegistryMsg.ListingFocusChangedCancelReadKeyText), limit: _width,
            tone: _registryKeyRenameProblem is null && RegistryKeyRenameCurrent(draft) ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 1, 0, RegistryMsg.EnterReviewWholeKeySubtreeEscText(), tone: FrameTone.Accent);
    }

    private void DrawRegistryRenameKeyReview(TerminalFrame frame)
    {
        if (_registryKeyRename is not { } draft || _registryKeyRenameEvidence is not { } evidence) return;
        frame.PutTitle(RegistryMsg.ReviewKeyRenameTitleText);
        PutRegistryView(frame, draft.Parent);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(LocalizedText Text, FrameTone Tone)>
        {
            (Fmt.Gap(RegistryMsg.ParentKeyLabelText, TerminalEvidence.Path(draft.Parent.Path)), FrameTone.Target),
            (Fmt.Gap(RegistryMsg.SourceKeyLabelText, TerminalEvidence.Path(draft.Parent.Path + "\\" + draft.SourceName)), FrameTone.Warning),
            (Fmt.Gap(RegistryMsg.TargetKeyLabelText, TerminalEvidence.Path(draft.Parent.Path + "\\" + draft.TargetName)), FrameTone.Target),
            (Fmt.Gap(RegistryMsg.TreeScopeLabelText, RegistryKeyScope(evidence.Keys, evidence.Values, evidence.Bytes)), FrameTone.Default),
            (Fmt.Gap(RegistryMsg.LinksLabelText, RegistryMsg.NestedLinksText(evidence.Links)), FrameTone.Muted),
            (Fmt.Gap(RegistryMsg.SubtreeDigestLabelText, TerminalText.Code(evidence.Digest)), FrameTone.Default),
            EmptyRow,
            (Fmt.Gap(RegistryMsg.ScopeLabelText, RegistryMsg.RenameKeyScopeText), FrameTone.Default),
            (Fmt.Gap(RegistryMsg.ConflictLabelText, RegistryMsg.RenameKeyConflictText), FrameTone.Warning),
            (Fmt.Gap(RegistryMsg.OutcomeLabelText, RegistryMsg.RenameKeyOutcomeText), FrameTone.Muted),
        };
        if (TerminalText.NeedsScalarEvidence(draft.SourceName))
            details.Insert(2, (Fmt.Gap(RegistryMsg.SourceScalarsLabelText, TerminalEvidence.Escaped(TerminalText.ScalarEvidence(draft.SourceName))), FrameTone.Muted));
        if (TerminalText.NeedsScalarEvidence(draft.TargetName))
            details.Insert(3, (Fmt.Gap(RegistryMsg.TargetScalarsLabelText, TerminalEvidence.Escaped(TerminalText.ScalarEvidence(draft.TargetName))), FrameTone.Muted));
        DrawDetails(frame, details, 3, _height - 3);
        if (_registryKeyRenameProblem is { } problem)
            frame.Put(_height - 3, 0, problem, limit: _width, tone: FrameTone.Warning);
        else if (!RegistryKeyRenameCurrent(draft))
            frame.Put(_height - 3, 0, RegistryMsg.ListingFocusChangedCancelReviewAgainText, tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, FitKeys(_width, RegistryMsg.YSubmitsThisKeyRenameJob()), tone: FrameTone.Success);
        frame.Put(_height - 2, 0, RegistryMsg.UpDownPgUpPgDnScrollApprovalText(), tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, RegistryMsg.YRenameKeyEscEditNameText(), tone: FrameTone.Accent);
    }
}
