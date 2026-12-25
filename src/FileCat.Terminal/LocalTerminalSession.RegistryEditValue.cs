using System.Security.Cryptography;
using System.Text;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Platform.Windows;

namespace FileCat.Terminal;

/// <summary>Edits one HKCU value after capturing its native type and exact previous bytes.</summary>
internal sealed partial class LocalTerminalSession
{
    private const int RegistryTerminalEditLimit = 4096;
    private sealed record RegistryValueEditDraft(ListingModel Listing, Location Parent, int Generation,
        int FocusedStore, string Name);
    private RegistryValueEditDraft? _registryEditValue;
    private RegistryValueSnapshot? _registryEditPrevious;
    private RegistryValueSnapshot? _registryEditDesired;
    private string? _registryEditOldDigest;
    /// <summary>The captured value's data as the edit field first held it, for the review's OLD line (M-63).</summary>
    private string? _registryEditOldInput;
    private string? _registryEditNewDigest;
    private LocalizedText? _registryEditProblem;
    private CancellationTokenSource? _registryEditStop;
    private int _registryEditGeneration;
    private bool _registryEditBusy;
    private bool _registryEditRaw;

    private bool RegistryValueEditCurrent(RegistryValueEditDraft draft) =>
        !_disposed && !_exitWhenIdle && !_foregroundLost && RegistryHkcuWritable(draft.Parent) &&
        ReferenceEquals(Active, draft.Listing) && Active.Location == draft.Parent &&
        Active.Generation == draft.Generation && Active.State == ListingState.Complete &&
        !Active.IsRefreshing && Active.Issues.Count == 0 && Active.MarkedCount == 0 &&
        Active.FocusedStoreIndex == draft.FocusedStore && Active.TryGetFocused(out var entry) &&
        entry.Kind == EntryKind.RegistryValue && entry.Name == draft.Name;

    private void OpenRegistryEditValue()
    {
        if (!RegistryHkcuWritable(Active.Location))
        { _status = RegistryMsg.RegistryValueEditingAvailableUnderHkcuText; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = RegistryMsg.WaitToEditText(ReadAgainChord); return; }
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.RegistryValue)
        { _status = RegistryMsg.ClearMarksFocusExactlyOneHkcuValueText(); return; }
        CloseRegistryEditValue();
        var draft = _registryEditValue = new RegistryValueEditDraft(Active, Active.Location!,
            Active.Generation, Active.FocusedStoreIndex, entry.Name);
        _field.Set("", 1024);
        _registryEditBusy = true;
        _page = Page.RegistryEditValueData;
        int generation = ++_registryEditGeneration;
        var stop = _registryEditStop = new CancellationTokenSource();
        _ = CaptureRegistryEditValueAsync(draft, generation, stop);
    }

    private async Task CaptureRegistryEditValueAsync(RegistryValueEditDraft draft, int generation,
        CancellationTokenSource stop)
    {
        (RegistryValueSnapshot Snapshot, string Digest, string Input, bool Raw)? captured = null;
        LocalizedText? problem = null;
        try
        {
            captured = await _io.RunOwned("registry:" + draft.Parent.Session, IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                using var key = WindowsRegistryProvider.Open(draft.Parent, writable: false);
                var value = RegistryRaw.Read(key, draft.Name, RegistryTerminalEditLimit);
                if (value.Data.Length != value.Length)
                    throw Fault.New<IOException>(RegistryMsg.ValueTooLargeText(RegistryValueWork.Edit, value.Length, RegistryTerminalEditLimit));
                string input = RegistryValueCodec.Format(value, out bool raw);
                if (value.Type == 7 || input.Any(char.IsControl) || input.Length > 1024)
                { raw = true; input = Convert.ToHexString(value.Data); }
                if (input.Length > 1024)
                    throw Fault.New<IOException>(RegistryMsg.ThisValueNeedsMoreThanLimitText(1_024));
                ct.ThrowIfCancellationRequested();
                return (Snapshot: new RegistryValueSnapshot(value.Type, value.Data),
                    Digest: Convert.ToHexString(SHA256.HashData(value.Data)), Input: input, Raw: raw);
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
        var result = captured;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.RegistryEditValueData) ||
                generation != _registryEditGeneration || !ReferenceEquals(_registryEditValue, draft))
            { stop.Dispose(); return; }
            _registryEditPrevious = result?.Snapshot;
            _registryEditOldDigest = result?.Digest;
            _registryEditOldInput = result?.Input;
            _registryEditRaw = result?.Raw ?? false;
            if (result is { } ready) _field.Set(ready.Input, 1024);
            _registryEditProblem = problem ?? (result is null ? RegistryMsg.ValueCouldNotCapturedText : null);
            _registryEditBusy = false;
            if (ReferenceEquals(_registryEditStop, stop)) _registryEditStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, stop.Dispose)) stop.Dispose();
    }

    private void RegistryEditValueDataKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseRegistryEditValue(); return; }
        if (_registryEditBusy || _registryEditPrevious is not { } previous) return;
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            if (_registryEditValue is not { } draft) return;
            if (!RegistryValueEditCurrent(draft))
            { _registryEditProblem = RegistryMsg.RegistryListingFocusChangedEscReadText(); return; }
            if (!RegistryValueCodec.TryParse(previous.Type, FieldText, _registryEditRaw, out var bytes, out var error))
            { _registryEditProblem = error; return; }
            if (!_registryEditRaw && previous.Type is 1 or 2 &&
                !string.Equals(Encoding.Unicode.GetString(bytes.AsSpan(0, bytes.Length - 2)),
                    FieldText, StringComparison.Ordinal))
            { _registryEditProblem = RegistryMsg.TextContainsInvalidUnicodeCharacterCannotText; return; }
            if (previous.Data.AsSpan().SequenceEqual(bytes))
            { _registryEditProblem = RegistryMsg.TypeBytesUnchangedEditDataPressText(); return; }
            _registryEditDesired = new RegistryValueSnapshot(previous.Type, bytes);
            _registryEditNewDigest = Convert.ToHexString(SHA256.HashData(bytes));
            _registryEditProblem = null;
            _detailOffset = 0;
            _page = Page.RegistryEditValueReview;
            return;
        }
        if (Edit(key, text)) _registryEditProblem = null;
    }

    private void RegistryEditValueReviewKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape") { _registryEditProblem = null; _page = Page.RegistryEditValueData; return; }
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
            if (_registryEditValue is not { } draft || _registryEditPrevious is not { } previous ||
                _registryEditDesired is not { } desired) return;
            if (!RegistryValueEditCurrent(draft))
            { _registryEditProblem = RegistryMsg.RegistryListingFocusChangedEscReadText(); return; }
            var change = new RegistryChange(RegistryAction.SetValue, draft.Parent, draft.Name,
                Expected: previous, Desired: desired);
            try
            {
                var job = _jobs.Submit(new JobRequest
                {
                    Kind = JobKind.Registry, Registry = change, Destination = draft.Parent,
                    Description = RegistryChangeRunner.Describe(change),
                });
                CloseRegistryEditValue();
                _status = RegistryMsg.IdRegistryValueEditAcceptedF12Text(job.ShortId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryEditProblem = RegistryMsg.EditNotAdmittedText(ErrorText.ForPeople(ex)); }
        }
    }

    private void CloseRegistryEditValue()
    {
        ++_registryEditGeneration;
        CancelWork(_registryEditStop);
        _registryEditStop = null;
        _registryEditValue = null;
        _registryEditPrevious = null;
        _registryEditDesired = null;
        _registryEditOldDigest = null;
        _registryEditOldInput = null;
        _registryEditNewDigest = null;
        _registryEditProblem = null;
        _registryEditBusy = false;
        _registryEditRaw = false;
        ClosePage(page => page is Page.RegistryEditValueData or Page.RegistryEditValueReview);
        _field.Set("");
    }

    private void DrawRegistryEditValueData(TerminalFrame frame)
    {
        if (_registryEditValue is not { } draft) return;
        frame.PutTitle(RegistryMsg.EditValueTitleText);
        PutRegistryView(frame, draft.Parent);
        PutPathEnd(frame, 2, RegistryMsg.ParentLabelText, TerminalText.PathEvidence(draft.Parent.Path), FrameTone.Target);
        string name = RegistryValueName(draft.Name);
        PutPathEnd(frame, 3, RegistryMsg.ValueLabelText, TerminalText.NameEvidence(name), FrameTone.Target);
        if (_registryEditPrevious is { } previous)
        {
            frame.Put(5, 0, Fmt.Gap(RegistryMsg.TypeLabelText, Dotted(TerminalText.Code(RegistryValueCodec.TypeName(previous.Type)),
                _registryEditRaw ? RegistryMsg.RawHexBytesText : RegistryMsg.TypedDataText)), tone: FrameTone.Target);
            frame.Put(6, 0, _registryEditRaw ? RegistryMsg.HexBytePairsSpacesAllowedNativeText :
                FitKeys(_width, RegistryMsg.OneLineTextUnsignedNumberNative()), tone: FrameTone.Muted);
            PutField(frame, 8, _registryEditRaw ? RegistryMsg.HexBytesFieldText : RegistryMsg.NewDataFieldText);
            frame.Put(10, 0, Fmt.Gap(RegistryMsg.CurrentLabelText, RegistryData(previous.Data.Length, _registryEditOldDigest)),
                limit: _width, tone: FrameTone.Muted);
        }
        else frame.Put(6, 0, _registryEditBusy ? RegistryMsg.CapturingNativeTypeExactCurrentBytesText :
            RegistryMsg.NoCompleteValueSnapshotAvailableText, tone: FrameTone.Muted);
        frame.Put(_height - 3, 0, _registryEditProblem ??
            (RegistryValueEditCurrent(draft) ? RegistryMsg.EnterPreparesSeparateOldNewByteText() :
                FitKeys(_width, RegistryMsg.ListingFocusChangedCancelReadValue())), limit: _width,
            tone: _registryEditProblem is null && RegistryValueEditCurrent(draft) ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 1, 0, RegistryMsg.EnterReviewExactChangeEscKeepText(), tone: FrameTone.Accent);
    }

    [return: Technical]
    private static string SpacedHex(byte[] data) =>
        string.Join(' ', data.Select(value => value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));

    private void DrawRegistryEditValueReview(TerminalFrame frame)
    {
        if (_registryEditValue is not { } draft || _registryEditPrevious is not { } previous ||
            _registryEditDesired is not { } desired) return;
        frame.PutTitle(RegistryMsg.ReviewEditTitleText);
        PutRegistryView(frame, draft.Parent);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        string name = RegistryValueName(draft.Name);
        // The old data beside the new, so they can be compared before Y, not only their digests (M-63): a raw value as its
        // bytes on both sides, text and numbers as the field shows them.
        var (oldData, newData) = _registryEditRaw
            ? (Fmt.Gap(RegistryMsg.OldBytesLabelText, TerminalText.Code(SpacedHex(previous.Data))),
                Fmt.Gap(RegistryMsg.NewBytesLabelText, TerminalText.Code(SpacedHex(desired.Data))))
            : (Fmt.Gap(RegistryMsg.OldDataLabelText, TerminalEvidence.OutsideText(_registryEditOldInput ?? "")),
                Fmt.Gap(RegistryMsg.NewDataLabelText, TerminalEvidence.OutsideText(FieldText)));
        int column = ValueColumn(RegistryMsg.BeforeLabelText, RegistryMsg.AfterLabelText);
        var details = new List<(TextSegments Text, FrameTone Tone)>
        {
            Fact(RegistryMsg.ParentKeyLabelText, TerminalEvidence.Path(draft.Parent.Path), FrameTone.Target),
            Fact(RegistryMsg.ValueNameLabelText, TerminalEvidence.Name(name), FrameTone.Target),
            Fact(RegistryMsg.TargetValueLabelText, TerminalEvidence.Path(draft.Parent.Path, '\\', name), FrameTone.Target),
            Fact(RegistryMsg.NativeTypeLabelText, RegistryMsg.TypePreservedText(RegistryValueCodec.TypeName(previous.Type)), FrameTone.Default),
            Side(RegistryMsg.BeforeLabelText, RegistryData(previous.Data.Length, _registryEditOldDigest), FrameTone.Warning),
            Side(RegistryMsg.AfterLabelText, RegistryData(desired.Data.Length, _registryEditNewDigest), FrameTone.Success),
            (oldData.ToSegments(), FrameTone.Warning),
            (newData.ToSegments(), FrameTone.Default),
            (EmptyRow.Text.ToSegments(), EmptyRow.Tone),
            Fact(RegistryMsg.ScopeLabelText, RegistryMsg.EditScopeText, FrameTone.Default),
            Fact(RegistryMsg.ConflictLabelText, RegistryMsg.EditConflictText, FrameTone.Warning),
            Fact(RegistryMsg.OutcomeLabelText, RegistryMsg.EditOutcomeText, FrameTone.Muted),
        };
        if (TerminalText.NeedsScalarEvidence(draft.Name))
            details.Insert(3, Fact(RegistryMsg.NameScalarsLabelText, TerminalEvidence.Escaped(TerminalText.ScalarEvidence(draft.Name)), FrameTone.Muted));
        DrawDetails(frame, details, 3, _height - 3);
        if (_registryEditProblem is { } problem)
            frame.Put(_height - 3, 0, problem, limit: _width, tone: FrameTone.Warning);
        else if (!RegistryValueEditCurrent(draft))
            frame.Put(_height - 3, 0, RegistryMsg.ListingFocusChangedCancelReviewAgainText, tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, RegistryMsg.YSubmitsThisEditJobRechecksText(), tone: FrameTone.Success);
        frame.Put(_height - 2, 0, RegistryMsg.UpDownPgUpPgDnScrollApprovalText(), tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, RegistryMsg.YApplyValueEditEscEditText(), tone: FrameTone.Accent);

        static (TextSegments, FrameTone) Fact(LocalizedText label, LocalizedText value, FrameTone tone) => (Fmt.Gap(label, value).ToSegments(), tone);
        // The two digests stand below one another.
        (TextSegments, FrameTone) Side(LocalizedText label, LocalizedText value, FrameTone tone) =>
            (HintRow.SideBySide(column - TerminalText.Width(label), [label, value]), tone);
    }
}
