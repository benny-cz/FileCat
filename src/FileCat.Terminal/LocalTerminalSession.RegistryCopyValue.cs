using System.ComponentModel;
using System.Security.Cryptography;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Platform.Windows;

namespace FileCat.Terminal;

/// <summary>Copies one exact Registry value to the other panel's HKCU key without replacing a value.</summary>
internal sealed partial class LocalTerminalSession
{
    private sealed record RegistryValueCopyDraft(ListingModel SourceListing, ListingModel TargetListing,
        Location SourceKey, Location TargetKey, int SourceGeneration, int TargetGeneration,
        int FocusedStore, string Name);
    private RegistryValueCopyDraft? _registryCopyValue;
    private RegistryValueSnapshot? _registryCopySnapshot;
    private string? _registryCopyDigest;
    private string? _registryCopyProblem;
    private CancellationTokenSource? _registryCopyStop;
    private int _registryCopyGeneration;
    private bool _registryCopyBusy;

    private bool RegistryValueCopyCurrent(RegistryValueCopyDraft draft) =>
        !_disposed && !_exitWhenIdle && !_foregroundLost && RegistryHkcuWritable(draft.TargetKey) &&
        ReferenceEquals(Active, draft.SourceListing) && Active.Location == draft.SourceKey &&
        Active.Generation == draft.SourceGeneration && Active.State == ListingState.Complete &&
        !Active.IsRefreshing && Active.Issues.Count == 0 && Active.MarkedCount == 0 &&
        Active.FocusedStoreIndex == draft.FocusedStore && Active.TryGetFocused(out var entry) &&
        entry.Kind == EntryKind.RegistryValue && entry.Name == draft.Name &&
        ReferenceEquals(Target, draft.TargetListing) && Target.Location == draft.TargetKey &&
        Target.Generation == draft.TargetGeneration && Target.State == ListingState.Complete &&
        !Target.IsRefreshing && Target.Issues.Count == 0;

    private void OpenRegistryCopyValue()
    {
        if (Active.Location is not { Scheme: Schemes.Registry } source ||
            !RegistryHkcuWritable(Target.Location))
        { _status = "F5 Registry copy needs a Registry source and an ordinary HKCU TARGET key."; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0 ||
            Target.State != ListingState.Complete || Target.IsRefreshing || Target.Issues.Count != 0)
        { _status = "Wait for complete SOURCE and TARGET Registry listings, then review F5 again."; return; }
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.RegistryValue)
        { _status = "Clear marks and focus exactly one Registry value before pressing F5."; return; }
        CloseRegistryCopyValue();
        var draft = _registryCopyValue = new RegistryValueCopyDraft(Active, Target, source, Target.Location!,
            Active.Generation, Target.Generation, Active.FocusedStoreIndex, entry.Name);
        _detailOffset = 0;
        _registryCopyBusy = true;
        _page = Page.RegistryCopyValueReview;
        int generation = ++_registryCopyGeneration;
        var stop = _registryCopyStop = new CancellationTokenSource();
        _ = CaptureRegistryCopyValueAsync(draft, generation, stop);
    }

    private async Task CaptureRegistryCopyValueAsync(RegistryValueCopyDraft draft, int generation,
        CancellationTokenSource stop)
    {
        (RegistryValueSnapshot Snapshot, string Digest)? captured = null;
        string? problem = null;
        try
        {
            captured = await _io.RunOwned("registry:" + draft.SourceKey.Session, IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                using var key = WindowsRegistryProvider.Open(draft.SourceKey, writable: false);
                var value = RegistryRaw.Read(key, draft.Name, RegistryTerminalValueLimit);
                if (value.Data.Length != value.Length)
                    throw new IOException($"This value is {UiCount(value.Length)} bytes; the terminal copy limit is {UiCount(RegistryTerminalValueLimit)} bytes.");
                ct.ThrowIfCancellationRequested();
                return (Snapshot: new RegistryValueSnapshot(value.Type, value.Data),
                    Digest: Convert.ToHexString(SHA256.HashData(value.Data)));
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
        var result = captured;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.RegistryCopyValueReview) ||
                generation != _registryCopyGeneration || !ReferenceEquals(_registryCopyValue, draft))
            { stop.Dispose(); return; }
            _registryCopySnapshot = result?.Snapshot;
            _registryCopyDigest = result?.Digest;
            _registryCopyProblem = problem ?? (result is null ? "The source value could not be captured." :
                RegistryCopyValueTargetProblem(draft.TargetKey, draft.Name));
            _registryCopyBusy = false;
            if (ReferenceEquals(_registryCopyStop, stop)) _registryCopyStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, stop.Dispose)) stop.Dispose();
    }

    private static string? RegistryCopyValueTargetProblem(Location target, string name)
    {
        try
        {
            using var key = WindowsRegistryProvider.Open(target, writable: false);
            return RegistryRaw.ReadIfPresent(key, name, RegistryRaw.PreviewLimit) is null ? null :
                "A value with this name exists in TARGET. F5 never overwrites it.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or
                                   InvalidOperationException or ArgumentException or System.Security.SecurityException)
        { return "The TARGET key or value could not be checked: " + ex.Message; }
    }

    private void RegistryCopyValueReviewKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape") { CloseRegistryCopyValue(); return; }
        int step = Math.Max(1, _height - 7);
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
            if (_registryCopyValue is not { } draft || _registryCopySnapshot is not { } snapshot ||
                _registryCopyBusy) return;
            if (!RegistryValueCopyCurrent(draft))
            { _registryCopyProblem = "SOURCE or TARGET listing changed. Esc, read both again and review anew."; return; }
            _registryCopyProblem = RegistryCopyValueTargetProblem(draft.TargetKey, draft.Name);
            if (_registryCopyProblem is not null) return;
            var change = new RegistryChange(RegistryAction.CopyValue, draft.SourceKey, draft.Name,
                Expected: snapshot, TargetKey: draft.TargetKey, TargetName: draft.Name);
            try
            {
                var job = _jobs.Submit(new JobRequest
                {
                    Kind = JobKind.Registry, Registry = change, Destination = draft.TargetKey,
                    Description = RegistryChangeRunner.Describe(change),
                });
                CloseRegistryCopyValue();
                _status = $"{job.ShortId} Registry value copy accepted; F12 shows its journaled outcome.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryCopyProblem = "Registry copy was not admitted: " + ex.Message; }
        }
    }

    private void CloseRegistryCopyValue()
    {
        ++_registryCopyGeneration;
        CancelWork(_registryCopyStop);
        _registryCopyStop = null;
        _registryCopyValue = null;
        _registryCopySnapshot = null;
        _registryCopyDigest = null;
        _registryCopyProblem = null;
        _registryCopyBusy = false;
        ClosePage(Page.RegistryCopyValueReview);
    }

    private void DrawRegistryCopyValueReview(TerminalFrame frame)
    {
        if (_registryCopyValue is not { } draft) return;
        frame.Put(0, 0, "=^.^=  REGISTRY / REVIEW VALUE COPY", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "SOURCE VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(draft.SourceKey.Session)) +
            "   TARGET VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(draft.TargetKey.Session)),
            limit: _width, tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        string name = draft.Name.Length == 0 ? "(Default)" : draft.Name;
        var details = new List<(string, FrameTone)>
        {
            ("SOURCE value  " + TerminalText.PathEvidence(draft.SourceKey.Path, '\\', name), FrameTone.Warning),
            ("TARGET value  " + TerminalText.PathEvidence(draft.TargetKey.Path, '\\', name), FrameTone.Target),
        };
        if (_registryCopySnapshot is { } snapshot)
        {
            details.Add(("NATIVE type  " + RegistryValueCodec.TypeName(snapshot.Type) + " (preserved)", FrameTone.Default));
            details.Add(($"EXACT bytes  {UiCount(snapshot.Data.Length)}  ·  SHA-256 {_registryCopyDigest}", FrameTone.Default));
        }
        else details.Add((_registryCopyBusy ? "Capturing the native type and exact source bytes…" :
            "No complete source value snapshot is available.", FrameTone.Muted));
        details.Add(("", FrameTone.Default));
        details.Add(("SCOPE  One new value in TARGET; SOURCE stays unchanged.", FrameTone.Default));
        details.Add(("CONFLICT  Changed source or occupied TARGET refuses before copying.", FrameTone.Warning));
        details.Add(("OUTCOME  Job journal and guarded Undo while TARGET bytes remain.", FrameTone.Muted));
        DrawDetails(frame, details, 3, _height - 3);
        if (_registryCopyProblem is { } problem)
            frame.Put(_height - 3, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        else if (!RegistryValueCopyCurrent(draft))
            frame.Put(_height - 3, 0, "SOURCE or TARGET changed; cancel and review again.", tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, FitKeys(_width, "Y submits this copy; the job rechecks bytes and TARGET absence.",
                "Y submits; the job rechecks bytes and TARGET absence."), tone: FrameTone.Success);
        frame.Put(_height - 2, 0, "Up/Down PgUp/PgDn scroll; approval is a separate keypress.", tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Y Copy value to TARGET   Esc Cancel", tone: FrameTone.Accent);
    }
}
