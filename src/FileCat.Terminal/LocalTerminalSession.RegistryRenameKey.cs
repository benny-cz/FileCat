using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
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
    private string? _registryKeyRenameProblem;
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
        { _status = "Registry key rename is available under HKCU only."; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = "Wait for a complete Registry listing before renaming; R reads it again."; return; }
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) ||
            entry.Kind != EntryKind.RegistryKey || entry.Has(EntryFlags.Link | EntryFlags.Unavailable))
        { _status = "Clear marks and focus exactly one ordinary HKCU key before pressing F2."; return; }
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
        string? problem = null;
        try
        {
            captured = await _io.RunOwned("registry:" + draft.Parent.Session, IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                var source = draft.Parent.WithPath(draft.Parent.Path + "\\" + draft.SourceName);
                var scope = RegistryTree.Scan(source, ct);
                if (scope.Keys.Count == 0 || scope.Keys[0].IsLink)
                    throw new NotSupportedException("Registry links cannot be renamed as ordinary keys.");
                return new RegistryKeyRenameEvidence(RegistryTree.Digest(scope), scope.KeyCount,
                    scope.ValueCount, scope.DataBytes, scope.LinkCount);
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
        var result = captured;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.RegistryRenameKeyName) ||
                generation != _registryKeyRenameGeneration || !ReferenceEquals(_registryKeyRename, draft))
            { stop.Dispose(); return; }
            _registryKeyRenameEvidence = result;
            _registryKeyRenameProblem = problem ?? (result is null ? "The subtree could not be captured." : null);
            _registryKeyRenameBusy = false;
            // The prompt starts from the current name, selected, as every rename prompt does (L-60): it started empty.
            if (result is not null && FieldOf(Page.RegistryRenameKeyName) is { } field)
                SetRenameField(field, draft.SourceName, whole: true);
            if (ReferenceEquals(_registryKeyRenameStop, stop)) _registryKeyRenameStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, stop.Dispose)) stop.Dispose();
    }

    private static string? RegistryRenameKeyTargetProblem(Location parent, string source, string target)
    {
        if (source.Equals(target, StringComparison.OrdinalIgnoreCase))
            return "The destination name is the same key. Choose a different name.";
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
            { _registryKeyRenameProblem = "The Registry listing or focus changed. Esc, read it again and review anew."; return; }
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
        if (key.Key != "Y" || !CanAccept) return;
        lock (_admission)
        {
            if (_registryKeyRename is not { } draft || _registryKeyRenameEvidence is not { } evidence) return;
            if (!RegistryKeyRenameCurrent(draft))
            { _registryKeyRenameProblem = "The Registry listing or focus changed. Esc, read it again and review anew."; return; }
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
                _status = $"{job.ShortId} Registry key rename accepted; F12 shows its journaled outcome.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryKeyRenameProblem = "Registry rename was not admitted: " + ex.Message; }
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
        frame.Put(0, 0, "=^.^=  REGISTRY / RENAME KEY", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(draft.Parent.Session)), tone: FrameTone.Target);
        frame.Put(2, 0, "PARENT  " + TerminalText.TailCell(TerminalText.PathEvidence(draft.Parent.Path), _width - 9),
            tone: FrameTone.Target);
        frame.Put(4, 0, "FROM  " + TerminalText.TailCell(TerminalText.NameEvidence(draft.SourceName), _width - 7),
            tone: FrameTone.Warning);
        if (_registryKeyRenameEvidence is { } evidence)
        {
            frame.Put(5, 0, $"TREE  {UiCount(evidence.Keys)} keys  ·  {UiCount(evidence.Values)} values  ·  {UiCount(evidence.Bytes)} bytes",
                limit: _width, tone: FrameTone.Muted);
            PutField(frame, 7, "New key name > ");
            if (FieldText.Length > 0)
                frame.Put(9, 0, "TO  " + TerminalText.TailCell(TerminalText.PathEvidence(FieldText), _width - 5),
                    tone: FrameTone.Target);
        }
        else frame.Put(6, 0, _registryKeyRenameBusy ? "Scanning the bounded subtree and its exact values…" :
            "No complete subtree fingerprint is available.", tone: FrameTone.Muted);
        frame.Put(_height - 3, 0, TerminalText.Evidence(_registryKeyRenameProblem ??
            (RegistryKeyRenameCurrent(draft) ? "Enter checks that the new key name is absent." :
                "The listing or focus changed; cancel and read the key again.")), limit: _width,
            tone: _registryKeyRenameProblem is null && RegistryKeyRenameCurrent(draft) ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 1, 0, "Enter Review whole key subtree   Esc Keep key", tone: FrameTone.Accent);
    }

    private void DrawRegistryRenameKeyReview(TerminalFrame frame)
    {
        if (_registryKeyRename is not { } draft || _registryKeyRenameEvidence is not { } evidence) return;
        frame.Put(0, 0, "=^.^=  REGISTRY / REVIEW KEY RENAME", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(draft.Parent.Session)), tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(string, FrameTone)>
        {
            ("PARENT key  " + TerminalText.PathEvidence(draft.Parent.Path), FrameTone.Target),
            ("SOURCE key  " + TerminalText.PathEvidence(draft.Parent.Path + "\\" + draft.SourceName), FrameTone.Warning),
            ("TARGET key  " + TerminalText.PathEvidence(draft.Parent.Path + "\\" + draft.TargetName), FrameTone.Target),
            ($"TREE scope  {UiCount(evidence.Keys)} keys  ·  {UiCount(evidence.Values)} values  ·  {UiCount(evidence.Bytes)} bytes", FrameTone.Default),
            ($"LINKS  {UiCount(evidence.Links)} nested Registry links; targets are never followed.", FrameTone.Muted),
            ("SHA-256 subtree  " + evidence.Digest, FrameTone.Default),
            ("", FrameTone.Default),
            ("SCOPE  Rename this whole key and its children; values move with it.", FrameTone.Default),
            ("CONFLICT  Changed subtree or occupied target refuses before rename.", FrameTone.Warning),
            ("OUTCOME  Job journal and guarded Undo while this subtree is unchanged.", FrameTone.Muted),
        };
        if (TerminalText.NeedsScalarEvidence(draft.SourceName))
            details.Insert(2, ("Source scalars  " + TerminalText.ScalarEvidence(draft.SourceName), FrameTone.Muted));
        if (TerminalText.NeedsScalarEvidence(draft.TargetName))
            details.Insert(3, ("Target scalars  " + TerminalText.ScalarEvidence(draft.TargetName), FrameTone.Muted));
        DrawDetails(frame, details, 3, _height - 3);
        if (_registryKeyRenameProblem is { } problem)
            frame.Put(_height - 3, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        else if (!RegistryKeyRenameCurrent(draft))
            frame.Put(_height - 3, 0, "Listing or focus changed; cancel and review again.", tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, FitKeys(_width, "Y submits this key rename; the job rechecks the whole subtree.",
                "Y submits this rename; the job rechecks the whole subtree."), tone: FrameTone.Success);
        frame.Put(_height - 2, 0, "Up/Down PgUp/PgDn scroll; approval is a separate keypress.", tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Y Rename key   Esc Edit name", tone: FrameTone.Accent);
    }
}
