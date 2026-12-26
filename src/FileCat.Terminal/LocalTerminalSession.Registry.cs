using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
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
    private LocalizedText? _registryCreateProblem;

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
        { _status = RegistryMsg.NewRegistryKeysAvailableUnderHkcuText; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = RegistryMsg.WaitToCreateKeyText(ReadAgainChord); return; }
        _registryCreate = new RegistryCreateDraft(Active, Active.Location!, Active.Generation, "");
        _registryCreateProblem = null;
        _field.Set("", 255);
        _page = Page.RegistryCreateForm;
    }

    private static LocalizedText? RegistryCreateNameProblem(string name)
    {
        if (name.Length == 0) return RegistryMsg.EnterOneNewRegistryKeyNameText;
        if (name.Length > 255) return RegistryMsg.ThisTerminalReviewAcceptsAtMostText;
        if (name is "." or ".." || name.Contains('\\') || name.Contains('\0'))
            return RegistryMsg.EnterOneKeyNameWithoutPathText;
        return TerminalText.ControlNameProblem(name);
    }

    private static LocalizedText? RegistryCreateTargetProblem(Location parent, string name)
    {
        try
        {
            using var key = WindowsRegistryProvider.Open(parent, writable: false);
            return RegistryRaw.SubKeyExists(key, name) ? RegistryMsg.ThisKeyAlreadyExistsChooseAnotherText : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or
                                   InvalidOperationException or ArgumentException or System.Security.SecurityException)
        { return RegistryMsg.ParentOrTargetNotCheckedText(ErrorText.ForPeople(ex)); }
    }

    private void RegistryCreateFormKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseRegistryCreate(); return; }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            if (_registryCreate is not { } draft) return;
            if (!RegistryCreateCurrent(draft))
            { _registryCreateProblem = RegistryMsg.RegistryListingChangedEscReadItText(); return; }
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
        int step = DetailStep(_height - 7);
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
            { _registryCreateProblem = RegistryMsg.RegistryListingChangedEscTwiceReadText(); return; }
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
                _status = RegistryMsg.IdNewRegistryKeyAcceptedF12Text(job.ShortId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryCreateProblem = RegistryMsg.ChangeNotAdmittedText(ErrorText.ForPeople(ex)); }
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
        { Active.Refresh(); _status = RegistryMsg.ReadingThisRegistryKeyAgainNoText; return true; }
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
            CommandIds.ContextMenu or CommandIds.Undo || key == new KeyChord("C", KeyMods.None) || IsActionsChord(key, command))
            return false;
        _status = RegistryHkcuWritable(Active.Location) ? RegistryMsg.FileActionsUnavailableText() : RegistryMsg.BrowsingReadOnlyText();
        return true;
    }

    /// <summary>Which of the views that Windows has of its Registry a location is in.</summary>
    private static void PutRegistryView(TerminalFrame frame, Location location) =>
        frame.Put(1, 0, Fmt.Gap(RegistryMsg.ViewLabelText, WindowsRegistryProvider.ViewLabel(location.Session)), tone: FrameTone.Target);

    private void PutRegistryViews(TerminalFrame frame, Location source, Location target) =>
        frame.Put(1, 0, TerminalText.InRow(3, Fmt.Gap(RegistryMsg.SourceViewLabelText, WindowsRegistryProvider.ViewLabel(source.Session)),
            Fmt.Gap(RegistryMsg.TargetViewLabelText, WindowsRegistryProvider.ViewLabel(target.Session))), limit: _width, tone: FrameTone.Target);

    /// <summary>The name of a value as the pages show it: the one without a name has the word that Windows shows for it.</summary>
    private static string RegistryValueName(string name) => name.Length == 0 ? RegistryMsg.DefaultValueNameText.ToString() : name;

    /// <summary>How many keys, values and bytes a key holds.</summary>
    private static LocalizedText RegistryKeyScope(int keys, int values, long bytes) =>
        Dotted(RegistryMsg.KeysText(keys), RegistryMsg.ValuesText(values), LocalizedText.Of(MessageArg.Size(bytes, SizeStyle.Exact)));

    /// <summary>How many bytes the data of a value have, and their checksum.</summary>
    private static LocalizedText RegistryData(int length, string? digest) =>
        Dotted(LocalizedText.Of(MessageArg.Size(length, SizeStyle.Exact)), RegistryMsg.Sha256Text(digest ?? ""));

    /// <summary>The same after a label that names the bytes.</summary>
    private static LocalizedText RegistryExactBytes(int length, string? digest) =>
        Fmt.Gap(RegistryMsg.ExactBytesLabelText, Dotted(NumberAlone(length), RegistryMsg.Sha256Text(digest ?? "")));

    private void DrawRegistryCreateForm(TerminalFrame frame)
    {
        if (_registryCreate is not { } draft) return;
        frame.PutTitle(RegistryMsg.NewKeyTitleText);
        PutRegistryView(frame, draft.Parent);
        PutPathEnd(frame, 2, RegistryMsg.ParentLabelText, TerminalText.PathEvidence(draft.Parent.Path), FrameTone.Target);
        frame.PutRule(3, 0, Math.Max(1, _width - 1));
        frame.Put(5, 0, FitKeys(_width, RegistryMsg.OneEmptySubkeyWillCreatedExisting()), limit: _width);
        PutField(frame, 7, RegistryMsg.NewKeyNameFieldText);
        if (FieldText.Length > 0)
            PutPathEnd(frame, 9, RegistryMsg.TargetLabelText, TerminalText.PathEvidence(draft.Parent.Path + "\\" + FieldText), FrameTone.Target);
        if (_registryCreateProblem is { } problem)
            frame.Put(_height - 3, 0, problem, limit: _width, tone: FrameTone.Warning);
        else if (!RegistryCreateCurrent(draft))
            frame.Put(_height - 3, 0, RegistryMsg.ListingChangedCancelReadParentAgainText, tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, RegistryMsg.EnterChecksTargetBeforeSeparateApprovalText(), tone: FrameTone.Muted);
        frame.Put(_height - 2, 0, RegistryMsg.JobRechecksThatNewKeyAbsentText, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, RegistryMsg.EnterReviewEscCancelText(), tone: FrameTone.Accent);
    }

    private void DrawRegistryCreateReview(TerminalFrame frame)
    {
        if (_registryCreate is not { } draft) return;
        frame.PutTitle(RegistryMsg.ReviewNewKeyTitleText);
        PutRegistryView(frame, draft.Parent);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(LocalizedText Text, FrameTone Tone)>
        {
            (Fmt.Gap(RegistryMsg.ParentKeyLabelText, TerminalEvidence.Path(draft.Parent.Path)), FrameTone.Target),
            (Fmt.Gap(RegistryMsg.NewKeyNameLabelText, TerminalEvidence.Name(draft.Name)), FrameTone.Success),
            (Fmt.Gap(RegistryMsg.TargetKeyLabelText, TerminalEvidence.Path(draft.Parent.Path + "\\" + draft.Name)), FrameTone.Target),
            EmptyRow,
            (Fmt.Gap(RegistryMsg.ScopeLabelText, RegistryMsg.NewKeyScopeText), FrameTone.Default),
            (Fmt.Gap(RegistryMsg.AuthorityLabelText, RegistryMsg.CurrentAccountOnlyText), FrameTone.Muted),
            (Fmt.Gap(RegistryMsg.ConflictLabelText, RegistryMsg.NewKeyConflictText), FrameTone.Warning),
            (Fmt.Gap(RegistryMsg.OutcomeLabelText, RegistryMsg.NewKeyOutcomeText), FrameTone.Muted),
        };
        if (TerminalText.NeedsScalarEvidence(draft.Name))
            details.Insert(3, (Fmt.Gap(RegistryMsg.NameScalarsLabelText, TerminalEvidence.Escaped(TerminalText.ScalarEvidence(draft.Name))), FrameTone.Muted));
        DrawDetails(frame, details, 3, _height - 3);
        if (_registryCreateProblem is { } problem)
            frame.Put(_height - 3, 0, problem, limit: _width, tone: FrameTone.Warning);
        else if (!RegistryCreateCurrent(draft))
            frame.Put(_height - 3, 0, RegistryMsg.ListingChangedCancelReviewAgainText, tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, RegistryMsg.YSubmitsExactlyThisKeyJobText(), tone: FrameTone.Success);
        frame.Put(_height - 2, 0, RegistryMsg.UpDownPgUpPgDnScrollApprovalText(), tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, RegistryMsg.YCreateKeyEscEditNameText(), tone: FrameTone.Accent);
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
            _status = RegistryMsg.ReadingRegistryKeyAgainEarlierPreviewText;
            return;
        }
        int step = DetailStep(_height - 6);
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
        frame.PutTitle(RegistryMsg.EvidenceTitleText);
        PutRegistryView(frame, location);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        string name = RegistryValueName(entry.Name);
        var details = new List<(LocalizedText Text, FrameTone Tone)>
        {
            (Fmt.Gap(RegistryMsg.EvidenceParentKeyLabelText, TerminalEvidence.Path(location.Path)), FrameTone.Target),
            (Fmt.Gap(RegistryMsg.EntryLabelText, TerminalEvidence.OutsideText(name)), FrameTone.Target),
            (Fmt.Gap(RegistryMsg.KindLabelText, info.Kind), FrameTone.Default),
            (Fmt.Gap(RegistryMsg.SnapshotLabelText, RegistryMsg.SnapshotOfLastListingText()), FrameTone.Muted),
            EmptyRow,
            (RegistryMsg.ValueDetailsHeadingText, FrameTone.Accent),
            (TerminalEvidence.WithValues(info.Details, TerminalText.Evidence), FrameTone.Default),
        };
        if (info.LinkTarget is { } target)
            details.Add((Fmt.Gap(RegistryMsg.LinkTargetLabelText, TerminalEvidence.Path(target)), FrameTone.Warning));
        details.Add((RegistryMsg.NoRegistryValueKeyChangedByText, FrameTone.Muted));
        DrawDetails(frame, details, 3, _height - 2);
        frame.Put(_height - 1, 0, RegistryMsg.UpDownPgUpPgDnScrollRText(), tone: FrameTone.Accent);
    }
}
