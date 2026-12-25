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

/// <summary>One HKCU value captured by exact type and bytes, then deleted only if still identical.</summary>
internal sealed partial class LocalTerminalSession
{
    private const int RegistryTerminalValueLimit = 4 * 1024 * 1024;
    private sealed record RegistryValueDeleteDraft(ListingModel Listing, Location Parent, int Generation,
        int FocusedStore, string Name);
    private RegistryValueDeleteDraft? _registryDeleteValue;
    private RegistryValueSnapshot? _registryDeleteSnapshot;
    private string? _registryDeleteDigest;
    private LocalizedText? _registryDeleteProblem;
    private CancellationTokenSource? _registryDeleteStop;
    private int _registryDeleteGeneration;
    private bool _registryDeleteBusy;

    private bool RegistryValueDeleteCurrent(RegistryValueDeleteDraft draft) =>
        !_disposed && !_exitWhenIdle && !_foregroundLost && RegistryHkcuWritable(draft.Parent) &&
        ReferenceEquals(Active, draft.Listing) && Active.Location == draft.Parent &&
        Active.Generation == draft.Generation && Active.State == ListingState.Complete &&
        !Active.IsRefreshing && Active.Issues.Count == 0 && Active.MarkedCount == 0 &&
        Active.FocusedStoreIndex == draft.FocusedStore && Active.TryGetFocused(out var entry) &&
        entry.Kind == EntryKind.RegistryValue && entry.Name == draft.Name;

    private void OpenRegistryDeleteValue()
    {
        if (!RegistryHkcuWritable(Active.Location))
        { _status = RegistryMsg.RegistryValueDeletionAvailableUnderHkcuText; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = RegistryMsg.WaitToDeleteText(ReadAgainChord); return; }
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.RegistryValue)
        { _status = RegistryMsg.ClearMarksFocusExactlyOneHkcuText(); return; }
        CloseRegistryDeleteValue();
        var draft = _registryDeleteValue = new RegistryValueDeleteDraft(Active, Active.Location!,
            Active.Generation, Active.FocusedStoreIndex, entry.Name);
        _field.Set("", 16);
        _detailOffset = 0;
        _registryDeleteBusy = true;
        _page = Page.RegistryDeleteValueReview;
        int generation = ++_registryDeleteGeneration;
        var stop = _registryDeleteStop = new CancellationTokenSource();
        _ = CaptureRegistryDeleteValueAsync(draft, generation, stop);
    }

    private async Task CaptureRegistryDeleteValueAsync(RegistryValueDeleteDraft draft, int generation,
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
                var value = RegistryRaw.Read(key, draft.Name, RegistryTerminalValueLimit);
                if (value.Data.Length != value.Length)
                    throw Fault.New<IOException>(RegistryMsg.ValueTooLargeText(RegistryValueWork.Review, value.Length, RegistryTerminalValueLimit));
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
            if (_disposed || !IsLive(Page.RegistryDeleteValueReview) ||
                generation != _registryDeleteGeneration || !ReferenceEquals(_registryDeleteValue, draft))
            { stop.Dispose(); return; }
            _registryDeleteSnapshot = result?.Snapshot;
            _registryDeleteDigest = result?.Digest;
            _registryDeleteProblem = problem ?? (result is null ? RegistryMsg.ValueCouldNotCapturedText : null);
            _registryDeleteBusy = false;
            if (ReferenceEquals(_registryDeleteStop, stop)) _registryDeleteStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, stop.Dispose)) stop.Dispose();
    }

    private void RegistryDeleteValueKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseRegistryDeleteValue(); return; }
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
                case "Enter": SubmitRegistryDeleteValue(); return;
            }
        }
        if (_registryDeleteBusy || _registryDeleteSnapshot is null) return;
        if (Edit(key, text)) _registryDeleteProblem = null;
    }

    private void SubmitRegistryDeleteValue()
    {
        if (!CanAccept) { _sizeBlockedApproval = true; return; }
        lock (_admission)
        {
            if (_registryDeleteValue is not { } draft || _registryDeleteSnapshot is not { } snapshot || _registryDeleteBusy)
                return;
            if (!RegistryValueDeleteCurrent(draft))
            { _registryDeleteProblem = RegistryMsg.RegistryListingFocusChangedEscReadText(); return; }
            if (!Typed(FieldText, TypedWord.Delete))
            { _registryDeleteProblem = SessionMsg.TypeWordThenPressEnterToRemoveThisExactText(WordToType(TypedWord.Delete)); return; }
            var change = new RegistryChange(RegistryAction.DeleteValue, draft.Parent, draft.Name, Expected: snapshot);
            try
            {
                var job = _jobs.Submit(new JobRequest
                {
                    Kind = JobKind.Registry, Registry = change, Destination = draft.Parent,
                    Description = RegistryChangeRunner.Describe(change),
                });
                CloseRegistryDeleteValue();
                _status = RegistryMsg.IdRegistryValueDeletionAcceptedF12Text(job.ShortId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryDeleteProblem = RegistryMsg.DeletionNotAdmittedText(ErrorText.ForPeople(ex)); }
        }
    }

    private void CloseRegistryDeleteValue()
    {
        ++_registryDeleteGeneration;
        CancelWork(_registryDeleteStop);
        _registryDeleteStop = null;
        _registryDeleteValue = null;
        _registryDeleteSnapshot = null;
        _registryDeleteDigest = null;
        _registryDeleteProblem = null;
        _registryDeleteBusy = false;
        ClosePage(Page.RegistryDeleteValueReview);
        _field.Set("");
    }

    private void DrawRegistryDeleteValue(TerminalFrame frame)
    {
        if (_registryDeleteValue is not { } draft) return;
        frame.PutTitle(RegistryMsg.DeleteValueTitleText, FrameTone.Warning);
        PutRegistryView(frame, draft.Parent);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        string name = RegistryValueName(draft.Name);
        var details = new List<(LocalizedText Text, FrameTone Tone)>
        {
            (Fmt.Gap(RegistryMsg.ParentKeyLabelText, TerminalEvidence.Path(draft.Parent.Path)), FrameTone.Target),
            (Fmt.Gap(RegistryMsg.ValueNameLabelText, TerminalEvidence.Name(name)), FrameTone.Target),
            (Fmt.Gap(RegistryMsg.TargetValueLabelText, TerminalEvidence.Path(draft.Parent.Path, '\\', name)), FrameTone.Target),
        };
        if (_registryDeleteSnapshot is { } snapshot)
        {
            details.Add((Fmt.Gap(RegistryMsg.ValueTypeLabelText, TerminalText.Code(RegistryValueCodec.TypeName(snapshot.Type))), FrameTone.Default));
            details.Add((RegistryExactBytes(snapshot.Data.Length, _registryDeleteDigest), FrameTone.Default));
        }
        else details.Add((_registryDeleteBusy ? RegistryMsg.CapturingCurrentTypeExactBytesText :
            RegistryMsg.NoCompleteValueSnapshotAvailableText, FrameTone.Muted));
        details.Add(EmptyRow);
        details.Add((Fmt.Gap(RegistryMsg.ScopeLabelText, RegistryMsg.DeleteValueScopeText), FrameTone.Default));
        details.Add((Fmt.Gap(RegistryMsg.ConflictLabelText, RegistryMsg.DeleteValueConflictText), FrameTone.Warning));
        details.Add((Fmt.Gap(RegistryMsg.OutcomeLabelText, RegistryMsg.DeleteValueOutcomeText), FrameTone.Warning));
        DrawDetails(frame, details, 3, _height - 5);
        if (!_registryDeleteBusy && _registryDeleteSnapshot is not null)
            PutField(frame, _height - 4, TypeWordLabel(TypedWord.Delete));
        else frame.Put(_height - 4, 0, RegistryMsg.ReviewUnavailableUntilExactBytesCapturedText,
            tone: FrameTone.Muted);
        if (_registryDeleteProblem is { } problem)
            frame.Put(_height - 3, 0, problem, limit: _width, tone: FrameTone.Warning);
        else if (!RegistryValueDeleteCurrent(draft))
            frame.Put(_height - 3, 0, RegistryMsg.ListingFocusChangedCancelReviewAgainText, tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, TypeWordRule(TypedWord.Delete), limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 2, 0, RegistryMsg.UpDownPgUpPgDnScrollJournalText(), tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, SessionMsg.KeepValueKeysText(WordText(TypedWord.Delete)), tone: FrameTone.Accent);
    }

}
