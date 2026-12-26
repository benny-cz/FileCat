using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Records;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Platform.Windows.Permissions;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private WindowsAccessGrantReview? _windowsGrant;
    private CancellationTokenSource? _windowsGrantStop;
    private LocalizedText? _windowsGrantProblem;
    private bool _windowsGrantBusy;
    private int _windowsGrantGeneration;
    private WindowsGrantPreset _windowsGrantPreset;
    private bool _windowsGrantRemoving;

    /// <summary>
    /// What the removal form shows of its own capture (H-16), readable while a preparation owns the review: the DACL a
    /// removal is prepared against, whether the object is a folder, its hard links, the DACL's digest, and whether that
    /// DACL differs from the one the permissions page read.
    /// </summary>
    private sealed record WindowsRemovalList(WindowsDacl Rules, bool Folder, uint? Links, string Digest, bool Changed);

    private WindowsRemovalList? _windowsRemovalList;

    /// <summary>The digest and rule count of the DACL on the permissions page the removal form was opened from.</summary>
    private string? _windowsRemovalReadDigest;
    private int _windowsRemovalReadRules;

    /// <summary>
    /// The rule the list last brought into view, and whether it keeps it there: a new choice does, at any terminal size,
    /// until PgUp or PgDn scrolls the list away from it.
    /// </summary>
    private int _windowsRemovalShown;
    private bool _windowsRemovalFollows;

    private void OpenWindowsAccessGrant(bool remove = false)
    {
        if (_windowsPermission is not { Binding.Identity.Kind:
            FileCat.Core.Permissions.PermissionObjectKind.File or FileCat.Core.Permissions.PermissionObjectKind.Directory } current)
        { _windowsPermissionProblem = PermissionsMsg.GrantReviewNeedsBoundLocalNtfsText; return; }
        if (WindowsAccessGrantReview.GrantRefusal(current) is { } refusal)
        { _windowsPermissionProblem = refusal; return; }
        if (remove && current.Access.Value?.Acl is WindowsDacl acl &&
            !acl.Entries.Any(WindowsAccessGrantReview.IsRemovable))
        { _windowsPermissionProblem = PermissionsMsg.NoExplicitNonInheritingAllowRuleText; return; }
        if (_windowsProperties?.Summary is not { } properties || _propertiesSource is not { } source ||
            _propertiesPath is not { } path)
        { _windowsPermissionProblem = PermissionsMsg.ReadThisObjectsCurrentPropertiesAgainText; return; }
        CloseWindowsAccessGrant();
        _page = Page.PermissionGrantForm;
        _detailOffset = 0;
        _windowsGrantPreset = WindowsGrantPreset.Read;
        _windowsGrantRemoving = remove;
        if (remove)
        {
            // The form lists the rules of its own capture; what the permissions page read only tells whether they changed.
            _windowsRemovalReadDigest = WindowsAccessGrantReview.DigestOf(current);
            _windowsRemovalReadRules = (current.Access.Value?.Acl as WindowsDacl)?.Entries.Length ?? 0;
        }
        string sid = WindowsAccessGrantReview.CurrentAccountSid ?? "";
        if (remove) _field.Set("", 4);
        else _field.Set(sid, 184, 0, sid.Length);
        _windowsGrantBusy = true;
        int generation = ++_windowsGrantGeneration;
        var stop = _windowsGrantStop = new CancellationTokenSource();
        _ = CaptureWindowsGrantAsync(source, properties, path, generation, stop);
    }

    private async Task CaptureWindowsGrantAsync(ItemRef source, FileDetailsSnapshot properties, string path,
        int generation, CancellationTokenSource stop)
    {
        WindowsAccessGrantReview? captured = null;
        LocalizedText? problem = null;
        try
        {
            captured = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                ct => WindowsAccessGrantReview.Capture(source, properties, ct), stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
        var review = captured;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.PermissionGrantForm) || generation != _windowsGrantGeneration)
            { review?.Dispose(); stop.Dispose(); return; }
            _windowsGrant = review;
            _windowsGrantProblem = problem ?? (review is null ? PermissionsMsg.OriginalNtfsObjectCouldNotBoundText
                : review.Refusal);
            _windowsGrantBusy = false;
            if (_windowsGrantRemoving && review is { Refusal: null }) ListWindowsRemovalRules(review);
            if (ReferenceEquals(_windowsGrantStop, stop)) _windowsGrantStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, () => { review?.Dispose(); stop.Dispose(); })) { review?.Dispose(); stop.Dispose(); }
    }

    /// <summary>
    /// The removal form lists the rules of the capture the removal is prepared against (H-16), not the permissions page's
    /// older read, and says when the two differ. Account names are looked up for the rules it can remove first.
    /// </summary>
    private void ListWindowsRemovalRules(WindowsAccessGrantReview review)
    {
        if (review.BeforeDacl is not { Form: WindowsDaclForm.Entries } acl || review.DaclDigest is not { } digest)
        {
            _windowsGrantProblem = PermissionsMsg.AccessRulesThisObjectCouldNotText;
            return;
        }
        bool changed = _windowsRemovalReadDigest is { } read && !string.Equals(read, digest, StringComparison.Ordinal);
        _windowsRemovalList = new(acl, review.Snapshot.Binding?.Identity.Kind == PermissionObjectKind.Directory,
            review.Snapshot.Binding?.LinkCount, digest, changed);
        RequestWindowsNames(review.Snapshot.Subject.Authority, acl.Entries.Where(WindowsAccessGrantReview.IsRemovable)
            .Concat(acl.Entries).Select(entry => entry.Principal).OfType<Principal>());
    }

    private void WindowsGrantFormKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseWindowsAccessGrant(); return; }
        if (_windowsGrantBusy || _windowsGrant is not { Refusal: null, IsCaptured: true }) return;
        if (_windowsGrantRemoving && key.Mods == KeyMods.None)
        {
            switch (key.Key)
            {
                case "Up": ChooseWindowsRule(-1); return;
                case "Down": ChooseWindowsRule(1); return;
                case "PageDown":
                    _windowsRemovalFollows = false;
                    _detailOffset += Math.Max(1, _detailRows - 1);
                    return;
                case "PageUp":
                    _windowsRemovalFollows = false;
                    _detailOffset = Math.Max(0, _detailOffset - Math.Max(1, _detailRows - 1));
                    return;
            }
        }
        if (!_windowsGrantRemoving && key == new KeyChord("Tab", KeyMods.None))
        {
            _windowsGrantPreset = (WindowsGrantPreset)(((int)_windowsGrantPreset + 1) % 4);
            _windowsGrantProblem = null;
            return;
        }
        if (!_windowsGrantRemoving && key == new KeyChord("Tab", KeyMods.Shift))
        {
            _windowsGrantPreset = (WindowsGrantPreset)(((int)_windowsGrantPreset + 3) % 4);
            _windowsGrantProblem = null;
            return;
        }
        if (key == new KeyChord("Enter", KeyMods.None)) { PrepareWindowsGrant(); return; }
        if (Edit(key, text)) _windowsGrantProblem = null;
    }

    /// <summary>Up and Down choose the previous or next rule the form can remove; the field shows its number.</summary>
    private void ChooseWindowsRule(int step)
    {
        if (_windowsRemovalList is not { } list) return;
        int[] removable = Enumerable.Range(1, list.Rules.Entries.Length)
            .Where(number => WindowsAccessGrantReview.IsRemovable(list.Rules.Entries[number - 1])).ToArray();
        if (removable.Length == 0) return;
        int current = ChosenWindowsRule();
        int next = current == 0 ? removable[0] : step > 0
            ? removable.FirstOrDefault(number => number > current, removable[^1])
            : removable.LastOrDefault(number => number < current, removable[0]);
        _field.Set(RuleNumber(next), 4);
        _windowsGrantProblem = null;
    }

    /// <summary>The number of the listed rule the removal form's field names, or 0.</summary>
    private int ChosenWindowsRule() =>
        _windowsRemovalList is { } list && int.TryParse(FieldText, NumberStyles.None, CultureInfo.InvariantCulture, out int number) &&
        number >= 1 && number <= list.Rules.Entries.Length ? number : 0;

    private void PrepareWindowsGrant()
    {
        if (_windowsGrant is not { } review || _propertiesPath is not { } path) return;
        string input = FieldText;
        WindowsRuleChoice? choice = null;
        if (_windowsGrantRemoving)
        {
            int number = ChosenWindowsRule();
            if (_windowsRemovalList is not { } list || number == 0)
            { _windowsGrantProblem = PermissionsMsg.TypeNumberRuleListChooseOneText(); return; }
            var rule = list.Rules.Entries[number - 1];
            if (!WindowsAccessGrantReview.IsRemovable(rule))
            {
                _windowsGrantProblem = Fmt.Clauses(WindowsRuleKept(rule, number), PermissionsMsg.OnlyExplicitAllowRemovableText(RuledBy(list.Folder)));
                return;
            }
            // The choice binds the entry itself, not its number: account, mask, flags, which of the identical entries it is,
            // and the digest of the DACL listed here. The removal never resolves it against another DACL (H-16).
            try { choice = review.Choose(number); }
            catch (NotSupportedException error) { _windowsGrantProblem = ErrorText.ForPeople(error); return; }
        }
        else if (input.Length is < 5 or > 184 || input.Contains(' ') ||
            !input.StartsWith("S-", StringComparison.OrdinalIgnoreCase))
        { _windowsGrantProblem = PermissionsMsg.EnterCompleteSidS1PasteText; return; }
        _windowsGrant = null; // The worker owns the held native binding until its result reaches this loop.
        _windowsGrantBusy = true;
        _windowsGrantProblem = null;
        int generation = _windowsGrantGeneration;
        var stop = _windowsGrantStop = new CancellationTokenSource();
        _ = PrepareWindowsGrantAsync(review, input, choice, _windowsGrantPreset, path, generation, stop);
    }

    private async Task PrepareWindowsGrantAsync(WindowsAccessGrantReview review, string input, WindowsRuleChoice? choice,
        WindowsGrantPreset preset, string path, int generation, CancellationTokenSource stop)
    {
        LocalizedText? problem = null;
        try
        {
            await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                ct => { if (choice is not null) review.PrepareRemove(choice, ct);
                    else review.Prepare(input, preset, ct); return true; }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
        bool prepared = review.IsPrepared;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.PermissionGrantForm) || generation != _windowsGrantGeneration)
            { review.Dispose(); stop.Dispose(); return; }
            _windowsGrant = review;
            _windowsGrantBusy = false;
            _windowsGrantProblem = problem;
            if (prepared) { EntryOf(Page.PermissionGrantForm)!.DetailOffset = 0; Become(Page.PermissionGrantForm, Page.PermissionGrantReview); }
            if (ReferenceEquals(_windowsGrantStop, stop)) _windowsGrantStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, () => { review.Dispose(); stop.Dispose(); })) { review.Dispose(); stop.Dispose(); }
    }

    private void WindowsGrantReviewKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape") { ReturnToWindowsGrantForm(); return; }
        switch (key.Key)
        {
            case "PageDown": _detailOffset += DetailStep(_height - 6); return;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - DetailStep(_height - 6)); return;
            case "Down": _detailOffset++; return;
            case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); return;
        }
        if (key.Key != "Y" || !CanAccept || _windowsGrant is not { IsPrepared: true } review) return;
        lock (_admission)
        {
            if (_exitWhenIdle || _foregroundLost)
            { _windowsGrantProblem = PermissionsMsg.SessionClosingNoAclChangeSubmittedText; return; }
            try
            {
                var job = review.Submit(_jobs);
                CloseWindowsPermissionInspection();
                _page = Page.Panels;
                _status = PermissionsMsg.AccessChangeAcceptedText(job.ShortId, review.IsRemoval ? AccessChange.NtfsRemoval : AccessChange.NtfsRule);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                CloseWindowsPermissionInspection();
                _page = Page.Panels;
                _status = PermissionsMsg.AccessRuleNotAdmittedText(ErrorText.ForPeople(ex));
            }
        }
    }

    /// <summary>
    /// Esc on a review goes back one level (M-56): to the form, with the SID or rule number typed and the rights chosen. A
    /// prepared review cannot be prepared again, so the object is read again; the form takes keys when the read lands.
    /// </summary>
    private void ReturnToWindowsGrantForm()
    {
        string typed = FieldText;
        var preset = _windowsGrantPreset;
        bool remove = _windowsGrantRemoving;
        OpenWindowsAccessGrant(remove);
        if (VisiblePage != Page.PermissionGrantForm) { CloseWindowsAccessGrant(); return; } // It could not be read again.
        _windowsGrantPreset = preset;
        _field.Set(typed, remove ? 4 : 184);
    }

    private void CloseWindowsAccessGrant()
    {
        ++_windowsGrantGeneration;
        CancelWork(_windowsGrantStop);
        _windowsGrantStop = null;
        _windowsGrant?.Dispose();
        _windowsGrant = null;
        _windowsGrantBusy = false;
        _windowsGrantProblem = null;
        _windowsGrantRemoving = false;
        _windowsRemovalList = null;
        _windowsRemovalReadDigest = null;
        _windowsRemovalReadRules = 0;
        _windowsRemovalShown = 0;
        _windowsRemovalFollows = false;
        Become(page => page is Page.PermissionGrantForm or Page.PermissionGrantReview, Page.PermissionInspect);
    }

    private void DrawWindowsGrantForm(TerminalFrame frame)
    {
        if (_windowsGrantRemoving) { DrawWindowsRemovalForm(frame); return; }
        PutPermissionsHead(frame, PermissionsMsg.AddRuleTitleText);
        bool folder = _windowsGrant?.Snapshot.Binding?.Identity.Kind == FileCat.Core.Permissions.PermissionObjectKind.Directory;
        if (_windowsGrant is { } review)
        {
            frame.Put(4, 0, Dotted(PermissionsMsg.BoundNtfsItemText(RuledBy(folder)), PermissionsMsg.ExistingAccessRulesText(review.BeforeRuleCount)),
                tone: FrameTone.Default);
            if (review.Snapshot.Binding?.LinkCount is { } links and > 1)
                frame.Put(5, 0, FitKeys(_width, PermissionsMsg.RuleReachesEveryName(links)), tone: FrameTone.Warning);
        }
        else frame.Put(4, 0, PermissionsMsg.BindingOriginalFileIdDiscretionaryDescriptorText, tone: FrameTone.Muted);
        frame.Put(7, 0, PermissionsMsg.RightsTabShiftTabChoosesOneText(), tone: FrameTone.Accent);
        for (int i = 0; i < 4; i++)
        {
            var choice = (WindowsGrantPreset)i;
            frame.Put(8 + i, 0, TerminalText.InRow(0, choice == _windowsGrantPreset ? "  > " : "    ", WindowsGrantLabel(choice)),
                tone: choice == _windowsGrantPreset ? FrameTone.Target : FrameTone.Muted);
        }
        if (_height >= 22)
            PutCatBeside(frame, 13, folder ? PermissionsMsg.CatOneFolderRuleText : PermissionsMsg.CatOneFileRuleText,
                PermissionsMsg.CatKeepsOutcomeText());
        if (_windowsGrantProblem is { } problem)
            frame.Put(_height - 6, 0, problem, limit: _width, tone: FrameTone.Warning);
        if (!_windowsGrantBusy && _windowsGrant is { Refusal: null, IsCaptured: true })
            PutField(frame, _height - 5, PermissionsMsg.AccountSidLabelText);
        else frame.Put(_height - 5, 0, _windowsGrantBusy ? PermissionsMsg.CheckingOriginalBindingText :
            PermissionsMsg.EditingUnavailableThisObjectEscReturnsText(),
            tone: _windowsGrantBusy ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 3, 0, FitKeys(_width, PermissionsMsg.DefaultSidThisAccountTypingPaste()),
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 2, 0, FitKeys(_width, PermissionsMsg.OneExplicitNonInheritingAllowRule()),
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, FitKeys(_width, PermissionsMsg.TabRightsEnterReviewExactRule()), tone: FrameTone.Accent);
    }

    /// <summary>
    /// The removal form (H-16): every rule of the captured DACL, numbered as the permissions page numbers them, with its
    /// account, rights in words and inheritance; the rule the field names is marked and kept in view.
    /// </summary>
    private void DrawWindowsRemovalForm(TerminalFrame frame)
    {
        PutPermissionsHead(frame, PermissionsMsg.RemoveRuleTitleText);
        int row = 3;
        if (_windowsRemovalList is { } list)
        {
            frame.Put(row++, 0, Dotted(PermissionsMsg.BoundNtfsItemText(RuledBy(list.Folder)), DisplayMsg.AccessRulesText(list.Rules.Entries.Length),
                PermissionsMsg.RemovableRulesText(list.Rules.Entries.Count(WindowsAccessGrantReview.IsRemovable))), limit: _width, tone: FrameTone.Default);
            if (list.Links is { } links and > 1)
                frame.Put(row++, 0, FitKeys(_width, PermissionsMsg.RemovalReachesEveryName(links)), limit: _width, tone: FrameTone.Warning);
            if (list.Changed)
                frame.Put(row++, 0, FitKeys(_width, [PermissionsMsg.RulesChangedFromText(_windowsRemovalReadRules), .. PermissionsMsg.RulesChangedSinceRead()]), limit: _width, tone: FrameTone.Warning);
            DrawWindowsRuleList(frame, list, row, _height - 6);
        }
        else if (_windowsGrantBusy)
            frame.Put(row, 0, PermissionsMsg.BindingOriginalFileIdDiscretionaryDescriptorText, tone: FrameTone.Muted);
        if (_windowsGrantProblem is { } problem)
            frame.Put(_height - 6, 0, problem, limit: _width, tone: FrameTone.Warning);
        if (!_windowsGrantBusy && _windowsGrant is { Refusal: null, IsCaptured: true })
            PutField(frame, _height - 5, PermissionsMsg.RuleNumberLabelText);
        else frame.Put(_height - 5, 0, !_windowsGrantBusy ? PermissionsMsg.EditingUnavailableThisObjectEscReturnsText()
                : _windowsRemovalList is null ? PermissionsMsg.CheckingOriginalBindingText
                : PermissionsMsg.BindingRuleToItemText(ChosenWindowsRule()),
            limit: _width, tone: _windowsGrantBusy ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 3, 0, FitKeys(_width,
                PermissionsMsg.TypeRulesNumberChooseOneWith()),
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 2, 0, FitKeys(_width, PermissionsMsg.OnlyOneExplicitNonInheritingAllow()),
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, FitKeys(_width, PermissionsMsg.UpDownChooseEnterReviewPgUp()),
            tone: FrameTone.Accent);
    }

    private void DrawWindowsRuleList(TerminalFrame frame, WindowsRemovalList list, int start, int end)
    {
        int chosen = ChosenWindowsRule();
        var paragraphs = new List<(TextSegments Text, FrameTone Tone)>(2 * list.Rules.Entries.Length);
        int chosenAt = -1;
        for (int i = 0; i < list.Rules.Entries.Length; i++)
        {
            var rule = list.Rules.Entries[i];
            bool removable = WindowsAccessGrantReview.IsRemovable(rule), isChosen = i + 1 == chosen;
            if (isChosen) chosenAt = paragraphs.Count;
            paragraphs.Add((HintRow.Led((isChosen ? "> " : "  ") + RuleNumberCell(i + 1),
                Dotted(WindowsRuleHead(rule), removable ? null : PermissionsMsg.NotRemovableHereText)),
                isChosen ? FrameTone.Target : removable ? FrameTone.Default : FrameTone.Muted));
            paragraphs.Add((HintRow.Indented(6, Dotted(WindowsRuleRights(rule, list.Folder, maskToo: true),
                WindowsRuleInheritance(rule.Flags, list.Folder))), isChosen ? FrameTone.Target : FrameTone.Muted));
        }
        // A new choice (typed, pasted or Up/Down) brings its rule into view and keeps it there, also when the terminal
        // is resized, until PgUp or PgDn scrolls the list.
        if (chosen != _windowsRemovalShown)
        {
            _windowsRemovalShown = chosen;
            _windowsRemovalFollows = true;
        }
        if (_windowsRemovalFollows && chosenAt >= 0)
        {
            int width = Math.Max(1, _width - 1), rows = Math.Max(1, ScrollRows(end - start));
            int first = paragraphs.Take(chosenAt).Sum(paragraph => TerminalText.WordWrap(paragraph.Text, width).Count());
            int last = first + paragraphs.Skip(chosenAt).Take(2).Sum(paragraph => TerminalText.WordWrap(paragraph.Text, width).Count()) - 1;
            if (first < _detailOffset) _detailOffset = first;
            else if (last >= _detailOffset + rows) _detailOffset = Math.Min(first, last - rows + 1);
        }
        DrawDetails(frame, paragraphs, start, end);
    }

    private void DrawWindowsGrantReview(TerminalFrame frame)
    {
        if (_windowsGrantRemoving) { DrawWindowsRemovalReview(frame); return; }
        PutPermissionsHead(frame, PermissionsMsg.ReviewAddRuleTitleText);
        var review = _windowsGrant;
        var item = RuledBy(review?.Snapshot.Binding?.Identity.Kind == FileCat.Core.Permissions.PermissionObjectKind.Directory);
        var details = new List<(LocalizedText, FrameTone)>
        {
            (ExactOriginalPath, FrameTone.Target),
            (Fmt.Gap(PermissionsMsg.AccountSidLabelText, review?.GrantedSid is { } sid ? TerminalEvidence.OutsideText(sid)
                : PermissionsMsg.FactNotKnownText), FrameTone.Target),
            (Dotted(Fmt.Gap(PermissionsMsg.AllowLabelText, review?.GrantedRights is { } rights ? WindowsGrantLabel(rights) : PermissionsMsg.FactNotKnownText),
                review?.GrantedMask is { } mask ? RuleMask(mask) : null, DisplayMsg.RuleFlagsText("0")), FrameTone.Default),
            (Fmt.Gap(PermissionsMsg.AccessRulesLabelText, Fmt.Route(PermissionsMsg.AccessRulesBeforeText(review?.BeforeRuleCount ?? 0),
                PermissionsMsg.AccessRulesAfterText(review?.ExpectedRuleCount ?? 0))), FrameTone.Default),
            (Fmt.Gap(PermissionsMsg.ScopeLabelText, PermissionsMsg.ThisNtfsItemOnlyText(item)), FrameTone.Muted),
            (Fmt.Gap(PermissionsMsg.CheckLabelText, PermissionsMsg.GrantChecksText("NtSetSecurityObject")), FrameTone.Muted),
            (Fmt.Gap(PermissionsMsg.ReceiptLabelText, PermissionsMsg.JournalAndReadBackText(item)), FrameTone.Muted),
        };
        if (review?.Snapshot.Binding?.LinkCount is { } links and > 1)
            details.Add((PermissionsMsg.NamesShareAclText(links), FrameTone.Warning));
        DrawDetails(frame, details, 3, _height - 3);
        frame.Put(_height - 3, 0, _windowsGrantProblem ?? PermissionsMsg.YSubmitsThisBoundRuleEscText(),
            limit: _width, tone: FrameTone.Warning);
        frame.Put(_height - 2, 0, PermissionsMsg.UpDownPgUpPgDnScrollFullSidText(),
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, PermissionsMsg.YApplyUpDownEvidenceEscText(), tone: FrameTone.Accent);
    }

    /// <summary>
    /// The removal's approval (H-16): the bound entry by account, rights in words and inheritance, where it is among
    /// identical entries, and the whole DACL before and after, so Y can only remove the rule shown.
    /// </summary>
    private void DrawWindowsRemovalReview(TerminalFrame frame)
    {
        PutPermissionsHead(frame, PermissionsMsg.ReviewRemoveRuleTitleText);
        var review = _windowsGrant;
        bool folder = _windowsRemovalList?.Folder ??
            review?.Snapshot.Binding?.Identity.Kind == FileCat.Core.Permissions.PermissionObjectKind.Directory;
        var details = new List<(TextSegments, FrameTone)>();
        void Say(LocalizedText fact, FrameTone tone) => details.Add((fact.ToSegments(), tone));
        Say(ExactOriginalPath, FrameTone.Target);
        if (review is { RemovedEntry: { } removed, Removal: { } choice, BeforeDacl: { } before, ExpectedDacl: { } after })
        {
            Say(Gaps(PermissionsMsg.RemoveLabelText, WindowsRuleKind(removed), WindowsRuleAccount(removed.Principal, explain: true)), FrameTone.Target);
            Say(Fmt.Gap(PermissionsMsg.RightsLabelText, WindowsRuleRights(removed, folder, maskToo: true)), FrameTone.Target);
            Say(Dotted(Fmt.Gap(PermissionsMsg.InheritanceLabelText, WindowsRuleInheritance(removed.Flags, folder)), RuleFlags(removed.Flags)),
                FrameTone.Default);
            Say(Dotted(Fmt.Gap(PermissionsMsg.PositionLabelText, PermissionsMsg.RuleOfRulesText(choice.Number, before.Entries.Length)),
                choice.Identical > 1 ? PermissionsMsg.IdenticalEntryOfText(choice.Ordinal, choice.Identical) : PermissionsMsg.NoIdenticalEntryText),
                FrameTone.Default);
            if (_windowsRemovalList is { Changed: true })
                Say(Fmt.Gap(PermissionsMsg.ChangedLabelText, PermissionsMsg.RulesChangedShownNowText), FrameTone.Warning);
            Say(Fmt.Gap(PermissionsMsg.DaclBeforeLabelText, PermissionsMsg.RuleCountText(before.Entries.Length)), FrameTone.Accent);
            for (int i = 0; i < before.Entries.Length; i++)
            {
                bool goes = i + 1 == choice.Number;
                details.Add((HintRow.Led((goes ? "- " : "  ") + RuleNumberCell(i + 1),
                    Dotted(WindowsRuleLine(before.Entries[i], folder), goes ? PermissionsMsg.RuleRemovedMarkText : null)),
                    goes ? FrameTone.Warning : FrameTone.Muted));
            }
            Say(Fmt.Gap(PermissionsMsg.DaclAfterLabelText, PermissionsMsg.RuleCountText(after.Entries.Length)), FrameTone.Accent);
            for (int i = 0; i < after.Entries.Length; i++)
                details.Add((HintRow.Led("  " + RuleNumberCell(i + 1), WindowsRuleLine(after.Entries[i], folder)), FrameTone.Muted));
            Say(Fmt.Gap(PermissionsMsg.BoundDaclLabelText, TerminalText.Code("SHA-256 " + choice.DaclDigest)), FrameTone.Muted);
        }
        else Say(Fmt.Gap(PermissionsMsg.RemoveLabelText, PermissionsMsg.FactNotKnownText), FrameTone.Warning);
        Say(Fmt.Gap(PermissionsMsg.ScopeLabelText, PermissionsMsg.ThisNtfsItemOnlyText(RuledBy(folder))), FrameTone.Muted);
        Say(Fmt.Gap(PermissionsMsg.CheckLabelText, PermissionsMsg.RemovalChecksText("NtSetSecurityObject")), FrameTone.Muted);
        Say(Fmt.Gap(PermissionsMsg.ReceiptLabelText, PermissionsMsg.JournalAndReadBackText(RuledBy(folder))), FrameTone.Muted);
        if (review?.Snapshot.Binding?.LinkCount is { } links and > 1) Say(PermissionsMsg.NamesShareAclText(links), FrameTone.Warning);
        DrawDetails(frame, details, 3, _height - 3);
        frame.Put(_height - 3, 0, _windowsGrantProblem ?? PermissionsMsg.YRemovesOnlyThisRuleEscText(),
            limit: _width, tone: FrameTone.Warning);
        frame.Put(_height - 2, 0, FitKeys(_width, PermissionsMsg.UpDownPgUpPgDnScrollRule()),
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, PermissionsMsg.YApplyUpDownEvidenceEscText(), tone: FrameTone.Accent);
    }

    private static RuledItem RuledBy(bool folder) => folder ? RuledItem.Folder : RuledItem.File;

    /// <summary>Why the removal form keeps a rule that it cannot remove.</summary>
    private static LocalizedText WindowsRuleKept(WindowsAce rule, int number) => rule switch
    {
        { Kind: WindowsAceKind.Opaque } => PermissionsMsg.KeptRuleWhyText(number, KeptRule.NotInterpreted),
        _ when (rule.Flags & 0x10) != 0 => PermissionsMsg.KeptRuleWhyText(number, KeptRule.Inherited),
        { Kind: WindowsAceKind.Deny } => PermissionsMsg.KeptRuleWhyText(number, KeptRule.Deny),
        _ when (rule.Flags & 0x0f) != 0 => PermissionsMsg.KeptRuleWhyText(number, KeptRule.ReachesChildren),
        _ => PermissionsMsg.KeptRuleFlagsText(number, "0x" + rule.Flags.ToString("X2", CultureInfo.InvariantCulture)),
    };

    private static LocalizedText WindowsRuleKind(WindowsAce rule) => rule.Kind switch
    {
        WindowsAceKind.Allow => PermissionsMsg.RuleAllowsText,
        WindowsAceKind.Deny => PermissionsMsg.RuleDeniesText,
        _ => PermissionsMsg.RuleOfOtherTypeText("0x" + rule.Type.ToString("X2", CultureInfo.InvariantCulture)),
    };

    /// <summary>A rule in a list: its kind and its account.</summary>
    private LocalizedText WindowsRuleHead(WindowsAce rule) => Fmt.Gap(WindowsRuleKind(rule), WindowsRuleAccount(rule.Principal));

    /// <summary>A rule's number as the field takes it: digits only, never grouped.</summary>
    [return: Technical]
    private static string RuleNumber(int number) => number.ToString(CultureInfo.InvariantCulture);

    /// <summary>What stands before a rule in a list: its number, as the permissions page numbers it.</summary>
    [return: Technical]
    private static string RuleNumberCell(int number) => TerminalText.PadCellStart(RuleNumber(number), 3) + ". ";

    private static LocalizedText RuleMask(uint mask) => DisplayMsg.RuleMaskText("0x" + mask.ToString("X8", CultureInfo.InvariantCulture));

    private static LocalizedText RuleFlags(byte flags) => DisplayMsg.RuleFlagsText("0x" + flags.ToString("X2", CultureInfo.InvariantCulture));

    /// <summary>One rule on one line, as the approval's DACL before and after lists it.</summary>
    private LocalizedText WindowsRuleLine(WindowsAce rule, bool folder) => Dotted(WindowsRuleHead(rule),
        WindowsRuleRights(rule, folder, maskToo: false), WindowsRuleInheritance(rule.Flags, folder, compact: true));

    /// <summary>
    /// An account as a rule shows it: its name and SID once the name is known. <paramref name="explain"/> says why a name
    /// is missing, where the rule is the one being removed.
    /// </summary>
    private LocalizedText WindowsRuleAccount(Principal? principal, bool explain = false)
    {
        if (principal is not { } known) return PermissionsMsg.UninterpretedAccountText;
        if (!explain || _windowsAccountNames.TryGetValue(known, out var answer) && answer.Status == NameStatus.Resolved)
            return AccountText(known);
        var id = TerminalEvidence.OutsideText(known.Id);
        return answer is null ? PermissionsMsg.AccountNameSoughtText(id) :
            answer.Status == NameStatus.NotFound ? PermissionsMsg.AccountNameUnknownText(id) : PermissionsMsg.AccountNameUnavailableText(id);
    }

    /// <summary>
    /// Rights in words: Explorer's basic name, or for any other mask every right it grants. The mask follows where
    /// <paramref name="maskToo"/>; a list line names a special mask by its value instead of every right.
    /// </summary>
    private static LocalizedText WindowsRuleRights(WindowsAce rule, bool folder, bool maskToo)
    {
        if (rule.Mask is not { } mask) return PermissionsMsg.AccessNotInterpretedText;
        var access = WindowsTerminalPermissionReader.AccessKind(mask, rule.Flags, folder);
        bool special = access == WindowsAccessKind.Special;
        if (!maskToo) return special ? PermissionsMsg.SpecialRightsText("0x" + mask.ToString("X8", CultureInfo.InvariantCulture)) : access.DisplayName();
        return Dotted(special ? Fmt.LabelValue(access.DisplayName(), PlainList([.. WindowsTerminalPermissionReader.DescribeRights(mask, folder)]))
            : access.DisplayName(), RuleMask(mask));
    }

    private static LocalizedText WindowsRuleOrigin(byte flags) =>
        (flags & 0x10) != 0 ? PermissionsMsg.RuleInheritedText : PermissionsMsg.RuleExplicitText;

    /// <summary>
    /// Where a rule comes from and what it reaches: "explicit, this file only", "inherited, this folder, …". A
    /// <paramref name="compact"/> line says only where a file's rule comes from, as it reaches the file alone, unless it is
    /// inherit-only and reaches nothing.
    /// </summary>
    private static LocalizedText WindowsRuleInheritance(byte flags, bool folder, bool compact = false) =>
        compact && !folder && (flags & 0x08) == 0 ? WindowsRuleOrigin(flags)
            : PlainList(WindowsRuleOrigin(flags), WindowsTerminalPermissionReader.DescribeAppliesTo(flags, folder));

    /// <summary>The rights that a new rule can give, by the names that the rules in the lists have.</summary>
    private static LocalizedText WindowsGrantLabel(WindowsGrantPreset preset) => (preset switch
    {
        WindowsGrantPreset.Read => WindowsAccessKind.Read,
        WindowsGrantPreset.ReadAndExecute => WindowsAccessKind.ReadAndExecute,
        WindowsGrantPreset.Modify => WindowsAccessKind.Modify,
        WindowsGrantPreset.FullControl => WindowsAccessKind.FullControl,
        _ => WindowsAccessKind.Special,
    }).DisplayName();
}
