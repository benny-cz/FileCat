using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Platform.Windows;

namespace FileCat.Terminal;

/// <summary>Creates one absent HKCU value through the same typed bytes and job guard as the desktop.</summary>
internal sealed partial class LocalTerminalSession
{
    private static readonly uint[] RegistryNewTypes = [1, 4, 3]; // REG_SZ, REG_DWORD, REG_BINARY.
    private sealed record RegistryNewValueDraft(ListingModel Listing, Location Parent, int Generation, string Name);
    private RegistryNewValueDraft? _registryNewValue;
    private RegistryValueSnapshot? _registryNewDesired;
    private string? _registryNewDigest;
    private string? _registryNewProblem;
    private int _registryNewTypeIndex;

    private bool RegistryNewValueCurrent(RegistryNewValueDraft draft) =>
        !_disposed && !_exitWhenIdle && !_foregroundLost && RegistryHkcuWritable(draft.Parent) &&
        ReferenceEquals(Active, draft.Listing) && Active.Location == draft.Parent &&
        Active.Generation == draft.Generation && Active.State == ListingState.Complete &&
        !Active.IsRefreshing && Active.Issues.Count == 0;

    private void OpenRegistryNewValue()
    {
        if (!RegistryHkcuWritable(Active.Location))
        { _status = "New Registry values are available under HKCU only."; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = "Wait for a complete Registry listing before creating a value; R reads it again."; return; }
        CloseRegistryNewValue();
        _registryNewValue = new RegistryNewValueDraft(Active, Active.Location!, Active.Generation, "");
        _registryNewTypeIndex = 0;
        _field.Set("", 255);
        _page = Page.RegistryNewValueName;
    }

    private static string? RegistryNewValueNameProblem(string name)
    {
        if (name.Length > 255) return "This terminal review accepts at most 255 characters in a value name.";
        if (name.Contains('\0')) return "A Registry value name cannot contain NUL.";
        return TerminalText.ControlNameProblem(name);
    }

    private static string? RegistryNewValueTargetProblem(Location parent, string name)
    {
        try
        {
            using var key = WindowsRegistryProvider.Open(parent, writable: false);
            return RegistryRaw.ReadIfPresent(key, name, RegistryRaw.PreviewLimit) is null ? null :
                "A value with this name already exists. Select it to edit rather than replacing it.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or
                                   InvalidOperationException or ArgumentException or System.Security.SecurityException)
        { return "The parent key or value could not be checked: " + ex.Message; }
    }

    private void RegistryNewValueNameKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseRegistryNewValue(); return; }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            if (_registryNewValue is not { } draft) return;
            if (!RegistryNewValueCurrent(draft))
            { _registryNewProblem = "The Registry listing changed. Esc, read it again and start a fresh review."; return; }
            string name = FieldText;
            _registryNewProblem = RegistryNewValueNameProblem(name) ?? RegistryNewValueTargetProblem(draft.Parent, name);
            if (_registryNewProblem is not null) return;
            _registryNewValue = draft with { Name = name };
            _field.Set("", 1024);
            _page = Page.RegistryNewValueData;
            return;
        }
        if (Edit(key, text)) _registryNewProblem = null;
    }

    private void RegistryNewValueDataKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            if (_registryNewValue is { } draft) _field.Set(draft.Name, 255);
            _registryNewProblem = null;
            _page = Page.RegistryNewValueName;
            return;
        }
        if (key == new KeyChord("Tab", KeyMods.None))
        { _registryNewTypeIndex = (_registryNewTypeIndex + 1) % RegistryNewTypes.Length; _registryNewProblem = null; return; }
        if (key == new KeyChord("Tab", KeyMods.Shift))
        { _registryNewTypeIndex = (_registryNewTypeIndex + RegistryNewTypes.Length - 1) % RegistryNewTypes.Length;
            _registryNewProblem = null; return; }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            if (_registryNewValue is not { } draft) return;
            if (!RegistryNewValueCurrent(draft))
            { _registryNewProblem = "The Registry listing changed. Esc twice, read it again and review anew."; return; }
            uint type = RegistryNewTypes[_registryNewTypeIndex];
            if (!RegistryValueCodec.TryParse(type, FieldText, rawHex: type == 3, out var bytes, out var error))
            { _registryNewProblem = error; return; }
            if (type == 1 && !string.Equals(Encoding.Unicode.GetString(bytes.AsSpan(0, bytes.Length - 2)),
                    FieldText, StringComparison.Ordinal))
            { _registryNewProblem = "Text contains an invalid Unicode character and cannot be stored exactly."; return; }
            _registryNewDesired = new RegistryValueSnapshot(type, bytes);
            _registryNewDigest = Convert.ToHexString(SHA256.HashData(bytes));
            _registryNewProblem = null;
            _detailOffset = 0;
            _page = Page.RegistryNewValueReview;
            return;
        }
        if (Edit(key, text)) _registryNewProblem = null;
    }

    private void RegistryNewValueReviewKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape") { _registryNewProblem = null; _page = Page.RegistryNewValueData; return; }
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
            if (_registryNewValue is not { } draft || _registryNewDesired is not { } desired) return;
            if (!RegistryNewValueCurrent(draft))
            { _registryNewProblem = "The Registry listing changed. Esc back and review it again."; return; }
            _registryNewProblem = RegistryNewValueNameProblem(draft.Name) ??
                RegistryNewValueTargetProblem(draft.Parent, draft.Name);
            if (_registryNewProblem is not null) return;
            var change = new RegistryChange(RegistryAction.SetValue, draft.Parent, draft.Name, Desired: desired);
            try
            {
                var job = _jobs.Submit(new JobRequest
                {
                    Kind = JobKind.Registry, Registry = change, Destination = draft.Parent,
                    Description = RegistryChangeRunner.Describe(change),
                });
                CloseRegistryNewValue();
                _status = $"{job.ShortId} new Registry value accepted; F12 shows its journaled outcome.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryNewProblem = "Registry value was not admitted: " + ex.Message; }
        }
    }

    private void CloseRegistryNewValue()
    {
        _registryNewValue = null;
        _registryNewDesired = null;
        _registryNewDigest = null;
        _registryNewProblem = null;
        ClosePage(page => page is Page.RegistryNewValueName or Page.RegistryNewValueData or Page.RegistryNewValueReview);
        _field.Set("");
    }

    private void DrawRegistryNewValueName(TerminalFrame frame)
    {
        if (_registryNewValue is not { } draft) return;
        frame.Put(0, 0, "=^.^=  REGISTRY / NEW VALUE NAME", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(draft.Parent.Session)), tone: FrameTone.Target);
        frame.Put(2, 0, "PARENT  " + TerminalText.TailCell(TerminalText.PathEvidence(draft.Parent.Path), _width - 9),
            tone: FrameTone.Target);
        frame.Put(4, 0, FitKeys(_width, "One absent HKCU value. Empty name selects the (Default) value.",
                "One absent HKCU value; an empty name means (Default)."), tone: FrameTone.Muted);
        PutField(frame, 6, "Value name > ");
        frame.Put(8, 0, "NAME  " + TerminalText.NameEvidence(FieldText.Length == 0 ? "(Default)" : FieldText),
            limit: _width, tone: FrameTone.Target);
        frame.Put(_height - 3, 0, TerminalText.Evidence(_registryNewProblem ??
            (RegistryNewValueCurrent(draft) ? "Enter checks that this value is absent." :
                "The listing changed; cancel and read the parent again.")), limit: _width,
            tone: _registryNewProblem is null && RegistryNewValueCurrent(draft) ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 1, 0, "Enter Next: data and type   Esc Cancel", tone: FrameTone.Accent);
    }

    private void DrawRegistryNewValueData(TerminalFrame frame)
    {
        if (_registryNewValue is not { } draft) return;
        uint type = RegistryNewTypes[_registryNewTypeIndex];
        frame.Put(0, 0, "=^.^=  REGISTRY / NEW VALUE DATA", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "PARENT  " + TerminalText.TailCell(TerminalText.PathEvidence(draft.Parent.Path), _width - 9),
            tone: FrameTone.Target);
        frame.Put(2, 0, "NAME  " + TerminalText.TailCell(TerminalText.NameEvidence(draft.Name.Length == 0 ? "(Default)" : draft.Name),
            _width - 7), tone: FrameTone.Target);
        frame.Put(4, 0, "TYPE  " + RegistryValueCodec.TypeName(type) + "   Tab cycles text / DWORD / hex",
            tone: FrameTone.Target);
        frame.Put(5, 0, type == 1 ? "Stored UTF-16 text; no variable expansion." : type == 4 ?
            "Unsigned decimal or 0x hexadecimal (32 bits)." : "Hex byte pairs; spaces allowed.", tone: FrameTone.Muted);
        PutField(frame, 7, type == 3 ? "Hex bytes > " : type == 4 ? "Number > " : "Text > ");
        frame.Put(9, 0, FitKeys(_width, "One line, at most 1,024 characters; the review shows encoded bytes.",
                "One line, at most 1,024 characters; review shows the bytes."),
            tone: FrameTone.Muted);
        frame.Put(_height - 3, 0, TerminalText.Evidence(_registryNewProblem ??
            "Enter encodes exact bytes for the separate approval screen."), limit: _width,
            tone: _registryNewProblem is null ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 1, 0, "Tab Type   Enter Review bytes   Esc Name", tone: FrameTone.Accent);
    }

    private void DrawRegistryNewValueReview(TerminalFrame frame)
    {
        if (_registryNewValue is not { } draft || _registryNewDesired is not { } desired) return;
        frame.Put(0, 0, "=^.^=  REGISTRY / REVIEW NEW VALUE", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(draft.Parent.Session)), tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(string, FrameTone)>
        {
            ("PARENT key  " + TerminalText.PathEvidence(draft.Parent.Path), FrameTone.Target),
            ("VALUE name  " + TerminalText.NameEvidence(draft.Name.Length == 0 ? "(Default)" : draft.Name), FrameTone.Target),
            ("TARGET value  " + TerminalText.PathEvidence(draft.Parent.Path, '\\',
                (draft.Name.Length == 0 ? "(Default)" : draft.Name)), FrameTone.Target),
            ("TYPE  " + RegistryValueCodec.TypeName(desired.Type), FrameTone.Default),
            ($"EXACT bytes  {UiCount(desired.Data.Length)}  ·  SHA-256 {_registryNewDigest}", FrameTone.Default),
            ("DATA  " + TerminalText.Evidence(FieldText), FrameTone.Default),
            ("", FrameTone.Default),
            ("SCOPE  One new HKCU value; the key and other values stay.", FrameTone.Default),
            ("CONFLICT  Existing value refuses; it is never overwritten.", FrameTone.Warning),
            ("OUTCOME  Job journal and guarded Undo while this value is unchanged.", FrameTone.Muted),
        };
        if (TerminalText.NeedsScalarEvidence(draft.Name))
            details.Insert(2, ("Name scalars  " + TerminalText.ScalarEvidence(draft.Name), FrameTone.Muted));
        DrawDetails(frame, details, 3, _height - 3);
        if (_registryNewProblem is { } problem)
            frame.Put(_height - 3, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        else if (!RegistryNewValueCurrent(draft))
            frame.Put(_height - 3, 0, "Listing changed; cancel and review again.", tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, "Y submits exactly these bytes; the job rechecks absence.", tone: FrameTone.Success);
        frame.Put(_height - 2, 0, "Up/Down PgUp/PgDn scroll; approval is a separate keypress.", tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Y Create value   Esc Edit data", tone: FrameTone.Accent);
    }
}
