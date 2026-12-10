using System.ComponentModel;
using System.Security.Cryptography;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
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
    private string? _registryRenameProblem;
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
        { _status = "Registry value rename is available under HKCU only."; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = "Wait for a complete Registry listing before renaming; R reads it again."; return; }
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.RegistryValue)
        { _status = "Clear marks and focus exactly one HKCU value before pressing F2."; return; }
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
        string? problem = null;
        try
        {
            captured = await _io.RunOwned("registry:" + draft.Parent.Session, IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                using var key = WindowsRegistryProvider.Open(draft.Parent, writable: false);
                var value = RegistryRaw.Read(key, draft.SourceName, RegistryTerminalValueLimit);
                if (value.Data.Length != value.Length)
                    throw new IOException($"This value is {UiCount(value.Length)} bytes; the terminal rename limit is {UiCount(RegistryTerminalValueLimit)} bytes.");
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
            if (_disposed || !IsLive(Page.RegistryRenameValueName) ||
                generation != _registryRenameGeneration || !ReferenceEquals(_registryRenameValue, draft))
            { stop.Dispose(); return; }
            _registryRenameSnapshot = result?.Snapshot;
            _registryRenameDigest = result?.Digest;
            _registryRenameProblem = problem ?? (result is null ? "The value could not be captured." : null);
            _registryRenameBusy = false;
            // The prompt starts from the current name, selected, as every rename prompt does (L-60): it started empty.
            if (result is not null && FieldOf(Page.RegistryRenameValueName) is { } field)
                SetRenameField(field, draft.SourceName, whole: true);
            if (ReferenceEquals(_registryRenameStop, stop)) _registryRenameStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, stop.Dispose)) stop.Dispose();
    }

    private static string? RegistryRenameValueTargetProblem(Location parent, string source, string target)
    {
        if (source.Equals(target, StringComparison.OrdinalIgnoreCase))
            return "The destination name is the same value. Choose a different name.";
        try
        {
            using var key = WindowsRegistryProvider.Open(parent, writable: false);
            return RegistryRaw.ReadIfPresent(key, target, RegistryRaw.PreviewLimit) is null ? null :
                "A value with this destination name already exists. It will not be overwritten.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or
                                   InvalidOperationException or ArgumentException or System.Security.SecurityException)
        { return "The parent key or destination could not be checked: " + ex.Message; }
    }

    private void RegistryRenameValueNameKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseRegistryRenameValue(); return; }
        if (_registryRenameBusy || _registryRenameSnapshot is null) return;
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            if (_registryRenameValue is not { } draft) return;
            if (!RegistryValueRenameCurrent(draft))
            { _registryRenameProblem = "The Registry listing or focus changed. Esc, read it again and review anew."; return; }
            string target = FieldText;
            // An empty name is the key's (Default) value: a rename never makes one (L-60).
            _registryRenameProblem = (target.Length == 0
                    ? "Type the new name. An empty name would be the key's (Default) value, which rename does not create."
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
            if (_registryRenameValue is not { } draft || _registryRenameSnapshot is not { } snapshot) return;
            if (!RegistryValueRenameCurrent(draft))
            { _registryRenameProblem = "The Registry listing or focus changed. Esc, read it again and review anew."; return; }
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
                _status = $"{job.ShortId} Registry value rename accepted; F12 shows its journaled outcome.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryRenameProblem = "Registry rename was not admitted: " + ex.Message; }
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
        frame.Put(0, 0, "=^.^=  REGISTRY / RENAME VALUE", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(draft.Parent.Session)), tone: FrameTone.Target);
        frame.Put(2, 0, "PARENT  " + TerminalText.TailCell(TerminalText.PathEvidence(draft.Parent.Path), _width - 9),
            tone: FrameTone.Target);
        frame.Put(4, 0, "FROM  " + TerminalText.TailCell(TerminalText.PathEvidence(
            draft.SourceName.Length == 0 ? "(Default)" : draft.SourceName), _width - 7), tone: FrameTone.Target);
        if (_registryRenameSnapshot is { } snapshot)
        {
            frame.Put(5, 0, $"TYPE  {RegistryValueCodec.TypeName(snapshot.Type)}  ·  {UiCount(snapshot.Data.Length)} exact bytes",
                limit: _width, tone: FrameTone.Muted);
            PutField(frame, 7, "New name > ");
            frame.Put(9, 0, "TO  " + TerminalText.TailCell(TerminalText.PathEvidence(
                FieldText.Length == 0 ? "(Default)" : FieldText), _width - 5), tone: FrameTone.Target);
        }
        else frame.Put(6, 0, _registryRenameBusy ? "Capturing the native type and exact bytes…" :
            "No complete value snapshot is available.", tone: FrameTone.Muted);
        frame.Put(_height - 3, 0, TerminalText.Evidence(_registryRenameProblem ??
            (RegistryValueRenameCurrent(draft) ? "Enter checks that the destination name is absent." :
                FitKeys(_width, "The listing or focus changed; cancel and read the value again.",
                "Listing or focus changed; cancel and read the value again."))), limit: _width,
            tone: _registryRenameProblem is null && RegistryValueRenameCurrent(draft) ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 1, 0, "Enter Review source and destination   Esc Keep name", tone: FrameTone.Accent);
    }

    private void DrawRegistryRenameValueReview(TerminalFrame frame)
    {
        if (_registryRenameValue is not { } draft || _registryRenameSnapshot is not { } snapshot) return;
        frame.Put(0, 0, "=^.^=  REGISTRY / REVIEW VALUE RENAME", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(draft.Parent.Session)), tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        string source = draft.SourceName.Length == 0 ? "(Default)" : draft.SourceName;
        string target = draft.TargetName.Length == 0 ? "(Default)" : draft.TargetName;
        var details = new List<(string, FrameTone)>
        {
            ("PARENT key  " + TerminalText.PathEvidence(draft.Parent.Path), FrameTone.Target),
            ("SOURCE value  " + TerminalText.PathEvidence(draft.Parent.Path, '\\', source), FrameTone.Warning),
            ("TARGET value  " + TerminalText.PathEvidence(draft.Parent.Path, '\\', target), FrameTone.Target),
            ("NATIVE type  " + RegistryValueCodec.TypeName(snapshot.Type) + " (preserved)", FrameTone.Default),
            ($"EXACT bytes  {UiCount(snapshot.Data.Length)}  ·  SHA-256 {_registryRenameDigest}", FrameTone.Default),
            ("", FrameTone.Default),
            ("SCOPE  Copy this value under the new name, then remove the old one.", FrameTone.Default),
            ("CONFLICT  Changed source or occupied target refuses before copying.", FrameTone.Warning),
            ("PARTIAL  If source removal fails, both names remain; inspect Operations.", FrameTone.Warning),
            ("OUTCOME  Job journal and guarded Undo after a complete rename.", FrameTone.Muted),
        };
        if (TerminalText.NeedsScalarEvidence(draft.SourceName))
            details.Insert(2, ("Source scalars  " + TerminalText.ScalarEvidence(draft.SourceName), FrameTone.Muted));
        if (TerminalText.NeedsScalarEvidence(draft.TargetName))
            details.Insert(3, ("Target scalars  " + TerminalText.ScalarEvidence(draft.TargetName), FrameTone.Muted));
        DrawDetails(frame, details, 3, _height - 3);
        if (_registryRenameProblem is { } problem)
            frame.Put(_height - 3, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        else if (!RegistryValueRenameCurrent(draft))
            frame.Put(_height - 3, 0, "Listing or focus changed; cancel and review again.", tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, FitKeys(_width, "Y submits this rename; the job rechecks bytes and target absence.",
                "Y submits; the job rechecks bytes and target absence."), tone: FrameTone.Success);
        frame.Put(_height - 2, 0, "Up/Down PgUp/PgDn scroll; approval is a separate keypress.", tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Y Rename value   Esc Edit name", tone: FrameTone.Accent);
    }
}
