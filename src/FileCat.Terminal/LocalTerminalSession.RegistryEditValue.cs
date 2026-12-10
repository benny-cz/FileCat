using System.Security.Cryptography;
using System.Text;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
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
    private string? _registryEditProblem;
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
        { _status = "Registry value editing is available under HKCU only."; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = "Wait for a complete Registry listing before editing; R reads it again."; return; }
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.RegistryValue)
        { _status = "Clear marks and focus exactly one HKCU value before pressing F4."; return; }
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
        string? problem = null;
        try
        {
            captured = await _io.RunOwned("registry:" + draft.Parent.Session, IoPriority.Interactive, ct =>
            {
                ct.ThrowIfCancellationRequested();
                using var key = WindowsRegistryProvider.Open(draft.Parent, writable: false);
                var value = RegistryRaw.Read(key, draft.Name, RegistryTerminalEditLimit);
                if (value.Data.Length != value.Length)
                    throw new IOException($"This value is {UiCount(value.Length)} bytes; the terminal edit limit is {UiCount(RegistryTerminalEditLimit)} bytes.");
                string input = RegistryValueCodec.Format(value, out bool raw);
                if (value.Type == 7 || input.Any(char.IsControl) || input.Length > 1024)
                { raw = true; input = Convert.ToHexString(value.Data); }
                if (input.Length > 1024)
                    throw new IOException("This value needs more than 1,024 editable characters; it stays unchanged.");
                ct.ThrowIfCancellationRequested();
                return (Snapshot: new RegistryValueSnapshot(value.Type, value.Data),
                    Digest: Convert.ToHexString(SHA256.HashData(value.Data)), Input: input, Raw: raw);
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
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
            _registryEditProblem = problem ?? (result is null ? "The value could not be captured." : null);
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
            { _registryEditProblem = "The Registry listing or focus changed. Esc, read it again and review anew."; return; }
            if (!RegistryValueCodec.TryParse(previous.Type, FieldText, _registryEditRaw, out var bytes, out var error))
            { _registryEditProblem = error; return; }
            if (!_registryEditRaw && previous.Type is 1 or 2 &&
                !string.Equals(Encoding.Unicode.GetString(bytes.AsSpan(0, bytes.Length - 2)),
                    FieldText, StringComparison.Ordinal))
            { _registryEditProblem = "Text contains an invalid Unicode character and cannot be stored exactly."; return; }
            if (previous.Data.AsSpan().SequenceEqual(bytes))
            { _registryEditProblem = "The type and bytes are unchanged. Edit the data or press Esc."; return; }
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
            if (_registryEditValue is not { } draft || _registryEditPrevious is not { } previous ||
                _registryEditDesired is not { } desired) return;
            if (!RegistryValueEditCurrent(draft))
            { _registryEditProblem = "The Registry listing or focus changed. Esc, read it again and review anew."; return; }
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
                _status = $"{job.ShortId} Registry value edit accepted; F12 shows its journaled outcome.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryEditProblem = "Registry edit was not admitted: " + ex.Message; }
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
        frame.Put(0, 0, "=^.^=  REGISTRY / EDIT VALUE DATA", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(draft.Parent.Session)), tone: FrameTone.Target);
        frame.Put(2, 0, "PARENT  " + TerminalText.TailCell(TerminalText.PathEvidence(draft.Parent.Path), _width - 9),
            tone: FrameTone.Target);
        string name = draft.Name.Length == 0 ? "(Default)" : draft.Name;
        frame.Put(3, 0, "VALUE  " + TerminalText.TailCell(TerminalText.NameEvidence(name), _width - 8),
            tone: FrameTone.Target);
        if (_registryEditPrevious is { } previous)
        {
            frame.Put(5, 0, "TYPE  " + RegistryValueCodec.TypeName(previous.Type) +
                (_registryEditRaw ? "  ·  raw hex bytes" : "  ·  typed data"), tone: FrameTone.Target);
            frame.Put(6, 0, _registryEditRaw ? "Hex byte pairs; spaces allowed. Native type stays the same." :
                FitKeys(_width, "One line of text or an unsigned number. Native type stays the same.",
                "One line of text or an unsigned number; same native type."), tone: FrameTone.Muted);
            PutField(frame, 8, _registryEditRaw ? "Hex bytes > " : "New data > ");
            frame.Put(10, 0, $"CURRENT  {UiCount(previous.Data.Length)} bytes  ·  SHA-256 {_registryEditOldDigest}",
                limit: _width, tone: FrameTone.Muted);
        }
        else frame.Put(6, 0, _registryEditBusy ? "Capturing the native type and exact current bytes…" :
            "No complete value snapshot is available.", tone: FrameTone.Muted);
        frame.Put(_height - 3, 0, TerminalText.Evidence(_registryEditProblem ??
            (RegistryValueEditCurrent(draft) ? "Enter prepares a separate old/new byte review." :
                FitKeys(_width, "The listing or focus changed; cancel and read the value again.",
                "Listing or focus changed; cancel and read the value again."))), limit: _width,
            tone: _registryEditProblem is null && RegistryValueEditCurrent(draft) ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 1, 0, "Enter Review exact change   Esc Keep value", tone: FrameTone.Accent);
    }

    private static string SpacedHex(byte[] data) =>
        string.Join(' ', data.Select(value => value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));

    private void DrawRegistryEditValueReview(TerminalFrame frame)
    {
        if (_registryEditValue is not { } draft || _registryEditPrevious is not { } previous ||
            _registryEditDesired is not { } desired) return;
        frame.Put(0, 0, "=^.^=  REGISTRY / REVIEW VALUE EDIT", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(draft.Parent.Session)), tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        string name = draft.Name.Length == 0 ? "(Default)" : draft.Name;
        // The old data beside the new, so they can be compared before Y, not only their digests (M-63): a raw value as its
        // bytes on both sides, text and numbers as the field shows them.
        var (oldData, newData) = _registryEditRaw
            ? ("OLD bytes  " + SpacedHex(previous.Data), "NEW bytes  " + SpacedHex(desired.Data))
            : ("OLD data  " + TerminalText.Evidence(_registryEditOldInput ?? ""), "NEW data  " + TerminalText.Evidence(FieldText));
        var details = new List<(string, FrameTone)>
        {
            ("PARENT key  " + TerminalText.PathEvidence(draft.Parent.Path), FrameTone.Target),
            ("VALUE name  " + TerminalText.NameEvidence(name), FrameTone.Target),
            ("TARGET value  " + TerminalText.PathEvidence(draft.Parent.Path, '\\', name), FrameTone.Target),
            ("NATIVE type  " + RegistryValueCodec.TypeName(previous.Type) + " (preserved)", FrameTone.Default),
            ($"BEFORE  {UiCount(previous.Data.Length)} bytes  ·  SHA-256 {_registryEditOldDigest}", FrameTone.Warning),
            ($"AFTER   {UiCount(desired.Data.Length)} bytes  ·  SHA-256 {_registryEditNewDigest}", FrameTone.Success),
            (oldData, FrameTone.Warning),
            (newData, FrameTone.Default),
            ("", FrameTone.Default),
            ("SCOPE  One HKCU value; the key and other values stay.", FrameTone.Default),
            ("CONFLICT  Changed or missing original refuses at execution.", FrameTone.Warning),
            ("OUTCOME  Job journal and guarded Undo while these bytes remain.", FrameTone.Muted),
        };
        if (TerminalText.NeedsScalarEvidence(draft.Name))
            details.Insert(3, ("Name scalars  " + TerminalText.ScalarEvidence(draft.Name), FrameTone.Muted));
        DrawDetails(frame, details, 3, _height - 3);
        if (_registryEditProblem is { } problem)
            frame.Put(_height - 3, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        else if (!RegistryValueEditCurrent(draft))
            frame.Put(_height - 3, 0, "Listing or focus changed; cancel and review again.", tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, "Y submits this edit; the job rechecks the exact old bytes.", tone: FrameTone.Success);
        frame.Put(_height - 2, 0, "Up/Down PgUp/PgDn scroll; approval is a separate keypress.", tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Y Apply value edit   Esc Edit data", tone: FrameTone.Accent);
    }
}
