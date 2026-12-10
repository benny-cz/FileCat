using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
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
    private string? _registryDeleteKeyProblem;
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
        { _status = "Registry key deletion is available under HKCU only."; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = "Wait for a complete Registry listing before reviewing deletion; R reads it again."; return; }
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) ||
            entry.Kind != EntryKind.RegistryKey || entry.Has(EntryFlags.Link | EntryFlags.Unavailable))
        { _status = "Clear marks and focus exactly one ordinary HKCU key before pressing F8."; return; }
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
        string? problem = null;
        try
        {
            captured = await _io.RunOwned("registry:" + draft.Parent.Session, IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                var target = draft.Parent.WithPath(draft.Parent.Path + "\\" + draft.Name);
                var scope = RegistryTree.Scan(target, ct);
                if (scope.Keys.Count == 0 || scope.Keys[0].IsLink)
                    throw new NotSupportedException("Registry links cannot be deleted as ordinary keys here.");
                return new RegistryKeyDeleteEvidence(RegistryTree.Digest(scope), scope.KeyCount,
                    scope.ValueCount, scope.DataBytes, scope.LinkCount);
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
        var result = captured;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.RegistryDeleteKeyReview) ||
                generation != _registryDeleteKeyGeneration || !ReferenceEquals(_registryDeleteKey, draft))
            { stop.Dispose(); return; }
            _registryDeleteKeyEvidence = result;
            _registryDeleteKeyProblem = problem ?? (result is null ? "The subtree could not be captured." : null);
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
            int step = Math.Max(1, _height - 8);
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
            { _registryDeleteKeyProblem = "The Registry listing or focus changed. Esc, read it again and review anew."; return; }
            if (!Typed(FieldText, "delete"))
            { _registryDeleteKeyProblem = TypeWordRefusal("delete", "remove this whole subtree permanently"); return; }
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
                _status = $"{job.ShortId} Registry subtree deletion accepted; F12 shows its journaled outcome.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryDeleteKeyProblem = "Registry deletion was not admitted: " + ex.Message; }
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
        frame.Put(0, 0, "=^.^=  REGISTRY / DELETE KEY SUBTREE", true, tone: FrameTone.Warning);
        frame.Put(1, 0, "VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(draft.Parent.Session)),
            tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(string, FrameTone)>
        {
            ("PARENT key  " + TerminalText.PathEvidence(draft.Parent.Path), FrameTone.Target),
            ("TARGET key  " + TerminalText.PathEvidence(draft.Parent.Path + "\\" + draft.Name), FrameTone.Warning),
        };
        if (_registryDeleteKeyEvidence is { } evidence)
        {
            details.Add(($"TREE scope  {Many(evidence.Keys, "key")}  ·  {Many(evidence.Values, "value")}  ·  {Many(evidence.Bytes, "byte")}",
                FrameTone.Default));
            details.Add(($"LINKS  {UiCount(evidence.Links)} nested Registry links; targets are never followed.",
                FrameTone.Muted));
            details.Add(("SHA-256 subtree  " + evidence.Digest, FrameTone.Default));
        }
        else details.Add((_registryDeleteKeyBusy ? "Scanning the bounded subtree and its exact values…" :
            "No complete subtree fingerprint is available.", FrameTone.Muted));
        details.Add(("", FrameTone.Default));
        details.Add(("SCOPE  This key, all child keys and values are permanently removed.", FrameTone.Warning));
        details.Add(("CONFLICT  A changed subtree refuses before deletion starts.", FrameTone.Warning));
        details.Add(("PARTIAL  A later refusal may leave part of the tree; inspect Operations.", FrameTone.Warning));
        details.Add(("OUTCOME  Job journal records each step. No Undo for a deleted subtree.", FrameTone.Warning));
        DrawDetails(frame, details, 3, _height - 5);
        if (!_registryDeleteKeyBusy && _registryDeleteKeyEvidence is not null)
            PutField(frame, _height - 4, TypeWordLabel("delete"));
        else frame.Put(_height - 4, 0, "Review unavailable until the whole scope is captured.",
            tone: FrameTone.Muted);
        if (_registryDeleteKeyProblem is { } problem)
            frame.Put(_height - 3, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        else if (!RegistryKeyDeleteCurrent(draft))
            frame.Put(_height - 3, 0, "Listing or focus changed; cancel and review again.", tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, TypeWordRule("delete"), limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 2, 0, "Up/Down PgUp/PgDn scroll the exact scope; it has no Undo.", tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Type delete, then Enter   Esc Keep subtree", tone: FrameTone.Accent);
    }
}
