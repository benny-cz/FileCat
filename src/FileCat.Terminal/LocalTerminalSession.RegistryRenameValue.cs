using System.ComponentModel;
using System.Security.Cryptography;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Platform.Windows;

namespace FileCat.Terminal;

/// <summary>Renames one captured HKCU value through the shared guarded Registry job.</summary>
internal sealed partial class LocalTerminalSession
{
    private sealed record RegistryValueRenameDraft(ListingModel Listing, Location Parent, int Generation,
        int FocusedStore, string SourceName, string TargetName);
    private RegistryValueRenameDraft? _registryRenameValue;
    private RegistryValueSnapshot? _registryRenameSnapshot;
    private string? _registryRenameDigest;
    private LocalizedText? _registryRenameProblem;
    private CancellationTokenSource? _registryRenameStop;
    private int _registryRenameGeneration;
    private bool _registryRenameBusy;

    private bool RegistryValueRenameCurrent(RegistryValueRenameDraft draft) =>
        !_disposed && !_exitWhenIdle && !_foregroundLost && RegistryHkcuWritable(draft.Parent) &&
        ReferenceEquals(Active, draft.Listing) && Active.Location == draft.Parent &&
        Active.Generation == draft.Generation && Active.State == ListingState.Complete &&
        !Active.IsRefreshing && Active.Issues.Count == 0 && Active.MarkedCount == 0 &&
        Active.FocusedStoreIndex == draft.FocusedStore && Active.TryGetFocused(out var entry) &&
        entry.Kind == EntryKind.RegistryValue && entry.Name == draft.SourceName;

    private void OpenRegistryRenameValue()
    {
        if (!RegistryHkcuWritable(Active.Location))
        { _status = RegistryMsg.RegistryValueRenameAvailableUnderHkcuText; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = RegistryMsg.WaitToRenameText(ReadAgainChord); return; }
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.RegistryValue)
        { _status = RegistryMsg.ClearMarksFocusExactlyOneHkcuValueBeforeText(); return; }
        CloseRegistryRenameValue();
        var draft = _registryRenameValue = new RegistryValueRenameDraft(Active, Active.Location!,
            Active.Generation, Active.FocusedStoreIndex, entry.Name, "");
        _field.Set("", 255);
        _registryRenameBusy = true;
        _page = Page.RegistryRenameValueName;
        int generation = ++_registryRenameGeneration;
        var stop = _registryRenameStop = new CancellationTokenSource();
        _ = CaptureRegistryRenameValueAsync(draft, generation, stop);
    }

    private async Task CaptureRegistryRenameValueAsync(RegistryValueRenameDraft draft, int generation,
        CancellationTokenSource stop)
    {
        (RegistryValueSnapshot Snapshot, string Digest)? captured = null;
        LocalizedText? problem = null;
        try
        {
            captured = await _io.RunOwned("registry:" + draft.Parent.Session, IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                using var key = WindowsRegistryProvider.Open(draft.Parent, writable: false);
                var value = RegistryRaw.Read(key, draft.SourceName, RegistryTerminalValueLimit);
                if (value.Data.Length != value.Length)
                    throw Fault.New<IOException>(RegistryMsg.ValueTooLargeText(RegistryValueWork.Rename, value.Length, RegistryTerminalValueLimit));
                ct.ThrowIfCancellationRequested();
                return (Snapshot: new RegistryValueSnapshot(value.Type, value.Data),
                    Digest: Convert.ToHexString(SHA256.HashData(value.Data)));
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
        var result = captured;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.RegistryRenameValueName) ||
                generation != _registryRenameGeneration || !ReferenceEquals(_registryRenameValue, draft))
            { stop.Dispose(); return; }
            _registryRenameSnapshot = result?.Snapshot;
            _registryRenameDigest = result?.Digest;
            _registryRenameProblem = problem ?? (result is null ? RegistryMsg.ValueCouldNotCapturedText : null);
            _registryRenameBusy = false;
            // The prompt starts from the current name, selected, as every rename prompt does (L-60): it started empty.
            if (result is not null && FieldOf(Page.RegistryRenameValueName) is { } field)
                SetRenameField(field, draft.SourceName, whole: true);
            if (ReferenceEquals(_registryRenameStop, stop)) _registryRenameStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, stop.Dispose)) stop.Dispose();
    }

    private static LocalizedText? RegistryRenameValueTargetProblem(Location parent, string source, string target)
    {
        if (source.Equals(target, StringComparison.OrdinalIgnoreCase))
            return RegistryMsg.DestinationNameSameValueChooseDifferentText;
        try
        {
            using var key = WindowsRegistryProvider.Open(parent, writable: false);
            return RegistryRaw.ReadIfPresent(key, target, RegistryRaw.PreviewLimit) is null ? null :
                RegistryMsg.ValueWithThisDestinationNameAlreadyText;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or
                                   InvalidOperationException or ArgumentException or System.Security.SecurityException)
        { return RegistryMsg.ParentOrDestinationNotCheckedText(ErrorText.ForPeople(ex)); }
    }

    private void RegistryRenameValueNameKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseRegistryRenameValue(); return; }
        if (_registryRenameBusy || _registryRenameSnapshot is null) return;
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            if (_registryRenameValue is not { } draft) return;
            if (!RegistryValueRenameCurrent(draft))
            { _registryRenameProblem = RegistryMsg.RegistryListingFocusChangedEscReadText(); return; }
            string target = FieldText;
            // An empty name is the key's (Default) value: a rename never makes one (L-60).
            _registryRenameProblem = (target.Length == 0
                    ? RegistryMsg.TypeNewNameEmptyNameWouldText
                    : null) ??
                RegistryNewValueNameProblem(target) ??
                RegistryRenameValueTargetProblem(draft.Parent, draft.SourceName, target);
            if (_registryRenameProblem is not null) return;
            _registryRenameValue = draft with { TargetName = target };
            _detailOffset = 0;
            _page = Page.RegistryRenameValueReview;
            return;
        }
        if (Edit(key, text)) _registryRenameProblem = null;
    }

    private void RegistryRenameValueReviewKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape") { _registryRenameProblem = null; _page = Page.RegistryRenameValueName; return; }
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
            if (_registryRenameValue is not { } draft || _registryRenameSnapshot is not { } snapshot) return;
            if (!RegistryValueRenameCurrent(draft))
            { _registryRenameProblem = RegistryMsg.RegistryListingFocusChangedEscReadText(); return; }
            _registryRenameProblem = RegistryNewValueNameProblem(draft.TargetName) ??
                RegistryRenameValueTargetProblem(draft.Parent, draft.SourceName, draft.TargetName);
            if (_registryRenameProblem is not null) return;
            var change = new RegistryChange(RegistryAction.RenameValue, draft.Parent, draft.SourceName,
                Expected: snapshot, TargetKey: draft.Parent, TargetName: draft.TargetName);
            try
            {
                var job = _jobs.Submit(new JobRequest
                {
                    Kind = JobKind.Registry, Registry = change, Destination = draft.Parent,
                    Description = RegistryChangeRunner.Describe(change),
                });
                CloseRegistryRenameValue();
                _status = RegistryMsg.IdRegistryValueRenameAcceptedF12Text(job.ShortId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryRenameProblem = RegistryMsg.RenameNotAdmittedText(ErrorText.ForPeople(ex)); }
        }
    }

    private void CloseRegistryRenameValue()
    {
        ++_registryRenameGeneration;
        CancelWork(_registryRenameStop);
        _registryRenameStop = null;
        _registryRenameValue = null;
        _registryRenameSnapshot = null;
        _registryRenameDigest = null;
        _registryRenameProblem = null;
        _registryRenameBusy = false;
        ClosePage(page => page is Page.RegistryRenameValueName or Page.RegistryRenameValueReview);
        _field.Set("");
    }

    private void DrawRegistryRenameValueName(TerminalFrame frame)
    {
        if (_registryRenameValue is not { } draft) return;
        frame.PutTitle(RegistryMsg.RenameValueTitleText);
        PutRegistryView(frame, draft.Parent);
        PutPathEnd(frame, 2, RegistryMsg.ParentLabelText, TerminalText.PathEvidence(draft.Parent.Path), FrameTone.Target);
        PutPathEnd(frame, 4, RegistryMsg.FromLabelText, TerminalText.PathEvidence(RegistryValueName(draft.SourceName)), FrameTone.Target);
        if (_registryRenameSnapshot is { } snapshot)
        {
            frame.Put(5, 0, Fmt.Gap(RegistryMsg.TypeLabelText, Dotted(TerminalText.Code(RegistryValueCodec.TypeName(snapshot.Type)),
                RegistryMsg.ExactBytesText(snapshot.Data.Length))), limit: _width, tone: FrameTone.Muted);
            PutField(frame, 7, RegistryMsg.NewNameFieldText);
            PutPathEnd(frame, 9, RegistryMsg.ToLabelText, TerminalText.PathEvidence(RegistryValueName(FieldText)), FrameTone.Target);
        }
        else frame.Put(6, 0, _registryRenameBusy ? RegistryMsg.CapturingNativeTypeExactBytesText :
            RegistryMsg.NoCompleteValueSnapshotAvailableText, tone: FrameTone.Muted);
        frame.Put(_height - 3, 0, _registryRenameProblem ??
            (RegistryValueRenameCurrent(draft) ? RegistryMsg.EnterChecksThatDestinationNameAbsentText() :
                FitKeys(_width, RegistryMsg.ListingFocusChangedCancelReadValue())), limit: _width,
            tone: _registryRenameProblem is null && RegistryValueRenameCurrent(draft) ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 1, 0, RegistryMsg.EnterReviewSourceDestinationEscKeepText(), tone: FrameTone.Accent);
    }

    private void DrawRegistryRenameValueReview(TerminalFrame frame)
    {
        if (_registryRenameValue is not { } draft || _registryRenameSnapshot is not { } snapshot) return;
        frame.PutTitle(RegistryMsg.ReviewValueRenameTitleText);
        PutRegistryView(frame, draft.Parent);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        string source = RegistryValueName(draft.SourceName);
        string target = RegistryValueName(draft.TargetName);
        var details = new List<(LocalizedText Text, FrameTone Tone)>
        {
            (Fmt.Gap(RegistryMsg.ParentKeyLabelText, TerminalEvidence.Path(draft.Parent.Path)), FrameTone.Target),
            (Fmt.Gap(RegistryMsg.SourceValueLabelText, TerminalEvidence.Path(draft.Parent.Path, '\\', source)), FrameTone.Warning),
            (Fmt.Gap(RegistryMsg.TargetValueLabelText, TerminalEvidence.Path(draft.Parent.Path, '\\', target)), FrameTone.Target),
            (Fmt.Gap(RegistryMsg.NativeTypeLabelText, RegistryMsg.TypePreservedText(RegistryValueCodec.TypeName(snapshot.Type))), FrameTone.Default),
            (RegistryExactBytes(snapshot.Data.Length, _registryRenameDigest), FrameTone.Default),
            EmptyRow,
            (Fmt.Gap(RegistryMsg.ScopeLabelText, RegistryMsg.RenameValueScopeText), FrameTone.Default),
            (Fmt.Gap(RegistryMsg.ConflictLabelText, RegistryMsg.RenameValueConflictText), FrameTone.Warning),
            (Fmt.Gap(RegistryMsg.PartialLabelText, RegistryMsg.RenameValuePartialText), FrameTone.Warning),
            (Fmt.Gap(RegistryMsg.OutcomeLabelText, RegistryMsg.RenameValueOutcomeText), FrameTone.Muted),
        };
        if (TerminalText.NeedsScalarEvidence(draft.SourceName))
            details.Insert(2, (Fmt.Gap(RegistryMsg.SourceScalarsLabelText, TerminalEvidence.Escaped(TerminalText.ScalarEvidence(draft.SourceName))), FrameTone.Muted));
        if (TerminalText.NeedsScalarEvidence(draft.TargetName))
            details.Insert(3, (Fmt.Gap(RegistryMsg.TargetScalarsLabelText, TerminalEvidence.Escaped(TerminalText.ScalarEvidence(draft.TargetName))), FrameTone.Muted));
        DrawDetails(frame, details, 3, _height - 3);
        if (_registryRenameProblem is { } problem)
            frame.Put(_height - 3, 0, problem, limit: _width, tone: FrameTone.Warning);
        else if (!RegistryValueRenameCurrent(draft))
            frame.Put(_height - 3, 0, RegistryMsg.ListingFocusChangedCancelReviewAgainText, tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, FitKeys(_width, RegistryMsg.YSubmitsThisRenameJobRechecks()), tone: FrameTone.Success);
        frame.Put(_height - 2, 0, RegistryMsg.UpDownPgUpPgDnScrollApprovalText(), tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, RegistryMsg.YRenameValueEscEditNameText(), tone: FrameTone.Accent);
    }
}
