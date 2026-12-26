using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;
using FileCat.Core.Threading;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private LinuxAclGrantReview? _linuxAcl;
    private CancellationTokenSource? _linuxAclStop;
    private LocalizedText? _linuxAclProblem;
    private bool _linuxAclBusy;
    private int _linuxAclGeneration;
    private bool _linuxAclGroup;
    private bool _linuxAclDefault;
    private bool _linuxAclRemoveNamed;
    private byte _linuxAclRights;
    /// <summary>Whether the prepared change came from the rule form (N, U, D) rather than from the ACL page itself (X).</summary>
    private bool _linuxAclFromForm;

    private void OpenLinuxAcl()
    {
        if (!OperatingSystem.IsLinux()) { _status = PermissionsMsg.PosixAclInspectionQualifiedLinuxOnlyText; return; }
        if (_properties is not { } facts || _propertiesSource is not { } source || _propertiesPath is not { } path)
        { _status = PermissionsMsg.ReadEntryFirstThenPressLToText(); return; }
        if (facts.Stat.IsLink || source.Kind is not (EntryKind.File or EntryKind.Directory))
        { _status = PermissionsMsg.LinkSpecialEntryNotAdmittedAclText; return; }
        // The path's refusal stats it: read off the loop, and the page opens when it passes, while the properties it was
        // asked from is still the page in front (review round 3, pages #3).
        var identity = facts.Stat.Identity;
        WhenPathAllowed(path, PageAsNow(), () => OpenLinuxAclAllowed(source, identity, path));
    }

    private void OpenLinuxAclAllowed(ItemRef source, FileIdentity identity, string path)
    {
        CloseLinuxAcl();
        _page = Page.PosixAclInspect;
        _detailOffset = 0;
        _linuxAclBusy = true;
        int generation = ++_linuxAclGeneration;
        var stop = _linuxAclStop = new CancellationTokenSource();
        _ = CaptureLinuxAclAsync(source, identity, path, generation, stop);
    }

    private async Task CaptureLinuxAclAsync(ItemRef source, FileIdentity identity, string path, int generation,
        CancellationTokenSource stop)
    {
        LinuxAclGrantReview? captured = null;
        LocalizedText? problem = null;
        try
        {
            captured = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                ct => LinuxAclGrantReview.Capture(source, identity, ct), stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
        var review = captured;
        if (!_owner.TryPost(() =>
        {
            // The rule form waits on this read too when Esc returned to it from a review (M-56).
            if (_disposed || !IsLive(page => page is Page.PosixAclInspect or Page.PosixAclGrantForm) ||
                generation != _linuxAclGeneration)
            { review?.Dispose(); stop.Dispose(); return; }
            _linuxAcl = review;
            _linuxAclProblem = problem ?? (review is null ? PermissionsMsg.OriginalPosixAclCouldNotReadText : null);
            _linuxAclBusy = false;
            if (ReferenceEquals(_linuxAclStop, stop)) _linuxAclStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, () => { review?.Dispose(); stop.Dispose(); })) { review?.Dispose(); stop.Dispose(); }
    }

    private void LinuxAclInspectKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        switch (key.Key)
        {
            case "Escape": CloseLinuxAcl(); return;
            case "N": OpenLinuxAclGrantForm(isDefault: false); return;
            case "U": OpenLinuxAclGrantForm(isDefault: false, removeNamed: true); return;
            case "D": OpenLinuxAclGrantForm(isDefault: true); return;
            case "X": OpenLinuxAclRemove(); return;
            case "R": CloseLinuxAcl(); RefreshProperties(); return;
            case "PageDown": _detailOffset += DetailStep(_height - 6); return;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - DetailStep(_height - 6)); return;
            case "Down": _detailOffset++; return;
            case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); return;
        }
    }

    private void OpenLinuxAclGrantForm(bool isDefault, bool removeNamed = false)
    {
        if (_linuxAcl is not { IsCaptured: true, Refusal: null } review)
        { _linuxAclProblem = _linuxAcl?.Refusal ?? PermissionsMsg.ReadAclAgainBeforeAddingRuleText; return; }
        if (isDefault && review.Snapshot.Binding?.Identity.Kind != PermissionObjectKind.Directory)
        { _linuxAclProblem = PermissionsMsg.DefaultAclRulesRequireBoundDirectoryText; return; }
        if (isDefault && review.DefaultStatus is not (PermissionReadStatus.Absent or PermissionReadStatus.Present) ||
            isDefault && review.DefaultStatus == PermissionReadStatus.Present && review.DefaultRows.IsEmpty)
        { _linuxAclProblem = PermissionsMsg.OriginalDirectoryDefaultAclCouldNotText; return; }
        if (removeNamed && !review.BeforeRows.Any(row => row.Tag is PosixAclTag.NamedUser or PosixAclTag.NamedGroup))
        { _linuxAclProblem = PermissionsMsg.NoNamedAccessRuleExistsThisText; return; }
        _page = Page.PosixAclGrantForm;
        _detailOffset = 0;
        _linuxAclProblem = null;
        _linuxAclGroup = false;
        _linuxAclDefault = isDefault;
        _linuxAclRemoveNamed = removeNamed;
        _linuxAclRights = 4;
        _field.Set("", 10);
    }

    private void OpenLinuxAclRemove()
    {
        if (_linuxAcl is not { IsCaptured: true, Refusal: null } review ||
            review.Snapshot.Binding?.Identity.Kind != PermissionObjectKind.Directory ||
            review.DefaultStatus != PermissionReadStatus.Present || review.DefaultRows.IsEmpty)
        { _linuxAclProblem = PermissionsMsg.SelectBoundDirectoryWithReadableDefaultText; return; }
        if (_propertiesPath is not { } path) return;
        _linuxAcl = null;
        _linuxAclBusy = true;
        _linuxAclProblem = null;
        _linuxAclFromForm = false;
        int generation = _linuxAclGeneration;
        var stop = _linuxAclStop = new CancellationTokenSource();
        _ = PrepareLinuxAclRemoveAsync(review, path, generation, stop);
    }

    private async Task PrepareLinuxAclRemoveAsync(LinuxAclGrantReview review, string path, int generation,
        CancellationTokenSource stop)
    {
        LocalizedText? problem = null;
        try
        {
            await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                ct => { review.PrepareRemoveDefault(ct); return true; }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
        bool prepared = review.IsPrepared;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.PosixAclInspect) || generation != _linuxAclGeneration)
            { review.Dispose(); stop.Dispose(); return; }
            _linuxAcl = review;
            _linuxAclBusy = false;
            _linuxAclProblem = problem;
            if (prepared) { EntryOf(Page.PosixAclInspect)!.DetailOffset = 0; Become(Page.PosixAclInspect, Page.PosixAclGrantReview); }
            if (ReferenceEquals(_linuxAclStop, stop)) _linuxAclStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, () => { review.Dispose(); stop.Dispose(); })) { review.Dispose(); stop.Dispose(); }
    }

    private void LinuxAclGrantFormKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            // The ACL page shows the captured ACL, which a preparation (or the read after a review) holds while it runs: Esc
            // then cancels it and reads the ACL again, instead of leaving that page on "Reading…" (M-71).
            if (_linuxAclBusy || _linuxAcl is not { IsCaptured: true })
            {
                OpenLinuxAcl();
                if (VisiblePage == Page.PosixAclGrantForm) CloseLinuxAcl(); // The entry could not be read again.
                return;
            }
            _page = Page.PosixAclInspect;
            _linuxAclProblem = null;
            return;
        }
        if (_linuxAclBusy || _linuxAcl is not { IsCaptured: true, Refusal: null }) return;
        if (key == new KeyChord("Tab", KeyMods.None) || key == new KeyChord("Tab", KeyMods.Shift))
        { _linuxAclGroup = !_linuxAclGroup; _linuxAclProblem = null; return; }
        if (!_linuxAclRemoveNamed && key == new KeyChord("Up", KeyMods.None))
        { _linuxAclRights = (byte)((_linuxAclRights + 1) & 7); _linuxAclProblem = null; return; }
        if (!_linuxAclRemoveNamed && key == new KeyChord("Down", KeyMods.None))
        { _linuxAclRights = (byte)((_linuxAclRights + 7) & 7); _linuxAclProblem = null; return; }
        if (key == new KeyChord("Enter", KeyMods.None)) { PrepareLinuxAclGrant(); return; }
        if (Edit(key, text)) _linuxAclProblem = null;
    }

    private void PrepareLinuxAclGrant()
    {
        if (_linuxAcl is not { } review || _propertiesPath is not { } path) return;
        string id = FieldText;
        if (id.Length is < 1 or > 10 || !id.All(char.IsAsciiDigit) || !uint.TryParse(id, out uint value) || value == uint.MaxValue)
        { _linuxAclProblem = PermissionsMsg.EnterNumericUidGidFrom0Text; return; }
        _linuxAcl = null;
        _linuxAclBusy = true;
        _linuxAclProblem = null;
        _linuxAclFromForm = true;
        int generation = _linuxAclGeneration;
        var stop = _linuxAclStop = new CancellationTokenSource();
        _ = PrepareLinuxAclGrantAsync(review, id, _linuxAclGroup, _linuxAclRights, _linuxAclDefault,
            _linuxAclRemoveNamed, path, generation, stop);
    }

    private async Task PrepareLinuxAclGrantAsync(LinuxAclGrantReview review, string id, bool group, byte rights, bool isDefault,
        bool removeNamed, string path, int generation, CancellationTokenSource stop)
    {
        LocalizedText? problem = null;
        try
        {
            await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                ct => { if (removeNamed) review.PrepareRemoveAccess(id, group, ct);
                    else review.Prepare(id, group, rights, ct, isDefault); return true; }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
        bool prepared = review.IsPrepared;
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.PosixAclGrantForm) || generation != _linuxAclGeneration)
            { review.Dispose(); stop.Dispose(); return; }
            _linuxAcl = review;
            _linuxAclBusy = false;
            _linuxAclProblem = problem;
            if (prepared) { EntryOf(Page.PosixAclGrantForm)!.DetailOffset = 0; Become(Page.PosixAclGrantForm, Page.PosixAclGrantReview); }
            if (ReferenceEquals(_linuxAclStop, stop)) _linuxAclStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, () => { review.Dispose(); stop.Dispose(); })) { review.Dispose(); stop.Dispose(); }
    }

    private void LinuxAclGrantReviewKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape") { ReturnFromLinuxAclReview(); return; }
        switch (key.Key)
        {
            case "PageDown": _detailOffset += DetailStep(_height - 6); return;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - DetailStep(_height - 6)); return;
            case "Down": _detailOffset++; return;
            case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); return;
        }
        if (key.Key != "Y" || !CanAccept || _linuxAcl is not { IsPrepared: true } review) return;
        lock (_admission)
        {
            if (_exitWhenIdle || _foregroundLost)
            { _linuxAclProblem = PermissionsMsg.SessionClosingNoAclChangeSubmittedText; return; }
            try
            {
                var job = review.Submit(_jobs);
                CloseLinuxAcl(Page.Panels);
                _status = PermissionsMsg.AccessChangeAcceptedText(job.ShortId, review.IsRemoval ? AccessChange.DefaultRemoval :
                    review.IsDefaultRule ? AccessChange.DefaultRule : review.IsNamedRemoval ? AccessChange.AccessRemoval :
                    AccessChange.AccessRule);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                CloseLinuxAcl(Page.Panels);
                _status = PermissionsMsg.AclChangeNotAdmittedText(ErrorText.ForPeople(ex));
            }
        }
    }

    /// <summary>
    /// Esc on the review goes back one level (M-56): to the rule form it came from, with the id typed and the kind, rights
    /// and scope chosen, or to the ACL page for a default ACL removal. A prepared review cannot be prepared again, so the
    /// object is read again; the form shows at once and takes keys when the read lands.
    /// </summary>
    private void ReturnFromLinuxAclReview()
    {
        string typed = FieldText;
        bool fromForm = _linuxAclFromForm, group = _linuxAclGroup, isDefault = _linuxAclDefault, removeNamed = _linuxAclRemoveNamed;
        byte rights = _linuxAclRights;
        OpenLinuxAcl();
        if (VisiblePage == Page.PosixAclGrantReview) { CloseLinuxAcl(); return; } // The entry could not be read again.
        if (VisiblePage != Page.PosixAclInspect || !fromForm) return;
        _page = Page.PosixAclGrantForm;
        _linuxAclGroup = group;
        _linuxAclDefault = isDefault;
        _linuxAclRemoveNamed = removeNamed;
        _linuxAclRights = rights;
        _field.Set(typed, 10);
    }

    private void CloseLinuxAcl(Page returnPage = Page.Properties)
    {
        ++_linuxAclGeneration;
        CancelWork(_linuxAclStop);
        _linuxAclStop = null;
        _linuxAcl?.Dispose();
        _linuxAcl = null;
        _linuxAclBusy = false;
        _linuxAclProblem = null;
        _linuxAclDefault = false;
        _linuxAclRemoveNamed = false;
        ClosePage(page => page is Page.PosixAclInspect or Page.PosixAclGrantForm or Page.PosixAclGrantReview, returnPage);
    }

    private void DrawLinuxAclInspect(TerminalFrame frame)
    {
        PutPermissionsHead(frame, PermissionsMsg.PosixAclsTitleText);
        var details = new List<(LocalizedText, FrameTone)> { (ExactOriginalPath, FrameTone.Target) };
        if (_linuxAcl is { } review)
        {
            details.Add((Dotted(Fmt.Gap(PermissionsMsg.BindingLabelText, KnownOr(review.Snapshot.Binding?.FileSystem)),
                KnownOr(review.Snapshot.Binding?.Identity.Object.ToString())), FrameTone.Muted));
            details.Add((Dotted(Fmt.Gap(SessionMsg.ModeLabelText, TerminalText.Code(AclOctal(review.BeforeMode))),
                PermissionsMsg.AccessMaskValueText(ObservedAclMask(review, false))), FrameTone.Default));
            details.Add((review.Snapshot.Access.Status == PermissionReadStatus.Absent
                ? PermissionsMsg.NoExtendedAccessAclTheseBaseText
                : PermissionsMsg.CurrentAccessEntriesEffectiveRightsIncludeText, FrameTone.Muted));
            foreach (var row in review.BeforeRows) SayRow("", row, review.BeforeMask);
            if (review.Snapshot.Binding?.Identity.Kind == PermissionObjectKind.Directory)
            {
                details.Add((PermissionsMsg.DefaultAclFutureChildrenText, FrameTone.Accent));
                if (review.DefaultStatus == PermissionReadStatus.Absent)
                    details.Add((PermissionsMsg.NoDefaultAclNewChildrenUseText, FrameTone.Muted));
                else if (review.DefaultStatus == PermissionReadStatus.Present && review.DefaultRows.IsEmpty)
                    details.Add((PermissionsMsg.DefaultAclExistsUnsupportedFormatText, FrameTone.Warning));
                else if (review.DefaultStatus == PermissionReadStatus.Present)
                {
                    byte mask = review.DefaultRows.FirstOrDefault(row => row.Tag == PosixAclTag.Mask,
                        new(PosixAclTag.Mask, 7, null)).Rights;
                    foreach (var row in review.DefaultRows) SayRow("default:", row, mask);
                    details.Add((PermissionsMsg.DefaultRulesAffectNewChildrenExistingText, FrameTone.Muted));
                }
                else details.Add((Fmt.Gap(PermissionsMsg.DefaultAclUnavailableText,
                    ObservationProblem(review.DefaultStatus, review.Snapshot.Defaults.Reason)), FrameTone.Warning));
            }
            if (review.Refusal is { } refusal) details.Add((Fmt.Gap(PermissionsMsg.ChangeUnavailableText, refusal), FrameTone.Warning));
            else if (!review.IsCaptured) details.Add((PermissionsMsg.BoundCaptureExpiredRReadsOriginalText(), FrameTone.Warning));
            else details.Add((Fmt.Sentences(review.Snapshot.Binding?.Identity.Kind == PermissionObjectKind.Directory
                    ? PermissionsMsg.AclFolderKeysDoText() : PermissionsMsg.AclFileKeysDoText(),
                review.BeforeRows.Any(row => row.Tag is PosixAclTag.NamedUser or PosixAclTag.NamedGroup)
                    ? PermissionsMsg.RemoveNamedRuleKeyDoesText() : null), FrameTone.Target));
            if (_linuxAclProblem is { } problem) details.Add((problem, FrameTone.Warning));
        }
        else details.Add((_linuxAclProblem ?? PermissionsMsg.ReadingAccessAclText,
            _linuxAclProblem is null ? FrameTone.Muted : FrameTone.Warning));

        // A rule as the system's own commands write it, and what the mask leaves of its rights.
        void SayRow([Technical] string scope, PosixAclEntry row, byte mask)
        {
            byte effective = PosixEffective(row, mask);
            var entry = TerminalText.Code(scope + TerminalText.PadCell(AclLabel(row), 18) + " " + AclRights(row.Rights));
            details.Add((effective == row.Rights ? entry : Fmt.Route(entry, DisplayMsg.EffectiveRightsText(AclRights(effective))),
                row.Tag == PosixAclTag.Mask ? FrameTone.Warning : FrameTone.Default));
        }
        DrawDetails(frame, details, 3, _height - 2);
        bool folder = _linuxAcl?.Snapshot.Binding?.Identity.Kind == PermissionObjectKind.Directory;
        bool removableDefaults = _linuxAcl is { DefaultStatus: PermissionReadStatus.Present } current &&
            !current.DefaultRows.IsEmpty;
        bool removableAccess = _linuxAcl?.BeforeRows.Any(row => row.Tag is PosixAclTag.NamedUser or PosixAclTag.NamedGroup) == true;
        frame.Put(_height - 2, 0, _linuxAclBusy ? PermissionsMsg.ReadingWithoutChangingThisObjectText : FitKeys(_width, PermissionsMsg.AclReach()),
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, LinuxAclKeyRow(_width, _linuxAcl is { IsCaptured: true, Refusal: null }, folder, removableDefaults,
            removableAccess), tone: FrameTone.Accent);
    }

    /// <summary>
    /// The ACL page's key row: each remove key says what it removes, access or default rules, at every width the page
    /// draws (L-64); "U Remove … X Remove" left that to guesswork.
    /// </summary>
    internal static LocalizedText LinuxAclKeyRow(int width, bool captured, bool folder, bool removableDefaults, bool removableAccess) =>
        FitKeysAsWritten(width, (captured, folder, removableDefaults, removableAccess) switch
        {
            (false, _, _, _) => PermissionsMsg.AclKeysUnchangeable(),
            (_, true, true, true) => PermissionsMsg.AclKeysFolderBoth(),
            (_, true, true, false) => PermissionsMsg.AclKeysFolderDefaults(),
            (_, true, false, true) => PermissionsMsg.AclKeysFolderNamed(),
            (_, true, false, false) => PermissionsMsg.AclKeysFolder(),
            (_, false, _, true) => PermissionsMsg.AclKeysFileNamed(),
            _ => PermissionsMsg.AclKeysFile(),
        });

    [Technical]
    private const string RightsLegend = "0=---  1=--x  2=-w-  3=-wx  4=r--  5=r-x  6=rw-  7=rwx";

    private void DrawLinuxAclGrantForm(TerminalFrame frame)
    {
        PutPermissionsHead(frame, _linuxAclRemoveNamed ? PermissionsMsg.Ext4RemoveAccessRuleTitleText :
            _linuxAclDefault ? PermissionsMsg.Ext4AddDefaultRuleTitleText : PermissionsMsg.Ext4AddAccessRuleTitleText);
        if (_linuxAcl is { } review)
        {
            frame.Put(4, 0, Dotted(PermissionsMsg.BoundExt4ItemText, PermissionsMsg.CurrentAclEntriesText(
                _linuxAclDefault ? review.DefaultRows.Length : review.BeforeRows.Length, _linuxAclDefault ? AclList.Default : AclList.Access)),
                tone: FrameTone.Default);
            frame.Put(5, 0, Dotted(PermissionsMsg.ModeValueText(AclOctal(review.BeforeMode)),
                PermissionsMsg.CurrentMaskValueText(ObservedAclMask(review, _linuxAclDefault))), tone: FrameTone.Muted);
        }
        frame.Put(7, 0, PermissionsMsg.IdentityTabSwitchesNamedUserNamedText(), tone: FrameTone.Accent);
        int column = Math.Max(17, TerminalText.Width(PermissionsMsg.NamedUserChoiceText) + 2);
        frame.Put(8, 0, TerminalText.InRow(0, _linuxAclGroup ? "    " : "  > ", ((TerminalLine)PermissionsMsg.NamedUserChoiceText).Pad(column),
            _linuxAclGroup ? "> " : "  ", PermissionsMsg.NamedGroupChoiceText), tone: FrameTone.Target);
        frame.Put(10, 0, _linuxAclRemoveNamed ? Fmt.Gap(PermissionsMsg.RuleHeadingText, PermissionsMsg.EnterExactIdText) :
            PermissionsMsg.RightsCycleText(AclRights(_linuxAclRights), _linuxAclRights), tone: FrameTone.Accent);
        frame.Put(11, 0, _linuxAclRemoveNamed ? PermissionsMsg.OneNamedEntryRemovedText : TerminalText.Code(RightsLegend), tone: FrameTone.Muted);
        if (_height >= 22)
            PutCatBeside(frame, 13, _linuxAclDefault ? PermissionsMsg.CatFutureChildrenText :
                _linuxAclRemoveNamed ? PermissionsMsg.CatOneInodeRemovalText : PermissionsMsg.CatOneInodeRuleText,
                PermissionsMsg.CatReviewMaskText());
        if (_linuxAclProblem is { } problem)
            frame.Put(_height - 6, 0, problem, limit: _width, tone: FrameTone.Warning);
        if (!_linuxAclBusy && _linuxAcl is { IsCaptured: true, Refusal: null })
            PutField(frame, _height - 5, _linuxAclGroup ? PermissionsMsg.NumericGidLabelText : PermissionsMsg.NumericUidLabelText);
        else frame.Put(_height - 5, 0, _linuxAclBusy ? PermissionsMsg.PreparingBoundAclText :
            PermissionsMsg.ReopenLFromPropertiesToReadText(), tone: FrameTone.Warning);
        frame.Put(_height - 3, 0, FitKeys(_width, PermissionsMsg.NumericIdAdvice()), limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 2, 0, FitKeys(_width, _linuxAclDefault ? PermissionsMsg.DefaultRuleReach() :
            _linuxAclRemoveNamed ? PermissionsMsg.AccessRemovalReach() : PermissionsMsg.AccessRuleReach()),
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, _linuxAclRemoveNamed ? PermissionsMsg.TabKindEnterReviewEscAclText() :
            PermissionsMsg.TabKindUpDownRightsEnterText(), tone: FrameTone.Accent);
    }

    private void DrawLinuxAclGrantReview(TerminalFrame frame)
    {
        var review = _linuxAcl;
        PutPermissionsHead(frame, review?.IsRemoval == true ? PermissionsMsg.ReviewRemoveDefaultAclTitleText :
            review?.IsNamedRemoval == true ? PermissionsMsg.ReviewRemoveAccessRuleTitleText :
            review?.IsDefaultRule == true ? PermissionsMsg.ReviewExt4DefaultRuleTitleText : PermissionsMsg.ReviewExt4AccessRuleTitleText);
        var details = new List<(LocalizedText, FrameTone)> { (ExactOriginalPath, FrameTone.Target) };
        if (review?.IsRemoval == true)
            details.Add((Fmt.Gap(PermissionsMsg.EffectLabelText, PermissionsMsg.NewChildrenStopInheritingText), FrameTone.Warning));
        else
        {
            details.Add((Fmt.Gap(review?.GrantedPrincipal?.Kind == PrincipalKind.UnixGroup ? PermissionsMsg.NamedGroupGidLabelText
                : PermissionsMsg.NamedUserUidLabelText, KnownOr(review?.GrantedPrincipal?.Id)), FrameTone.Target));
            string rights = AclRights(review?.GrantedRights), effective = AclRights(review?.EffectiveRights);
            details.Add((review?.IsNamedRemoval == true
                ? Dotted(Fmt.Gap(PermissionsMsg.RemoveLabelText, TerminalText.Code(rights)), PermissionsMsg.EffectiveBeforeMaskText(effective))
                : Dotted(Fmt.Gap(PermissionsMsg.RequestedLabelText, TerminalText.Code(rights)), PermissionsMsg.EffectiveAfterMaskText(effective)),
                FrameTone.Default));
        }
        details.Add((Fmt.Gap(review?.IsDefaultRule == true ? PermissionsMsg.DefaultEntriesLabelText : PermissionsMsg.AccessEntriesLabelText,
            Fmt.Route(PermissionsMsg.AccessRulesBeforeText(review?.RuleBeforeRows.Length ?? 0),
                PermissionsMsg.AccessRulesAfterText(review?.ExpectedRows.Length ?? 0))), FrameTone.Default));
        details.Add((Fmt.Gap(PermissionsMsg.MaskLabelText, BeforeAndAfter(ObservedAclMask(review, review?.IsDefaultRule == true),
            review?.IsRemoval == true ? PermissionsMsg.NoAclMaskText : TerminalText.Code(AclRights(review?.ExpectedMask)))), FrameTone.Default));
        details.Add((Fmt.Gap(SessionMsg.ModeLabelText, BeforeAndAfter(TerminalText.Code(AclOctal(review?.BeforeMode)),
            TerminalText.Code(AclOctal(review?.ExpectedMode)))), FrameTone.Default));
        details.Add((Fmt.Gap(PermissionsMsg.ScopeLabelText, review?.IsDefaultRule == true ? PermissionsMsg.FutureChildrenScopeText
            : PermissionsMsg.ThisInodeScopeText), FrameTone.Muted));
        details.Add((Fmt.Gap(PermissionsMsg.CheckLabelText, PermissionsMsg.AclChecksText(review?.IsRemoval == true ? "removexattr" : "setxattr")),
            FrameTone.Muted));
        details.Add((Fmt.Gap(PermissionsMsg.ReceiptLabelText, PermissionsMsg.JournalAndReadBackOfObjectText), FrameTone.Muted));
        if (review?.Snapshot.Binding?.LinkCount is { } links and > 1)
            details.Add((PermissionsMsg.InodeNamesShareAclText(links), FrameTone.Warning));
        if (review?.BeforeMode is { } before && review.ExpectedMode is { } after && (before & 0xc00 & ~after) != 0)
            details.Add((PermissionsMsg.IdBitsClearedHereText(IdBits(before & ~after)), FrameTone.Warning));
        DrawDetails(frame, details, 3, _height - 3);
        frame.Put(_height - 3, 0, _linuxAclProblem ?? PermissionsMsg.YSubmitsThisBoundRuleEscText(), limit: _width, tone: FrameTone.Warning);
        frame.Put(_height - 2, 0, PermissionsMsg.UpDownPgUpPgDnScrollFullText(),
            limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, PermissionsMsg.YApplyUpDownEvidenceEscText(), tone: FrameTone.Accent);
    }

    private static byte PosixEffective(PosixAclEntry row, byte mask) =>
        row.Tag is PosixAclTag.NamedUser or PosixAclTag.NamedGroup or PosixAclTag.OwningGroup
            ? (byte)(row.Rights & mask) : row.Rights;

    /// <summary>A value before the change, an arrow, and the value after it.</summary>
    private static LocalizedText BeforeAndAfter(LocalizedText before, LocalizedText after) =>
        Fmt.Route(PermissionsMsg.ValueBeforeText(before), PermissionsMsg.ValueAfterText(after));

    /// <summary>A name or a number that the system gave, or that it is not known.</summary>
    private static LocalizedText KnownOr(string? outside) => outside is null ? PermissionsMsg.FactNotKnownText : TerminalEvidence.OutsideText(outside);

    /// <summary>Whom an access rule is for, in the notation of the commands that list such rules.</summary>
    [return: Technical]
    private static string AclLabel(PosixAclEntry row) => row.Tag switch
    {
        PosixAclTag.Owner => "owner::",
        PosixAclTag.NamedUser => "user:" + row.Principal?.Id,
        PosixAclTag.OwningGroup => "group::",
        PosixAclTag.NamedGroup => "group:" + row.Principal?.Id,
        PosixAclTag.Mask => "mask::",
        PosixAclTag.Other => "other::",
        _ => "unknown:",
    };

    private static LocalizedText ObservedAclMask(LinuxAclGrantReview? review, bool isDefault)
    {
        if (review is null) return TerminalText.Code("???");
        var mask = (isDefault ? review.DefaultRows : review.BeforeRows).FirstOrDefault(row => row.Tag == PosixAclTag.Mask);
        return mask.Tag == PosixAclTag.Mask ? TerminalText.Code(AclRights(mask.Rights)) : PermissionsMsg.NoAclMaskText;
    }

    [return: Technical]
    private static string AclRights(byte? bits) => bits is { } value
        ? new string([(value & 4) != 0 ? 'r' : '-', (value & 2) != 0 ? 'w' : '-', (value & 1) != 0 ? 'x' : '-'])
        : "???";

    [return: Technical]
    private static string AclOctal(ushort? bits) => bits is { } value ? ModeOctal(value) : "????";
}
