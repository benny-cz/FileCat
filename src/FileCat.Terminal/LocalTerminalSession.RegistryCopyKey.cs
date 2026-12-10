using System.ComponentModel;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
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
    private string? _registryCopyKeyProblem;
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
        { _status = "F5 Registry copy needs a Registry source and an ordinary HKCU TARGET key."; return; }
        if (RegistryAliases.IsAliasPath(source.Path))
        { _status = "Merged Registry alias sources need an explicit underlying key before subtree copy."; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0 ||
            Target.State != ListingState.Complete || Target.IsRefreshing || Target.Issues.Count != 0)
        { _status = "Wait for complete SOURCE and TARGET Registry listings, then review F5 again."; return; }
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) ||
            entry.Kind != EntryKind.RegistryKey || entry.Has(EntryFlags.Link | EntryFlags.Unavailable))
        { _status = "Clear marks and focus exactly one ordinary Registry key before pressing F5."; return; }
        if (RegistryTargetWithinSource(source, entry.Name, Target.Location!))
        { _status = "TARGET is inside the SOURCE subtree. Choose a separate Registry key before copying."; return; }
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
        string? problem = null;
        try
        {
            captured = await _io.RunOwned("registry:" + draft.SourceParent.Session, IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                var source = draft.SourceParent.WithPath(draft.SourceParent.Path + "\\" + draft.Name);
                var scope = RegistryTree.Scan(source, ct);
                if (scope.LinkCount != 0)
                    throw new NotSupportedException("This subtree contains Registry links; F5 never follows or copies them.");
                return new RegistryKeyCopyEvidence(RegistryTree.Digest(scope), scope.KeyCount,
                    scope.ValueCount, scope.DataBytes);
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
        var result = captured;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.RegistryCopyKeyReview) ||
                generation != _registryCopyKeyGeneration || !ReferenceEquals(_registryCopyKey, draft))
            { stop.Dispose(); return; }
            _registryCopyKeyEvidence = result;
            _registryCopyKeyProblem = problem ?? (result is null ? "The source subtree could not be captured." :
                RegistryCopyKeyTargetProblem(draft));
            _registryCopyKeyBusy = false;
            if (ReferenceEquals(_registryCopyKeyStop, stop)) _registryCopyKeyStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, stop.Dispose)) stop.Dispose();
    }

    private static string? RegistryCopyKeyTargetProblem(RegistryKeyCopyDraft draft)
    {
        if (RegistryTargetWithinSource(draft.SourceParent, draft.Name, draft.TargetParent))
            return "TARGET is inside the SOURCE subtree; choose another target key.";
        try
        {
            using var target = WindowsRegistryProvider.Open(draft.TargetParent, writable: false);
            return RegistryRaw.SubKeyExists(target, draft.Name) ?
                "A key with this name exists in TARGET. F5 never overwrites it." : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or
                                   InvalidOperationException or ArgumentException or System.Security.SecurityException)
        { return "The TARGET key could not be checked: " + ex.Message; }
    }

    private void RegistryCopyKeyReviewKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape") { CloseRegistryCopyKey(); return; }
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
            if (_registryCopyKey is not { } draft || _registryCopyKeyEvidence is not { } evidence ||
                _registryCopyKeyBusy) return;
            if (!RegistryKeyCopyCurrent(draft))
            { _registryCopyKeyProblem = "SOURCE or TARGET listing changed. Esc, read both again and review anew."; return; }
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
                _status = $"{job.ShortId} Registry subtree copy accepted; F12 shows its journaled outcome.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryCopyKeyProblem = "Registry copy was not admitted: " + ex.Message; }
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
        frame.Put(0, 0, "=^.^=  REGISTRY / REVIEW KEY COPY", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "SOURCE VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(draft.SourceParent.Session)) +
            "   TARGET VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(draft.TargetParent.Session)),
            limit: _width, tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(string, FrameTone)>
        {
            ("SOURCE key  " + TerminalText.PathEvidence(draft.SourceParent.Path + "\\" + draft.Name), FrameTone.Warning),
            ("TARGET key  " + TerminalText.PathEvidence(draft.TargetParent.Path + "\\" + draft.Name), FrameTone.Target),
        };
        if (_registryCopyKeyEvidence is { } evidence)
        {
            details.Add(($"TREE scope  {UiCount(evidence.Keys)} keys  ·  {UiCount(evidence.Values)} values  ·  {UiCount(evidence.Bytes)} bytes",
                FrameTone.Default));
            details.Add(("SHA-256 subtree  " + evidence.Digest, FrameTone.Default));
        }
        else details.Add((_registryCopyKeyBusy ? "Scanning the bounded source tree and exact values…" :
            "No complete source subtree fingerprint is available.", FrameTone.Muted));
        details.Add(("", FrameTone.Default));
        details.Add(("SCOPE  A new key and its children in TARGET; SOURCE stays unchanged.", FrameTone.Default));
        details.Add(("LINKS  Subtrees with Registry links refuse before any copy.", FrameTone.Muted));
        details.Add(("CONFLICT  Changed source or occupied TARGET refuses before copying.", FrameTone.Warning));
        details.Add(("PARTIAL  A later failure may leave some copied keys in TARGET.", FrameTone.Warning));
        details.Add(("OUTCOME  Job journal and guarded Undo for a complete copy.", FrameTone.Muted));
        DrawDetails(frame, details, 3, _height - 3);
        if (_registryCopyKeyProblem is { } problem)
            frame.Put(_height - 3, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        else if (!RegistryKeyCopyCurrent(draft))
            frame.Put(_height - 3, 0, "SOURCE or TARGET changed; cancel and review again.", tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, "Y submits this copy; the job rechecks source and TARGET.", tone: FrameTone.Success);
        frame.Put(_height - 2, 0, "Up/Down PgUp/PgDn scroll; approval is a separate keypress.", tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Y Copy key to TARGET   Esc Cancel", tone: FrameTone.Accent);
    }
}
