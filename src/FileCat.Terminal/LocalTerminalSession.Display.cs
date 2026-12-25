using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Transfers;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;
using FileCat.Core.Search;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private int PanelHeight => Math.Max(1, _height - 6 - CommandLineRows - _panelMessageRows);

    /// <summary>The row above the key row that the always-open command line takes from the panel list.</summary>
    private int CommandLineRows => CommandLineShown ? 1 : 0;

    /// <summary>The rows a long panel message took from the panel list in the last frame (0 to 2).</summary>
    private int _panelMessageRows;

    /// <summary>Rows for a panel's entries: its notices (a failed listing, or up to two issues) keep rows of their own.</summary>
    private int EntryRows(ListingModel listing) => Math.Max(1, PanelHeight - NoticeRows(listing));

    private static int NoticeRows(ListingModel listing) =>
        listing.State == ListingState.Failed ? 1 : Math.Min(2, listing.Issues.Count);
    internal int[] LastPanelFormattedRows { get; } = new int[2];

    /// <summary>The mark after which the person types, on a row of its own.</summary>
    [Technical]
    private const string PromptSign = "> ";

    /// <summary>A prompt: its label, then the mark after which the person types.</summary>
    private static TerminalLine Prompt(LocalizedText label) => (TerminalLine)label + " > ";

    /// <summary>
    /// Draw the active one-line prompt: its label, the visible part of the field and the real terminal cursor, which
    /// screen readers and the person's eyes follow. A selection is shown in the opposite video of the field's row.
    /// </summary>
    private void PutField(TerminalFrame frame, int row, LocalizedText label, FrameTone tone = FrameTone.Target, TerminalTextField? field = null) =>
        PutField(frame, row, Prompt(label), tone, field);

    private void PutField(TerminalFrame frame, int row, TerminalLine label, FrameTone tone = FrameTone.Target, TerminalTextField? field = null)
    {
        int labelWidth = Math.Min(label.Width, Math.Max(0, _width - 4));
        frame.Put(row, 0, label.Cut(labelWidth).Pad(_width), true, tone: tone);
        var (runs, cursor) = (field ?? _field).Render(Math.Max(3, TerminalText.RowRoom(_width) - labelWidth));
        int x = labelWidth;
        foreach (var (text, selected) in runs)
        {
            // The frame draws the field's row as a prompt (M-37): label, typed text, and a selection in reverse.
            frame.Put(row, x, text, !selected, tone: tone, role: selected ? TerminalRole.PromptSelection : null);
            x += TerminalText.Width(text);
        }
        frame.Cursor = (labelWidth + cursor, row);
    }

    /// <summary>
    /// A prompt whose page takes no typing in its current stage (L-50: preparing, submitting, refused): its label and text,
    /// with no cursor, so nothing invites typing that would be ignored.
    /// </summary>
    private void PutIdleField(TerminalFrame frame, int row, LocalizedText label, FrameTone tone = FrameTone.Target) =>
        PutIdleField(frame, row, Prompt(label), tone);

    private void PutIdleField(TerminalFrame frame, int row, TerminalLine label, FrameTone tone = FrameTone.Target)
    {
        int labelWidth = Math.Min(label.Width, Math.Max(0, _width - 4));
        frame.Put(row, 0, label.Cut(labelWidth).Pad(_width), true, tone: tone);
        if (_field.Text.Length > 0)
            frame.Put(row, labelWidth, TerminalText.TailCell(TerminalText.FieldEvidence(_field.Text), Math.Max(1, _width - labelWidth - 1)),
                true, tone: tone);
    }

    /// <summary>
    /// A prompt for a password: its label, one dot for each character that was typed, and the terminal's cursor behind them.
    /// </summary>
    private void PutSecretField(TerminalFrame frame, int row, LocalizedText label, TerminalSecretField secret)
    {
        var prompt = Prompt(label);
        int labelWidth = prompt.Width;
        frame.Put(row, 0, prompt.Pad(_width), true, tone: FrameTone.Target);
        int shown = Math.Min(secret.Length, Math.Max(0, _width - labelWidth - 2));
        frame.Put(row, labelWidth, new string('•', shown), true, tone: FrameTone.Target);
        frame.Cursor = (Math.Min(_width - 1, labelWidth + shown), row);
    }

    /// <summary>Where the values start beside labels that stand under each other: two cells behind the widest label.</summary>
    private static int ValueColumn(params ReadOnlySpan<LocalizedText> labels) => Widest(labels) + 2;

    /// <summary>The cells that the widest of the texts takes, for a column that holds one of them.</summary>
    private static int Widest(params ReadOnlySpan<LocalizedText> texts)
    {
        int widest = 0;
        foreach (var text in texts) widest = Math.Max(widest, TerminalText.Width(text));
        return widest;
    }

    /// <summary>A whole number that stands by itself, behind the label that says what it counts.</summary>
    private static LocalizedText NumberAlone(long value) => LocalizedText.Of(MessageArg.Count(value));

    /// <summary>A label, and its value from <paramref name="column"/> on.</summary>
    private void PutFact(TerminalFrame frame, int row, LocalizedText label, int column, LocalizedText value, FrameTone tone = FrameTone.Default) =>
        frame.Put(row, 0, HintRow.SideBySide(column - TerminalText.Width(label), [label, value]), limit: _width, tone: tone);

    /// <summary>The same on a row that keeps its end where it is too long: the label gives way first.</summary>
    private void PutTailFact(TerminalFrame frame, int row, LocalizedText label, int column, LocalizedText value, FrameTone tone = FrameTone.Default) =>
        frame.Put(row, 0, ((TerminalLine)HintRow.SideBySide(column - TerminalText.Width(label), [label, value])).Tail(_width), tone: tone);

    /// <summary>
    /// A label, and a local path from <paramref name="column"/> on. The label stays whole; a path that is too long is cut in its
    /// middle, as the review of a copy does it, so that its end stays (review round 2, #8). <paramref name="spare"/>: the cells
    /// that stay empty behind it.
    /// </summary>
    private void PutPathFact(TerminalFrame frame, int row, LocalizedText label, int column, string path, FrameTone tone = FrameTone.Default,
        int spare = 1) =>
        PutFact(frame, row, label, column, TerminalEvidence.Escaped(TerminalText.ReviewPath(path, Math.Max(1, _width - spare - column))), tone);

    /// <summary>
    /// A label, and from <paramref name="column"/> on a path as it is shown, which keeps its end where it is too long.
    /// <paramref name="spare"/>: the cells that stay empty behind it.
    /// </summary>
    private void PutPathEnd(TerminalFrame frame, int row, LocalizedText label, int column, string evidence,
        FrameTone tone = FrameTone.Default, int spare = 1) =>
        PutFact(frame, row, label, column,
            TerminalEvidence.Escaped(TerminalText.TailCell(evidence, Math.Max(10, _width - spare - column))), tone);

    /// <summary>The same two cells behind its label.</summary>
    private void PutPathEnd(TerminalFrame frame, int row, LocalizedText label, string evidence, FrameTone tone = FrameTone.Default) =>
        PutPathEnd(frame, row, label, ValueColumn(label), evidence, tone);

    /// <summary>The head of a page about the permissions of one item: its title, the item, and a line below them.</summary>
    private void PutPermissionsHead(TerminalFrame frame, LocalizedText title)
    {
        frame.PutTitle(title);
        PutPathEnd(frame, 1, PermissionsMsg.OriginalHeadingText, TerminalText.PathEvidence(_propertiesPath ?? ""), FrameTone.Target);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
    }

    /// <summary>The item that such a page is about, with its whole path.</summary>
    private LocalizedText ExactOriginalPath => Fmt.Gap(PermissionsMsg.ExactOriginalPathLabelText, TerminalEvidence.Path(_propertiesPath ?? ""));

    /// <summary>The cat on the free rows of a form, and beside it what the form does and what comes after it.</summary>
    private static void PutCatBeside(TerminalFrame frame, int row, LocalizedText does, LocalizedText then)
    {
        frame.Put(row, 1, TerminalText.Code(CatEars), tone: FrameTone.Accent);
        frame.Put(row + 1, 1, TerminalText.Code(CatFace), tone: FrameTone.Muted);
        frame.Put(row + 1, 11, does, tone: FrameTone.Muted);
        frame.Put(row + 2, 1, TerminalText.Code(CatPaws), tone: FrameTone.Muted);
        frame.Put(row + 2, 11, then, tone: FrameTone.Muted);
    }

    /// <summary>Facts of one row with a dot between them; one that is missing leaves no dot.</summary>
    private static LocalizedText Dotted(params LocalizedText?[] facts)
    {
        LocalizedText? row = null;
        foreach (var fact in facts)
            if (fact is not null) row = row is null ? fact : Fmt.Gap(Fmt.Gap(row, TerminalEvidence.Escaped("·")), fact);
        return row ?? TerminalEvidence.Escaped("");
    }

    /// <summary>An empty row between groups of facts.</summary>
    private static (LocalizedText Text, FrameTone Tone) EmptyRow => (TerminalEvidence.Escaped(""), FrameTone.Default);

    /// <summary>
    /// The widest row that fits: <paramref name="head"/> and one of the steps of keys, the first <paramref name="wide"/> of
    /// them three cells behind it and the others two; or the head alone.
    /// </summary>
    private TerminalLine WithKeys(TerminalLine head, IReadOnlyList<LocalizedText> keys, int wide)
    {
        for (int step = 0; step < keys.Count; step++)
        {
            var row = TerminalText.InRow(step < wide ? 3 : 2, head, keys[step]);
            if (TerminalText.Width(row.Text) <= _width) return row;
        }
        return head;
    }

    /// <summary>A check box of a form: the mark of the focused row, the box and what it says.</summary>
    private static TerminalLine CheckBox(bool focused, bool on, TerminalLine label) =>
        (focused ? "> " : "  ") + (on ? "[x] " : "[ ] ") + label;

    /// <summary>The first of the rows that fits, or the last of them, which the screen's edge cuts.</summary>
    private TerminalLine FirstThatFits(params ReadOnlySpan<TerminalLine> rows)
    {
        foreach (var row in rows) if (TerminalText.Width(row.Text) <= _width) return row;
        return rows[^1];
    }

    /// <summary>The items that are there, with commas between them, for a list that is no part of a sentence.</summary>
    private static LocalizedText PlainList(params ReadOnlySpan<LocalizedText?> items)
    {
        var present = new List<LocalizedText>(items.Length);
        foreach (var item in items) if (item is not null) present.Add(item);
        return Fmt.List(present, ListKind.Plain);
    }

    /// <summary>An item of a review's list: its number at the end of a column of its own, then the item.</summary>
    private static TerminalLine ListedItem(int index, TerminalLine item) =>
        " " + TerminalText.PadCellStart(Fmt.Number(index + 1), 4) + "  " + item;

    /// <summary>
    /// A review's list of roots from <paramref name="top"/> to <paramref name="bottom"/> (L-47): every row the page has left,
    /// a position row above it ("Roots 4-9 of 12") when the list is longer, and PgUp/PgDn stepping by the rows drawn.
    /// </summary>
    private int PutRootList(TerminalFrame frame, int top, int bottom, int count, ref int offset, Func<int, (TerminalLine Text, FrameTone Tone)> row)
    {
        int rows = Math.Max(1, bottom - top + 1);
        offset = Math.Clamp(offset, 0, Math.Max(0, count - rows));
        for (int i = 0; i < rows && offset + i < count; i++)
        {
            var (text, tone) = row(offset + i);
            frame.Put(top + i, 0, text.Tail(_width), tone: tone);
        }
        if (count > rows)
            frame.Put(top - 1, 2, TerminalText.InRow(3, DisplayMsg.RootsShownText(offset + 1, Math.Min(count, offset + rows), count),
                DisplayMsg.ListScrollKeysText()), tone: FrameTone.Muted);
        return rows;
    }

    /// <summary>One field of a form at <paramref name="x"/>: the focused one edits with the real cursor, the others show their text.</summary>
    private static void PutFormField(TerminalFrame frame, int row, int x, int width, TerminalTextField field, bool focused, FrameTone tone)
    {
        width = Math.Max(3, width);
        if (!focused)
        {
            frame.Put(row, x, TerminalText.TailCell(TerminalText.FieldEvidence(field.Text), width), limit: width, tone: tone);
            return;
        }
        var (runs, cursor) = field.Render(width);
        int at = x;
        foreach (var (text, selected) in runs)
        {
            frame.Put(row, at, text, !selected, tone: tone, role: selected ? TerminalRole.PromptSelection : null);
            at += TerminalText.Width(text);
        }
        frame.Cursor = (x + cursor, row);
    }

    internal TerminalFrame Render(int width, int height)
    {
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
        Array.Clear(LastPanelFormattedRows);
        var frame = new TerminalFrame(_width, _height) { KeyRow = HostText };
        // Below 60 x 18 the panels, the viewer, Help and Quit draw down to 40 x 12 (M-46); every other page waits.
        if (!CanAccept && !(Compact && CompactPage(VisiblePage)))
        {
            // Too small is a wait: a page that grows back becomes ready again (C-01).
            NoteReadiness();
            int notice = 0;
            foreach (var line in TerminalText.WordWrap(CompactPage(VisiblePage) ? DisplayMsg.ResizeToBrowseText : DisplayMsg.ResizeTerminalText,
                Math.Max(1, _width)))
                frame.Put(notice++, 0, line, tone: FrameTone.Warning);
            // Key capture records Esc and F10 as keys, a second Esc leaving it; the theme picker and the languages take no F10 (L-64).
            frame.Put(notice++, 0, VisiblePage switch
            {
                Page.KeyCapture => DisplayMsg.BackTwiceKeyText(),
                Page.ThemePicker or Page.Language => DisplayMsg.BackKeyText(),
                _ => DisplayMsg.BackAndExitKeysText(),
            });
            // "Approval paused" only where there is an approval to pause (L-28).
            if (_sizeBlockedApproval)
                foreach (var line in TerminalText.WordWrap(HasApproval(VisiblePage) ? DisplayMsg.ApprovalPausedText() : DisplayMsg.EnlargeToContinueText(),
                    Math.Max(1, _width)))
                    frame.Put(notice++, 0, line, tone: FrameTone.Warning);
            DrawElevatedBanner(frame);
            return frame;
        }
        _sizeBlockedApproval = false;
        NoteReadiness();
        // The rows a click chooses are the page's on screen now (L-66).
        _clickRows.Clear();
        _clickPage = VisiblePage;
        try
        {
            DrawPage(frame);
            if (frame.MakeRoom() is > 0 and var missing && _hasScrollRows)
            {
                // The page is full, but a part of it scrolls: drawn again, that part leaves the rows that are missing.
                frame = new TerminalFrame(_width, _height) { KeyRow = HostText };
                _clickRows.Clear();
                Array.Clear(LastPanelFormattedRows);
                _rowsToLeave = missing;
                DrawPage(frame);
            }
        }
        finally
        {
            _rowsToLeave = 0;
            ReadWantedFacts();
        }
        frame.Complete();
        _pageRows = frame.PageRows;
        return frame;
    }

    /// <summary>Whether the page has a part that scrolls and can leave rows to a text, and how many it leaves (<see cref="ScrollRows"/>).</summary>
    private bool _hasScrollRows;
    private int _rowsToLeave;

    /// <summary>
    /// How many of its rows a part of the page that scrolls uses. Where the page has no empty row for a text that a person has to
    /// read before acting, that part leaves some below itself, and keeps three (<see cref="TerminalFrame.MakeRoom()"/>).
    /// </summary>
    private int ScrollRows(int rows)
    {
        _hasScrollRows = true;
        return Math.Max(Math.Min(rows, 3), rows - _rowsToLeave);
    }

    /// <summary>
    /// How far PgUp and PgDn go in a part of the page that scrolls: <paramref name="rows"/>, but no further than the rows it
    /// showed, so that they pass over no line.
    /// </summary>
    private int DetailStep(int rows) => Math.Max(1, Math.Min(rows, _detailRows));

    private void DrawPage(TerminalFrame frame)
    {
        _hasScrollRows = false;
        RenderPage(frame, VisiblePage);
        DrawQuestion(frame);
        PutWaitingQuestionsNotice(frame);
        PutExitPendingNotice(frame);
        // Ctrl+Q's first press is answered on every page, on its key row, for the three seconds it waits. As a panel
        // message the diff, viewer and facts never showed it, and the panels kept it after it ran out (the seventeenth review).
        // The key row pads itself once routed: padded here, a line its route shortens was cut first (review round 3, L7).
        if (QuitPending)
            frame.Put(_height - 1, 0, FitKeys(_width, DisplayMsg.PressAgainToQuit(Host.QuitRoutes)), tone: FrameTone.Warning);
        DrawElevatedBanner(frame);
    }

    private void DrawElevatedBanner(TerminalFrame frame)
    {
        if (!_elevatedReadOnly) return;
        var banner = ElevatedBanner(narrow: _width < 32);
        frame.Put(0, Math.Max(0, _width - TerminalText.Width(banner)), banner, role: TerminalRole.Warning);
        var keys = VisiblePage switch
        {
            Page.Panels => DisplayMsg.ReadOnlyPanelKeysText(),
            Page.Viewer => DisplayMsg.ReadOnlyViewerKeysText(),
            Page.Help when !_helpSearching => DisplayMsg.ReadOnlyHelpKeysText(),
            _ => null,
        };
        if (keys is not null) frame.Put(_height - 1, 0, keys, tone: FrameTone.Warning);
    }

    /// <summary>
    /// The working page as it would show once the overlays above it close: what a completion applied under Help or
    /// Operations, for tests of the page stack (H-07). Nothing on screen changes.
    /// </summary>
    internal string RenderWorkingPageForTests(int width, int height)
    {
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
        var frame = new TerminalFrame(_width, _height);
        _fieldOverride = _entries[WorkingIndex].Field;
        try { RenderPage(frame, _page); }
        finally { _fieldOverride = null; }
        return frame.AsMonospaceText();
    }

    /// <summary>The current status message, for tests that check what a refused key said on a page that hides it.</summary>
    internal string StatusForTests => _status?.ToString() ?? "";

    /// <summary>For tests: words added to the status as a notice that lands after it is (H-17).</summary>
    internal void AppendStatusForTests([DisplayText] string text) => AppendStatus(LocalizedText.Rendered(text));

    /// <summary>For tests: the text of the active one-line field, shown or not.</summary>
    internal string FieldTextForTests => FieldText;

    /// <summary>The page shown under its overlays, for tests: the stack from the bottom.</summary>
    internal string PageStackForTests => string.Join(" > ", _entries.Select(entry => entry.Page.ToString()));

    /// <summary>
    /// For tests: whether something still runs that the page in front waits for, so that a key would come too early: the check
    /// of a path, what the page reads or captures, or the names of the accounts that it shows.
    /// </summary>
    internal bool PageWaitsForTests => _checkLanes.Values.Any(lane => lane.Running) || CanAccept && !ReadyToSubmit(_page) ||
        _page == Page.Properties && _properties is null && _windowsProperties is null && _propertiesProblem is null ||
        _windowsPermissionBusy || _permissionBusy || _linuxAclBusy || _darwinAclBusy ||
        _windowsNamesAsked.Any(account => !_windowsAccountNames.ContainsKey(account));

    private void RenderPage(TerminalFrame frame, Page page)
    {
        switch (page)
        {
            case Page.Panels: DrawPanels(frame); break;
            case Page.CommandLine: DrawCommandLine(frame); break;
            case Page.OpenerReview: DrawOpenerReview(frame); break;
            case Page.Properties: DrawProperties(frame); break;
            case Page.HiddenData: DrawHiddenData(frame); break;
            case Page.PermissionInspect: DrawWindowsPermissionInspection(frame); break;
            case Page.PermissionGrantForm: DrawWindowsGrantForm(frame); break;
            case Page.PermissionGrantReview: DrawWindowsGrantReview(frame); break;
            case Page.PosixAclInspect: DrawLinuxAclInspect(frame); break;
            case Page.DarwinAclInspect: DrawDarwinAclInspect(frame); break;
            case Page.PosixAclGrantForm: DrawLinuxAclGrantForm(frame); break;
            case Page.PosixAclGrantReview: DrawLinuxAclGrantReview(frame); break;
            case Page.PermissionModeEdit: DrawPermissionModeEdit(frame); break;
            case Page.PermissionModeReview: DrawPermissionModeReview(frame); break;
            case Page.RegistryEvidence: DrawRegistryEvidence(frame); break;
            case Page.RegistryCreateForm: DrawRegistryCreateForm(frame); break;
            case Page.RegistryCreateReview: DrawRegistryCreateReview(frame); break;
            case Page.RegistryDeleteValueReview: DrawRegistryDeleteValue(frame); break;
            case Page.RegistryDeleteKeyReview: DrawRegistryDeleteKey(frame); break;
            case Page.RegistryNewValueName: DrawRegistryNewValueName(frame); break;
            case Page.RegistryNewValueData: DrawRegistryNewValueData(frame); break;
            case Page.RegistryNewValueReview: DrawRegistryNewValueReview(frame); break;
            case Page.RegistryEditValueData: DrawRegistryEditValueData(frame); break;
            case Page.RegistryEditValueReview: DrawRegistryEditValueReview(frame); break;
            case Page.RegistryRenameValueName: DrawRegistryRenameValueName(frame); break;
            case Page.RegistryRenameValueReview: DrawRegistryRenameValueReview(frame); break;
            case Page.RegistryRenameKeyName: DrawRegistryRenameKeyName(frame); break;
            case Page.RegistryRenameKeyReview: DrawRegistryRenameKeyReview(frame); break;
            case Page.RegistryCopyValueReview: DrawRegistryCopyValueReview(frame); break;
            case Page.RegistryCopyKeyReview: DrawRegistryCopyKeyReview(frame); break;
            case Page.Actions: DrawActions(frame); break;
            case Page.Hotlist: DrawHotlist(frame); break;
            case Page.Filter:
                DrawPanels(frame);
                PutField(frame, _height - 2, DisplayMsg.FilterPromptText);
                frame.Put(_height - 1, 0, FitKeys(_width, DisplayMsg.ApplyFilterKeys()));
                break;
            case Page.MarkMask:
                DrawPanels(frame);
                PutField(frame, _height - 2, _markMaskSelect ? DisplayMsg.MarkFilesPromptText : DisplayMsg.UnmarkFilesPromptText);
                frame.Put(_height - 1, 0, FitKeys(_width, _markMaskSelect ? DisplayMsg.MarkMaskKeys() : DisplayMsg.UnmarkMaskKeys()), tone: FrameTone.Accent);
                break;
            case Page.PanelFind:
                DrawPanels(frame);
                PutField(frame, _height - 2, DisplayMsg.FindNamePromptText);
                // The focus jumps as the name is typed (M-48): Enter keeps it there, Esc puts it back.
                frame.Put(_height - 1, 0, FitKeys(_width, _panelFindProblem is { } problem ? DisplayMsg.FindNameProblemKeys(problem) : DisplayMsg.FindNameKeys()),
                    tone: _panelFindProblem is null ? FrameTone.Accent : FrameTone.Warning);
                break;
            case Page.Location:
                DrawPanels(frame);
                PutField(frame, _height - 2, DisplayMsg.LocationPromptText);
                DrawCompletion(frame, Math.Max(3, _height - 12), _height - 3);
                frame.Put(_height - 1, 0, FitKeys(_width, DisplayMsg.LocationKeys()), tone: FrameTone.Accent);
                break;
            case Page.Sort: DrawSort(frame); break;
            case Page.CreateItem: DrawCreateItem(frame); break;
            case Page.MtpCreateReview: DrawMtpCreateReview(frame); break;
            case Page.MtpUploadReview: DrawMtpUploadReview(frame); break;
            case Page.MtpRenameReview: DrawMtpRenameReview(frame); break;
            case Page.MtpDeleteReview: DrawMtpDeleteReview(frame); break;
            case Page.Capturing:
                frame.PutTitle(DisplayMsg.PreparingSelectionTitleText);
                frame.Put(2, 0, DisplayMsg.FrozenMarksCountOrderingRootsOffText(_captureCount));
                frame.Put(4, 0, _deleteCapture ? DisplayMsg.DeletionReviewOpensWhenReadyText : DisplayMsg.CopyReviewOpensWhenReadyText, tone: FrameTone.Target);
                frame.Put(_height - 1, 0, DisplayMsg.StartUnavailableKeysText(), tone: FrameTone.Warning);
                break;
            case Page.Review: DrawReview(frame); break;
            case Page.DeleteReview: DrawDeleteReview(frame); break;
            case Page.UndoReview: DrawUndoReview(frame); break;
            case Page.KeyCapture: DrawKeyCapture(frame); break;
            case Page.ThemePicker: DrawThemePicker(frame); break;
            case Page.Language: DrawLanguagePage(frame); break;
            case Page.Operations: DrawOperations(frame); break;
            case Page.OperationDetail: DrawOperationDetail(frame); break;
            case Page.Decision: DrawDecision(frame); break;
            case Page.Interrupted: DrawInterrupted(frame); break;
            case Page.CleanupConfirm: DrawCleanupConfirm(frame); break;
            case Page.ArchiveRecovery: DrawArchiveRecovery(frame); break;
            case Page.Viewer: DrawViewer(frame); break;
            case Page.RecoveryEvidence: DrawRecoveryEvidence(frame); break;
            case Page.RecoverySearch: DrawRecoverySearch(frame); break;
            case Page.DeviceScanReview: DrawDeviceScanReview(frame); break;
            case Page.ViewerSearch:
            {
                DrawViewer(frame);
                PutField(frame, _height - 2, (_viewer?.Hex == true, _viewerPromptBackward) switch
                {
                    (true, false) => DisplayMsg.FindHexPromptText, (true, true) => DisplayMsg.FindHexBackwardPromptText,
                    (false, false) => DisplayMsg.FindTextPromptText, _ => DisplayMsg.FindTextBackwardPromptText,
                });
                // The search runs from the top line, forward after / and backward after ? (M-35); n repeats it, N the other
                // way (the third review named the next and previous match here).
                frame.Put(_height - 1, 0, FitKeys(_width, _viewerPromptBackward ? DisplayMsg.ViewerBackwardSearchKeys() : DisplayMsg.ViewerSearchKeys()),
                    tone: FrameTone.Accent);
                break;
            }
            case Page.ViewerGoTo:
                DrawViewer(frame);
                PutField(frame, _height - 2, _viewer?.Hex == true ? DisplayMsg.GoToBytePromptText : DisplayMsg.GoToLinePromptText);
                frame.Put(_height - 1, 0, DisplayMsg.GoToKeysText(), tone: FrameTone.Accent);
                break;
            case Page.HexEdit or Page.HexValue or Page.HexValueReview or Page.HexGoTo or Page.HexSaveReview or
                Page.HexSaveAs or Page.HexSaveAsReview or Page.HexSaving or Page.HexInterrupted or Page.HexExitReview:
                DrawHexEditor(frame);
                break;
            case Page.HexRecoveryList or Page.HexRecoveryDetail or Page.HexRecoveryApplying:
                DrawHexRecovery(frame);
                break;
            case Page.Help: DrawHelp(frame); break;
            case Page.SearchForm: DrawSearchForm(frame); break;
            case Page.SearchResults: DrawSearchResults(frame); break;
            case Page.WorkingSets: DrawWorkingSets(frame); break;
            case Page.ArchiveOpening: DrawArchiveOpening(frame); break;
            case Page.ArchivePassword: DrawArchivePassword(frame); break;
            case Page.ArchiveEdit: DrawArchiveEdit(frame); break;
            case Page.ArchiveFolder: DrawArchiveFolder(frame); break;
            case Page.ArchiveDelete: DrawArchiveDelete(frame); break;
            case Page.ArchiveAdd: DrawArchiveAdd(frame); break;
            case Page.RemotePrompt: DrawRemotePrompt(frame); break;
            case Page.RemoteMutationReview: DrawRemoteMutation(frame); break;
            case Page.RemoteTransferReview: DrawRemoteTransfer(frame); break;
            case Page.RemoteEdit: DrawRemoteEdit(frame); break;
            case Page.RetainedEdits: DrawRetainedEdits(frame); break;
            case Page.FullNames: DrawFullNames(frame); break;
            case Page.Checksums: DrawChecksums(frame); break;
            case Page.CompareForm: DrawCompareForm(frame); break;
            case Page.Comparing: DrawComparing(frame); break;
            case Page.FileDiff: DrawFileDiff(frame); break;
            case Page.BulkRename: DrawBulkRename(frame); break;
            case Page.ExtractReview: DrawExtractReview(frame); break;
            case Page.PackReview: DrawPackReview(frame); break;
            case Page.LinkReview: DrawLinkReview(frame); break;
            case Page.SyncReview: DrawSyncReview(frame); break;
            case Page.DiskUsage: DrawDiskUsage(frame); break;
            case Page.DiskUsageExportPath or Page.DiskUsageExportReview or Page.DiskUsageExporting: DrawDiskUsageExport(frame); break;
            case Page.Quit:
            {
                frame.Put(0, 0, DisplayMsg.QuitFileCatText, true, tone: FrameTone.Accent);
                // Every piece of work that keeps FileCat open, one to a row and wrapped, from the list HasActiveWork reads (M-60).
                int line = 2;
                // After W, Quit says that FileCat already waits to quit, and Enter is the way back (L-61).
                if (_exitWhenIdle)
                    frame.Put(1, 0, FitKeys(_width, DisplayMsg.FileCatQuitsOnceThisWorkDone()), limit: _width, tone: FrameTone.Warning);
                foreach (var (text, yours) in QuitReasons(CurrentWork()))
                    foreach (var row in TerminalText.WordWrap(text, _width - 1))
                        if (line < _height - 2) frame.Put(line++, 0, row, limit: _width, tone: yours ? FrameTone.Warning : FrameTone.Default);
                foreach (var job in _jobs.Jobs.Where(job => !job.State.IsFinished()).Take(Math.Max(0, _height - 2 - line)))
                    frame.Put(line++, 2, TerminalText.InRow(2, job.ShortId, job.State.Describe(), TerminalText.Evidence(job.TitleText)), limit: _width - 2);
                frame.Put(_height - 1, 0, _exitWhenIdle
                    ? FitKeys(_width,
                        DisplayMsg.ExitPendingKeys())
                    : FitKeys(_width,
                        DisplayMsg.QuitKeys()));
                break;
            }
        }
    }

    private void DrawPanels(TerminalFrame frame)
    {
        // A message first; else what the start says about the language; else the server questions waiting for the person
        // (H-18); else the focused item.
        int room = TerminalText.RowRoom(_width);
        var languageNotice = StatusShown is null ? LanguageNoticeText(room) : null;
        LocalizedText? message = StatusShown ?? languageNotice ?? WaitingQuestionsNote();
        bool failed = false;
        if (Active.Location is { Scheme: Schemes.Mtp } && !Active.IsRefreshing &&
            Active.Issues.Count > 0 && _statusIsDeviceReread)
        {
            failed = true;
            message = DisplayMsg.DeviceRefreshFailedText(ReadAgainChord);
        }
        if (message is null && Active.State == ListingState.Failed)
        {
            failed = true;
            message = DisplayMsg.CannotListFolderText(ShortListingError(Active));
        }
        // A message wider than its row takes up to two more rows, from the bottom of the panel list, until a key moves the
        // focus; the marks row moves up with it and stays. 226 messages had been cut at 60 columns, among them what to do
        // next. Text beyond three rows ends in a cut sign; one that must be read before acting may take a quarter of the screen.
        // The detail line names the focused item readably (M-66): its last cell stays free where wide ambiguous characters
        // need it.
        List<TerminalLine> lines = message is null ? [ListingOrFocusLine()]
            : TerminalText.Width(message) > room || ReferenceEquals(message, languageNotice)
            ? [.. TerminalText.WordWrap(message.ToSegments(), Math.Max(1, room - 1), rows: message.IsReadBeforeActing ? Math.Max(3, _height / 4) : 3)]
            : [message];
        _panelMessageRows = lines.Count - 1;
        int marksRow = _height - 3 - CommandLineRows - _panelMessageRows;
        if (_width >= 80 && _height >= 24)
        {
            int panelWidth = (_width - 2) / 2;
            // Quick view (L-68) takes the TARGET panel's place; the TARGET folder stays the destination of F5 and F6.
            if (_quickView)
            {
                DrawPanel(frame, _active, _active == 0 ? 0 : panelWidth + 1, panelWidth);
                DrawQuickView(frame, _active == 0 ? panelWidth + 1 : 0, panelWidth, marksRow);
            }
            else
            {
                DrawPanel(frame, 0, 0, panelWidth);
                DrawPanel(frame, 1, panelWidth + 1, panelWidth);
            }
            for (int row = 0; row < marksRow; row++) frame.PutStructure(row, panelWidth, "│");
            // The target panel on its own page (painted themes' PanelInactive, M-37).
            frame.TargetRegion = (_active == 0 ? panelWidth + 1 : 0, panelWidth, 0, marksRow);
        }
        else DrawPanel(frame, _active, 0, _width);
        DrawMarksRow(frame, marksRow);
        // The message row, and the rows above it that a long message takes from the panel list.
        for (int i = 0; i < lines.Count; i++)
            frame.Put(marksRow + 1 + i, 0, lines.Count == 1 ? lines[i] : lines[i].Pad(room), limit: room,
                tone: failed ? FrameTone.Warning : FrameTone.Default,
                role: failed ? i == 0 ? TerminalRole.Error : TerminalRole.ErrorContinued : null);
        if (languageNotice is not null && ReferenceEquals(message, languageNotice)) NoteLanguageNoticeDrawn();
        // A prompt opened over the panels takes this row; what the line holds comes back with them.
        if (CommandLineShown && VisiblePage == Page.Panels) DrawCommandLineRow(frame, _height - 2);
        PutPanelKeys(frame);
    }

    /// <summary>The row under the panels while no message takes it: what the active listing waits for, else the focused item.</summary>
    private TerminalLine ListingOrFocusLine()
    {
        // A deeper search says how far it is, as the provider reports it, and how to stop it.
        if (ReferenceEquals(_recoverySearchListing, Active) && (Active.State == ListingState.Loading || Active.IsRefreshing))
            return DisplayMsg.ProgressEscStopsText(Active.LoadingProgress is { } progress ? TerminalEvidence.OutsideText(progress) : DisplayMsg.SearchingImageText);
        if (Active.IsRefreshing) return DisplayMsg.RefreshingThisFolderF5WaitsListingText();
        if (!Active.TryGetFocused(out var focused)) return "";
        if (focused.Tag is ResultTag result)
        {
            var path = TerminalEvidence.Path(Path.Join(_providers.For(result.Parent).GetDisplayPath(result.Parent), focused.Name));
            return ResultReferenceChanged(focused, result) ? DisplayMsg.ChangedReferenceText(path) : DisplayMsg.OriginalReferenceText(path);
        }
        if (focused.Kind == EntryKind.Parent && _paths is PrototypePaths && (Active.Location?.Path == _paths.Left || Active.Location?.Path == _paths.Right))
            // l10n: technical (the prototype's own folder, which no released program opens)
            return "Top of the fixture";
        return FocusedSummary(focused);
    }

    /// <summary>
    /// The row under the panels' lists: the marked items of both, the free space of their volumes, the history, and what waits
    /// for the person. What fits less gives way first; the marks and the pending decisions keep their places.
    /// </summary>
    private void DrawMarksRow(TerminalFrame frame, int marksRow)
    {
        int waiting = _jobs.Jobs.Count(job => job.State == JobState.AwaitingDecision);
        LocalizedText? pending = waiting > 0 ? DisplayMsg.DecisionsPendingText(waiting) : null;
        // After Quit's W, the marks row says FileCat waits to quit, where no message replaces it (L-61).
        LocalizedText? exiting = _exitWhenIdle ? ExitPendingNotice : null;
        LocalizedText left = MarkedText(PanelSide.Left), right = MarkedText(PanelSide.Right);
        if (_width < 80 || _height < 24)
        {
            // One panel is shown: say first where F5 and F6 go, then the marks and pending decisions.
            TerminalLine target = DisplayMsg.TargetPanelText(_active == 0 ? PanelSide.Right : PanelSide.Left);
            int pathStart = TerminalText.Width(target.Text) + 1;
            int summaryWidth = _width - pathStart - 3 - 8;
            // The active panel's free space (L-32) joins the full summary where it fits.
            var free = PanelSpace(_active) is { } space ? SessionMsg.FreeSpaceText(VolumeSpaceText(space, withTotal: false)) : null;
            var summary = FirstFitting(summaryWidth, TerminalText.InRow(3, left, right, pending, exiting, free),
                TerminalText.InRow(3, left, right, pending, exiting),
                TerminalText.InRow(3, MarkedText(PanelSide.Left, exact: false), MarkedText(PanelSide.Right, exact: false), pending, exiting),
                TerminalText.InRow(2, ShortMarkedText(PanelSide.Left), ShortMarkedText(PanelSide.Right),
                    waiting > 0 ? DisplayMsg.DecisionsPendingShortText(waiting) : null, exiting),
                (waiting > 0, _exitWhenIdle) switch
                {
                    (false, false) => DisplayMsg.TinyMarksText(_panels[0].MarkedCount, _panels[1].MarkedCount),
                    (true, false) => DisplayMsg.TinyMarksPendingText(_panels[0].MarkedCount, _panels[1].MarkedCount, waiting),
                    (false, true) => DisplayMsg.TinyMarksQuitsText(_panels[0].MarkedCount, _panels[1].MarkedCount),
                    _ => DisplayMsg.TinyMarksPendingQuitsText(_panels[0].MarkedCount, _panels[1].MarkedCount, waiting),
                });
            var path = ShownPath(Target).Tail(Math.Max(8, _width - pathStart - 3 - summary.Width));
            frame.Put(marksRow, 0, target, limit: _width, tone: FrameTone.Mark);
            // The TARGET path keeps the path role; the marks keep the mark color (M-37).
            frame.Put(marksRow, pathStart, path, limit: _width, role: TerminalRole.Path);
            frame.Put(marksRow, pathStart + path.Width + 3, summary, limit: _width, tone: FrameTone.Mark);
            return;
        }
        // The free space of the panels' volumes (L-32) shows where the row has room for it: free of total, then free alone.
        // The history counts show only when there is history to go back or forward to, and give way first (L-36).
        int back = _back[_active].Count, forward = _forward[_active].Count;
        var history = TerminalText.InRow(2, back > 0 ? DisplayMsg.HistoryBackText(back) : null, forward > 0 ? DisplayMsg.HistoryForwardText(forward) : null);
        LocalizedText? total = PanelSpaceText(withTotal: true);
        frame.Put(marksRow, 0, FirstFitting(_width, TerminalText.InRow(3, left, right, total, history, pending, exiting),
            TerminalText.InRow(3, left, right, total, pending, exiting),
            TerminalText.InRow(3, left, right, PanelSpaceText(withTotal: false), pending, exiting),
            TerminalText.InRow(3, left, right, pending, exiting),
            TerminalText.InRow(3, MarkedText(PanelSide.Left, exact: false), MarkedText(PanelSide.Right, exact: false), pending, exiting)),
            tone: FrameTone.Mark);
    }

    /// <summary>The first of these rows that <paramref name="width"/> cells hold, or the last.</summary>
    private static TerminalLine FirstFitting(int width, params ReadOnlySpan<TerminalLine> rows)
    {
        foreach (var row in rows)
            if (TerminalText.Width(row.Text) <= width) return row;
        return rows[^1];
    }

    /// <summary>
    /// The panels' keys: what they do with the focused item where it is, and with the target panel's folder. The text is the
    /// same while only the bin's name differs (<see cref="RecycleText.Kind"/>).
    /// </summary>
    private void PutPanelKeys(TerminalFrame frame)
    {
        Location? here = Active.Location, target = Target.Location;
        // A compact terminal browses only (M-46): its key row names the keys that act there. Where F10's route is longer
        // (GNOME's "Ctrl+Q twice"), the way out still fits at 40 columns (L7).
        if (Compact) Put(FitKeys(_width, DisplayMsg.CompactPanelKeys()).ToSegments());
        else if (CanMtpUploadTarget && here is { IsFileSystem: true }) Fit(DisplayMsg.DeviceTargetKeys());
        else if (target is { Scheme: Schemes.Mtp } && here is not { Scheme: Schemes.Mtp or Schemes.Registry }) Fit(DisplayMsg.DeviceTargetReadOnlyKeys());
        else if (here is { Scheme: Schemes.Recovery }) Put(RecoveryPanelKeys());
        else if (here is { Scheme: Schemes.Mtp }) Put(MtpPanelKeys());
        else if (here is { Scheme: Schemes.Registry }) Fit(RegistryPanelKeys(here, target));
        else if (here is not null && _archives?.IsStandaloneTarget(here) == true) Fit(DisplayMsg.CompressedFileKeys());
        else if (InArchive(Active)) Fit(DisplayMsg.ArchivePanelKeys());
        else if (target is { Scheme: Schemes.Registry }) Fit(DisplayMsg.RegistryTargetKeys());
        else if (target is not null && _archives?.IsStandaloneTarget(target) == true) Fit(DisplayMsg.CompressedTargetKeys(RecycleText.Kind));
        else if (ResultSetProvider.IsResultSet(here)) Fit(DisplayMsg.ResultSetKeys());
        else if (InArchive(Target)) Fit(DisplayMsg.ArchiveTargetKeys(RecycleText.Kind));
        else Fit(DisplayMsg.PanelKeys(RecycleText.Kind));

        void Fit(IReadOnlyList<LocalizedText> steps) => Put(FitPanelKeys(_width, steps));
        void Put(TextSegments keys) => frame.Put(_height - 1, 0, keys, tone: FrameTone.Accent);
    }

    /// <summary>The keys in the Windows Registry, of which only a part can be changed here.</summary>
    private IReadOnlyList<LocalizedText> RegistryPanelKeys(Location here, Location? target)
    {
        EntryData focus = default;
        bool alone = Active.MarkedCount == 0 && Active.TryGetFocused(out focus);
        bool value = alone && focus.Kind == EntryKind.RegistryValue;
        bool key = alone && focus.Kind == EntryKind.RegistryKey && !focus.Has(EntryFlags.Link | EntryFlags.Unavailable);
        bool copies = RegistryHkcuWritable(target);
        if (!RegistryHkcuWritable(here)) return (value || key) && copies ? DisplayMsg.RegistryCopyKeys() : DisplayMsg.RegistryReadOnlyKeys();
        if (value) return copies ? DisplayMsg.RegistryValueKeysWithCopy() : DisplayMsg.RegistryValueKeys();
        if (key) return copies ? DisplayMsg.RegistryKeyKeysWithCopy() : DisplayMsg.RegistryKeyKeys();
        return DisplayMsg.RegistryWritableKeys();
    }

    private void DrawCreateItem(TerminalFrame frame)
    {
        bool folder = _createKind == JobKind.CreateDirectory;
        frame.PutTitle(folder ? DisplayMsg.CreateFolderTitleText : DisplayMsg.CreateEmptyFileTitleText);
        frame.Put(2, 0, DisplayMsg.ParentPathText(TerminalEvidence.Path(_createParent?.Path ?? "")), tone: FrameTone.Target);
        frame.Put(3, 0, FitKeys(_width, DisplayMsg.NameOneLiteralUnixPathComponent()), tone: FrameTone.Muted);
        PutField(frame, 5, PromptSign);
        LocalizedText? validation = PathUtil.ValidateNewName(FieldText) ?? TerminalText.ControlNameProblem(FieldText);
        if (validation is null && System.Text.Encoding.UTF8.GetByteCount(FieldText) > 255)
            validation = DisplayMsg.ThisReviewedNameLimitedTo255Text;
        if (FieldText.Length > 0 && _createParent is { } parent && validation is null)
        {
            frame.Put(7, 0, DisplayMsg.CreatePathText(TerminalEvidence.Path(Path.Join(parent.Path, FieldText))), tone: FrameTone.Success);
            if (TerminalText.NeedsScalarEvidence(FieldText))
                frame.Put(8, 0, DisplayMsg.NameScalarsText(TerminalText.ScalarEvidence(FieldText)), tone: FrameTone.Muted);
        }
        LocalizedText message = _createProblem ?? validation ?? (_createEvidence is null
            ? DisplayMsg.CheckingParentDirectorysIdentityMountText
            : FitKeys(_width, DisplayMsg.ReadyJobRechecksThisParentCreates()));
        frame.Put(_height - 3, 0, TerminalText.Evidence(message), tone: _createProblem is not null || validation is not null
            ? FrameTone.Warning : FrameTone.Muted);
        frame.Put(_height - 2, 0, FitKeys(_width, DisplayMsg.InterruptedCreateEvidenceReviewNoAutomatic()), tone: FrameTone.Warning);
        frame.Put(_height - 1, 0, _createEvidence is null || validation is not null || !CanAccept ? DisplayMsg.CreateUnavailableKeysText()
            : FitKeys(_width, folder ? DisplayMsg.CreateFolderKeys() : DisplayMsg.CreateEmptyFileKeys()), tone: FrameTone.Accent);
    }

    private void DrawSort(TerminalFrame frame)
    {
        var order = OrderOf(Active.Sort);
        frame.PutTitle(DisplayMsg.OrderTitleText);
        frame.Put(2, 0, _active == 0 ? DisplayMsg.LeftPanelOrderText(order) : DisplayMsg.RightPanelOrderText(order), tone: FrameTone.Target);
        frame.Put(4, 0, DisplayMsg.OrderByNameKeysText(), tone: FrameTone.Default);
        frame.Put(5, 0, DisplayMsg.OrderByTimeKeysText(), tone: FrameTone.Default);
        frame.Put(6, 0, DisplayMsg.OrderReverseKeysText(), tone: FrameTone.Default);
        LocalizedText again = DisplayMsg.RepeatedFieldReversesItsDirectionText, start = DisplayMsg.TimeSizeStartNewestLargestFirstText;
        var both = Fmt.Sentences(again, start);
        if (TerminalText.Width(both) <= _width) frame.Put(8, 0, both, tone: FrameTone.Muted);
        else
        {
            frame.Put(8, 0, again, tone: FrameTone.Muted);
            frame.Put(9, 0, start, tone: FrameTone.Muted);
        }
        frame.Put(10, 0, FitKeys(_width, DisplayMsg.OrderChangesThisPanelOnlyMarks()),
            tone: FrameTone.Mark);
        frame.Put(_height - 1, 0, DisplayMsg.OrderKeysText(), tone: FrameTone.Accent);
    }

    /// <summary>
    /// What Replace does to the previous file, as the platform does it (H-10): on Windows the reviewed replace deletes it
    /// once the incoming file is in place; elsewhere it is kept in the Trash or beside the target.
    /// </summary>
    internal static LocalizedText ReplaceHelpText(bool windows) => windows
        ? DisplayMsg.ReplaceDeletesPreviousFileOnWindowsText(WordToType(TypedWord.Replace))
        : DisplayMsg.ReplaceKeepsPreviousFileText;

    private void DrawHelp(TerminalFrame frame)
    {
        frame.PutTitle(DisplayMsg.KeyAtlasTitleText);
        if (_elevatedReadOnly)
        {
            frame.Put(1, 0, DisplayMsg.ElevatedReadOnlyNoProfileRecoveryText, tone: FrameTone.Warning);
            frame.Put(2, 0, DisplayMsg.BrowseFoldersF3ViewsFilesNoText(), tone: FrameTone.Warning);
            frame.Put(3, 0, DisplayMsg.F10ExitsTopicsBelowDescribeOrdinaryText(), tone: FrameTone.Muted);
        }
        else if (HelpReadabilityEnabled)
        {
            frame.Put(1, 0, DisplayMsg.HelpTopicsFirstRowText, tone: FrameTone.Target);
            frame.Put(2, 0, DisplayMsg.HelpTopicsSecondRowText, tone: FrameTone.Target);
            frame.Put(3, 0, DisplayMsg.HelpTopicKeysText(), tone: FrameTone.Muted);
        }
        else
        {
            PutMotto(1, CatEars, DisplayMsg.HelpMottoTwoPanelsText, FrameTone.Target);
            PutMotto(2, CatFace, DisplayMsg.HelpMottoActiveAndTargetText, FrameTone.Muted);
            PutMotto(3, CatPaws, DisplayMsg.HelpMottoWithoutColorText, FrameTone.Mark);
        }

        var (lines, sections, paragraphOffsets) = ComposeHelp(_width);
        int bodyHeight = Math.Max(1, _height - 6);
        int lastTop = Math.Max(0, lines.Count - bodyHeight);
        _helpSections = sections.Select(section => (Offset: Math.Min(section.Offset, lastTop), section.Section))
            .GroupBy(section => section.Offset).Select(group => group.Last()).ToArray();
        _helpParagraphs = [.. paragraphOffsets];
        // Help opens at the section about the page it covers (M-49).
        if (_helpOpenAt is { } openAt)
        {
            _helpOpenAt = null;
            int at = sections.FindIndex(section => section.Section == openAt);
            if (at >= 0) _helpOffset = sections[at].Offset;
        }
        _helpOffset = Math.Clamp(_helpOffset, 0, lastTop);
        frame.Focus = (0, 4); // The reading position, where screen readers follow it (M-65).
        for (int i = 0; i < bodyHeight && i + _helpOffset < lines.Count; i++)
        {
            var (line, tone) = lines[i + _helpOffset];
            frame.Put(4 + i, 0, line, i + _helpOffset == _helpFoundLine, tone: tone);
        }
        // Panels, the first, also where the window shows no section's start.
        var section = _helpSections.LastOrDefault(section => section.Offset <= _helpOffset).Section;
        // Help's message is evidence already: the pattern in it is escaped where it is made (H-17).
        frame.Put(_height - 2, 0, _helpMessage ?? Fmt.Gap(DisplayMsg.HelpPositionText(Math.Min(lines.Count, _helpOffset + 1),
            Math.Min(lines.Count, _helpOffset + bodyHeight), lines.Count), DisplayMsg.InBracketsText(section.DisplayName())), limit: _width, tone: FrameTone.Muted);
        // ? finds backward, as / finds forward (M-47).
        if (_helpSearching)
            PutField(frame, _height - 1, _helpPromptBackward ? DisplayMsg.FindBackwardInHelpPromptText : DisplayMsg.FindInHelpPromptText, field: _helpField);
        else frame.Put(_height - 1, 0, FitKeys(_width, DisplayMsg.HelpKeys()), tone: FrameTone.Accent);

        void PutMotto(int row, [Technical] string cat, LocalizedText motto, FrameTone tone)
        {
            frame.Put(row, 0, cat, tone: tone);
            frame.Put(row, 11, motto, tone: tone);
        }
    }

    // The cat beside Help's three sentences, and beside the forms for access rules.
    [Technical] private const string CatEars = "  /\\_/\\";
    [Technical] private const string CatFace = " ( o.o )";
    [Technical] private const string CatPaws = "  > ^ <";

    /// <summary>A row of a Help section's key table (M-49): one row a key, so a section starts with what to press.</summary>
    /// <param name="keys">The keys as the catalog stores them, with a slash between two ("Space/Insert").</param>
    private static HelpParagraph HelpRow([Technical] string keys, LocalizedText action) => HelpRow(KeyCell(keys), action);

    private static HelpParagraph HelpRow(LocalizedText keys, LocalizedText action) => HelpRow(keys.ToSegments(), action);

    private static HelpParagraph HelpRow(TextSegments keys, LocalizedText action) => new(action, FrameTone.Target, Keys: keys);

    /// <summary>Paragraphs that Help has under a condition only.</summary>
    private static HelpParagraph[] When(bool condition, params HelpParagraph[] paragraphs) => condition ? paragraphs : [];

    /// <summary>A key by its name in the language of the interface; a sign or a small letter as it is typed.</summary>
    /// <param name="key">The key as the catalog stores it, or what is typed.</param>
    internal static LocalizedText NamedKey([Technical] string key) =>
        KeyChord.TryParse(key, out var chord) && chord.ToInvariantString() == key ? LocalizedText.Of(MessageArg.Key(chord)) : TerminalText.Code(key);

    /// <summary>Several keys with a slash between two of them, as a key table's row begins with them.</summary>
    private static TextSegments KeyCell([Technical] string keys) =>
        KeyCell([.. (keys.Length == 1 ? [keys] : keys.Split('/')).Select(NamedKey)]);

    private static TextSegments KeyCell(params KeyChord[] keys) => KeyCell([.. keys.Select(key => LocalizedText.Of(MessageArg.Key(key)))]);

    private static TextSegments KeyCell(LocalizedText[] keys)
    {
        var cell = new List<TextSegment>();
        foreach (var key in keys)
        {
            if (cell.Count > 0) cell.Add(new TextSegment("/", SegmentKind.Literal, null, null));
            cell.AddRange(key.ToSegments());
        }
        return new TextSegments(cell, leftToRightBase: true) { Sources = keys };
    }

    /// <summary>The least width of a key table's key column, in cells.</summary>
    private const int HelpKeyColumn = 15;

    /// <summary>
    /// The width of a table's key column: its widest keys and a space, up to half the page; longer keys keep a space before
    /// their action.
    /// </summary>
    private static int KeyColumnOf(IEnumerable<TextSegments> keys, int width) =>
        Math.Clamp(keys.Max(TerminalText.Width) + 1, HelpKeyColumn, Math.Max(HelpKeyColumn, width / 2));

    /// <summary>A key table's row at a width: the keys in their column, and the action wrapped under itself, never at column 0.</summary>
    private static IEnumerable<TerminalLine> HelpKeyRow(TextSegments keys, TextSegments action, int column, int width)
    {
        TerminalLine shown = keys;
        int cell = Math.Max(column, shown.Width + 1);
        bool first = true;
        foreach (var line in TerminalText.WordWrap(action, Math.Max(10, width - 2 - cell)))
        {
            yield return TerminalText.Row(new("", 2), new(first ? shown : "", cell), new(line, line.Width));
            first = false;
        }
    }

    /// <summary>The key atlas at a width: its lines, where each section starts, and where each paragraph starts with its text.</summary>
    private (List<(TerminalLine Line, FrameTone Tone)> Lines, List<(int Offset, HelpSection Section)> Sections,
        List<(int Offset, string Text)> Paragraphs) ComposeHelp(int width)
    {
        KeyChord Bound(string commandId, KeyChord otherwise) => _keymap.GetChords(commandId) is [var first, ..] ? first : otherwise;
        KeyChord copy = Bound(CommandIds.Copy, Plain("F5")), move = Bound(CommandIds.Move, Plain("F6"));
        KeyChord view = Bound(CommandIds.View, Plain("F3")), help = Bound(CommandIds.Help, Plain("F1"));
        KeyChord find = Bound(CommandIds.FindFiles, new KeyChord("F7", KeyMods.Alt));
        KeyChord compare = Bound(CommandIds.CompareDirectories, new KeyChord("F10", KeyMods.Ctrl));
        KeyChord delete = Bound(CommandIds.Delete, Plain("F8"));
        KeyChord deletePermanent = Bound(CommandIds.DeletePermanent, new KeyChord("F8", KeyMods.Shift));
        KeyChord menu = Plain(CommandLineOn ? ":" : "C"), ctrlG = new("G", KeyMods.Ctrl);
        var copyPath = _keymap.GetChords(CommandIds.CopyPaths) is [var pathKey, ..]
            ? LocalizedText.Of(MessageArg.Key(pathKey)) : DisplayMsg.MenuThenCopyPathText(menu);
        var copyName = _keymap.GetChords(CommandIds.CopyNames) is [var nameKey, ..]
            ? LocalizedText.Of(MessageArg.Key(nameKey)) : DisplayMsg.MenuThenCopyNameText(menu);
        KeyChord[] menus = [menu, .. _viKeys && !CommandLineOn ? new[] { Plain(":") } : [], .. Host.IsTaken(ctrlG) ? [] : new[] { ctrlG }];
        var menuKeys = menus switch
        {
            [var one] => LocalizedText.Of(MessageArg.Key(one)),
            [var one, var other] => DisplayMsg.EitherKeyText(one, other),
            _ => DisplayMsg.OneOfThreeKeysText(menus[0], menus[1], menus[2]),
        };
        HelpParagraph[] paragraphs =
        [
            HelpSection.Panels,
            .. When(CommandLineOn, (DisplayMsg.CommandLineStaysOpenUnderPanelsSoText(MenuChord), FrameTone.Target)),
            HelpRow("Tab", HelpReadabilityEnabled
                ? DisplayMsg.SwitchWhichPanelYouUseText
                : DisplayMsg.SwapsACTIVETARGETText),
            HelpRow("Enter", DisplayMsg.OpensFolderFollowsLinkText),
            HelpRow("Back", DisplayMsg.GoesToParentFolderText),
            HelpRow("Space/Insert", DisplayMsg.MarksRowUUnmarksBothPanelsText()),
            // In vi mode / is the name search and the filter is in the palette (M-47).
            _viKeys
                ? HelpRow(DisplayMsg.EitherKeyText(Plain("/"), Plain("S")), DisplayMsg.JumpsToNameAsYouTypeText)
                : HelpRow("S", DisplayMsg.JumpsToNameAsYouTypeText),
            _viKeys
                ? HelpRow(DisplayMsg.EitherKeyText(Plain("C"), Plain(":")), DisplayMsg.ActionsFilterChecksumsMoreText)
                : HelpRow("/", DisplayMsg.FiltersPanelText),
            HelpRow("?", DisplayMsg.OpensThisHelpAsF1DoesText()),
            HelpRow("Ctrl+L", DisplayMsg.OpensLocationText),
            HelpRow("Alt+T", DisplayMsg.SwitchesFullLongBriefListingsText),
            HelpRow("Ctrl+Space", DisplayMsg.CountsFolderSizesText),
            HelpRow("Ctrl+T/Ctrl+W", DisplayMsg.OpensClosesTabText),
            HelpRow("'", DisplayMsg.OpensHotlistBookmarkedFoldersText),
            HelpRow("~", DisplayMsg.GoesToYourHomeFolderText),
            HelpRow("Alt+OemPeriod", DisplayMsg.ShowsHidesHiddenFilesText),
            (DisplayMsg.TabSwapsACTIVETARGETEnterOpensText(), FrameTone.Default),
            (DisplayMsg.CtrlTOpensThisFolderNewTabText(), FrameTone.Default),
            (DisplayMsg.CtrlTabCtrlShiftTabCycleThisPanelsTabsText(), FrameTone.Default),
            (DisplayMsg.PlainSwitchToNextPreviousTabText(), FrameTone.Default),
            (_viKeys ? DisplayMsg.HotlistKeysInViModeText() : DisplayMsg.HotlistKeysText(), FrameTone.Default),
            (DisplayMsg.BackspaceCtrlPgUpOpensParentAltLeftRightText(), FrameTone.Default),
            (DisplayMsg.ArrowsPgUpPgDnHomeEndMoveText(), FrameTone.Default),
            (DisplayMsg.NamesEndWithLsFMarksText, FrameTone.Default),
            (DisplayMsg.MouseClickFileRowToFocusText(), FrameTone.Default),
            (DisplayMsg.FiltersActivePanelTxtMeansTxtText(), FrameTone.Default),
            (DisplayMsg.SizeModifiedShowAtEveryWidthText(), FrameTone.Default),
            (DisplayMsg.CtrlSpaceCountsMarkedFoldersSizesFocusedText(), FrameTone.Default),
            (DisplayMsg.CtrlF3F4F5F6F7SortText(), FrameTone.Default),
            (DisplayMsg.OOpensPlainKeySortMenuText(), FrameTone.Default),
            HelpSection.ViKeys,
            .. ViHelpRows(),
            .. ViHelpParagraphs(),
            HelpSection.Prompts,
            HelpRow("Ctrl+U", DisplayMsg.ClearsLineText),
            HelpRow("Ctrl+W", DisplayMsg.DeletesWordBeforeText),
            HelpRow("Up/Down", DisplayMsg.RecallWhatGivenBeforeText),
            HelpRow("Tab", DisplayMsg.CompletesLocalPathText),
            (DisplayMsg.EveryPromptEditsLikeShellLineText(), FrameTone.Default),
            (DisplayMsg.UpDownRecallWhatLocationCopyText(), FrameTone.Default),
            HelpSection.InspectAndAct,
            HelpRow(KeyCell(view, new KeyChord("F3", KeyMods.Alt)), DisplayMsg.ViewsAsTextHexText),
            HelpRow("A", DisplayMsg.ShowsPropertiesText),
            HelpRow(menuKeys, DisplayMsg.OpensActionsMenuTypingFiltersItText),
            HelpRow("Ctrl+C/Ctrl+X", DisplayMsg.CopiesCutsToFileBufferText),
            HelpRow("B", DisplayMsg.PastesFileBufferText),
            HelpRow(copyPath, DisplayMsg.CopiesPathToSystemClipboardText),
            HelpRow(copyName, DisplayMsg.CopiesNameToSystemClipboardText),
            HelpRow("X", DisplayMsg.EditsBytesHexText),
            HelpRow("Y", DisplayMsg.ListsInterruptedHexSavesText),
            (DisplayMsg.ViewOpensReadOnlyTextViewerText(view), FrameTone.Target),
            (OperatingSystem.IsWindows() ? DisplayMsg.PropertiesKeysOnWindowsText()
                : OperatingSystem.IsMacOS()
                ? DisplayMsg.PropertiesKeysOnMacOSText()
                : DisplayMsg.PropertiesKeysOnLinuxText(), FrameTone.Default),
            (DisplayMsg.InsidePropertiesHListsExtraDataText(), FrameTone.Default),
            (DisplayMsg.WindowsCtrlLThenRegOpensRegistryText(), FrameTone.Default),
            (DisplayMsg.WindowsCtrlLThenMtpListsPhonesText(WordToType(TypedWord.Delete)), FrameTone.Default),
            (DisplayMsg.MenuKeysOpenFileCatActionsText(CommandLineOn ? menuKeys
                : DisplayMsg.EitherKeyText(Plain("C"), new KeyChord("G", KeyMods.Ctrl))), FrameTone.Default),
            (DisplayMsg.CtrlCCopiesCtrlXCutsFrozenLocalText(), FrameTone.Default),
            (DisplayMsg.CopyPathNameToSystemClipboardText(copyPath, copyName, menu), FrameTone.Default),
            (DisplayMsg.XOpensFixedLengthLocalHexText(), FrameTone.Default),
            (DisplayMsg.YListsInterruptedHexSaveJournalsText(WordToType(TypedWord.Finish), WordToType(TypedWord.Rollback)),
                FrameTone.Default),
            HelpSection.FindFiles,
            HelpRow(DisplayMsg.EitherKeyText(find, Plain("F")), DisplayMsg.FindsFilesUnderThisFolderText),
            HelpRow("S/C", DisplayMsg.SkipsFolderBeingReadStopsText),
            HelpRow("Enter", DisplayMsg.OpensResultsFolderText),
            HelpRow("P", DisplayMsg.OpensResultsPanelText),
            (DisplayMsg.FindSearchesUnderActiveFolderText(find), FrameTone.Default),
            (DisplayMsg.InsideArchivesSearchesMemberNamesNotText(), FrameTone.Default),
            HelpSection.Archives,
            HelpRow("Enter", DisplayMsg.OpensArchiveAsFolderText),
            HelpRow("F3", DisplayMsg.ReadsMemberText),
            HelpRow("F5", DisplayMsg.ExtractsMarkedMembersText),
            HelpRow("Back", DisplayMsg.LeavesArchiveAtItsRootText),
            (DisplayMsg.EnterOpensZIPTARAlsoTarText(), FrameTone.Default),
            (DisplayMsg.PasswordedRAR7zArchivesAskMaskedText(), FrameTone.Muted),
            HelpSection.DiskImageRecovery,
            HelpRow("R", DisplayMsg.ScansDiskImageDeletedItemsText),
            HelpRow(DisplayMsg.RInDevText(), DisplayMsg.ScansLiveDiskHeldExclusivelyLinuxText),
            HelpRow("Enter", DisplayMsg.OpensVolumeFolderEvidenceText),
            HelpRow("F5", DisplayMsg.ReviewsRecoveryToTARGETText),
            (DisplayMsg.FocusRawImgDdBinRawText(), FrameTone.Default),
            (DisplayMsg.FocusedRowNamesRecoverabilityEnterFileText(), FrameTone.Warning),
            (DisplayMsg.LinuxRWholeDiskDevSuchText(), FrameTone.Default),
            (DisplayMsg.F4OneOrdinaryMemberQualifiedOuterText(WordToType(TypedWord.Rebase)), FrameTone.Target),
            HelpSection.RemoteFolders,
            HelpRow("Ctrl+L", DisplayMsg.OpensSftpFtpesOtherAddressesText),
            HelpRow("F5/F6", DisplayMsg.ReviewsCopyMoveText),
            HelpRow("F4", DisplayMsg.EditsServerFilePrivatelyText),
            HelpRow("Alt+F5", DisplayMsg.ReviewsNewArchiveText),
            HelpRow("W", DisplayMsg.ListsWorkingSetsText),
            (DisplayMsg.CtrlLOpensLocationEnterSftpUserText(WordToType(TypedWord.Trust)), FrameTone.Default),
            (DisplayMsg.ChangedSSHKeyCertificateRequiresTypingText(WordToType(TypedWord.Change), WordToType(TypedWord.Plain)), FrameTone.Warning),
            (DisplayMsg.F5ReviewsCopiesBetweenLocalServerText(), FrameTone.Default),
            (DisplayMsg.F4OrdinaryServerFileMakesResumesText(WordToType(TypedWord.Overwrite), WordToType(TypedWord.Create)),
                FrameTone.Target),
            (DisplayMsg.AltF5ReviewsNewArchiveFromMarkedText(), FrameTone.Default),
            (DisplayMsg.WListsPersistentWorkingSetsAltWText(), FrameTone.Default),
            HelpSection.BulkRename,
            HelpRow("M", DisplayMsg.RenamesMarkedItemsByRulesText),
            HelpRow("Enter", DisplayMsg.SubmitsReviewedRenamesText),
            HelpRow("Ctrl+Z", DisplayMsg.ReviewsUndoText),
            (DisplayMsg.MRenamesMarkedItemsFocusedOneText(), FrameTone.Default),
            (DisplayMsg.EnterSubmitsOneRenameJobBoundText(), FrameTone.Default),
            HelpSection.QuickViewAndLinks,
            HelpRow("Q", DisplayMsg.ShowsFocusedItemTARGETsPlaceText),
            HelpRow("Alt+F6", DisplayMsg.ReviewsLinksTARGETFolderText),
            (DisplayMsg.QShowsACTIVEPanelsFocusedItemText(QuickViewBytes), FrameTone.Default),
            (DisplayMsg.AltF6ReviewsSymbolicLinkTARGETFolderText(), FrameTone.Default),
            HelpSection.CompareDirectories,
            HelpRow(DisplayMsg.EitherKeyText(Plain("="), compare), DisplayMsg.ComparesTwoPanelsText),
            HelpRow("D/M", DisplayMsg.PicksDirectionUpdateMirrorText),
            HelpRow("Space", DisplayMsg.IncludesStepText),
            HelpRow("Enter", DisplayMsg.RunsChosenStepsText),
            (DisplayMsg.CompareTwoPanelsByNameSizeText(compare), FrameTone.Default),
            (DisplayMsg.IncludeSubfoldersReviewsEveryDifferenceText(RecycleText.Kind), FrameTone.Default),
            HelpSection.CompareFiles,
            HelpRow("I", DisplayMsg.ComparesTwoFilesText),
            HelpRow("n/N", DisplayMsg.GoesToNextPreviousHunkText),
            HelpRow("Tab", DisplayMsg.SwitchesTextByteDifferencesText),
            HelpRow("C", DisplayMsg.MarksTabsTextText),
            HelpRow("P", DisplayMsg.ShowsBothCompletePathsText),
            (DisplayMsg.IComparesTwoMarkedOrdinaryLocalText(), FrameTone.Default),
            HelpSection.Checksums,
            HelpRow("H", DisplayMsg.HashesMarkedFilesWithSHA256Text),
            HelpRow("Tab/Alt+A", DisplayMsg.AddsEveryKindBackToSHAText),
            HelpRow("Up/Down", DisplayMsg.PicksHashText),
            HelpRow("F5", DisplayMsg.CopiesPickedHashToClipboardText),
            HelpRow("V", DisplayMsg.VerifiesChecksumFileText),
            (DisplayMsg.HHashesMarkedFilesFocusedOneText(), FrameTone.Default),
            (DisplayMsg.VChecksumFileSHA256SUMSSha256Md5Text(), FrameTone.Default),
            HelpSection.DiskUsage,
            HelpRow("D", DisplayMsg.AnalyzesThisFolderText),
            HelpRow("Enter/Back", DisplayMsg.OpensFolderGoesUpText),
            HelpRow("M", DisplayMsg.SwitchesMeasureText),
            HelpRow("C", DisplayMsg.StopsScanKeepingWhatItReadText),
            HelpRow("I", DisplayMsg.ListsUnreadBoundaryItemsText),
            HelpRow(DisplayMsg.BothKeysText(Plain("["), Plain("]")), DisplayMsg.StepThroughKeptAnalysesText),
            HelpRow("N/S/F/T", DisplayMsg.OrderByNameSizeFilesTimeText),
            HelpRow("P", DisplayMsg.GroupsFilesByExtensionTypeAgeText),
            HelpRow(DisplayMsg.DInTableText(), DisplayMsg.ReviewsMovingFocusedItemToBinText),
            HelpRow("R", DisplayMsg.ReadsFolderShownAgainText),
            // G is the end in vi mode; Go to is in its palette (M-47).
            HelpRow(_viKeys ? DisplayMsg.ColonGoToText() : NamedKey("G"), DisplayMsg.GoesToItemPanelText),
            HelpRow("E", DisplayMsg.ExportsReportText),
            HelpRow("X", DisplayMsg.DiscardsAnalysisText),
            HelpRow("Escape", DisplayMsg.ReturnsToPanelsKeepsItText),
            (DisplayMsg.DReadsActiveFoldersMetadataNeverText(), FrameTone.Default),
            (DisplayMsg.GOpensFocusedItemsFolderActiveText(), FrameTone.Default),
            (DisplayMsg.EscReturnsToPanelsKeepsAnalysisText(), FrameTone.Default),
            HelpSection.ReviewedTransfers,
            .. When(HelpReadabilityEnabled, (DisplayMsg.CopyToOtherPanelStepByStepText(copy), FrameTone.Default)),
            HelpRow(KeyCell(copy, move), DisplayMsg.ReviewsCopyMoveText),
            HelpRow("F2", DisplayMsg.RenamesFocusedItemText),
            HelpRow("Shift+F5", DisplayMsg.DuplicatesItText),
            HelpRow(DisplayMsg.EitherKeyText(Plain("Enter"), Plain("F8")), DisplayMsg.StartsF9QueuesText()),
            HelpRow("Escape", DisplayMsg.CancelsReviewText),
            (DisplayMsg.CopyFreezesSourceSelectionText(copy), FrameTone.Default),
            (DisplayMsg.MoveReviewsFilesFoldersText(move), FrameTone.Default),
            (DisplayMsg.F2RenamesOneFocusedOrdinaryFileText(), FrameTone.Default),
            (DisplayMsg.ShiftF5DuplicatesOneFocusedOrdinaryItemText(), FrameTone.Default),
            (DisplayMsg.F2MeansIntoFolderF3MeansText(), FrameTone.Default),
            (DisplayMsg.InsideCopyF6SwitchesNativeReadText(1024 * 1024), FrameTone.Default),
            (DisplayMsg.EnterF8StartsF9QueuesEscText(), FrameTone.Warning),
            (DisplayMsg.AsksFirstReviewThatHelpQuitText(), FrameTone.Warning),
            (Fmt.Sentences(DisplayMsg.RenameProposesCurrentNameText(), ReplaceHelpText(OperatingSystem.IsWindows())),
                OperatingSystem.IsWindows() ? FrameTone.Warning : FrameTone.Default),
            HelpSection.Delete,
            HelpRow(KeyCell(delete), DisplayMsg.ReviewsMoveToBinText(RecycleText.Kind)),
            HelpRow(KeyCell(deletePermanent), DisplayMsg.ReviewsPermanentDeletionText),
            HelpRow("F4", DisplayMsg.IncludesHiddenMarksText),
            (DisplayMsg.DeleteReviewsMovingToBinText(RecycleText.Kind, delete, WordToType(TypedWord.Delete)),
                FrameTone.Default),
            (DisplayMsg.DeletePermanentlyReviewsCountedContentsText(deletePermanent, WordToType(TypedWord.Delete)),
                FrameTone.Warning),
            (DisplayMsg.InsideQualifiedOuterArchiveF8ShiftF8Text(WordToType(TypedWord.Delete)), FrameTone.Warning),
            (DisplayMsg.HiddenMarksStayOutUnlessF4Text(), FrameTone.Default),
            (DisplayMsg.EachReviewedItemBoundToItsText, FrameTone.Muted),
            HelpSection.CreateItems,
            HelpRow("F7", DisplayMsg.ReviewsNewFolderText),
            HelpRow("T", DisplayMsg.CreatesEmptyFileText),
            (DisplayMsg.F7ReviewsNewFolderQualifiedOuterText(), FrameTone.Default),
            (DisplayMsg.WithLocalSourceOuterArchiveTargetText(WordToType(TypedWord.Replace)), FrameTone.Default),
            (DisplayMsg.OneLocalFileIntoExistingGzText(WordToType(TypedWord.Replace)), FrameTone.Warning),
            (DisplayMsg.F6ToQualifiedOuterArchiveUsesText(WordToType(TypedWord.Move), WordToType(TypedWord.MoveAndReplace)),
                FrameTone.Warning),
            HelpSection.Undo,
            HelpRow("Ctrl+Z", DisplayMsg.ReviewsLatestUndoText),
            HelpRow("U", DisplayMsg.ReviewsSelectedJobsUndoOperationsText),
            (DisplayMsg.UndoReviewsMostRecentOperationText(RecycleText.Kind), FrameTone.Default),
            HelpSection.OperationsAndRecovery,
            HelpRow("F12", DisplayMsg.ListsJobsText),
            HelpRow("D", DisplayMsg.ShowsJobsDetailsText),
            HelpRow("Enter", DisplayMsg.OpensPendingDecisionText),
            HelpRow("P/C", DisplayMsg.PausesResumesCancelsText),
            HelpRow("I", DisplayMsg.ListsInterruptedCopiesText),
            HelpRow("E", DisplayMsg.ListsRetainedEditsText),
            (DisplayMsg.F12ListsJobsStartingAtOneText(), FrameTone.Default),
            (DisplayMsg.IOpensInterruptedCopyEvidenceCText(WordToType(TypedWord.Delete)), FrameTone.Warning),
            HelpSection.EditorAndShell,
            HelpRow("F4", DisplayMsg.EditsYourEditorText),
            HelpRow("Ctrl+O", DisplayMsg.OpensShellThisFolderText),
            HelpRow("E", DisplayMsg.ListsRetainedEditsText),
            .. CommandLineOn
                ? new[]
                {
                    HelpRow("Enter", DisplayMsg.RunsWhatTypedText),
                    HelpRow("Escape", DisplayMsg.ClearsItText),
                    HelpRow("Ctrl+P/Ctrl+N", DisplayMsg.BringBackEarlierCommandsText),
                    HelpRow("!", DisplayMsg.ReviewsOneShellCommandText),
                }
                : new[]
                {
                    HelpRow(";", DisplayMsg.FocusesInlineCommandLineText),
                    HelpRow("!", DisplayMsg.ReviewsOneShellCommandText),
                    HelpRow("F2", DisplayMsg.OpensCommandActionsText),
                },
            (CommandLineOn ? DisplayMsg.CommandLineStaysOpenKeysText(SessionMsg.CommandLineOpensWithText, "\"commandLineAlwaysOpen\": false")
                : DisplayMsg.CommandLineCanStayOpenText(SessionMsg.CommandLineAlwaysOpenText, "\"commandLineAlwaysOpen\": true"), FrameTone.Default),
            (DisplayMsg.CdMovesActivePanelToFolderText, FrameTone.Default),
            (DisplayMsg.TypedCommandsUseShellText(OperatingSystem.IsWindows() ? "System32 cmd.exe /d /v:off /s /c" : "/bin/sh -c"), FrameTone.Default),
            (CommandLineOn ? DisplayMsg.CommandPlaceholdersWithLineOpenText(MenuChord, SessionMsg.InsertFocusedNameText)
                : DisplayMsg.CommandPlaceholdersInCommandFieldText(SessionMsg.InsertFocusedNameText),
                FrameTone.Default),
            (DisplayMsg.ReviewShowsFolderVisibleMarkedCountText(), FrameTone.Default),
            (OperatingSystem.IsWindows() ? DisplayMsg.EditorOnWindowsText() : DisplayMsg.EditorOnUnixText(),
                FrameTone.Default),
            (OperatingSystem.IsWindows() ? DisplayMsg.ShellOnWindowsText() : DisplayMsg.ShellOnUnixText(),
                FrameTone.Default),
            (OperatingSystem.IsWindows() ? DisplayMsg.ProgramsOnWindowsText : DisplayMsg.ProgramsOnUnixText,
                FrameTone.Muted),
            HelpSection.Viewer,
            .. When(HelpReadabilityEnabled, HelpRow("Shift+H", DisplayMsg.OpenThisHelpReturnWithEscText())),
            HelpRow("PageUp/PageDown", DisplayMsg.PagesUpDownLineText()),
            HelpRow(DisplayMsg.BothKeysText(Plain("/"), Plain("?")), DisplayMsg.SearchForwardBackwardText),
            HelpRow("n/N", DisplayMsg.GoToNextMatchOtherWayText),
            // In vi mode : is the viewer's command palette, which takes a line number too (M-47, M-35).
            HelpRow(":", _viKeys ? DisplayMsg.ListsItsCommands120GoesToText : DisplayMsg.GoesToLineByteText),
            HelpRow("F", DisplayMsg.FollowsGrowingFileText),
            HelpRow("S", DisplayMsg.TogglesSyntaxColorsSupportedTextFilesText),
            HelpRow(DisplayMsg.QOrEscText(), DisplayMsg.ClosesViewerText),
            (DisplayMsg.PgUpPgDnSpaceBMoveThroughText(), FrameTone.Default),
            (DisplayMsg.SearchesForwardBackwardTextHexBytesText(), FrameTone.Default),
            HelpSection.TerminalNotes,
            HelpRow(KeyCell(help), DisplayMsg.OpensClosesThisAtlasText),
            HelpRow(DisplayMsg.BothKeysText(Plain("/"), Plain("?")), DisplayMsg.FindTextHereForwardBackwardNText),
            // Under vi keys k moves up, so Key capture takes the capital (M-47).
            HelpRow(_viKeys ? DisplayMsg.CapitalKText() : NamedKey("K"), DisplayMsg.OpensKeyCaptureText),
            HelpRow("F10", DisplayMsg.OpensQuitText),
            HelpRow("Ctrl+R", DisplayMsg.RepaintsScreenText),
            // The example's second chord is one that this terminal passes on.
            (DisplayMsg.KHereOpensKeyCaptureItText(Host.IsTaken("Alt+C") ? "{ \"file.copy\": [\"F5\", \"F9\"] }" : "{ \"file.copy\": [\"F5\", \"Alt+C\"] }"),
                FrameTone.Target),
            (DisplayMsg.OverSSHServersClipboardNotYoursText, FrameTone.Default),
            (DisplayMsg.Below60X18DownToText(), FrameTone.Default),
            (DisplayMsg.CommandWritesActivePanelsFolderToText("filecat-tui --choosedir FILE",
                "f=$(mktemp); filecat-tui --choosedir \"$f\"; cd -- \"$(cat \"$f\")\"; rm -f \"$f\""), FrameTone.Default),
            (DisplayMsg.SSHAllocatePTYWithSshTtText(), FrameTone.Muted),
            (DisplayMsg.CursorRestsAtStartFocusedRowText, FrameTone.Muted),
            (DisplayMsg.THereOpensThemePickerANSIText(), FrameTone.Default),
            (DisplayMsg.YourOwnThemesDefinedUnderThemesText, FrameTone.Default),
            .. When(!OperatingSystem.IsWindows(), (DisplayMsg.SuspendOnUnixText(), FrameTone.Default)),
            (DisplayMsg.NamesErrorsEscapeControlInvisibleCharactersText, FrameTone.Muted),
            (DisplayMsg.PermanentDeletionsOverwritesCopiesHaveNoText, FrameTone.Warning),
            (DisplayMsg.AtlasAndQuitKeysText(Host.QuitRoutes, help), FrameTone.Success),
        ];
        // Every paragraph as the host should show its keys, then this host's own section (H-14).
        var shown = paragraphs.Concat(HostHelpParagraphs()).Select(item => (Text: HostText(item.Text), item.Tone, item.Section,
            Keys: item.Keys is { } cell ? HostText(cell) : (TextSegments?)null)).ToArray();
        var lines = new List<(TerminalLine Line, FrameTone Tone)>();
        var sections = new List<(int Offset, HelpSection Section)>();
        var starts = new List<(int Offset, string Text)>();
        int column = 0;
        for (int i = 0; i < shown.Length; i++)
        {
            var (text, tone, section, keys) = shown[i];
            if (section is { } started) sections.Add((lines.Count, started));
            // The rows of a table share its key column.
            if (keys is not null && (i == 0 || shown[i - 1].Keys is null))
                column = KeyColumnOf(shown.Skip(i).TakeWhile(row => row.Keys is not null).Select(row => row.Keys!.Value), width);
            TerminalLine[] wrapped = [.. keys is { } named ? HelpKeyRow(named, text, column, width) : TerminalText.WordWrap(text, width)];
            starts.Add((lines.Count, keys is null ? text.ToString() : string.Join(' ', wrapped.Select(line => line.Text.TrimStart()))));
            lines.AddRange(wrapped.Select(line => (line, tone)));
        }
        return (lines, sections, starts);
    }

    /// <summary>The key atlas's lines at a width, for tests that check every section starts with its key table (M-49).</summary>
    internal IReadOnlyList<(string Text, FrameTone Tone)> HelpLinesForTests(int width) =>
        [.. ComposeHelp(width).Lines.Select(line => (line.Line.Text, line.Tone))];

    private void DrawViewer(TerminalFrame frame)
    {
        if (_viewerInspectMode) { DrawViewerInspect(frame); return; }
        var viewer = _viewer;
        // less's minimal view (-M) has no title row (L-33).
        if (viewer is null || !_viewerMinimal)
            frame.PutTitle(viewer is null ? DisplayMsg.ReadOnlyViewTitleText
                : Fmt.Gap(DisplayMsg.ReadOnlyViewTitleText, viewer.Hex ? DisplayMsg.HexViewMarkText : DisplayMsg.TextViewMarkText));
        if (viewer is null)
        {
            int messageRow = 2;
            // The viewer's messages are escaped where they are set, as below (H-17: never twice).
            if (_viewerMessage is not null)
                foreach (var line in TerminalText.WordWrap(_viewerMessage, Math.Max(1, _width - 1)))
                {
                    if (messageRow >= _height - 2) break;
                    frame.Put(messageRow++, 0, line, tone: FrameTone.Muted);
                }
            frame.Put(_height - 1, 0, DisplayMsg.BackKeyText(), tone: FrameTone.Accent);
            return;
        }
        // "at", not a dot: in ASCII a dot became "-", which read as a minus or a range (the fourth review).
        LocalizedText?[] place = [viewer.Hex ? DisplayMsg.ViewerPlaceText(viewer.Offset, viewer.Length)
                : viewer.TopLine is { } top ? DisplayMsg.ViewerLinePlaceText(top, viewer.Offset, viewer.Length)
                : DisplayMsg.ViewerUnknownLinePlaceText(viewer.Offset, viewer.Length),
            viewer.Hex ? null : viewer.Wrap ? DisplayMsg.LinesWrappedText
                : viewer.HorizontalGraphemes > 0 ? DisplayMsg.PannedColumnsText(viewer.HorizontalGraphemes) : null,
            !viewer.Hex && viewer.SyntaxEnabled ? DisplayMsg.SyntaxColorsOnText : null,
            // The encoding's name, as "UTF-8", not the detection's evidence (L-33).
            viewer.EncodingLabel];
        var (lines, next, loading) = viewer.Screen(_width, ViewerRows);
        _viewerNextOffset = next;
        // The message: a read error, a page still loading, or what the last key said; the opening words ("Read-only held
        // file") are no news once the content shows (L-33). Messages are FileCat's own words, any outside text escaped where
        // it was set: escaping them here showed FileCat's own ellipsis as an escape in ASCII.
        bool failed = viewer.ReadError is not null;
        var state = viewer.ReadError is { } unread ? DisplayMsg.ViewerReadErrorText(unread) :
            loading ? DisplayMsg.LoadingNextPageText : _viewerMessage == ViewerOpened ? null : _viewerMessage;
        // less's minimal prompt (-M): the content takes every row but the last, which says where it is (L-33).
        if (_viewerMinimal)
        {
            int minimalRow = 0;
            frame.Focus = (0, 0); // M-65.
            foreach (var line in lines)
            {
                if (minimalRow >= _height - 1) break;
                PutViewerLine(frame, minimalRow++, line);
            }
            var tone = failed ? FrameTone.Warning : FrameTone.Accent;
            if (state is not null) { frame.Put(_height - 1, 0, state, true, limit: _width, tone: tone); return; }
            var name = TerminalEvidence.Name(Path.GetFileName(viewer.Path.TrimEnd('/', '\\')) is { Length: > 0 } leaf ? leaf : viewer.Path);
            var status = HintRow.SideBySide(3, [name, .. place, DisplayMsg.FullViewKeyText]);
            // A row that is too wide is cut at its end: the name and the place are what it is for.
            if (TerminalText.Width(status) <= _width) frame.Put(_height - 1, 0, status, true, limit: _width, tone: tone);
            else frame.Put(_height - 1, 0, ((TerminalLine)status).Cut(_width), true, limit: _width, tone: tone);
            return;
        }
        frame.Put(1, 0, TerminalText.TailCell(TerminalText.BarePathEvidence(viewer.Path), _width), limit: _width, role: TerminalRole.Path);
        frame.Put(2, 0, TerminalText.InRow(3, [.. place]), limit: _width, tone: FrameTone.Muted);
        // The message takes the header's rule row while it is news, so no row is spent on a status of its own (L-33); a
        // caution about the content (zero-filled ranges, a guessed start) takes that row for as long as the viewer is open.
        if (state is not null) frame.Put(3, 0, state, limit: _width, tone: failed ? FrameTone.Warning : FrameTone.Muted);
        else if (_viewerCaution is { } caution) frame.Put(3, 0, caution, limit: _width, tone: FrameTone.Warning);
        else frame.PutRule(3, 0, _width - 1);
        int row = 4;
        frame.Focus = (0, row); // The reading position, where screen readers follow it (M-65).
        foreach (var line in lines)
        {
            if (row >= _height - 2) break;
            PutViewerLine(frame, row++, line);
        }
        // Named keys: in LANG=C arrows fall back to ^v and <>, which read as Ctrl+V and as less's first and last line.
        // Letters as typed (M-35): n and N repeat a search either way; : goes to a line or byte. Wrapped, -S pans again.
        // Down to 40 columns (M-46) each row keeps whole pairs: the last of a list was cut mid-pair there. A narrow terminal
        // cuts more lines, so Pan stays where Find gives way.
        var keys = FitKeys(_width, viewer.Hex ? DisplayMsg.ViewerHexScrollKeys()
            : viewer.Wrap ? DisplayMsg.ViewerWrappedScrollKeys() : DisplayMsg.ViewerScrollKeys());
        // Where the first row names Home/End and has no room left for :, : moves to the second (the eleventh review).
        var go = keys.ToSegments().Any(segment => segment is { PlaceholderType: "key", Key: null, Text: GoToSign }) ? null : DisplayMsg.GoToKeyText;
        LocalizedText tab = viewer.Hex ? DisplayMsg.ShowTextKeyText() : DisplayMsg.ShowHexKeyText(), encoding = DisplayMsg.EncodingKeyText(),
            reload = DisplayMsg.ReloadKeyText(), briefFacts = DisplayMsg.FactsKeyText(), back = DisplayMsg.BackKeyText();
        frame.Put(_height - 2, 0, keys, limit: _width, tone: FrameTone.Accent);
        if (HelpReadabilityEnabled)
        {
            var help = DisplayMsg.HelpKeyText();
            var actions = Host.IsTaken(new KeyChord("G", KeyMods.Ctrl)) ? null : DisplayMsg.ActionsKeyText();
            frame.Put(_height - 1, 0, FitKeys(_width, [Gaps(tab, briefFacts, help, actions, go, back), Gaps(tab, help, go, back)]), tone: FrameTone.Accent);
            return;
        }
        // Both views name I alike: "I Facts" wherever the text view's second row needs the room for :.
        var hexKeys = Gaps(DisplayMsg.ShowTextKeyText(), DisplayMsg.StaticFactsKeyText(), encoding, reload, DisplayMsg.GoToKeyText, back);
        var facts = TerminalText.Width(hexKeys) <= _width ? DisplayMsg.StaticFactsKeyText() : briefFacts;
        // C marks tabs in the text (H-08); where the row is short it gives way first, as Help names it.
        var marks = viewer.Hex ? null : DisplayMsg.MarkTabsKeyText();
        var syntax = viewer.Hex || !viewer.SyntaxAvailable ? null : DisplayMsg.SyntaxKeyText();
        frame.Put(_height - 1, 0, FitKeys(_width, [Gaps(tab, marks, syntax, facts, encoding, reload, go, back),
            Gaps(tab, marks, briefFacts, encoding, reload, go, back), Gaps(tab, facts, encoding, reload, go, back),
            Gaps(tab, briefFacts, encoding, reload, go, back), Gaps(tab, briefFacts, encoding, go, back),
            Gaps(tab, briefFacts, go, back), Gaps(tab, go, back)]), limit: _width, tone: FrameTone.Accent);
    }

    /// <summary>The key of the viewer's "Go to", as a row writes it.</summary>
    [Technical]
    private const string GoToSign = ":";

    /// <summary>Keys with their labels one after the other on a row, two spaces apart. One that is missing leaves no gap.</summary>
    private static LocalizedText Gaps(params ReadOnlySpan<LocalizedText?> pairs)
    {
        LocalizedText? row = null;
        foreach (var pair in pairs)
            if (pair is not null) row = row is null ? pair : Fmt.Gap(row, pair);
        return row!;
    }

    /// <summary>One line of viewed content: its text, FileCat's own escapes in it, and a search hit in the opposite video.</summary>
    private void PutViewerLine(TerminalFrame frame, int row, TerminalContentViewer.ScreenLine line)
    {
        if (line.Notice is { } notice)
        {
            frame.Put(row, 0, notice, limit: _width, tone: line.Tone);
            return;
        }
        frame.Put(row, 0, line.Text, limit: _width, tone: line.Tone);
        // Token roles change ink only. FileCat escapes and search hits are drawn after them so their cues win.
        foreach (var (column, cells, role) in line.Syntax ?? [])
            if (column < _width)
                frame.Put(row, column, TerminalText.SliceCells(line.Text, column, cells),
                    limit: _width - column, role: role);
        // FileCat's own escapes in the content, underlined in the secondary color (H-08).
        foreach (var (column, cells) in line.Escapes ?? [])
            frame.Put(row, column, TerminalText.SliceCells(line.Text, column, cells), limit: _width - column, tone: FrameTone.Escape);
        // A search hit is shown in the opposite video, so it is found without color.
        if (line.Mark is { } mark && mark.Column < _width)
            frame.Put(row, mark.Column, TerminalText.SliceCells(line.Text, mark.Column, mark.Cells), true,
                limit: _width - mark.Column, tone: FrameTone.Warning, role: TerminalRole.SearchHit);
    }

    private void DrawPanel(TerminalFrame frame, int panel, int x, int width)
    {
        var listing = _panels[panel];
        bool active = panel == _active;
        var tabs = TabHeader(panel, width);
        frame.Put(0, x, tabs.Cut(width).Pad(width),
            active, width, active ? FrameTone.Accent : FrameTone.Target);
        // The end of a long path (the folder or archive you are in) matters more than its start.
        frame.Put(1, x, ShownPath(listing).Tail(width), limit: width, role: TerminalRole.Path);
        // The columns beside the names (M-33): Size and Modified at every width from 60 columns, compact where the panel is
        // narrow; Alt+T switches the panel to the long (mode and owner) or brief listing.
        var columns = ColumnsFor(width, _listingMode[panel]);
        int tail = columns.Total;
        int nameWidth = Math.Max(4, width - 3 - tail);
        var (heading, named) = PanelHeading(listing, nameWidth);
        // The column header says its state in words (the filter, refreshing); only its column labels are underlined (M-37).
        frame.Put(2, x, TerminalText.Row(new("", 3), new(heading, nameWidth), new(ColumnsHeader(columns), tail)), limit: width, tone: FrameTone.Muted);
        if (named) frame.Put(2, x + 3, SessionMsg.NameColumnText, limit: width - 3, role: TerminalRole.ColumnHeader);
        if (3 + nameWidth < width)
            frame.Put(2, x + 3 + nameWidth, ColumnsHeader(columns), limit: width - 3 - nameWidth, role: TerminalRole.ColumnHeader);
        int focus = listing.FocusedIndex;
        // A listing's notices keep rows of their own below the entries, so a long list never hides them (the sixth review).
        int entryRows = EntryRows(listing);
        int top = Math.Clamp(_top[panel], 0, Math.Max(0, listing.VisibleCount - entryRows));
        if (focus < top) top = Math.Max(0, focus);
        if (focus >= top + entryRows) top = focus - entryRows + 1;
        _top[panel] = top;
        int visibleEnd = Math.Min(listing.VisibleCount, top + entryRows);
        for (int row = top; row < visibleEnd; row++)
        {
            LastPanelFormattedRows[panel]++;
            var entry = listing.GetVisible(row);
            bool marked = listing.IsVisibleMarked(row);
            bool focused = row == focus && active;
            string prefix = (row == focus ? ">" : " ") + (marked ? "*" : " ");
            var result = entry.Tag as ResultTag;
            bool stale = result is not null && ResultReferenceChanged(entry, result);
            // A deleted item says which way it is unavailable ([overwritten], [name only], [unknown fs]) before plain [gone].
            TerminalLine tag = RecoveryRowTag(entry) is { } recoveryTag ? recoveryTag
                : entry.Flags.HasFlag(EntryFlags.Unavailable) ? DisplayMsg.GoneMarkText : stale ? SessionMsg.ChangedMarkText : default(TerminalLine);
            int tagWidth = string.IsNullOrEmpty(tag.Text) ? 0 : 1 + TerminalText.Width(tag.Text);
            // The tag stays whole: a long name gives way to it rather than hiding it.
            // A name that differs from another here only in normalization shows its code points (M-66). A result shows its
            // relative folder in the platform's own separator, each separator as itself (H-17, L-41); every result's name is
            // escaped the same way, at the top of the search as below it (review round 2, nit 17).
            bool twin = IsNormalizationTwin(listing, entry.Name);
            string shownName = result is not null ? ShownRelativeName(result.RelativeFolder, entry.Name, twin)
                : twin ? TerminalText.TwinEvidence(entry.Name) : TerminalText.Evidence(entry.Name);
            // A long name is cut in its middle, keeping its start and its extension (M-67).
            // A Nerd Font icon before the name where FILECAT_ICONS=nerd asks for one (I-15), from the name's role.
            var style = NameStyle(listing, entry);
            string icon = TerminalIcons.Enabled ? TerminalIcons.For(entry, style.Role) + " " : "";
            int iconWidth = TerminalText.Width(icon);
            string label = TerminalText.NameCell(shownName + MarkerFor(listing, entry),
                Math.Max(1, nameWidth - iconWidth - tagWidth));
            var name = TerminalText.InRow(1, icon + label, tag).Cut(nameWidth);
            var rowText = (prefix + " " + (tail == 0 ? name : name.Pad(nameWidth)) + ColumnsText(listing, entry, columns)).Cut(width);
            bool warns = entry.Flags.HasFlag(EntryFlags.Unavailable) || stale || RecoveryStateWarns(entry.Tag);
            if (focused) frame.Focus = (x, 3 + row - top); // Where screen readers follow the focus (M-65).
            frame.Put(3 + row - top, x, (focused ? rowText.Pad(width) : rowText).InList(), focused, width,
                warns ? FrameTone.Warning : marked ? FrameTone.Mark : FrameTone.Default);
            // The name in its file type's role (folders one color everywhere, M-37) or the person's LS_COLORS; a marked or
            // warning row keeps its state's color, and the cursor bar its own.
            if (!focused && !marked && !warns && style is var (role, ls) && (role != TerminalRole.Body || ls > 0))
                frame.Put(3 + row - top, x + 3 + iconWidth, label, limit: Math.Max(1, width - 3 - iconWidth), role: role, ls: ls);
            // The inactive panel's cursor: its ">" marker (spec §3.3).
            if (row == focus && !active) frame.Put(3 + row - top, x, ">", role: TerminalRole.InactiveCursor);
        }
        // A folder that cannot be listed says why, below its parent row, instead of looking empty.
        if (listing.State == ListingState.Failed)
            frame.Put(3 + visibleEnd - top, x, TerminalText.InRow(1, "!", DisplayMsg.CannotListFolderText(ShortListingError(listing))),
                limit: width, tone: FrameTone.Warning, role: TerminalRole.Error);
        // A listing that left something out (names that are not valid UTF-8), or a scan's notes, say so below its entries:
        // up to two, the second counting any more.
        else if (listing.Issues.Count > 0)
            for (int i = 0; i < NoticeRows(listing); i++)
            {
                var issue = listing.Issues[i];
                // A finished search's notice is not a warning (the fifth review): muted, "-"; a search G offers is an
                // offer (the eighth review): accent, "+"; anything else stays a warning, "!".
                bool known = _searchNotices.TryGetValue(issue, out bool searched), done = known && searched, offer = known && !searched;
                TerminalLine more = i == 1 && listing.Issues.Count > 2 ? DisplayMsg.MoreNoticesText(listing.Issues.Count - 2) : default(TerminalLine);
                int moreWidth = string.IsNullOrEmpty(more.Text) ? 0 : 1 + TerminalText.Width(more.Text);
                // A marker on every kind, so with NO_COLOR a notice never reads as an entry the cursor cannot reach.
                frame.Put(3 + visibleEnd - top + i, x, TerminalText.InRow(1, done ? "-" : offer ? "+" : "!",
                    ((TerminalLine)issue).Cut(Math.Max(4, width - 2 - moreWidth)), more),
                    limit: width, tone: done ? FrameTone.Muted : offer ? FrameTone.Accent : FrameTone.Warning);
            }
        else if (listing.State == ListingState.Loading && visibleEnd == top)
            frame.Put(3, x, DisplayMsg.LoadingText, limit: width, tone: FrameTone.Muted);
    }

    /// <summary>
    /// What stands over the names of a panel: the order, and how many items there are or the filter shows. The heading "Name"
    /// begins it where there is room.
    /// </summary>
    private (TerminalLine Heading, bool Named) PanelHeading(ListingModel listing, int width)
    {
        var order = DisplayMsg.ShortPanelOrderText(OrderOf(listing.Sort), TerminalGlyphs.SortArrow(listing.Sort.Descending));
        if (listing.Filter is { } filter)
        {
            int shown = Math.Max(0, listing.VisibleCount - (listing.HasParentRow ? 1 : 0));
            return (FilteredPanelHeading(TerminalText.InRow(0, order, listing.IsRefreshing ? TerminalGlyphs.Refreshing : ""),
                TerminalText.Evidence(filter.Text), shown, listing.TotalCount, width), false);
        }
        // Where the list is longer than its rows, the count says which item the focus is on: "12/1,006 items" (I-13).
        int position = listing.FocusedIndex - (listing.HasParentRow ? 1 : 0) + 1;
        bool positioned = listing.State == ListingState.Complete && !listing.IsRefreshing &&
            listing.VisibleCount > EntryRows(listing) && position >= 1;
        var brackets = DisplayMsg.InBracketsText(order);
        var heading = TerminalText.InRow(2, SessionMsg.NameColumnText, brackets, Count(positioned));
        if (TerminalText.Width(heading.Text) <= width) return (heading, true);
        // Where the columns leave the names little room (M-33), the word "Name" gives way before the count does, and the
        // position before the count.
        var brief = TerminalText.InRow(2, brackets, Count(positioned));
        return TerminalText.Width(brief.Text) <= width ? (brief, false)
            : positioned ? (TerminalText.InRow(2, brackets, Count(withPosition: false)), false) : (heading, true);

        LocalizedText? Count(bool withPosition) => listing.IsRefreshing ? DisplayMsg.RefreshingMarkText
            : listing.State == ListingState.Loading ? DisplayMsg.LoadingItemsText(listing.TotalCount)
            : listing.State != ListingState.Complete ? null
            : withPosition ? DisplayMsg.ItemPositionText(position, listing.TotalCount) : DisplayMsg.ItemCountText(listing.TotalCount);
    }

    /// <summary>Keeps the exact visible/total count at the right edge of a narrow filtered panel.</summary>
    internal static TerminalLine FilteredPanelHeading(TerminalLine order, string mask, int shown, int total, int width)
    {
        TerminalLine counts = DisplayMsg.ShownOfTotalText(shown, total);
        if (counts.Width >= width) return counts.Tail(width);
        int maskWidth = width - TerminalText.Width(order.Text) - TerminalText.Width(counts.Text) - 2;
        if (maskWidth > 0) return TerminalText.InRow(1, order, TerminalText.Cell(mask, maskWidth), counts);
        return TerminalText.InRow(1, order, counts).Tail(width);
    }

    private static bool ResultReferenceChanged(EntryData entry, ResultTag result) =>
        result.ReferenceSize is { } size && size != entry.Size ||
        result.ReferenceModified is { } modified && modified != entry.Modified;

    /// <summary>A listing error without the path the panel already shows.</summary>
    private static LocalizedText ShortListingError(ListingModel listing) => IsPlainDenial(listing.LoadError) ? DisplayMsg.PermissionDeniedText
        : listing.Error is { Length: > 0 } error ? TerminalEvidence.Finished(error) : DisplayMsg.UnknownErrorText;

    /// <summary>
    /// Whether .NET itself reports that access was denied: its message adds only the path ("Access to the path '…' is
    /// denied."). A refusal of FileCat's says more, such as how to sign in or what a link points to, and keeps its words.
    /// </summary>
    internal static bool IsPlainDenial(Exception? failure) =>
        failure is not null && ErrorText.Classify(failure) == ErrorClass.Access && failure.Source == typeof(object).Assembly.GetName().Name;

    /// <summary>The first row of a panel: which one it is, and its tabs.</summary>
    private TerminalLine TabHeader(int side, int width)
    {
        var panel = side == 0 ? PanelSide.Left : PanelSide.Right;
        TerminalLine title = side == _active ? TerminalText.InRow(1, TerminalFrame.TitleMark, DisplayMsg.ActivePanelText(panel)) : DisplayMsg.TargetPanelText(panel);
        var tabs = _tabs[side];
        int selected = _tabIndex[side];
        string Chip(int i, int cells)
        {
            string path = tabs[i].Listing.Location is null ? "?" : DisplayPath(tabs[i].Listing);
            // A deleted-items tab is named by the provider ("deleted.img", "docs"), not the leaf of its display path.
            string name = tabs[i].Listing.Location is { Scheme: Schemes.Recovery } recovery
                ? _recovery.GetDisplayName(recovery)
                : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            if (name.Length == 0) name = path;
            string label = TerminalText.Cell(TerminalText.Evidence(name), cells);
            return i == selected ? $" [{i + 1}:{label}]" : $" {i + 1}:{label}";
        }
        // Every tab when they fit, with the widest labels that let them; otherwise scroll around the selected tab.
        for (int cells = 24; cells >= 4; cells--)
        {
            var all = title + string.Concat(Enumerable.Range(0, tabs.Count).Select(i => Chip(i, cells)));
            if (all.Width <= width) return all;
        }
        var header = title;
        int start = Math.Max(0, selected - 1);
        if (start > 0) header += " ‹";
        for (int i = start; i < tabs.Count; i++)
        {
            string chip = Chip(i, 7);
            if ((header + chip).Width > width)
            {
                if ((header + " ›").Width <= width) header += " ›";
                break;
            }
            header += chip;
        }
        return header;
    }

    private void DrawReview(TerminalFrame frame)
    {
        var draft = _draft!;
        int count = draft.EffectiveCount(_hidden);
        frame.PutTitle(_renameReview ? DisplayMsg.RenameOneItemTitleText : _duplicateReview ? DisplayMsg.DuplicateOneItemTitleText
            : _transferKind == JobKind.Move ? DisplayMsg.MoveItemsTitleText(count) : DisplayMsg.CopyItemsTitleText(count));
        bool ofResults = ResultSetProvider.IsResultSet(draft.SourceLocation);
        TerminalLine source = ofResults ? TerminalText.Evidence(_providers.For(draft.SourceLocation).GetDisplayPath(draft.SourceLocation))
            : ShownLocationPath(draft.SourceLocation, null);
        if (ResultSetProvider.IsWorkingSet(draft.SourceLocation) && _workingSetStore?.Get(draft.SourceLocation) is { } set)
            source = DisplayMsg.WorkingSetSourceText(TerminalEvidence.OutsideText(set.Title));
        // The source keeps its end, cut in the middle where it is long (H-12).
        int sourceAt = TerminalText.Width(DisplayMsg.CopySource) + 1;
        frame.Put(1, 0, DisplayMsg.CopySourceText, limit: _width);
        frame.Put(1, sourceAt, source.ReviewTail(Math.Max(10, _width - sourceAt)),
            limit: _width - sourceAt, role: TerminalRole.Path);
        frame.PutRule(2, 0, _width - 1);
        frame.Put(3, 0, _renameReview || _duplicateReview ? DisplayMsg.DestinationFieldLabelText() : FitKeys(_width,
            DisplayMsg.DestinationFieldLabelWithKeys()));
        PutField(frame, 4, PromptSign);
        // The rows of words under the field leave the last column free.
        int room = _width - 1;
        frame.Put(6, 0, FitKeys(room, _renameReview ? DisplayMsg.RenameModeHint() : _duplicateReview ? DisplayMsg.DuplicateModeHint()
            : DisplayMsg.DestinationModeKeys(_mode)));
        frame.Put(7, 0, _renameReview ? FitKeys(room, DisplayMsg.RenameScope()).ToSegments()
            : _duplicateReview ? FitKeys(room, DisplayMsg.DuplicateScope()).ToSegments() : ScopeKeys(draft.HiddenRootCount, ofResults, room));
        bool moves = !_renameReview && _transferKind == JobKind.Move;
        IReadOnlyList<LocalizedText> moveRule = DisplayMsg.MoveConflictRule();
        LocalizedText rule = _renameReview ? DisplayMsg.RenameConflictRuleText : moves ? FitKeys(room, moveRule) : DisplayMsg.CopyConflictRuleText(_verify);
        frame.Put(8, 0, rule);
        frame.Put(9, 0, _renameReview ? FitKeys(room, DisplayMsg.RenameJobNote())
            // Where the row above leaves out what a move to another mount does, this one says it too.
            : moves ? Fmt.Sentences(ReferenceEquals(rule, moveRule[0]) ? null : DisplayMsg.MoveToOtherMountNoteText, DisplayMsg.MoveJobNoteText)
            : _rate == 0 ? DisplayMsg.RateUnlimitedKeyText() : DisplayMsg.RateLimitKeyText(_rate));

        var review = _review;
        LocalizedText? nameProblem = NewNameProblem();
        bool ready = review is { IsPrepared: true } && draft.IsCurrent(review) && nameProblem is null;
        if (ready)
        {
            // The destination keeps its end (H-12).
            frame.Put(10, 0, PathInRow(review!.CreatesFolder ? DisplayMsg.CreateFolderPlanText
                : review.NewName is not null ? DisplayMsg.ExactNamePlanText : DisplayMsg.IntoFolderPlanText,
                TerminalText.BarePathEvidence(review.Destination!.Path)), tone: review.CreatesFolder ? FrameTone.Warning : FrameTone.Success);
            frame.Put(11, 0, HostText(FitKeys(room, DisplayMsg.MappingKeys(_rootIndex + 1, count))));
            DrawDetails(frame, MappingDetails(draft, review, count), 12, _height - 2);
        }
        else
        {
            var status = nameProblem ?? (review is null ? DisplayMsg.PreparingReviewedPathsIdentitiesText(draft.PreparedRootCount, count) :
                review.Problem ?? DisplayMsg.PanelsSelectionChangedCancelOpenNewText);
            DrawDetails(frame, [TerminalText.Evidence(status)], 10, _height - 2);
        }
        // Tab's candidates over the hints below the field while it completes (M-36).
        DrawCompletion(frame, 5, Math.Min(_height - 3, 14));
        frame.Put(_height - 1, 0, ready && CanAccept
            ? DisplayMsg.StartReviewKeysText()
            : DisplayMsg.StartUnavailableKeysText(), true,
            tone: ready && CanAccept ? FrameTone.Success : FrameTone.Warning);
    }

    /// <summary>Whether hidden marks are copied too, and which folders the items of a result set get.</summary>
    private TextSegments ScopeKeys(int hidden, bool ofResults, int room)
    {
        IReadOnlyList<LocalizedText> marks = DisplayMsg.HiddenMarksKey(_hidden ? HiddenMarks.Included : HiddenMarks.LeftOut, hidden);
        if (!ofResults) return FitKeys(room, marks).ToSegments();
        IReadOnlyList<LocalizedText> folders = DisplayMsg.ResultFoldersKey(_transferKind == JobKind.Move ? ResultFolders.FlatNames
            : _flatten ? ResultFolders.FlatFolders : ResultFolders.RelativeFolders);
        var whole = HintRow.SideBySide(3, [marks[0], folders[0]]);
        return TerminalText.Width(whole) <= room ? whole : HintRow.SideBySide(2, [marks[^1], folders[^1]]);
    }

    /// <summary>
    /// A row that names a path: where the row is short, the path gives way and keeps its end (H-12).
    /// </summary>
    /// <param name="taken">The cells of the row that something else takes, such as the mark before a title.</param>
    private LocalizedText PathInRow(Func<LocalizedText, LocalizedText> row, string path, int taken = 0)
    {
        int words = TerminalText.Width(row(TerminalEvidence.Escaped("")).ToString());
        return row(TerminalEvidence.Escaped(TerminalText.ReviewCell(path, Math.Max(10, _width - taken - words))));
    }

    /// <summary>The same for a path that shows without quotation marks, such as one on a device or a server.</summary>
    /// <param name="spare">The cells that stay empty behind it.</param>
    private LocalizedText PathEndInRow(Func<LocalizedText, LocalizedText> row, string path, int spare = 0)
    {
        int words = TerminalText.Width(row(TerminalEvidence.Escaped("")).ToString());
        return row(TerminalEvidence.Escaped(TerminalText.TailCell(path, Math.Max(12, _width - spare - words))));
    }

    /// <summary>What a review says of the item whose mapping it shows: first what holds for all items, then its two paths.</summary>
    private List<(TextSegments Text, FrameTone Tone)> MappingDetails(LocalCopyDraft draft, LocalCopyReview review, int count)
    {
        var detail = new List<(TextSegments, FrameTone)>();
        void Add(LocalizedText text, FrameTone tone) => detail.Add((text.ToSegments(), tone));
        if (count > 1 && review.ExistingTargetCount > 0)
            Add(DisplayMsg.TargetsExistText(review.ExistingTargetCount, count, review.FirstExistingTarget + 1), FrameTone.Warning);
        if (review.UnreadableCount > 0)
            Add(DisplayMsg.SourcesUnreadableText(review.UnreadableCount, TerminalEvidence.Path(review.FirstUnreadable!)), FrameTone.Warning);
        if (review.SkippedLinkCount > 0) Add(DisplayMsg.LinksStayAtSourceText(review.SkippedLinkCount), FrameTone.Warning);
        if (review.ExistingRelativeFolderCount > 0) Add(DisplayMsg.ReviewedExistingFoldersText(review.ExistingRelativeFolderCount), FrameTone.Success);
        if (review.NewRelativeFolderCount > 0) Add(DisplayMsg.NewDestinationFoldersText(review.NewRelativeFolderCount), FrameTone.Warning);

        // The two paths stand under each other, so they are easy to compare.
        var mapping = draft.MappingAt(review, _rootIndex);
        int labels = Math.Max(TerminalText.Width(DisplayMsg.FromLabel), TerminalText.Width(DisplayMsg.ToLabel)) + 1;
        void Named(LocalizedText label, string path, FrameTone tone) =>
            detail.Add((HintRow.SideBySide(labels - TerminalText.Width(label), [label, TerminalEvidence.Path(path)]), tone));
        Named(DisplayMsg.FromLabelText, mapping.Source, FrameTone.Default);
        Named(DisplayMsg.ToLabelText, mapping.Destination, FrameTone.Target);
        string sourceName = Path.GetFileName(mapping.Source);
        string targetName = Path.GetFileName(mapping.Destination);
        if (TerminalText.NeedsScalarEvidence(sourceName))
            Add(DisplayMsg.SourceNameScalarsText(TerminalText.ScalarEvidence(sourceName)), FrameTone.Muted);
        if (targetName != sourceName && TerminalText.NeedsScalarEvidence(targetName))
            Add(DisplayMsg.TargetNameScalarsText(TerminalText.ScalarEvidence(targetName)), FrameTone.Muted);
        if (review.CreatesFolder) Add(DisplayMsg.ExistingAncestorText(TerminalEvidence.Path(review.ExistingAncestor!)), FrameTone.Default);
        if (mapping.MergesDirectory) Add(DisplayMsg.MergeIntoReviewedFolderUnrelatedFilesText, FrameTone.Success);
        else if (mapping.DestinationExists) Add(DisplayMsg.TargetExistsFoldersMergeFileConflictsText, FrameTone.Warning);
        return detail;
    }

    /// <summary>
    /// Operations' rows: where the job list starts (below the waiting questions), how many jobs it shows at once, which PgUp
    /// and PgDn step by (L-56), and its key rows: one where every key fits, else two (the job's keys, then the pages').
    /// </summary>
    private (int Top, int Page, LocalizedText[] Keys) OperationsLayout(IReadOnlyList<Job> jobs)
    {
        int questions = _waitingQuestions.Count;
        int top = 2 + Math.Min(questions, 3) + (questions > 3 ? 1 : 0);
        var pairs = OperationsKeys(jobs, paging: false);
        LocalizedText[] keys = OperationsKeyRows(pairs);
        int page = Math.Max(1, _height - 6 - keys.Length - top);
        // PgUp/PgDn are named only where the list is longer than the page; naming them may take the second key row.
        if (jobs.Count > page)
        {
            keys = OperationsKeyRows(OperationsKeys(jobs, paging: true));
            page = Math.Max(1, _height - 6 - keys.Length - top);
        }
        return (top, page, keys);
    }

    /// <summary>The key pairs on one row where they fit; else the selected row's keys on one and the pages' on the other (L-56).</summary>
    private LocalizedText[] OperationsKeyRows((LocalizedText Pair, int Rank)[] pairs)
    {
        var one = KeyLine(pairs);
        if (TerminalText.Width(HostText(one).ToString()) <= _width) return [one];
        return [KeyPairs(_width, [.. pairs.Where(pair => pair.Rank < 7)]), KeyPairs(_width, [.. pairs.Where(pair => pair.Rank >= 7)])];
    }

    private void DrawOperations(TerminalFrame frame)
    {
        // After Quit's W the title says FileCat waits to quit, and how to keep it open (L-61): a message would be replaced.
        frame.PutTitle(_exitWhenIdle ? Fmt.Gap(DisplayMsg.OperationsTitleText, ExitPendingNotice) : DisplayMsg.OperationsTitleText);
        var jobs = _jobs.Jobs;
        var (top, page, keys) = OperationsLayout(jobs);
        // The rows above the key rows: the job's summary, counts, issue, progress, decision and current item.
        int bottom = _height - keys.Length;
        // Server questions that wait for the person come first (H-18), at most three rows of them.
        int questionTop = 2, questions = _waitingQuestions.Count;
        _questionRow = Math.Min(_questionRow, questions - 1);
        if (questions > 0)
        {
            int shown = Math.Min(questions, 3);
            int firstQuestion = Math.Clamp(_questionRow - 1, 0, questions - shown);
            for (int i = 0; i < shown; i++)
            {
                int index = firstQuestion + i;
                var question = _waitingQuestions[index];
                // A click chooses the question; a double click opens it, as Enter does (L-66).
                ClickRow(questionTop + i, () => _questionRow = index, () => DispatchPageKey(new KeyChord("Enter", KeyMods.None), null));
                if (index == _questionRow) frame.Focus = (0, questionTop + i); // M-65.
                frame.Put(questionTop + i, 0, TerminalText.InRow(1, index == _questionRow ? ">" : " ",
                    DisplayMsg.ServerQuestionRowText(TerminalEvidence.OutsideText(question.Profile.Display), RemoteMsg.QuestionAboutText(QuestionOf(question)))).InList(),
                    index == _questionRow, limit: _width, tone: FrameTone.Warning);
            }
            if (questions > shown) frame.Put(questionTop + shown, 2, DisplayMsg.MoreServerQuestionsText(questions - shown), tone: FrameTone.Muted);
        }
        if (jobs.Count == 0) frame.Put(top, 0, DisplayMsg.NoJobsYetText);
        else
        {
            // The selected job keeps its highlight when the list changes under it (M-68).
            int selectedRow = jobs.ToList().FindIndex(job => ReferenceEquals(job, _selectedJob));
            if (selectedRow >= 0) _jobIndex = selectedRow;
            _jobIndex = Math.Clamp(_jobIndex, 0, jobs.Count - 1);
            int first = Math.Min(_jobIndex, Math.Max(0, jobs.Count - page));
            for (int i = first; i < Math.Min(jobs.Count, first + page); i++)
            {
                var job = jobs[i];
                bool selected = i == _jobIndex && _questionRow < 0;
                // A click chooses the job; a double click shows its details, as D does (L-66).
                int row = i;
                ClickRow(top + i - first, () => { _questionRow = -1; SelectJob(jobs, row); },
                    () => DispatchPageKey(new KeyChord("D", KeyMods.None), null));
                if (selected) frame.Focus = (0, top + i - first); // M-65.
                var state = TerminalText.InRow(1, selected ? ">" : " ", job.ShortId, job.State.Describe());
                frame.Put(top + i - first, 0, TerminalText.InRow(2, state, TerminalText.Evidence(job.TitleText)).InList(),
                    selected, tone: job.State == JobState.AwaitingDecision ? FrameTone.Warning :
                    job.State == JobState.Completed ? FrameTone.Success : FrameTone.Default);
            }
            // Where the list goes on beyond the page, its position (L-56).
            if (jobs.Count > page)
            {
                var position = PositionInList(_jobIndex + 1, jobs.Count);
                frame.Put(0, Math.Max(0, _width - TerminalText.Width(position.Text)), position, tone: FrameTone.Muted);
            }
            var current = jobs[_jobIndex];
            frame.Put(bottom - 6, 0, TerminalText.Evidence(current.SummaryText));
            // A verification's summary above already counts what matched, differed and was missing (the third review: a
            // "Checked" counter here counted only the matches).
            if (current.Kind != JobKind.VerifyChecksums)
                // Bytes as a reader takes them in at a glance (I-16); the job's details keep the exact count.
                frame.Put(bottom - 5, 0, Gaps(DisplayMsg.CommittedRootsText(current.CompletedRootCount), DisplayMsg.SkippedItemsText(current.ItemsSkipped),
                    DisplayMsg.FailedItemsText(current.ItemsFailed), DisplayMsg.BytesDoneText(current.BytesDone)), limit: _width);
            if (current.ReadIssues(0, 1).FirstOrDefault() is { } issue)
            {
                var message = TerminalText.Evidence(issue.Message);
                frame.Put(bottom - 4, 0, TerminalText.Width(message) > _width - 1 ? FitNote(issue.Message) : message, limit: _width,
                    tone: FrameTone.Warning);
            }
            DrawOperationProgress(frame, current, bottom);
            if (current.Decision is not null)
                frame.Put(bottom - 2, 0, DisplayMsg.DecisionPendingEnterOpensReviewText(), tone: FrameTone.Warning);
        }
        // Row 1, under the title, is free: the job's own rows below hold its progress and current item.
        if (StatusShown is { } said) frame.Put(1, 0, said, limit: _width, tone: FrameTone.Target);
        // Only the keys that apply to the selected row, two spaces apart (L-30), on two rows where one cannot hold them (L-56).
        // The frame routes only its last row through the host's table (H-14); the row above is routed here.
        for (int i = 0; i < keys.Length; i++)
            frame.Put(bottom + i, 0, i < keys.Length - 1 ? HostText(keys[i]) : keys[i].ToSegments(), tone: FrameTone.Accent);
    }

    /// <summary>"12/345", with a space before it that keeps it apart from what stands to its left.</summary>
    private static TerminalLine PositionInList(int index, int count)
    {
        var position = DisplayMsg.ListPositionText(index, count);
        return TerminalText.Row(new TerminalCell(position, TerminalText.Width(position) + 1, AtEnd: true));
    }

    /// <summary>
    /// A list's position, "12/345", at the right end of <paramref name="row"/> where the list is longer than its rows (I-13),
    /// when that end is free.
    /// </summary>
    private void PutListPosition(TerminalFrame frame, int row, int index, int count, int shown)
    {
        if (count <= shown || count == 0) return;
        var position = PositionInList(Math.Clamp(index, 0, count - 1) + 1, count);
        int width = TerminalText.Width(position.Text);
        int used = frame.Runs.Where(run => run.Y == row).Select(run => run.X + TerminalText.Width(run.Text.TrimEnd()))
            .DefaultIfEmpty(0).Max();
        if (used + 1 + width > _width) return;
        frame.Put(row, _width - width, position, tone: FrameTone.Muted);
    }

    /// <summary>After Quit's W: FileCat waits to quit, and F10 (then Enter) keeps it open (L-61).</summary>
    private static LocalizedText ExitPendingNotice => DisplayMsg.ExitPendingNoticeText();

    /// <summary>
    /// While FileCat waits to quit (Quit's W), every page says so where a message cannot replace it (L-61): the panels on
    /// their marks row, Operations in its title, other pages at the free end of the title row or else the key row.
    /// </summary>
    private void PutExitPendingNotice(TerminalFrame frame)
    {
        if (!_exitWhenIdle || VisiblePage is Page.Panels or Page.Operations or Page.Quit) return;
        int width = TerminalText.Width(ExitPendingNotice);
        foreach (int row in new[] { 0, _height - 1 })
        {
            int used = frame.Runs.Where(run => run.Y == row).Select(run => run.X + TerminalText.Width(run.Text)).DefaultIfEmpty(0).Max();
            if (used + 2 + width > _width) continue;
            frame.Put(row, _width - width, ExitPendingNotice, tone: FrameTone.Warning);
            return;
        }
    }

    /// <summary>
    /// On a page without the panels' status line, the waiting server questions' count and route on the title row's free
    /// right end (H-18), when it fits there.
    /// </summary>
    private void PutWaitingQuestionsNotice(TerminalFrame frame)
    {
        if (_waitingQuestions.Count == 0 || VisiblePage is Page.Panels or Page.Operations or Page.RemotePrompt) return;
        var notice = DisplayMsg.ServerQuestionsWaitingText(_waitingQuestions.Count);
        int width = TerminalText.Width(notice);
        // The title row's free end, else the key row's (the footer of a page without a status line).
        foreach (int row in new[] { 0, _height - 1 })
        {
            int used = frame.Runs.Where(run => run.Y == row).Select(run => run.X + TerminalText.Width(run.Text)).DefaultIfEmpty(0).Max();
            if (used + 2 + width > _width) continue;
            frame.Put(row, _width - width, notice, tone: FrameTone.Warning);
            return;
        }
    }

    /// <summary>
    /// A page's message on at most <paramref name="rows"/> rows from <paramref name="row"/> (M-53): wrapped at words; when it
    /// needs more, its last row ends in the cut mark and names F3, which shows the whole message.
    /// </summary>
    private void PutMessage(TerminalFrame frame, int row, int rows, LocalizedText message, FrameTone tone) =>
        PutMessage(frame, row, rows, [.. TerminalText.WordWrap(message, Math.Max(1, _width - 1))], tone);

    private void PutMessage(TerminalFrame frame, int row, int rows, IReadOnlyList<TerminalLine> lines, FrameTone tone)
    {
        if (rows < 1) return;
        for (int i = 0; i < Math.Min(rows, lines.Count); i++)
            if (i < rows - 1 || lines.Count == rows) frame.Put(row + i, 0, lines[i], limit: _width, tone: tone);
        if (lines.Count <= rows) return;
        var more = DisplayMsg.MarkF3ShowsAllText(TerminalText.CutMark);
        int moreCells = TerminalText.Width(more), width = Math.Max(1, _width - 1 - moreCells);
        var last = lines[rows - 1];
        last = last.Until(TerminalText.WordWrap(last.Text, width).First().TrimEnd().Length);
        // The mark stands where the text ends for its reader.
        bool atTheLeft = Loc.Language.IsRightToLeft;
        frame.Put(row + rows - 1, atTheLeft ? moreCells : 0, last, limit: _width, tone: tone);
        frame.Put(row + rows - 1, atTheLeft ? 0 : last.Width, more, tone: tone);
    }

    /// <summary>
    /// The form of a review's key line while its F3 details are open (M-56): Esc returns to the review's list there, as F3
    /// does, so the line says so instead of offering to cancel.
    /// </summary>
    private static ReviewKeys KeysOf(bool details) => details ? ReviewKeys.Details : ReviewKeys.Review;

    /// <summary>
    /// A key line from key and label pairs, two spaces apart (L-30). Where the width is short the least important pairs (the
    /// highest ranks) give way first; the rest keep their order and their labels, at every width.
    /// </summary>
    private static LocalizedText KeyPairs(int width, params (LocalizedText Pair, int Rank)[] pairs)
    {
        var shown = pairs.ToList();
        while (shown.Count > 1 && TerminalText.Width(KeyLine(shown).ToString()) > width)
            shown.Remove(shown.MaxBy(pair => pair.Rank));
        return KeyLine(shown);
    }

    private static LocalizedText KeyLine(IEnumerable<(LocalizedText Pair, int Rank)> pairs) =>
        pairs.Select(pair => pair.Pair).Aggregate((row, next) => Fmt.Gap(row, next));

    /// <summary>
    /// Operations' keys that apply to the selected row (L-30): a question's, or the selected job's, and the pages (ranks 7 and
    /// up, which take the second key row where one is short, L-56); PgUp/PgDn where the list is longer than its page.
    /// </summary>
    private (LocalizedText Pair, int Rank)[] OperationsKeys(IReadOnlyList<Job> jobs, bool paging)
    {
        var pairs = new List<(LocalizedText, int)>();
        if (jobs.Count + _waitingQuestions.Count > 1) pairs.Add((DisplayMsg.ChooseRowKeyText(), 5));
        if (paging) pairs.Add((DisplayMsg.TurnPageKeyText(), 6));
        if (_questionRow >= 0 && _waitingQuestions.Count > 0) pairs.Add((DisplayMsg.AnswerQuestionKeyText(), 1));
        else if (jobs.Count > 0)
        {
            var job = jobs[Math.Clamp(_jobIndex, 0, jobs.Count - 1)];
            pairs.Add((DisplayMsg.JobDetailsKeyText(), 2));
            if (job.Decision is { } pending && !pending.Task.IsCompleted) pairs.Add((DisplayMsg.DecideKeyText(), 1));
            if (job.State == JobState.Running) pairs.Add((DisplayMsg.PauseJobKeyText(), 4));
            else if (job.State is JobState.Pausing or JobState.Paused) pairs.Add((DisplayMsg.ResumeJobKeyText(), 4));
            if (!job.State.IsFinished()) pairs.Add((DisplayMsg.CancelJobKeyText(), 3));
            else if (job.CanUndo) pairs.Add((DisplayMsg.UndoJobKeyText(), 6));
        }
        pairs.Add((DisplayMsg.InterruptedJobsKeyText(), 7));
        pairs.Add((DisplayMsg.ServerEditsKeyText(), 8));
        pairs.Add((DisplayMsg.HexRecoveryKeyText(), 9));
        pairs.Add((DisplayMsg.BackKeyText(), 0));
        return [.. pairs];
    }

    /// <summary>
    /// The first key line that fits the width (the third review: a fixed line dropped its last keys at 80 columns), measured
    /// as this host shows it: GNOME's route for F10, "Ctrl+Q twice", is 9 cells longer, and a line that fit before its
    /// routes was cut after them (review round 3, L7).
    /// </summary>
    internal LocalizedText FitKeys(int width, IReadOnlyList<LocalizedText> steps) =>
        steps.FirstOrDefault(step => TerminalText.Width(HostText(step).ToString()) <= width) ?? steps[^1];

    /// <summary>The first line that fits, measured as written: for static key rows that name no chord a host takes.</summary>
    private static LocalizedText FitKeysAsWritten(int width, IReadOnlyList<LocalizedText> steps) =>
        steps.FirstOrDefault(step => TerminalText.Width(step) <= width) ?? steps[^1];

    /// <summary>
    /// A long note on one row: its first sentence, which says what happened, with "(D shows all)" when more follows, so
    /// the row never ends mid-word.
    /// </summary>
    private LocalizedText FitNote(LocalizedText message)
    {
        var first = TerminalText.Evidence(Fmt.FirstSentence(message));
        var note = DisplayMsg.NoteDShowsAllText(first);
        int over = TerminalText.Width(note) - (_width - 1);
        if (over <= 0) return note;
        return DisplayMsg.NoteDShowsAllText(TerminalText.TailOf(first, Math.Max(10, TerminalText.Width(first) - over)));
    }

    /// <summary>The job's progress row and current item, above <paramref name="bottom"/> (the first key row).</summary>
    private void DrawOperationProgress(TerminalFrame frame, Job job, int bottom)
    {
        if (!_operationProgress.TryGetValue(job, out var estimator))
            _operationProgress[job] = estimator = new ProgressEstimator();
        long workDone = job.WorkBytesDone, workTotal = job.WorkBytesTotal;
        long itemsDone = job.ItemsDone + job.ItemsSkipped + job.ItemsFailed;
        var estimate = estimator.Update(new ProgressSample(job.ElapsedSinceStart,
            workDone, workTotal, itemsDone, job.ItemsTotal, job.TotalsFinal,
            job.State == JobState.Running && !job.IsPaused, job.IsPacing));
        int row = bottom - 3;
        if (job.State is JobState.Failed or JobState.Interrupted)
        {
            // The estimator caps unfinished work at 99%. Once a job has failed, that number looks like
            // transfer success even when every root was refused before any bytes were committed.
            frame.Put(row, 0, job.State == JobState.Failed
                ? DisplayMsg.FailedJobNoticeText()
                : DisplayMsg.InterruptedJobNoticeText(),
                tone: FrameTone.Warning);
        }
        else if (!job.TotalsFinal && !job.State.IsFinished())
        {
            frame.Put(row, 0, Fmt.Gap(DisplayMsg.CountingScopeText, DisplayMsg.WorkBytesKnownText(workDone, workTotal)), tone: FrameTone.Muted);
        }
        else
        {
            bool completed = job.State is JobState.Completed or JobState.CompletedWithIssues;
            int percent = completed ? 100 : (int)Math.Floor(100 * estimate.Fraction);
            int cells = _width >= 80 ? 16 : 10;
            int filled = (int)Math.Floor(cells * percent / 100.0);
            int words = Math.Max(TerminalText.Width(DisplayMsg.StoppedProgress), TerminalText.Width(DisplayMsg.AccountedProgress));
            var lead = TerminalText.Row(new(job.State == JobState.Canceled ? DisplayMsg.StoppedProgressText : DisplayMsg.AccountedProgressText, words + 1),
                new(LocalizedText.Of(MessageArg.Percent(percent / 100.0)), TerminalText.Width(Fmt.Percent(1)), AtEnd: true), new(" [", 2));
            int x = TerminalText.Width(lead.Text);
            frame.Put(row, 0, lead, tone: FrameTone.Muted);
            frame.Put(row, x, new string('█', filled), tone: job.State == JobState.CompletedWithIssues
                ? FrameTone.Warning : FrameTone.Success);
            frame.Put(row, x + filled, new string('░', cells - filled), tone: FrameTone.Muted);
            frame.Put(row, x + cells, "]", tone: FrameTone.Muted);
            if (job.State == JobState.Running && !job.IsPaused)
            {
                LocalizedText? pace = job.BytesPerSecond is > 1024 and var speed ? DisplayMsg.TransferPaceText((long)speed) : null;
                LocalizedText? remaining = estimate switch
                {
                    { Likely: { } likely, Pessimistic: { } pessimistic } => pessimistic > likely + TimeSpan.FromSeconds(1)
                        ? DisplayMsg.TimeToEndRangeText(likely, pessimistic) : DisplayMsg.TimeToEndText(likely),
                    { Note: ProgressNote.Measuring } => DisplayMsg.MeasuringPaceText,
                    { Note: ProgressNote.Stalled } => DisplayMsg.WaitingForProgressText,
                    { Note: ProgressNote.Finishing } => DisplayMsg.FinishingWorkText,
                    _ => null,
                };
                var facts = TerminalText.InRow(2, pace, remaining);
                x += cells + 3;
                // The estimate in words (I-16) is longer than "180m": where the row cannot hold its range, the likely end alone.
                if (estimate is { Likely: { } only } && x + TerminalText.Width(facts.Text) > _width)
                    facts = TerminalText.InRow(2, pace, DisplayMsg.TimeToEndText(only));
                frame.Put(row, x, facts, tone: FrameTone.Muted);
            }
        }
        if (!job.State.IsFinished() && job.Current is { } current && CurrentWork(current) is { } work)
            frame.Put(bottom - 1, 0, Fmt.Gap(DisplayMsg.CurrentWorkLabelText, work), tone: FrameTone.Target);
    }

    /// <summary>What a job has in hand: its step, or the item's own name with what is done to it.</summary>
    private static LocalizedText? CurrentWork(JobItem current)
    {
        if (current.Step is { } step) return TerminalText.Evidence(step);
        string path = (current.Path ?? "").TrimEnd('/', '\\');
        string name = Path.GetFileName(path) is { Length: > 0 } leaf ? leaf : path;
        return name.Length == 0 ? null : DisplayMsg.CurrentItemText(current.Phase, TerminalEvidence.OutsideText(name));
    }

    /// <summary>
    /// A job's counts, failures and skips first, on as many rows as they need (M-64): one long row lost the failed and skipped
    /// counts off its end at 80 columns, and the verify totals at 60.
    /// </summary>
    private List<TerminalLine> OperationDetailCountRows(Job job)
    {
        var rows = new List<TerminalLine>();
        Add(DisplayMsg.ItemCountsText(job.ItemsFailed, job.ItemsSkipped, job.ItemsDone));
        Add(DisplayMsg.RootCountsText(job.FailedRootCount, job.CompletedRootCount, job.Request.Sources.Count));
        // Exact byte counts have their readable form beside them (I-16), from a kibibyte on: "(1.2 MiB / 3.3 MiB)".
        Add(Math.Max(job.BytesDone, job.BytesTotal) < 1024 ? DisplayMsg.ByteCountsText(job.BytesDone, job.BytesTotal)
            : DisplayMsg.ByteCountsWithSizesText(job.BytesDone, job.BytesTotal, job.BytesDone, job.BytesTotal));
        Add(Math.Max(job.VerifyBytesDone, job.VerifyBytesTotal) < 1024 ? DisplayMsg.VerifiedCountsText(job.VerifyBytesDone, job.VerifyBytesTotal)
            : DisplayMsg.VerifiedCountsWithSizesText(job.VerifyBytesDone, job.VerifyBytesTotal, job.VerifyBytesDone, job.VerifyBytesTotal));
        return rows;

        void Add(TerminalLine count)
        {
            if (rows.Count > 0 && TerminalText.InRow(3, rows[^1], count) is var longer && TerminalText.Width(longer.Text) <= _width - 1) rows[^1] = longer;
            else rows.Add(count);
        }
    }

    /// <summary>The roots or issues a job's details list at once: PgUp and PgDn step by exactly these rows (L-55).</summary>
    private int OperationDetailListRows(Job job) =>
        Math.Max(1, _height - 13 - Math.Max(0, OperationDetailCountRows(job).Count - 2) - (OperationDetailDestination(job).Length - 1));

    /// <summary>Where a job puts its items, on two rows where one cannot hold the path.</summary>
    private TerminalLine[] OperationDetailDestination(Job job) => TerminalText.WordWrap(job.Request.Destination is { } destination
        ? DisplayMsg.DestinationBaseText(TerminalEvidence.Path(destination.Path)) : DisplayMsg.NoDestinationInRequestText, Math.Max(20, _width - 1), 2);

    private void DrawOperationDetail(TerminalFrame frame)
    {
        if (_operationDetailJob is not { } job) return;
        var totals = job.IssueTotals;
        frame.PutTitle(Fmt.Gap(TerminalText.Code(job.ShortId), TerminalText.Evidence(job.TitleText)));
        var stateTone = job.State is JobState.CompletedWithIssues or JobState.Failed or JobState.Interrupted
            ? FrameTone.Warning : job.State == JobState.Completed ? FrameTone.Success : FrameTone.Default;
        frame.Put(1, 0, DisplayMsg.JobKindAndStateText(DisplayMsg.JobKindWordsText(job.Kind), job.State.Describe()), tone: stateTone);
        // The summary has its own row, so its counts are not cut off.
        frame.Put(2, 0, TerminalText.Evidence(job.SummaryText), limit: _width, tone: stateTone);
        var countRows = OperationDetailCountRows(job);
        for (int i = 0; i < countRows.Count; i++) frame.Put(3 + i, 0, countRows[i], limit: _width);
        int extra = Math.Max(0, countRows.Count - 2);
        var destination = OperationDetailDestination(job);
        for (int i = 0; i < destination.Length; i++) frame.Put(5 + extra + i, 0, destination[i], tone: FrameTone.Target);
        extra += destination.Length - 1;
        var issuesTab = totals.Omitted > 0 ? DisplayMsg.IssuesTabOmittedText(totals.Total, totals.Omitted) : DisplayMsg.IssuesTabText(totals.Total);
        frame.Put(6 + extra, 0, TerminalText.InRow(4, TerminalText.InRow(1, _operationIssues ? " " : ">", DisplayMsg.RootsTabText(job.Request.Sources.Count)),
            TerminalText.InRow(1, _operationIssues ? ">" : " ", issuesTab)),
            true, tone: totals.Error > 0 || totals.Warning > 0 ? FrameTone.Warning : FrameTone.Mark);

        int rows = OperationDetailListRows(job);
        int count = _operationIssues ? totals.Retained : job.Request.Sources.Count;
        int selected = Math.Clamp(_operationIssues ? _operationIssueIndex : _operationRootIndex, 0, Math.Max(0, count - 1));
        int first = Math.Min(selected, Math.Max(0, count - rows));
        if (count == 0)
            frame.Put(7 + extra, 0, _operationIssues ? DisplayMsg.NoRetainedIssueDetailsText : DisplayMsg.ThisJobHasNoSourceRootsText, tone: FrameTone.Muted);
        else if (_operationIssues)
        {
            var issues = job.ReadIssues(first, rows);
            for (int i = 0; i < issues.Count; i++)
            {
                var issue = issues[i];
                // The item's name leads its row (a verification lists many files); the full path is in the detail below.
                var said = TerminalText.Evidence(issue.Message);
                if (!string.IsNullOrEmpty(issue.Path) && Path.GetFileName(Path.TrimEndingDirectorySeparator(issue.Path)) is { Length: > 0 } leaf)
                    said = Fmt.LabelValue(TerminalEvidence.OutsideText(leaf), said);
                int clicked = first + i;
                ClickRow(7 + extra + i, () => { _operationIssueIndex = clicked; _detailOffset = 0; }); // L-66.
                if (first + i == selected) frame.Focus = (0, 7 + extra + i); // M-65.
                var became = Fmt.LabelValue(DisplayMsg.IssueSeverityWordsText(issue.Severity), DisplayMsg.StepOutcomeWordsText(issue.Outcome));
                frame.Put(7 + extra + i, 0, NumberedRow(first + i, first + i == selected, TerminalText.InRow(2, became, said)).InList(), first + i == selected,
                    tone: issue.Severity >= IssueSeverity.Warning ? FrameTone.Warning : FrameTone.Muted);
            }
            var selectedIssue = job.ReadIssues(selected, 1).FirstOrDefault();
            if (selectedIssue is not null)
            {
                var outcome = DisplayMsg.StepOutcomeWordsText(selectedIssue.Outcome);
                var detail = new List<(LocalizedText, FrameTone)>
                {
                    (DisplayMsg.IssuePathText(TerminalEvidence.Path(selectedIssue.Path)), FrameTone.Target),
                    (DisplayMsg.IssueMessageText(TerminalText.Evidence(selectedIssue.Message)), FrameTone.Default),
                    (selectedIssue.Certainty is { } certainty ? DisplayMsg.RecordedAsWithCertaintyText(outcome, TerminalText.Evidence(certainty))
                        : DisplayMsg.RecordedAsText(outcome), selectedIssue.Severity >= IssueSeverity.Warning ? FrameTone.Warning : FrameTone.Muted),
                };
                if (selectedIssue.SourcePath is { } source) detail.Add((DisplayMsg.IssueSourceText(TerminalEvidence.Path(source)), FrameTone.Default));
                if (selectedIssue.TargetPath is { } target) detail.Add((DisplayMsg.IssueTargetText(TerminalEvidence.Path(target)), FrameTone.Target));
                if (selectedIssue.CommittedEffect is { } effect) detail.Add((DisplayMsg.IssueEffectText(TerminalText.Evidence(effect)), FrameTone.Success));
                DrawDetails(frame, detail, _height - 6, _height - 1);
            }
        }
        else
        {
            for (int i = first; i < Math.Min(count, first + rows); i++)
            {
                var outcome = job.RootOutcomeAt(i);
                int clicked = i;
                ClickRow(7 + extra + i - first, () => { _operationRootIndex = clicked; _detailOffset = 0; }); // L-66.
                if (i == selected) frame.Focus = (0, 7 + extra + i - first); // M-65.
                frame.Put(7 + extra + i - first, 0, NumberedRow(i, i == selected,
                    TerminalText.InRow(2, RootOutcome(outcome, job.State, job.Kind), SourceEvidence(job, i))).InList(), i == selected,
                    tone: outcome == JobRootOutcome.Failed || outcome == JobRootOutcome.CompletedAndFailed
                        ? FrameTone.Warning : outcome == JobRootOutcome.Completed ? FrameTone.Success : FrameTone.Muted);
            }
            var detail = new List<(LocalizedText, FrameTone)>
            {
                (DisplayMsg.RootSourceText(SourceEvidence(job, selected)), FrameTone.Default),
                (DisplayMsg.RootOutcomeText(RootOutcome(job.RootOutcomeAt(selected), job.State, job.Kind)), FrameTone.Target),
            };
            if (job.Kind == JobKind.Permissions && job.PermissionResults.ElementAtOrDefault(selected) is { } permission)
            {
                var kind = permission.Components.Any(component => component.Section == PermissionSections.Defaults)
                    ? DisplayMsg.DefaultAclText : permission.Components.Any(component => component.Section == PermissionSections.Access)
                    ? DisplayMsg.AccessAclText : permission.Components.Any(component => component.Section == PermissionSections.Mode)
                        ? DisplayMsg.ModeChangeText : DisplayMsg.PermissionChangeText;
                // Outcomes in words, as the desktop's report says them (L-03): "Failed before change", never "FailedBeforeChange".
                detail.Add((Fmt.Parts(kind, PermissionWords.Verdict(permission.Verdict)), permission.Verdict is PermissionVerdict.Verified or
                    PermissionVerdict.AlreadyMatching ? FrameTone.Success : FrameTone.Warning));
                foreach (var component in permission.Components)
                    detail.Add((Fmt.Parts(component.NativeCall is { } call ? DisplayMsg.NativeCallText(call) : DisplayMsg.NoNativeCallText,
                        PermissionWords.Verdict(component.Verdict), PermissionWords.Verification(component.Verification)),
                        component.Verdict == PermissionVerdict.Verified ? FrameTone.Success : FrameTone.Warning));
            }
            if (job.Request.Destination is { } destinationPath)
            {
                if (job.Request.Sources.Count == 1 && destinationPath.IsFileSystem &&
                    job.Kind is JobKind.Copy or JobKind.Move && job.SourceEvidenceAt(0) is { } sourcePath)
                {
                    string name = job.Request.NewName ?? Path.GetFileName(sourcePath);
                    detail.Add((DisplayMsg.RequestedTargetText(TerminalEvidence.Path(Path.Join(destinationPath.Path, name))), FrameTone.Target));
                }
                else detail.Add((DisplayMsg.DestinationBaseText(TerminalEvidence.Path(destinationPath.Path)), FrameTone.Target));
            }
            DrawDetails(frame, detail, _height - 6, _height - 1);
        }
        // G's pending check, or why it did nothing, on the page's own row: it draws no status (review round 5, #6).
        if (_operationDetailMessage is { } checking)
            frame.Put(_height - 2, 0, TerminalText.Row(new TerminalCell(TerminalText.Evidence(checking), _width)), tone: FrameTone.Warning);
        // In vi mode G is the end: Go to is in the palette, on : (M-47).
        frame.Put(_height - 1, 0, FitKeys(_width, _operationIssues ? DisplayMsg.JobIssuesKeys(new KeyChord(_viKeys ? ":" : "G", KeyMods.None))
            : DisplayMsg.JobRootsKeys()), tone: FrameTone.Accent);
    }

    /// <summary>A row of a numbered list, with the cursor's sign before it.</summary>
    private static TerminalLine NumberedRow(int index, bool selected, TerminalLine row) =>
        TerminalText.InRow(1, selected ? ">" : " ", DisplayMsg.RowNumberText(index + 1), row);

    /// <summary>The same for a path as it is shown, which keeps its end where the row is too short.</summary>
    private void PutNumberedPath(TerminalFrame frame, int y, int index, bool selected, string evidence)
    {
        int room = _width + 1 - TerminalText.Width(NumberedRow(index, selected, "0").Text);
        frame.Put(y, 0, NumberedRow(index, selected, TerminalText.TailCell(evidence, room)), limit: _width, tone: selected ? FrameTone.Mark : FrameTone.Default);
    }

    private static LocalizedText RootOutcome(JobRootOutcome outcome, JobState state, JobKind kind) =>
        outcome != JobRootOutcome.Pending || !state.IsFinished() ? DisplayMsg.RootOutcomeWordsText(outcome)
            // A verification only reads: it has nothing to commit, and its summary is its outcome.
            : kind == JobKind.VerifyChecksums ? DisplayMsg.ReadOnlyOutcomeText(state.Describe()) : DisplayMsg.NoCompletionRecordedText;

    private LocalizedText SourceEvidence(Job job, int index)
    {
        if (index < JobJournal.HeaderSampleSize && job.SourceEvidenceAt(index) is { } headerPath)
            return TerminalEvidence.Path(headerPath);
        if (_rootEvidence.TryGetValue(job, out var retained))
        {
            if (retained.TryGet(index, out var path) && path is not null) return TerminalEvidence.Path(path);
            if (retained.IsPending) return DisplayMsg.IndexingSourcePathsText;
            if (retained.Problem is { } problem) return DisplayMsg.SourceNameUnavailableText(TerminalText.Evidence(problem));
        }
        return job.SourceEvidenceAt(index) is { } live ? TerminalEvidence.Path(live) : DisplayMsg.SourceNameNoLongerRetainedThisText;
    }

    /// <summary>A time as people here read it: local, to the second.</summary>
    private static LocalizedText LocalTime(DateTime? utc) =>
        utc is { } value ? LocalizedText.Of(MessageArg.DateAndTime(value.ToLocalTime())) : DisplayMsg.UnknownTimeText;

    /// <summary>
    /// A decision message's lines (M-61): its own line breaks start new lines, each escaped alone; escaped whole, they showed
    /// as \u{A}. A name in a message may hold a line break on Unix: where the request's own path does, the message stays
    /// escaped whole, so such a name cannot start a line that reads as FileCat's.
    /// </summary>
    private static IEnumerable<LocalizedText> DecisionMessageLines(DecisionRequest request)
    {
        string[] paths = request switch
        {
            ConfirmRequest confirm => [confirm.Path],
            ErrorRequest error => [error.Path],
            ConflictRequest conflict => [conflict.SourcePath, conflict.DestinationPath],
            _ => [],
        };
        if (paths.Any(path => path.Contains('\n') || path.Contains('\r'))) return [TerminalText.Evidence(LocalizedText.Rendered(request.Message))];
        return TerminalEvidence.Lines(request.Message);
    }

    /// <summary>One answer to a decision: its key and what it does.</summary>
    private static LocalizedText Choice([Technical] string key, LocalizedText choice) => DisplayMsg.ChoiceKeyText(new KeyChord(key, KeyMods.None), choice);

    /// <summary>A key that switches something, with "yes" or "no" for what holds now.</summary>
    private static LocalizedText Setting(LocalizedText key, bool on) => on ? DisplayMsg.SettingYesText(key) : DisplayMsg.SettingNoText(key);

    /// <summary>The key that skips every later error of this kind. A job can name kinds of its own beside those of <see cref="ErrorClass"/>.</summary>
    private static LocalizedText SkipLaterErrors([Technical] string token)
    {
        foreach (var kind in Enum.GetValues<ErrorClass>())
            if (kind.Token() == token) return DisplayMsg.SkipLaterErrorsKeyText(kind);
        return DisplayMsg.SkipLaterOtherErrorsKeyText(token);
    }

    private void DrawDecision(TerminalFrame frame)
    {
        if (_decision is not { } pending) return;
        // The title's own rule replaces the one that was drawn under it (M-37: one rule per title).
        frame.Put(0, 0, Fmt.Gap(TerminalText.Code(pending.Job.ShortId), TerminalText.Evidence(LocalizedText.Rendered(pending.Request.Title))), true,
            tone: FrameTone.Warning);
        var details = new List<(TextSegments, FrameTone)>();
        void Say(LocalizedText text, FrameTone tone = FrameTone.Default) => details.Add((text.ToSegments(), tone));
        foreach (var line in DecisionMessageLines(pending.Request)) Say(line);
        if (pending.Request is ConflictRequest conflict)
        {
            bool canReplace = conflict.CanReplace && !conflict.TypeMismatch && !conflict.SameItem;
            details.Add((default, FrameTone.Default));
            Say(DisplayMsg.IncomingFileText(TerminalEvidence.Path(conflict.SourcePath)), FrameTone.Target);
            Facts(conflict.Incoming);
            Say(DisplayMsg.ExistingFileText(TerminalEvidence.Path(conflict.DestinationPath)), FrameTone.Mark);
            Facts(conflict.Existing);
            if (conflict.SuggestedIncomingName is { } renamed) Say(DisplayMsg.KeepBothNameText(TerminalEvidence.OutsideText(renamed)));
            if (CanRenameReviewedExisting(pending, conflict))
            {
                Say(DisplayMsg.OldFileAsideNameText(TerminalEvidence.OutsideText(conflict.SuggestedExistingName!)), FrameTone.Mark);
                Say(DisplayMsg.IfIncomingMoveFailsOldFileText, FrameTone.Muted);
            }
            if (canReplace && ReplaceDeletesOld(conflict))
            {
                Say(DisplayMsg.ReplaceDeletesOldFileAfterIncomingText, FrameTone.Warning);
                Say(DisplayMsg.UndoCannotRestoreOldBytesOperationsText, FrameTone.Warning);
                // Apply-to-all replaces every later conflict of this kind the same way (H-10).
                if (_applyToAll) Say(DisplayMsg.WithAEveryLaterConflictThisText(WordToType(TypedWord.Replace)), FrameTone.Warning);
            }
            else if (canReplace) Say(DisplayMsg.ReplaceKeepsExistingText(RecycleText.Kind, ".filecat-replaced-….bak"), FrameTone.Muted);
            frame.Put(_height - 4, 0, DisplayMsg.DefaultSkipText, true, tone: FrameTone.Target);
            // Every key stays named at 60 columns: shorter labels before any key is lost (L-57).
            var keys = new List<(LocalizedText Long, LocalizedText Short)>();
            void Offer([Technical] string key, params IReadOnlyList<LocalizedText> labels) => keys.Add((Choice(key, labels[0]), Choice(key, labels[^1])));
            Offer("Enter", DisplayMsg.SkipChoiceText);
            if (canReplace) Offer("R", DisplayMsg.ReplaceChoiceText);
            if (conflict.SuggestedIncomingName is not null) Offer("K", DisplayMsg.KeepBothChoice());
            if (CanRenameReviewedExisting(pending, conflict)) Offer("E", DisplayMsg.MoveOldAsideChoice());
            Offer("C", DisplayMsg.CancelJobChoiceText);
            var choices = HintRow.SideBySide(3, [.. keys.Select(key => key.Long)]);
            if (TerminalText.Width(choices) > _width) choices = HintRow.SideBySide(2, [.. keys.Select(key => key.Long)]);
            if (TerminalText.Width(choices) > _width) choices = HintRow.SideBySide(2, [.. keys.Select(key => key.Short)]);
            frame.Put(_height - 3, 0, choices);
            if (!_decisionAsking) frame.Put(_height - 2, 0, Setting(DisplayMsg.ApplyToConflictTypeKeyText(), _applyToAll));
            else
            {
                frame.Put(_height - 4, 0, TerminalText.Row(new TerminalCell(_decisionProblem ?? TypeWordRule(TypedWord.Replace), _width)), tone: FrameTone.Warning);
                PutField(frame, _height - 3, TypeWordLabel(TypedWord.Replace), FrameTone.Warning);
                frame.Put(_height - 2, 0, SessionMsg.BackToTheChoicesKeysText(WordText(TypedWord.Replace)), tone: FrameTone.Warning);
            }
        }
        else if (pending.Request is ErrorRequest error)
        {
            frame.Put(_height - 4, 0, DisplayMsg.DefaultSkipText, true, tone: FrameTone.Target);
            frame.Put(_height - 3, 0, HintRow.SideBySide(3, [Choice("Enter", DisplayMsg.SkipChoiceText),
                error.CanRetry ? Choice("R", DisplayMsg.RetryChoiceText) : null, Choice("C", DisplayMsg.CancelJobChoiceText)]));
            frame.Put(_height - 2, 0, Setting(SkipLaterErrors(error.ErrorClass), _applyToAll));
        }
        else if (pending.Request is ConfirmRequest confirm)
        {
            var proceed = confirm.ProceedLabel is { } own ? TerminalText.Evidence(LocalizedText.Rendered(own)) : DisplayMsg.ProceedChoiceText;
            (DecisionAction Action, string Key, LocalizedText Label)[] choices =
            [
                (DecisionAction.Retry, "R", DisplayMsg.RetryChoiceText), (DecisionAction.Skip, "S", DisplayMsg.SkipChoiceText),
                (DecisionAction.Proceed, "P", proceed), (DecisionAction.FollowLink, "F", DisplayMsg.FollowLinkChoiceText),
                (DecisionAction.KeepSource, "K", DisplayMsg.KeepSourceChoiceText), (DecisionAction.CreateJunction, "J", DisplayMsg.CreateJunctionChoiceText),
                (DecisionAction.CancelJob, "C", DisplayMsg.CancelJobChoiceText),
            ];
            // The default in words, as its key names it, never the enum's name ("CancelJob"); Retry has its own key (L-57).
            var initial = confirm.Actions.Contains(confirm.InitialAction) ? choices.FirstOrDefault(choice => choice.Action == confirm.InitialAction).Label : null;
            frame.Put(_height - 4, 0, Choice("Enter", initial ?? DisplayMsg.CancelJobChoiceText), true, tone: FrameTone.Target);
            frame.Put(_height - 3, 0, HintRow.SideBySide(3,
                [.. choices.Where(choice => confirm.Actions.Contains(choice.Action)).Select(choice => Choice(choice.Key, choice.Label))]));
            if (confirm.OffersApplyToAll) frame.Put(_height - 2, 0, Setting(DisplayMsg.ApplyToQuestionTypeKeyText(), _applyToAll));
        }
        else frame.Put(_height - 3, 0, Choice("C", DisplayMsg.CancelJobChoiceText));
        DrawDetails(frame, details, 2, _height - 5);
        // A vi motion pressed here answers nothing, and says so until the next key (M-47).
        frame.Put(_height - 1, 0, _decisionViNote ?? DisplayMsg.DecisionKeysText(), limit: _width,
            tone: _decisionViNote is null ? FrameTone.Default : FrameTone.Warning);

        // Two cells in from the path that they are about.
        void Facts(FileSystemItemInfo item) => details.Add((HintRow.Indented(2,
            Fmt.Gap(LocalizedText.Of(MessageArg.Size(item.Size, SizeStyle.Exact)), LocalTime(item.ModifiedUtc))), FrameTone.Muted));
    }

    private static bool CanRenameReviewedExisting(PendingDecision pending, ConflictRequest conflict) =>
        OperatingSystem.IsWindows() && pending.Job.Request.Kind == JobKind.Move &&
        pending.Job.Request.ExpectedDestinationPath is not null &&
        pending.Job.Request.ExpectedSources?.Any(pair => pair.Value.Identity is not null &&
            pair.Key.FileSystemPath is { } source && PathUtil.SafetyComparer.Equals(source, conflict.SourcePath)) == true &&
        conflict.CanReplace && !conflict.TypeMismatch && !conflict.SameItem &&
        !conflict.Existing.IsDirectory && !conflict.Existing.IsLink &&
        !conflict.Existing.Attributes.HasFlag(FileAttributes.Encrypted) &&
        conflict.SuggestedExistingName is not null;

    private void DrawInterrupted(TerminalFrame frame)
    {
        frame.PutTitle(_interrupted.ElementAtOrDefault(_interruptedIndex)?.IsPermissions == true
            ? DisplayMsg.InterruptedReadOnlyTitleText : DisplayMsg.InterruptedRecoveryTitleText);
        var caution = DisplayMsg.UnprovenArtifactsRetainedReviewText;
        // "None found" only once the scan finished: while it runs, and after it was refused, the page says so (H-11).
        if (_interrupted.Count == 0 && _interruptedScan == InterruptedScan.Scanning)
            frame.Put(2, 0, DisplayMsg.ScanningJournalsInterruptedJobsText, tone: FrameTone.Muted);
        else if (_interrupted.Count == 0 && _interruptedScan == InterruptedScan.Failed)
            foreach (var (row, line) in TerminalText.WordWrap(DisplayMsg.InterruptedScanFailedText(_interruptedScanProblem is { } scan
                ? TerminalText.Evidence(scan) : DisplayMsg.UnknownErrorText), Math.Max(20, _width - 1), 3).Index())
                frame.Put(2 + row, 0, line, tone: FrameTone.Warning);
        else if (_interrupted.Count == 0)
        {
            frame.Put(2, 0, DisplayMsg.NoInterruptedJobsFoundText);
            if (_recentlyEnded.Count > 0)
            {
                frame.Put(4, 0, FitKeys(_width, DisplayMsg.RecentlyEndedJobs()),
                    limit: _width, tone: FrameTone.Muted);
                for (int i = 0; i < _recentlyEnded.Count && 5 + i < _height - 3; i++)
                    frame.Put(5 + i, 2, _recentlyEnded[i], limit: _width - 2);
            }
        }
        else
        {
            var item = _interrupted[_interruptedIndex];
            var facts = new List<(TextSegments, FrameTone)>();
            void Say(LocalizedText fact) => facts.Add((fact.ToSegments(), FrameTone.Default));
            void SayUnder(LocalizedText fact) => facts.Add((HintRow.Indented(2, fact), FrameTone.Default));
            void SayRow(bool selected, LocalizedText fact) => facts.Add((HintRow.Marked(selected, fact), FrameTone.Default));
            var position = DisplayMsg.ListPositionText(_interruptedIndex + 1, _interrupted.Count);
            if (item.PermissionReview is { } permissions)
            {
                caution = DisplayMsg.InspectCurrentObjectBeforeNewPermissionText;
                Say(Fmt.Gap(position, DisplayMsg.PermissionsAndOwnershipText));
                Say(DisplayMsg.PrivateJournalText(TerminalEvidence.Path(item.JournalPath)));
                Say(Fmt.Clauses(DisplayMsg.OriginalObjectsText(item.SourceCount), DisplayMsg.NativeIntentsText(permissions.Calls.Count)));
                Say(permissions.Damaged ? DisplayMsg.PermissionJournalDamagedText : DisplayMsg.PermissionOutcomesHistoricalText);
                int firstSource = Math.Max(0, _artifactIndex - 2);
                foreach (var (offset, path) in item.Sources.Skip(firstSource).Take(6).Index())
                    SayRow(firstSource + offset == _artifactIndex,
                        DisplayMsg.OriginalObjectRowText(firstSource + offset + 1, TerminalEvidence.Path(path)));
                if (_permissionCurrentBusy) Say(DisplayMsg.ReadingCurrentPathNativeIdentityText);
                else if (_permissionCurrent is { } current)
                {
                    var owner = current.OwnerId is { } account ? TerminalEvidence.OutsideText(account) : DisplayMsg.FactUnavailableText;
                    var mode = current.Mode is { } bits ? DisplayMsg.CurrentModeText(ModeOctal(bits), ModeRights(bits)) : DisplayMsg.CurrentModeUnavailableText;
                    if (OperatingSystem.IsWindows())
                    {
                        Say(Fmt.Gap(DisplayMsg.CurrentOwnerSidText, owner));
                        Say(Fmt.Gap(DisplayMsg.CurrentDaclText, current.WindowsAclForm switch
                        {
                            WindowsDaclForm.Null => Fmt.Parts(TerminalText.Code("NULL"), DisplayMsg.UnrestrictedAccessText),
                            WindowsDaclForm.Absent => DisplayMsg.AclAbsentText,
                            WindowsDaclForm.Entries => DisplayMsg.AccessRulesText(current.WindowsAccessEntries.Length),
                            _ => ReadStatus(current.AccessStatus),
                        }));
                        foreach (var entry in current.WindowsAccessEntries.Take(8))
                            SayUnder(Gaps(DisplayMsg.WindowsRuleKindText(entry.Kind),
                                entry.Principal is { } principal ? TerminalEvidence.OutsideText(principal.Id) : DisplayMsg.PrincipalUninterpretedText,
                                entry.Mask is { } allowed ? DisplayMsg.RuleMaskText("0x" + allowed.ToString("X8", CultureInfo.InvariantCulture))
                                    : DisplayMsg.RuleMaskUnavailableText,
                                DisplayMsg.RuleFlagsText("0x" + entry.Flags.ToString("X2", CultureInfo.InvariantCulture))));
                        if (current.WindowsAccessEntries.Length > 8) Say(DisplayMsg.MoreDaclRulesText(current.WindowsAccessEntries.Length - 8));
                    }
                    else if (OperatingSystem.IsMacOS())
                    {
                        Say(mode);
                        Say(Fmt.Gap(DisplayMsg.CurrentOwnerUidText, owner));
                        Say(Fmt.Gap(DisplayMsg.CurrentExtendedAclText, current.AccessStatus switch
                        {
                            PermissionReadStatus.Absent => DisplayMsg.ExtendedAclAbsentText,
                            PermissionReadStatus.Present => DisplayMsg.AccessRulesText(current.DarwinAccessEntries.Length),
                            _ => ReadStatus(current.AccessStatus),
                        }));
                        foreach (var entry in current.DarwinAccessEntries.Take(8))
                            SayUnder(Gaps(DisplayMsg.MacRuleKindText(entry.Kind), TerminalEvidence.OutsideText(entry.Principal.Id),
                                DisplayMsg.RuleRightsText("0x" + entry.Rights.ToString("X8", CultureInfo.InvariantCulture)),
                                DisplayMsg.RuleFlagsText("0x" + entry.Flags.ToString("X8", CultureInfo.InvariantCulture))));
                        if (current.DarwinAccessEntries.Length > 8) Say(DisplayMsg.MoreExtendedAclRulesText(current.DarwinAccessEntries.Length - 8));
                    }
                    else
                    {
                        Say(mode);
                        var mask = current.AccessEntries.FirstOrDefault(row => row.Tag == PosixAclTag.Mask);
                        bool masked = mask.Tag == PosixAclTag.Mask;
                        Say(Fmt.Gap(DisplayMsg.CurrentAccessAclText, current.AccessStatus switch
                        {
                            PermissionReadStatus.Absent => DisplayMsg.AccessAclAbsentText,
                            PermissionReadStatus.Present when current.AccessEntries.IsEmpty => DisplayMsg.AccessAclUnsupportedText,
                            PermissionReadStatus.Present => Fmt.Parts(DisplayMsg.AclEntriesText(current.AccessEntries.Length),
                                masked ? DisplayMsg.AclMaskText(AclRights(mask.Rights)) : null),
                            _ => ReadStatus(current.AccessStatus),
                        }));
                        if (current.AccessStatus == PermissionReadStatus.Present)
                            SayNamedRules(current.AccessEntries, masked ? mask : null, "", DisplayMsg.MoreNamedAclEntriesText);
                        if (current.Identity?.Kind == PermissionObjectKind.Directory)
                        {
                            Say(Fmt.Gap(DisplayMsg.CurrentDefaultAclText, current.DefaultStatus switch
                            {
                                PermissionReadStatus.Absent => DisplayMsg.DefaultAclAbsentText,
                                PermissionReadStatus.Present when current.DefaultEntries.IsEmpty => DisplayMsg.DefaultAclUnsupportedText,
                                PermissionReadStatus.Present => Fmt.Parts(DisplayMsg.AclEntriesText(current.DefaultEntries.Length),
                                    DisplayMsg.FutureChildrenOnlyText),
                                _ => ReadStatus(current.DefaultStatus),
                            }));
                            if (current.DefaultStatus == PermissionReadStatus.Present)
                                SayNamedRules(current.DefaultEntries, current.DefaultEntries.FirstOrDefault(row => row.Tag == PosixAclTag.Mask,
                                    new(PosixAclTag.Mask, 7, null)), "default:", DisplayMsg.MoreNamedDefaultAclEntriesText);
                        }

                        // What a rule for a named account or group allows, and what the mask leaves of it.
                        void SayNamedRules(IReadOnlyList<PosixAclEntry> entries, PosixAclEntry? limit, [Technical] string scope, Func<long, LocalizedText> more)
                        {
                            var named = entries.Where(row => row.Tag is PosixAclTag.NamedUser or PosixAclTag.NamedGroup).ToArray();
                            foreach (var row in named.Take(8))
                                SayUnder(Gaps(TerminalText.Code(scope + AclLabel(row)), TerminalText.Code(AclRights(row.Rights)),
                                    limit is { } most && PosixEffective(row, most.Rights) != row.Rights
                                        ? DisplayMsg.EffectiveRightsText(AclRights(PosixEffective(row, most.Rights))) : null));
                            if (named.Length > 8) Say(more(named.Length - 8));
                        }
                    }
                    Say(current.SameReviewedObject switch
                    {
                        true => DisplayMsg.ObjectMatchesRecordText,
                        false => DisplayMsg.ObjectDiffersFromRecordText,
                        _ => DisplayMsg.ObjectCannotBeMatchedText,
                    });
                    if (current.Identity is { } identity) Say(DisplayMsg.ObservedIdentityText(TerminalEvidence.OutsideText(identity.Object.ToString())));
                    if (current.SecurityRevisionRelation is { } relation) Say(Fmt.Gap(DisplayMsg.SecurityRevisionText, LocalizedText.Rendered(relation)));
                    if (current.Problem is { } problem) Say(DisplayMsg.CurrentReadNoteText(TerminalText.Evidence(problem)));
                }
                else if (_permissionCurrentProblem is { } refused) Say(DisplayMsg.CurrentReadRefusedText(TerminalText.Evidence(refused)));
                else Say(DisplayMsg.RReadsCurrentPathComparesItsText());
                // The retained calls and verdicts in words, and how many more the journal holds (L-58).
                foreach (var call in permissions.Calls.Take(12))
                {
                    var sections = PermissionWords.Sections(call.Section);
                    var became = call.Outcome is { } recorded ? PermissionWords.Verdict(recorded) : DisplayMsg.NoOutcomeRecordedText;
                    Say(call.NativeError is { } code ? DisplayMsg.RecordedCallWithErrorText(call.Step, call.Target + 1, sections, became, code)
                        : DisplayMsg.RecordedCallText(call.Step, call.Target + 1, sections, became));
                }
                if (permissions.Calls.Count > 12) Say(DisplayMsg.MoreRecordedCallsText(permissions.Calls.Count - 12));
                foreach (var pair in permissions.ObjectVerdicts.Take(12))
                    Say(DisplayMsg.RecordedObjectText(pair.Key + 1, PermissionWords.Verdict(pair.Value)));
                if (permissions.ObjectVerdicts.Count > 12) Say(DisplayMsg.MoreRecordedObjectsText(permissions.ObjectVerdicts.Count - 12));
                DrawDetails(frame, facts, 2, _height - 3);
            }
            else if (item.ArchiveTransactions.HasRecords)
            {
                caution = DrawInterruptedArchive(frame, item);
            }
            else
            {
                if (OperatingSystem.IsWindows() && item.CopyArtifacts.Count > 0)
                    caution = DisplayMsg.IncompleteNtfsArtifactsCanReviewedExactText;
                else if (!OperatingSystem.IsLinux() && item.CopyArtifacts.Count > 0)
                    caution = DisplayMsg.CopyArtifactsInspectableHereNativeCleanupText;
                if (item.AnonymousCopies.Count > 0 && item.CopyArtifacts.Count == 0 &&
                    item.StagingDirectories.Count == 0 && item.CopyDirectories.Count == 0)
                    caution = DisplayMsg.UnnamedCopiesClosedExitCheckTargetText;
                Say(Fmt.Gap(position, TerminalText.Evidence(item.TitleText)));
                Say(DisplayMsg.JournalPathText(TerminalEvidence.Path(item.JournalPath)));
                Say(Fmt.Clauses(DisplayMsg.JournalSourceRootsText(item.SourceCount), DisplayMsg.JournalCompletedStepsText(item.CompletedSteps)));
                Say(item.TransferIntentProblem is { } problem ? TerminalText.Evidence(problem) : DisplayMsg.OpenFreshCopyReviewText);
                // Paths quoted as path evidence, so a name's own spaces and quotes read as part of it (L-58).
                foreach (string source in item.Sources.Take(6)) Say(DisplayMsg.JournalSourceText(TerminalEvidence.Path(source)));
                if (item.Sources.Count > 6) Say(DisplayMsg.MoreJournalSourcesText(item.Sources.Count - 6));
                if (RecoverableTransferIntent.LocalDestination(item.Destination) is { } destination)
                    Say(DisplayMsg.JournalDestinationText(TerminalEvidence.Path(destination.Path)));
                foreach (var fill in item.FillDirectories.Take(6))
                    Say(DisplayMsg.DirectCopyFolderText(TerminalEvidence.Path(fill.Source), TerminalEvidence.Path(fill.Destination)));
                if (item.FillDirectoriesCut) Say(DisplayMsg.MoreDirectCopyFoldersRecordedCandidatesText);
                foreach (string stage in item.StagingDirectories.Take(6)) Say(DisplayMsg.StageDirectoryText(TerminalEvidence.Path(stage)));
                if (item.CopyArtifacts.Count > 0)
                    Say(DisplayMsg.NamedArtifactsText(item.CopyArtifacts.Count, _artifactIndex + 1));
                int firstArtifact = Math.Max(0, _artifactIndex - 2);
                foreach (var (offset, artifact) in item.CopyArtifacts.Skip(firstArtifact).Take(6).Index())
                {
                    int index = firstArtifact + offset;
                    SayRow(index == _artifactIndex, DisplayMsg.CreatedArtifactText(TerminalEvidence.Path(artifact.Artifact)));
                    Say(DisplayMsg.RecordedIdentityText(TerminalEvidence.OutsideText(artifact.Identity)));
                    Say(artifact.ExpectedLength is not { } length ? DisplayMsg.LegacyReceiptText
                        : OperatingSystem.IsWindows() ? DisplayMsg.ExpectedSizeAndCreationText(length, artifact.BirthStamp ?? "")
                        : DisplayMsg.ExpectedSizeAndBirthText(length, artifact.BirthStamp ?? ""));
                    Say(_artifactPresence.ElementAtOrDefault(_interruptedIndex) is not { } found || found.Length <= index ? DisplayMsg.InspectionPendingText
                        : OperatingSystem.IsWindows() && found[index] == CopyArtifactPresence.Matching ? DisplayMsg.WindowsArtifactAtInspectionText
                        : DisplayMsg.ArtifactAtInspectionText(found[index]));
                }
                if (item.CopyArtifactsCut) Say(DisplayMsg.MoreNamedCopyArtifactsRecordedJournalText);
                foreach (var copy in item.AnonymousCopies.Take(6))
                {
                    Say(DisplayMsg.UnnamedCopyText(TerminalEvidence.Path(copy.Destination)));
                    Say(DisplayMsg.RecordedIdentityText(TerminalEvidence.OutsideText(copy.Identity)));
                }
                if (item.AnonymousCopiesCut) Say(DisplayMsg.MoreUnnamedCopiesRecordedJournalText);
                foreach (var (index, directory) in item.CopyDirectories.Take(6).Index())
                {
                    Say(DisplayMsg.CreatedFolderText(TerminalEvidence.Path(directory.Path)));
                    Say(DisplayMsg.RecordedIdentityText(TerminalEvidence.OutsideText(directory.Identity)));
                    Say(_directoryPresence.ElementAtOrDefault(_interruptedIndex) is not { } found || found.Length <= index ? DisplayMsg.InspectionPendingText
                        : DisplayMsg.FolderAtInspectionText(found[index]));
                }
                if (item.CopyDirectoriesCut) Say(DisplayMsg.MoreCreatedFoldersRecordedJournalText);
                if (item.CopyReceiptsInvalid) Say(DisplayMsg.JournalRecordDamagedHasUnsupportedCopyText);
                foreach (var pending in item.CopyCleanupPending.Take(6))
                    Say(DisplayMsg.CleanupInterruptedPathText(TerminalEvidence.Path(pending.Quarantine)));
                if (item.CopyCleanupPendingCut) Say(DisplayMsg.MoreCleanupRetentionPathsRecordedJournalText);
                foreach (var step in item.OpenIntents.Take(6))
                {
                    Say(DisplayMsg.OpenStepText(TerminalEvidence.OutsideText(step.Operation), TerminalEvidence.Path(step.Path)));
                    if (step.RecoveryPath is { } recovery) Say(DisplayMsg.RetainedDestinationText(TerminalEvidence.Path(recovery)));
                }
                DrawDetails(frame, facts, 2, _height - 3);
            }
        }
        if (_cleanupOutcome is { } outcome)
        {
            // The outcome whole, wrapped above the key row, over whatever the details drew there (M-42).
            var text = Fmt.Sentences(TerminalText.Evidence(outcome),
                _cleanupRetained is { } kept ? DisplayMsg.RetainedPathText(TerminalEvidence.Path(kept)) : null, DisplayMsg.F3ShowsInFullText());
            var outcomeLines = TerminalText.WordWrap(text, Math.Max(1, _width - 1)).ToList();
            int rows = Math.Min(outcomeLines.Count, Math.Max(1, _height - 6));
            // The cut mark of every review: ".." where '…' draws wide or the screen is ASCII (M-67).
            if (outcomeLines.Count > rows) outcomeLines = [.. outcomeLines.Take(rows - 1), DisplayMsg.MarkF3ShowsInFullText(TerminalText.CutMark)];
            for (int i = 0; i < outcomeLines.Count; i++)
                frame.Put(_height - 1 - outcomeLines.Count + i, 0, TerminalText.Row(new TerminalCell(outcomeLines[i], _width)), limit: _width,
                    tone: FrameTone.Warning);
        }
        else
            frame.Put(_height - 2, 0, _interruptedMessage is not null ? TerminalText.Evidence(_interruptedMessage) : caution,
                limit: _width, tone: FrameTone.Warning);
        var keys = _interrupted.ElementAtOrDefault(_interruptedIndex) is { ArchiveTransactions.HasRecords: true } archiveJob &&
            ArchiveCleanupQualifies(archiveJob)
            ? FitKeys(_width, DisplayMsg.InterruptedArchiveCleanupKeys())
            : _interrupted.ElementAtOrDefault(_interruptedIndex)?.ArchiveTransactions.HasRecords == true
            ? FitKeys(_width, DisplayMsg.InterruptedArchiveKeys())
            // R reads the current object wherever ReadPermissionCurrent can: macOS too (L-58).
            : _interrupted.ElementAtOrDefault(_interruptedIndex)?.IsPermissions == true &&
            (OperatingSystem.IsLinux() || OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            ? FitKeys(_width, DisplayMsg.InterruptedPermissionKeys())
            : _interrupted.ElementAtOrDefault(_interruptedIndex)?.IsPermissions == true
            ? FitKeys(_width, DisplayMsg.InterruptedSourceKeys())
            : OperatingSystem.IsLinux() || OperatingSystem.IsWindows()
            ? FitKeys(_width, DisplayMsg.InterruptedCopyCleanupKeys())
            : FitKeys(_width, DisplayMsg.InterruptedCopyKeys());
        frame.Put(_height - 1, 0, keys, tone: FrameTone.Accent);
    }

    private LocalizedText DrawInterruptedArchive(TerminalFrame frame, InterruptedJob item)
    {
        var recovery = item.ArchiveTransactions;
        var details = new List<(LocalizedText Text, FrameTone Tone)>
        {
            (Fmt.Gap(DisplayMsg.ListPositionText(_interruptedIndex + 1, _interrupted.Count), TerminalText.Evidence(item.TitleText)), FrameTone.Accent),
            (Fmt.Gap(DisplayMsg.JournalLabelText, TerminalEvidence.Path(item.JournalPath)), FrameTone.Muted),
        };
        if (recovery.Problem is { } problem && problem.ToString() is { Length: > 0 })
            details.Add((Fmt.Gap(DisplayMsg.RecordProblemText, TerminalText.Evidence(problem)), FrameTone.Warning));
        details.Add((Fmt.Clauses(DisplayMsg.ArchiveTransactionsText(recovery.Transactions.Count),
            recovery.RequiresReview ? DisplayMsg.RecoveryReviewRequiredText : DisplayMsg.TransactionResolvedText), FrameTone.Warning));
        foreach (var transaction in recovery.Transactions.Take(2))
        {
            details.Add((Fmt.Gap(DisplayMsg.RecordedPhaseText, DisplayMsg.ArchivePhaseWordsText(transaction.Phase)), FrameTone.Mark));
            details.Add((Fmt.Gap(DisplayMsg.ArchivePublicNameText, TerminalEvidence.Path(transaction.ArchivePath)), FrameTone.Target));
            details.Add((Fmt.Gap(DisplayMsg.StagePrivateNameText, TerminalEvidence.Path(transaction.StagePath)), FrameTone.Warning));
            if (transaction.RetainedPath is { } retained)
                details.Add((Fmt.Gap(DisplayMsg.RetainedPreviousVersionText, TerminalEvidence.Path(retained)), FrameTone.Warning));
            if (transaction.Original is { } original)
                details.Add((Fmt.Gap(DisplayMsg.OriginalHashText, TerminalText.Code(original.Sha256)), FrameTone.Muted));
            if (transaction.Published is { } published)
                details.Add((Fmt.Gap(DisplayMsg.PublishedHashText, TerminalText.Code(published.Sha256)), FrameTone.Muted));
            foreach (var sidecar in transaction.Sidecars.Take(6))
                details.Add((Fmt.Gap(DisplayMsg.PrivateSidecarText, TerminalEvidence.Path(sidecar.Path)), FrameTone.Muted));
            if (transaction.Sidecars.Count > 6) details.Add((DisplayMsg.MorePrivateSidecarsText(transaction.Sidecars.Count - 6), FrameTone.Muted));
            foreach (string unresolved in transaction.UnresolvedArtifacts.Take(6))
                details.Add((Fmt.Gap(DisplayMsg.UnresolvedArtifactText, TerminalEvidence.Path(unresolved)), FrameTone.Warning));
        }
        if (recovery.Transactions.Count > 2) details.Add((DisplayMsg.MoreTransactionsText(recovery.Transactions.Count - 2), FrameTone.Warning));
        // C is promised only where it acts: on Linux and macOS, for a journal that qualifies (L-58).
        bool cleanable = ArchiveCleanupQualifies(item);
        details.Add((cleanable ? DisplayMsg.RecordedNamesEvidenceOnlyCOpensText()
            : OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()
                ? DisplayMsg.RecordedNamesEvidenceOnlyThisJournalText
                : DisplayMsg.RecordedNamesEvidenceOnlyNativeArchiveText,
            FrameTone.Warning));
        DrawDetails(frame, details, 2, _height - 3);
        return cleanable ? DisplayMsg.ArchiveEvidenceReadOnlyExactCleanupText
            : DisplayMsg.ArchiveEvidenceReadOnlyNothingRemovedText;
    }

    /// <summary>Whether C can open a native cleanup review for an interrupted archive job: Linux and macOS only, and only
    /// for a journal whose records qualify. The key row, the note and the key itself ask the same question.</summary>
    private static bool ArchiveCleanupQualifies(InterruptedJob job) =>
        (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && ArchiveRetainedRecoveryPolicy.Classify(job) is
            ArchiveRetainedRecoveryKind.CreationCleanup or ArchiveRetainedRecoveryKind.ExchangeCleanup or
            ArchiveRetainedRecoveryKind.DiscardUnpublished;

    private void DrawCleanupConfirm(TerminalFrame frame)
    {
        frame.Put(0, 0, _pendingCleanupReview is null ? DisplayMsg.DeleteIncompleteCopyArtifactText :
            DisplayMsg.FinishInterruptedCopyCleanupText, true, tone: FrameTone.Warning);
        if (_cleanupJob is not { } job || _cleanupReview is null && _pendingCleanupReview is null) return;
        var receipt = _cleanupReview?.Receipt ?? _pendingCleanupReview!.Receipt;
        long observedLength = _cleanupReview?.ObservedLength ?? _pendingCleanupReview!.ObservedLength;
        string ownedPath = _pendingCleanupReview?.Pending.Quarantine ?? receipt.Artifact;
        LocalizedText[] details =
        [
            DisplayMsg.CleanupJobText(TerminalText.Evidence(job.TitleText)),
            // Paths as path evidence (M-59): quoted, separators as themselves and a name's trailing spaces as code points.
            DisplayMsg.CleanupSourceText(TerminalEvidence.Path(receipt.Source)),
            DisplayMsg.CleanupDestinationText(TerminalEvidence.Path(receipt.Destination)),
            DisplayMsg.CleanupArtifactText(TerminalEvidence.Path(ownedPath)),
            // A review exists only for a copy whose length the journal gives.
            DisplayMsg.CleanupBytesText(observedLength, receipt.ExpectedLength ?? 0),
            OperatingSystem.IsWindows() ? DisplayMsg.WindowsCleanupRechecksText : DisplayMsg.CleanupRechecksText,
            DisplayMsg.CleanupKeepsOtherFilesText,
            !_cleanupBusy ? TypeWordRule(TypedWord.Delete)
                : OperatingSystem.IsWindows() ? DisplayMsg.RemovingByHandleText : DisplayMsg.RemovingThroughHeldFolderText,
        ];
        DrawDetails(frame, details, 2, _height - 4);
        if (!_cleanupBusy) PutField(frame, _height - 3, TypeWordLabel(TypedWord.Delete), FrameTone.Warning);
        if (_cleanupProblem is { } problem) frame.Put(_height - 2, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        frame.Put(_height - 1, 0, _cleanupBusy ? DisplayMsg.CleanupProgressText : FitKeys(_width, SessionMsg.KeepItKeys(WordText(TypedWord.Delete))),
            tone: FrameTone.Warning);
    }

    /// <summary>Why a page does not show a list of access rules.</summary>
    private static LocalizedText ReadStatus(PermissionReadStatus? status) =>
        status is { } known ? DisplayMsg.ReadStatusWordsText(known) : DisplayMsg.FactUnavailableText;

    private void DrawDetails(TerminalFrame frame, IEnumerable<LocalizedText> paragraphs, int start, int end) =>
        DrawDetails(frame, paragraphs.Select(text => (text, FrameTone.Default)), start, end);

    private void DrawDetails(TerminalFrame frame, IEnumerable<(LocalizedText Text, FrameTone Tone)> paragraphs, int start, int end) =>
        DrawDetails(frame, paragraphs.Select(paragraph => (paragraph.Text.ToSegments(), paragraph.Tone)), start, end);

    private void DrawDetails(TerminalFrame frame, IEnumerable<(TextSegments Text, FrameTone Tone)> paragraphs, int start, int end) =>
        DrawLines(frame, [.. paragraphs.SelectMany(paragraph =>
            TerminalText.WordWrap(paragraph.Text, Math.Max(1, _width - 1)).Select(line => (line, paragraph.Tone)))], start, end);

    /// <summary>The rows the last DrawDetails drew: a page whose detail area moves with its notes pages by them.</summary>
    private int _detailRows = 1;

    /// <summary>A scroll mark is emphasized only where nothing else sets it apart: ASCII without colour.</summary>
    private static bool MarkEmphasis => TerminalText.AsciiOnly && TerminalText.NoColor;

    private void DrawLines(TerminalFrame frame, (TerminalLine Text, FrameTone Tone)[] lines, int start, int end)
    {
        end = start + ScrollRows(end - start);
        _detailRows = Math.Max(1, end - start);
        _detailOffset = Math.Clamp(_detailOffset, 0, Math.Max(0, lines.Length - (end - start)));
        int shown = Math.Min(end - start, lines.Length - _detailOffset);
        for (int i = 0; i < shown; i++)
        {
            var (text, tone) = lines[i + _detailOffset];
            frame.Put(start + i, 0, text, tone: tone);
        }
        // The column the wrap leaves free marks lines hidden above and below, so none is hidden without a sign and no line is
        // shortened to make room (the eighteenth to twentieth reviews). A single row with lines both ways says so. In ASCII
        // without colour the mark is emphasized, so "^" or "v" stays apart from text beside it (the twenty-first review); a
        // triangle stands apart by itself, colour sets a muted mark apart, and an emphasized muted cell looks like the focus
        // bar in colour, under LANG=C too (the twenty-second and twenty-third).
        bool above = shown > 0 && _detailOffset > 0, below = shown > 0 && _detailOffset + shown < lines.Length;
        if (above && below && shown == 1) frame.Put(start, Math.Max(0, _width - 1), TerminalGlyphs.MoreBothWays, MarkEmphasis, tone: FrameTone.Muted);
        else
        {
            if (above) frame.Put(start, Math.Max(0, _width - 1), "▲", MarkEmphasis, tone: FrameTone.Muted);
            if (below) frame.Put(start + shown - 1, Math.Max(0, _width - 1), "▼", MarkEmphasis, tone: FrameTone.Muted);
        }
    }
}
