using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Platform.Windows;
using System.ComponentModel;

namespace FileCat.Terminal;

/// <summary>Typed Windows Registry navigation and narrowly reviewed HKCU key creation.</summary>
internal sealed partial class LocalTerminalSession
{
    private EntryData? _registryEvidence;
    private Location? _registryEvidenceLocation;
    private sealed record RegistryCreateDraft(ListingModel Listing, Location Parent, int Generation, string Name);
    private RegistryCreateDraft? _registryCreate;
    private string? _registryCreateProblem;

    private static bool RegistryHkcuWritable(Location? location) => OperatingSystem.IsWindows() &&
        location is { Scheme: Schemes.Registry } registry &&
        (registry.Path.Equals("HKCU", StringComparison.OrdinalIgnoreCase) ||
         registry.Path.StartsWith("HKCU\\", StringComparison.OrdinalIgnoreCase)) &&
        !RegistryAliases.IsAliasPath(registry.Path);

    private bool RegistryCreateCurrent(RegistryCreateDraft draft) => !_disposed && !_exitWhenIdle && !_foregroundLost &&
        ReferenceEquals(Active, draft.Listing) && Active.Location == draft.Parent &&
        Active.Generation == draft.Generation && Active.State == ListingState.Complete &&
        !Active.IsRefreshing && Active.Issues.Count == 0 && RegistryHkcuWritable(draft.Parent);

    private void OpenRegistryCreateKey()
    {
        if (!RegistryHkcuWritable(Active.Location))
        { _status = "New Registry keys are available under HKCU only; choose an ordinary HKCU key."; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = "Wait for a complete Registry listing before creating a key; R reads it again."; return; }
        _registryCreate = new RegistryCreateDraft(Active, Active.Location!, Active.Generation, "");
        _registryCreateProblem = null;
        _field.Set("", 255);
        _page = Page.RegistryCreateForm;
    }

    private static string? RegistryCreateNameProblem(string name)
    {
        if (name.Length == 0) return "Enter one new Registry key name.";
        if (name.Length > 255) return "This terminal review accepts at most 255 characters in a key name.";
        if (name is "." or ".." || name.Contains('\\') || name.Contains('\0'))
            return "Enter one key name without a path separator or dot-only component.";
        return TerminalText.ControlNameProblem(name);
    }

    private static string? RegistryCreateTargetProblem(Location parent, string name)
    {
        try
        {
            using var key = WindowsRegistryProvider.Open(parent, writable: false);
            return RegistryRaw.SubKeyExists(key, name) ? "This key already exists. Choose another name." : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or
                                   InvalidOperationException or ArgumentException or System.Security.SecurityException)
        { return "The parent key or target could not be checked: " + ex.Message; }
    }

    private void RegistryCreateFormKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseRegistryCreate(); return; }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            if (_registryCreate is not { } draft) return;
            if (!RegistryCreateCurrent(draft))
            { _registryCreateProblem = "The Registry listing changed. Esc, read it again and start a fresh review."; return; }
            string name = FieldText;
            _registryCreateProblem = RegistryCreateNameProblem(name) ?? RegistryCreateTargetProblem(draft.Parent, name);
            if (_registryCreateProblem is not null) return;
            _registryCreate = draft with { Name = name };
            _detailOffset = 0;
            _page = Page.RegistryCreateReview;
            return;
        }
        if (Edit(key, text)) _registryCreateProblem = null;
    }

    private void RegistryCreateReviewKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape") { _registryCreateProblem = null; _page = Page.RegistryCreateForm; return; }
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
            if (_registryCreate is not { } draft) return;
            if (!RegistryCreateCurrent(draft))
            { _registryCreateProblem = "The Registry listing changed. Esc twice, read it again and start a fresh review."; return; }
            _registryCreateProblem = RegistryCreateNameProblem(draft.Name) ??
                RegistryCreateTargetProblem(draft.Parent, draft.Name);
            if (_registryCreateProblem is not null) return;
            var change = new RegistryChange(RegistryAction.CreateKey, draft.Parent, draft.Name);
            try
            {
                var job = _jobs.Submit(new JobRequest
                {
                    Kind = JobKind.Registry, Registry = change, Destination = draft.Parent,
                    Description = RegistryChangeRunner.Describe(change),
                });
                CloseRegistryCreate();
                _status = $"{job.ShortId} new Registry key accepted; F12 shows its journaled outcome.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryCreateProblem = "Registry change was not admitted: " + ex.Message; }
        }
    }

    private void CloseRegistryCreate()
    {
        _registryCreate = null;
        _registryCreateProblem = null;
        ClosePage(page => page is Page.RegistryCreateForm or Page.RegistryCreateReview);
        _field.Set("");
    }

    private bool RefuseRegistryPanelCommand(KeyChord key, string? text)
    {
        if (key == new KeyChord("R", KeyMods.None))
        { Active.Refresh(); _status = "Reading this Registry key again; no values are changed."; return true; }
        if (key == new KeyChord("A", KeyMods.None) && Active.TryGetFocused(out var detail) &&
            detail.Tag is RegistryRowInfo)
        { OpenRegistryEvidence(detail); return true; }
        if (key.Mods == KeyMods.None && key.Key is
            "Escape" or "Tab" or "Up" or "Down" or "PageUp" or "PageDown" or "Home" or "End" or
            "Enter" or "O" or "S" or "N" or "P" or "C" or "U" or "Space" or "Insert") return false;
        if (TerminalInput.IsTypedText(key, text) && text is "/" or "," or "." or "[" or "]" or "+" or "-" or "*") return false;
        if (key.Mods == KeyMods.Shift && key.Key is "Up" or "Down") return false;
        if (key == new KeyChord("F12", KeyMods.None) || key == new KeyChord("J", KeyMods.Ctrl)) return false;
        string? command = _keymap.Resolve(key, CommandContext.Panel);
        if (command == CommandIds.MakeDirectory) { OpenRegistryCreateKey(); return true; }
        if (command == CommandIds.Copy && Active.TryGetFocused(out var copyValue) &&
            copyValue.Kind == EntryKind.RegistryValue)
        { OpenRegistryCopyValue(); return true; }
        if (command == CommandIds.Copy && Active.TryGetFocused(out var copyKey) &&
            copyKey.Kind == EntryKind.RegistryKey)
        { OpenRegistryCopyKey(); return true; }
        if (key == new KeyChord("T", KeyMods.None) || command == CommandIds.EditNew)
        { OpenRegistryNewValue(); return true; }
        if (command == CommandIds.Edit && Active.TryGetFocused(out var editable) &&
            editable.Kind == EntryKind.RegistryValue)
        { OpenRegistryEditValue(); return true; }
        if (command == CommandIds.Rename && Active.TryGetFocused(out var renamable) &&
            renamable.Kind == EntryKind.RegistryValue)
        { OpenRegistryRenameValue(); return true; }
        if (command == CommandIds.Rename && Active.TryGetFocused(out renamable) &&
            renamable.Kind == EntryKind.RegistryKey)
        { OpenRegistryRenameKey(); return true; }
        if ((command is CommandIds.Delete or CommandIds.DeletePermanent) &&
            Active.TryGetFocused(out var value) && value.Kind == EntryKind.RegistryValue)
        { OpenRegistryDeleteValue(); return true; }
        if ((command is CommandIds.Delete or CommandIds.DeletePermanent) &&
            Active.TryGetFocused(out var keyEntry) && keyEntry.Kind == EntryKind.RegistryKey)
        { OpenRegistryDeleteKey(); return true; }
        if (command is CommandIds.NewTab or CommandIds.CloseTab or CommandIds.NextTab or
            CommandIds.PreviousTab or CommandIds.OpenInNewTab or CommandIds.Parent or CommandIds.Back or
            CommandIds.Forward or CommandIds.SortName or CommandIds.SortExtension or CommandIds.SortTime or
            CommandIds.SortSize or CommandIds.SortNone or CommandIds.MarkAll or CommandIds.MarkNone or
            CommandIds.ContextMenu or CommandIds.Undo || key == new KeyChord("C", KeyMods.None)) return false;
        _status = RegistryHkcuWritable(Active.Location)
            ? "Registry file actions are unavailable. F5 copies one value to an HKCU TARGET key."
            : "Registry browsing is read-only here. Enter opens a key or value preview; Ctrl+L opens a Registry path.";
        return true;
    }

    private void DrawRegistryCreateForm(TerminalFrame frame)
    {
        if (_registryCreate is not { } draft) return;
        frame.Put(0, 0, "=^.^=  REGISTRY / NEW HKCU KEY", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(draft.Parent.Session)), tone: FrameTone.Target);
        frame.Put(2, 0, "PARENT  " + TerminalText.TailCell(TerminalText.PathEvidence(draft.Parent.Path), _width - 9),
            tone: FrameTone.Target);
        frame.PutRule(3, 0, Math.Max(1, _width - 1));
        frame.Put(5, 0, FitKeys(_width, "One empty subkey will be created. Existing keys and values stay as they are.",
                "Creates one empty subkey; existing keys and values stay."), limit: _width);
        PutField(frame, 7, "New key name > ");
        if (FieldText.Length > 0)
            frame.Put(9, 0, "TARGET  " + TerminalText.TailCell(TerminalText.PathEvidence(draft.Parent.Path + "\\" + FieldText),
                    _width - 9),
                limit: _width, tone: FrameTone.Target);
        if (_registryCreateProblem is { } problem)
            frame.Put(_height - 3, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        else if (!RegistryCreateCurrent(draft))
            frame.Put(_height - 3, 0, "The listing changed; cancel and read the parent again.", tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, "Enter checks the target before the separate approval screen.", tone: FrameTone.Muted);
        frame.Put(_height - 2, 0, "The job rechecks that the new key is absent before writing.", tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Enter Review   Esc Cancel", tone: FrameTone.Accent);
    }

    private void DrawRegistryCreateReview(TerminalFrame frame)
    {
        if (_registryCreate is not { } draft) return;
        frame.Put(0, 0, "=^.^=  REGISTRY / REVIEW NEW KEY", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(draft.Parent.Session)), tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(string, FrameTone)>
        {
            ("PARENT key  " + TerminalText.PathEvidence(draft.Parent.Path), FrameTone.Target),
            ("NEW KEY name  " + TerminalText.NameEvidence(draft.Name), FrameTone.Success),
            ("TARGET key  " + TerminalText.PathEvidence(draft.Parent.Path + "\\" + draft.Name), FrameTone.Target),
            ("", FrameTone.Default),
            ("SCOPE  One new empty HKCU key; no values or child keys.", FrameTone.Default),
            ("AUTHORITY  Current Windows account; no elevation or broker.", FrameTone.Muted),
            ("CONFLICT  Existing key refuses; it is never replaced.", FrameTone.Warning),
            ("OUTCOME  Job journal and guarded Undo if creation commits.", FrameTone.Muted),
        };
        if (TerminalText.NeedsScalarEvidence(draft.Name))
            details.Insert(3, ("Name scalars  " + TerminalText.ScalarEvidence(draft.Name), FrameTone.Muted));
        DrawDetails(frame, details, 3, _height - 3);
        if (_registryCreateProblem is { } problem)
            frame.Put(_height - 3, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        else if (!RegistryCreateCurrent(draft))
            frame.Put(_height - 3, 0, "Listing changed; cancel and review again.", tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, "Y submits exactly this key; the job checks absence again.", tone: FrameTone.Success);
        frame.Put(_height - 2, 0, "Up/Down PgUp/PgDn scroll; approval is a separate keypress.", tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Y Create key   Esc Edit name", tone: FrameTone.Accent);
    }

    private void OpenRegistryEvidence(EntryData entry)
    {
        if (Active.Location is not { Scheme: Schemes.Registry } location || entry.Tag is not RegistryRowInfo) return;
        _registryEvidence = entry;
        _registryEvidenceLocation = location;
        _detailOffset = 0;
        _page = Page.RegistryEvidence;
    }

    private void RegistryEvidenceKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key is "Escape" or "Enter")
        { _registryEvidence = null; _registryEvidenceLocation = null; _page = Page.Panels; return; }
        if (key.Key == "R")
        {
            _registryEvidence = null;
            _registryEvidenceLocation = null;
            _page = Page.Panels;
            Active.Refresh();
            _status = "Reading the Registry key again; the earlier preview was a snapshot.";
            return;
        }
        int step = Math.Max(1, _height - 6);
        switch (key.Key)
        {
            case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); break;
            case "Down": _detailOffset++; break;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - step); break;
            case "PageDown": _detailOffset += step; break;
            case "Home": _detailOffset = 0; break;
            case "End": _detailOffset = int.MaxValue; break;
        }
    }

    private void DrawRegistryEvidence(TerminalFrame frame)
    {
        if (_registryEvidence is not { } entry || _registryEvidenceLocation is not { } location ||
            entry.Tag is not RegistryRowInfo info) return;
        frame.Put(0, 0, "=^.^=  REGISTRY / READ-ONLY EVIDENCE", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "VIEW  " + TerminalText.Evidence(WindowsRegistryProvider.ViewLabel(location.Session)),
            tone: FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        string name = entry.Name.Length == 0 ? "(Default)" : entry.Name;
        var details = new List<(string, FrameTone)>
        {
            ("Parent key  " + TerminalText.PathEvidence(location.Path), FrameTone.Target),
            ("Entry  " + TerminalText.Evidence(name), FrameTone.Target),
            ("Kind  " + TerminalText.Evidence(info.KindText), FrameTone.Default),
            ("Snapshot  Bounded preview from this key's last listing; R reads again.", FrameTone.Muted),
            ("", FrameTone.Default),
            ("VALUE / DETAILS", FrameTone.Accent),
            (TerminalText.Evidence(info.DetailsText), FrameTone.Default),
        };
        if (info.LinkTarget is { } target)
            details.Add(("Link target  " + TerminalText.PathEvidence(target), FrameTone.Warning));
        details.Add(("No Registry value or key is changed by this view.", FrameTone.Muted));
        DrawDetails(frame, details, 3, _height - 2);
        frame.Put(_height - 1, 0, "Up/Down PgUp/PgDn Scroll   R Read again   Enter/Esc Back", tone: FrameTone.Accent);
    }
}
