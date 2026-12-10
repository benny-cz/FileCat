using System.ComponentModel;
using System.Security.Cryptography;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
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
    private string? _registryDeleteProblem;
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
        { _status = "Registry value deletion is available under HKCU only."; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = "Wait for a complete Registry listing before reviewing deletion; R reads it again."; return; }
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.RegistryValue)
        { _status = "Clear marks and focus exactly one HKCU value before pressing F8."; return; }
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
        string? problem = null;
        try
        {
            captured = await _io.RunOwned("registry:" + draft.Parent.Session, IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                using var key = WindowsRegistryProvider.Open(draft.Parent, writable: false);
                var value = RegistryRaw.Read(key, draft.Name, RegistryTerminalValueLimit);
                if (value.Data.Length != value.Length)
                    throw new IOException($"This value is {UiCount(value.Length)} bytes; the terminal review limit is {UiCount(RegistryTerminalValueLimit)} bytes.");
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
            if (_disposed || !IsLive(Page.RegistryDeleteValueReview) ||
                generation != _registryDeleteGeneration || !ReferenceEquals(_registryDeleteValue, draft))
            { stop.Dispose(); return; }
            _registryDeleteSnapshot = result?.Snapshot;
            _registryDeleteDigest = result?.Digest;
            _registryDeleteProblem = problem ?? (result is null ? "The value could not be captured." : null);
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
            int step = Math.Max(1, _height - 8);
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
            { _registryDeleteProblem = "The Registry listing or focus changed. Esc, read it again and review anew."; return; }
            if (!Typed(FieldText, "delete"))
            { _registryDeleteProblem = TypeWordRefusal("delete", "remove this exact value permanently"); return; }
            var change = new RegistryChange(RegistryAction.DeleteValue, draft.Parent, draft.Name, Expected: snapshot);
            try
            {
                var job = _jobs.Submit(new JobRequest
                {
                    Kind = JobKind.Registry, Registry = change, Destination = draft.Parent,
                    Description = RegistryChangeRunner.Describe(change),
                });
                CloseRegistryDeleteValue();
                _status = $"{job.ShortId} Registry value deletion accepted; F12 shows its journaled outcome.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryDeleteProblem = "Registry deletion was not admitted: " + ex.Message; }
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
        frame.Put(0, 0, "=^.^=  REGISTRY / DELETE VALUE", true, tone: FrameTone.Warning);
        frame.Put(1, 0, "VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(draft.Parent.Session)),
            tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        string name = draft.Name.Length == 0 ? "(Default)" : draft.Name;
        var details = new List<(string, FrameTone)>
        {
            ("PARENT key  " + TerminalText.PathEvidence(draft.Parent.Path), FrameTone.Target),
            ("VALUE name  " + TerminalText.NameEvidence(name), FrameTone.Target),
            ("TARGET value  " + TerminalText.PathEvidence(draft.Parent.Path, '\\', name), FrameTone.Target),
        };
        if (_registryDeleteSnapshot is { } snapshot)
        {
            details.Add(("VALUE type  " + new RegistryValueData(snapshot.Type, [], snapshot.Data.Length).TypeName,
                FrameTone.Default));
            details.Add(($"EXACT bytes  {UiCount(snapshot.Data.Length)}  ·  SHA-256 {_registryDeleteDigest}",
                FrameTone.Default));
        }
        else details.Add((_registryDeleteBusy ? "Capturing the current type and exact bytes…" :
            "No complete value snapshot is available.", FrameTone.Muted));
        details.Add(("", FrameTone.Default));
        details.Add(("SCOPE  One HKCU value only; no key or other value is removed.", FrameTone.Default));
        details.Add(("CONFLICT  A changed or missing value refuses at execution.", FrameTone.Warning));
        details.Add(("OUTCOME  Permanent deletion, job journal, guarded Undo while absent.", FrameTone.Warning));
        DrawDetails(frame, details, 3, _height - 5);
        if (!_registryDeleteBusy && _registryDeleteSnapshot is not null)
            PutField(frame, _height - 4, TypeWordLabel("delete"));
        else frame.Put(_height - 4, 0, "Review unavailable until the exact bytes are captured.",
            tone: FrameTone.Muted);
        if (_registryDeleteProblem is { } problem)
            frame.Put(_height - 3, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        else if (!RegistryValueDeleteCurrent(draft))
            frame.Put(_height - 3, 0, "Listing or focus changed; cancel and review again.", tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, TypeWordRule("delete"), limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 2, 0, "Up/Down PgUp/PgDn scroll; the journal keeps the outcome.", tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Type delete, then Enter   Esc Keep value", tone: FrameTone.Accent);
    }

}
