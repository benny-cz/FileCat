using System.Globalization;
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
    private int PanelHeight => Math.Max(1, _height - 6 - _panelMessageRows);

    /// <summary>The rows a long panel message took from the panel list in the last frame (0 to 2).</summary>
    private int _panelMessageRows;

    /// <summary>Rows for a panel's entries: its notices (a failed listing, or up to two issues) keep rows of their own.</summary>
    private int EntryRows(ListingModel listing) => Math.Max(1, PanelHeight - NoticeRows(listing));

    private static int NoticeRows(ListingModel listing) =>
        listing.State == ListingState.Failed ? 1 : Math.Min(2, listing.Issues.Count);
    internal int[] LastPanelFormattedRows { get; } = new int[2];

    // Terminal-owned counts must stay readable in LANG=C even when the OS culture groups with a no-break space.
    private static string UiCount(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>A count that may be unknown: empty when it is, as an interpolated null was.</summary>
    private static string UiCount(long? value) => value is { } known ? UiCount(known) : "";

    /// <summary>A count and its noun in the same style: "1 file", "1,006 files".</summary>
    private static string Many(long count, string noun) => UiCount(count) + " " + noun + (count == 1 ? "" : "s");

    /// <summary>
    /// Draw the active one-line prompt: its label, the visible part of the field and the real terminal cursor, which
    /// screen readers and the person's eyes follow. A selection is shown in the opposite video of the field's row.
    /// </summary>
    private void PutField(TerminalFrame frame, int row, string label, FrameTone tone = FrameTone.Target, TerminalTextField? field = null)
    {
        int labelWidth = Math.Min(TerminalText.Width(label), Math.Max(0, _width - 4));
        frame.Put(row, 0, TerminalText.PadCell(TerminalText.Cell(label, labelWidth), _width), true, tone: tone);
        var (runs, cursor) = (field ?? _field).Render(Math.Max(3, TerminalText.RowRoom(_width) - labelWidth));
        int x = labelWidth;
        foreach (var (text, selected) in runs)
        {
            // The frame draws the field's row as a prompt (M-37): label, typed text, and a selection in reverse.
            frame.Put(row, x, text, !selected, tone: tone, role: selected ? TerminalRole.PromptSelection : null, typed: true);
            x += TerminalText.Width(text);
        }
        frame.Cursor = (labelWidth + cursor, row);
    }

    /// <summary>
    /// A prompt whose page takes no typing in its current stage (L-50: preparing, submitting, refused): its label and text,
    /// with no cursor, so nothing invites typing that would be ignored.
    /// </summary>
    private void PutIdleField(TerminalFrame frame, int row, string label, FrameTone tone = FrameTone.Target)
    {
        int labelWidth = Math.Min(TerminalText.Width(label), Math.Max(0, _width - 4));
        frame.Put(row, 0, TerminalText.PadCell(TerminalText.Cell(label, labelWidth), _width), true, tone: tone);
        if (_field.Text.Length > 0)
            frame.Put(row, labelWidth, TerminalText.TailCell(TerminalText.FieldEvidence(_field.Text), Math.Max(1, _width - labelWidth - 1)),
                true, tone: tone);
    }

    /// <summary>
    /// A review's list of roots from <paramref name="top"/> to <paramref name="bottom"/> (L-47): every row the page has left,
    /// a position row above it ("Roots 4-9 of 12") when the list is longer, and PgUp/PgDn stepping by the rows drawn.
    /// </summary>
    private int PutRootList(TerminalFrame frame, int top, int bottom, int count, ref int offset, Func<int, (string Text, FrameTone Tone)> row)
    {
        int rows = Math.Max(1, bottom - top + 1);
        offset = Math.Clamp(offset, 0, Math.Max(0, count - rows));
        for (int i = 0; i < rows && offset + i < count; i++)
        {
            var (text, tone) = row(offset + i);
            frame.Put(top + i, 0, TerminalText.TailCell(text, _width), tone: tone);
        }
        if (count > rows)
            frame.Put(top - 1, 0, $"  Roots {UiCount(offset + 1)}-{UiCount(Math.Min(count, offset + rows))} of {UiCount(count)}" +
                "   Up/Down/PgUp/PgDn scroll", limit: _width, tone: FrameTone.Muted);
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
        var frame = new TerminalFrame(_width, _height) { KeyRowText = HostText };
        // Below 60 x 18 the panels, the viewer, Help and Quit draw down to 40 x 12 (M-46); every other page waits.
        if (!CanAccept && !(Compact && CompactPage(VisiblePage)))
        {
            // Too small is a wait: a page that grows back becomes ready again (C-01).
            NoteReadiness();
            int notice = 0;
            foreach (string line in TerminalText.WordWrap(CompactPage(VisiblePage)
                ? "Resize to at least 40 x 12 to browse, 60 x 18 for the rest." : "Resize to at least 60 x 18.", Math.Max(1, _width)))
                frame.Put(notice++, 0, line, tone: FrameTone.Warning);
            // Key capture records Esc and F10 as keys, a second Esc leaving it; the theme picker takes no F10 (L-64).
            frame.Put(notice++, 0, VisiblePage switch
            {
                Page.KeyCapture => "Esc twice Back",
                Page.ThemePicker => "Esc Back",
                _ => "Esc Back   F10 Exit",
            });
            // "Approval paused" only where there is an approval to pause (L-28).
            if (_sizeBlockedApproval)
                foreach (string line in TerminalText.WordWrap(HasApproval(VisiblePage)
                    ? "Approval paused. Only Esc and F10 act until the terminal is larger."
                    : "Enlarge the terminal to continue. Only Esc and F10 act until then.", Math.Max(1, _width)))
                    frame.Put(notice++, 0, line, tone: FrameTone.Warning);
            DrawElevatedBanner(frame);
            return frame;
        }
        _sizeBlockedApproval = false;
        NoteReadiness();
        // The rows a click chooses are the page's on screen now (L-66).
        _clickRows.Clear();
        _clickPage = VisiblePage;
        try { RenderPage(frame, VisiblePage); DrawQuestion(frame); PutWaitingQuestionsNotice(frame); PutExitPendingNotice(frame); }
        finally { ReadWantedFacts(); }
        // Ctrl+Q's first press is answered on every page, on its key row, for the three seconds it waits. As a panel
        // message the diff, viewer and facts never showed it, and the panels kept it after it ran out (the seventeenth review).
        // The key row pads itself once routed: padded here, a line its route shortens was cut first (review round 3, L7).
        if (QuitPending)
            frame.Put(_height - 1, 0, FitKeys(_width,
                "Press Ctrl+Q again within 3 seconds to quit (F10 quits at once).",
                "Ctrl+Q again within 3 seconds quits; F10 quits at once."), tone: FrameTone.Warning);
        DrawElevatedBanner(frame);
        return frame;
    }

    private void DrawElevatedBanner(TerminalFrame frame)
    {
        if (!_elevatedReadOnly) return;
        string banner = _width < 32 ? OperatingSystem.IsWindows() ? "ADMIN" : "ROOT" : ElevatedBanner;
        frame.Put(0, Math.Max(0, _width - TerminalText.Width(banner)), banner, role: TerminalRole.Warning);
        string? keys = VisiblePage switch
        {
            Page.Panels => "F3 View  Alt+F3 Hex  Enter Folder  Backspace Parent  Tab Panel  F1 Help  F10 Exit",
            Page.Viewer => "Arrows Move  / Search  Tab Text/Hex  F1 Help  Esc Back  F10 Exit",
            Page.Help when !_helpSearching => "Arrows Read  / Search  Esc Back  F10 Exit",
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
    internal string StatusForTests => _status;

    /// <summary>For tests: words added to the status as a notice that lands after it is (H-17).</summary>
    internal void AppendStatusForTests(string text) => AppendStatus(text);

    /// <summary>For tests: the text of the active one-line field, shown or not.</summary>
    internal string FieldTextForTests => FieldText;

    /// <summary>The page shown under its overlays, for tests: the stack from the bottom.</summary>
    internal string PageStackForTests => string.Join(" > ", _entries.Select(entry => entry.Page.ToString()));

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
                PutField(frame, _height - 2, "Filter > ");
                frame.Put(_height - 1, 0, TerminalText.PadCell(FitKeys(_width,
                    "Enter Apply filter   Up/Down History   Ctrl+U Clear text   Esc Cancel",
                    "Enter Apply  Up/Down History  Ctrl+U Clear  Esc Cancel"), _width));
                break;
            case Page.MarkMask:
                DrawPanels(frame);
                PutField(frame, _height - 2, _markMaskSelect ? "Mark files > " : "Unmark files > ");
                string verb = _markMaskSelect ? "Mark" : "Unmark";
                frame.Put(_height - 1, 0, TerminalText.PadCell(FitKeys(_width,
                    "Enter " + verb + " the files this mask matches (*.txt;*.md, /regex/)   Up/Down History   Esc Cancel",
                    "Enter " + verb + " matches (*.txt;*.md, /regex/)   Up/Down History   Esc Cancel",
                    "Enter " + verb + " matches (*.txt;*.md, /regex/)   Esc Cancel"), _width), tone: FrameTone.Accent);
                break;
            case Page.PanelFind:
                DrawPanels(frame);
                PutField(frame, _height - 2, "Find name > ");
                // The focus jumps as the name is typed (M-48): Enter keeps it there, Esc puts it back.
                frame.Put(_height - 1, 0, TerminalText.PadCell(_panelFindProblem is { } problem
                        ? FitKeys(_width, problem + "   Esc Back", "No match   Esc Back")
                        : FitKeys(_width, "Enter Stay here   Ctrl+U Clear   Esc Back to where it was", "Enter Stay  Ctrl+U Clear  Esc Back"), _width),
                    tone: _panelFindProblem is null ? FrameTone.Accent : FrameTone.Warning);
                break;
            case Page.Location:
                DrawPanels(frame);
                PutField(frame, _height - 2, "Location > ");
                DrawCompletion(frame, Math.Max(3, _height - 12), _height - 3);
                frame.Put(_height - 1, 0, TerminalText.PadCell(FitKeys(_width,
                    "Enter Open   Tab Complete   Up/Down History   Ctrl+U Clear   Esc Back" +
                    (_width >= 140 ? "   Local path, reg: or sftp://, sftp+agent://, ftpes://, ftps://, ftp://" : ""),
                    "Enter Open  Tab Complete  Up/Down History  Ctrl+U Clear  Esc Back",
                    "Enter Open  Tab Complete  Up/Down History  Esc Back"), _width), tone: FrameTone.Accent);
                break;
            case Page.Sort: DrawSort(frame); break;
            case Page.CreateItem: DrawCreateItem(frame); break;
            case Page.MtpCreateReview: DrawMtpCreateReview(frame); break;
            case Page.MtpUploadReview: DrawMtpUploadReview(frame); break;
            case Page.MtpRenameReview: DrawMtpRenameReview(frame); break;
            case Page.MtpDeleteReview: DrawMtpDeleteReview(frame); break;
            case Page.Capturing:
                frame.Put(0, 0, "=^.^=  Preparing marked selection", true, tone: FrameTone.Accent);
                frame.Put(2, 0, $"Frozen marks {UiCount(_captureCount)}; ordering roots off the terminal loop.");
                frame.Put(4, 0, (_deleteCapture ? "Deletion" : "Copy") + " review opens when the captured listing revision is ready.", tone: FrameTone.Target);
                frame.Put(_height - 1, 0, "Start and Queue unavailable   Esc Cancel", tone: FrameTone.Warning);
                break;
            case Page.Review: DrawReview(frame); break;
            case Page.DeleteReview: DrawDeleteReview(frame); break;
            case Page.UndoReview: DrawUndoReview(frame); break;
            case Page.KeyCapture: DrawKeyCapture(frame); break;
            case Page.ThemePicker: DrawThemePicker(frame); break;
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
                PutField(frame, _height - 2, (_viewer?.Hex == true ? "Find hex" : "Find text") + (_viewerPromptBackward ? " backward > " : " > "));
                // The search runs from the top line, forward after / and backward after ? (M-35); n repeats it, N the other
                // way (the third review named the next and previous match here).
                string way = _viewerPromptBackward ? "backward" : "forward";
                string again = _viewerPromptBackward ? "n previous  N next" : "n next  N previous";
                frame.Put(_height - 1, 0, TerminalText.PadCell(FitKeys(_width,
                    $"Enter Find {way} from the top line, then {again}   Ctrl+U Clear   Esc Back",
                    $"Enter Find {way}, then {again}   Esc Back", "Enter Find  n/N Hits  Esc"), _width),
                    tone: FrameTone.Accent);
                break;
            }
            case Page.ViewerGoTo:
                DrawViewer(frame);
                PutField(frame, _height - 2, _viewer?.Hex == true ? "Go to byte > " : "Go to line / @byte / 0xhex > ");
                frame.Put(_height - 1, 0, TerminalText.PadCell("Enter Go   Ctrl+U Clear   Esc Back", _width),
                    tone: FrameTone.Accent);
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
                frame.Put(0, 0, "Quit FileCat", true, tone: FrameTone.Accent);
                // Every piece of work that keeps FileCat open, one to a row and wrapped, from the list HasActiveWork reads (M-60).
                int line = 2;
                // After W, Quit says that FileCat already waits to quit, and Enter is the way back (L-61).
                if (_exitWhenIdle)
                    frame.Put(1, 0, FitKeys(_width, "FileCat quits once this work is done. Enter keeps it open.",
                        "Quits once this work is done; Enter keeps it open."), limit: _width, tone: FrameTone.Warning);
                foreach (var (text, yours) in QuitReasons(CurrentWork()))
                    foreach (string row in TerminalText.WordWrap(text, _width - 1))
                        if (line < _height - 2) frame.Put(line++, 0, row, limit: _width, tone: yours ? FrameTone.Warning : FrameTone.Default);
                foreach (var job in _jobs.Jobs.Where(job => !job.State.IsFinished()).Take(Math.Max(0, _height - 2 - line)))
                    frame.Put(line++, 2, $"{job.ShortId}  {job.State.Describe()}  {TerminalText.Evidence(job.Title)}", limit: _width - 2);
                frame.Put(_height - 1, 0, _exitWhenIdle
                    ? FitKeys(_width,
                        "Enter Stay open    C Cancel jobs and drain    F12 Operations    Esc Back",
                        "Enter Stay open  C Cancel/drain  F12 Ops  Esc Back")
                    : FitKeys(_width,
                        "Enter Stay    W Exit when idle    C Cancel jobs and drain    F12 Operations    Esc Stay",
                        "Enter Stay  W Exit idle  C Cancel/drain  F12 Ops  Esc Stay"));
                break;
            }
        }
    }

    private void DrawPanels(TerminalFrame frame)
    {
        // A message first; else the server questions waiting for the person (H-18); else the focused item.
        string context = _status.Length > 0 ? StatusShown : TerminalText.Evidence(WaitingQuestionsNote() ?? "");
        bool failed = false, message = context.Length > 0;
        if (Active.Location is { Scheme: Schemes.Mtp } && !Active.IsRefreshing &&
            Active.Issues.Count > 0 &&
            _status == "Reading the device listing again; no files are changed.")
        {
            failed = message = true;
            context = "Refresh failed; prior device rows remain. R retries after reconnect.";
        }
        if (context.Length == 0 && Active.State == ListingState.Failed)
        {
            failed = message = true;
            context = "Cannot list this folder: " + TerminalText.Evidence(ShortListingError(Active.Error));
        }
        // A deeper search says how far it is, as the provider reports it, and how to stop it.
        if (context.Length == 0 && ReferenceEquals(_recoverySearchListing, Active) &&
            (Active.State == ListingState.Loading || Active.IsRefreshing))
            context = TerminalText.Evidence(Active.LoadingProgress ?? "Searching the image read-only" + TerminalGlyphs.Ellipsis) + "  Esc stops";
        if (context.Length == 0 && Active.IsRefreshing)
            context = "Refreshing this folder… F5 waits for the listing to settle.";
        if (context.Length == 0 && Active.TryGetFocused(out var focused))
            context = focused.Tag is ResultTag result
                ? (ResultReferenceChanged(focused, result) ? "Changed reference: " : "Original: ") +
                    TerminalText.PathEvidence(Path.Join(_providers.For(result.Parent).GetDisplayPath(result.Parent), focused.Name))
                : focused.Kind == EntryKind.Parent && _paths is PrototypePaths &&
                (Active.Location?.Path == _paths.Left || Active.Location?.Path == _paths.Right)
                ? "Top of the fixture" : FocusedSummary(focused);
        // A message wider than its row takes up to two more rows, from the bottom of the panel list, until a key moves the
        // focus; the marks row moves up with it and stays. 226 messages had been cut at 60 columns, among them what to do
        // next. Text beyond three rows ends in a cut sign.
        // The detail line names the focused item readably (M-66): its last cell stays free where wide ambiguous characters
        // need it.
        int room = TerminalText.RowRoom(_width);
        List<string> lines = message && TerminalText.Width(context) > room
            ? TerminalText.WordWrap(context, Math.Max(1, room - 1)).ToList() : [context];
        if (lines.Count > 3) lines = [lines[0], lines[1], string.Join(" ", lines.Skip(2))];
        _panelMessageRows = lines.Count - 1;
        int marksRow = _height - 3 - _panelMessageRows;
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
        int waiting = _jobs.Jobs.Count(job => job.State == JobState.AwaitingDecision);
        bool focusedRegistryValue = Active.Location is { Scheme: Schemes.Registry } && Active.MarkedCount == 0 &&
            Active.TryGetFocused(out var registryFocus) && registryFocus.Kind == EntryKind.RegistryValue;
        bool focusedRegistryKey = Active.Location is { Scheme: Schemes.Registry } && Active.MarkedCount == 0 &&
            Active.TryGetFocused(out registryFocus) && registryFocus.Kind == EntryKind.RegistryKey &&
            !registryFocus.Has(EntryFlags.Link | EntryFlags.Unavailable);
        int HiddenMarks(int side)
        {
            var listing = _panels[side];
            return listing.Filter is null || listing.MarkedCount == 0 ? 0 : listing.GetMarkStats().HiddenByFilter;
        }
        int leftHidden = HiddenMarks(0), rightHidden = HiddenMarks(1);
        string Marks(int side)
        {
            var listing = _panels[side];
            int hidden = side == 0 ? leftHidden : rightHidden;
            // The marked files' bytes and the counted folders', and how many marked folders are not counted (M-34).
            return $"{(side == 0 ? "Left" : "Right")} {UiCount(listing.MarkedCount)} marked" + MarkedTotal(listing, compact: false) +
                (hidden > 0 ? $" ({UiCount(hidden)} hidden by filter)" : "");
        }
        string ShortMarks(int side)
        {
            var listing = _panels[side];
            int hidden = side == 0 ? leftHidden : rightHidden;
            return $"{(side == 0 ? "L" : "R")}:{UiCount(listing.MarkedCount)}" + MarkedTotal(listing, compact: true) +
                (hidden > 0 ? $"({UiCount(hidden)}h)" : "");
        }
        // After Quit's W, the marks row says FileCat waits to quit, where no message replaces it (L-61).
        string exiting = _exitWhenIdle ? "   " + ExitPendingNotice : "";
        if (_width < 80 || _height < 24)
        {
            // One panel is shown: say first where F5 and F6 go, then the marks and pending decisions.
            string target = $"TARGET {(_active == 0 ? "R" : "L")} ";
            int summaryWidth = _width - TerminalText.Width(target) - 3 - 8;
            string full = Marks(0) + "   " + Marks(1) + (waiting > 0 ? $"   {UiCount(waiting)} decision pending F12" : "") + exiting;
            string shortSummary = ShortMarks(0) + "  " + ShortMarks(1) + (waiting > 0 ? $"  {UiCount(waiting)} pending F12" : "") +
                (_exitWhenIdle ? "  " + ExitPendingNotice : "");
            string tiny = $"L{_panels[0].MarkedCount:D} R{_panels[1].MarkedCount:D}" +
                (waiting > 0 ? $" !{waiting:D}F12" : "") + (_exitWhenIdle ? " [quit:F10]" : "");
            // The active panel's free space (L-32) joins the full summary where it fits.
            string free = PanelSpace(_active) is { } activeSpace ? "   Free " + ShortBytes(activeSpace.AvailableBytes) : "";
            string summary = TerminalText.Width(full + free) <= summaryWidth ? full + free :
                TerminalText.Width(full) <= summaryWidth ? full :
                TerminalText.Width(shortSummary) <= summaryWidth ? shortSummary : tiny;
            int pathWidth = Math.Max(8, _width - TerminalText.Width(target) - 3 - TerminalText.Width(summary));
            frame.Put(marksRow, 0, target + TerminalText.TailCell(ShownPath(Target), pathWidth) +
                "   " + summary, limit: _width, tone: FrameTone.Mark);
            // The TARGET path keeps the path role; the marks keep the mark color (M-37).
            frame.Put(marksRow, TerminalText.Width(target), TerminalText.TailCell(ShownPath(Target), pathWidth), limit: _width,
                role: TerminalRole.Path);
        }
        else
        {
            // The free space of the panels' volumes (L-32) shows where the row has room for it: free of total, then free
            // alone. The history counts show only when there is history to go back or forward to, and give way first
            // (L-36); the marks and the pending decisions keep their places.
            string marks = Marks(0) + "   " + Marks(1);
            int back = _back[_active].Count, forward = _forward[_active].Count;
            string history = (back > 0 ? $"   Back {UiCount(back)}" : "") +
                (forward > 0 ? (back > 0 ? "  " : "   ") + $"Forward {UiCount(forward)}" : "");
            string pending = (waiting > 0 ? $"   {UiCount(waiting)} decision pending F12" : "") + exiting;
            string row = marks + PanelSpaceText(withTotal: true) + history + pending;
            if (TerminalText.Width(row) > _width) row = marks + PanelSpaceText(withTotal: true) + pending;
            if (TerminalText.Width(row) > _width) row = marks + PanelSpaceText(withTotal: false) + pending;
            if (TerminalText.Width(row) > _width) row = marks + pending;
            frame.Put(marksRow, 0, row, tone: FrameTone.Mark);
        }
        // The message row, and the rows above it that a long message takes from the panel list.
        for (int i = 0; i < lines.Count; i++)
            frame.Put(marksRow + 1 + i, 0, lines.Count == 1 ? lines[i] : TerminalText.PadCell(lines[i], room), limit: room,
                tone: failed ? FrameTone.Warning : FrameTone.Default,
                role: failed ? i == 0 ? TerminalRole.Error : TerminalRole.ErrorContinued : null);
        // A compact terminal browses only (M-46): its key row names the keys that act there.
        frame.Put(_height - 1, 0, Compact
            ? FitKeys(_width,
                "Enter Open  Bksp Up  F3 View  Tab Panel  F1 Help  F10 Quit",
                "Enter Open  Bksp Up  F3 View  Tab Panel  F10 Quit",
                "Enter Open  Bksp Up  F3 View  F10 Quit",
                // Where F10's route is longer (GNOME's "Ctrl+Q twice"), the way out still fits at 40 columns (L7).
                "Enter Open  Bksp Up  F10 Quit")
            : CanMtpUploadTarget && Active.Location is { IsFileSystem: true }
            ? FitKeys(_width, "F1 Help F3 View F5 Copy to device F6 No move Tab Switch F12 Ops F10 Quit",
                "F5 Copy to device  F6 No move  Tab Switch F10 Quit")
            : Target.Location is { Scheme: Schemes.Mtp } &&
            Active.Location is not { Scheme: Schemes.Mtp or Schemes.Registry }
            ? FitKeys(_width, "F1 Help F3 View  TARGET device rejects writes  Tab Switch  F10 Quit",
                "TARGET device rejects writes  Tab Switch  F10 Quit")
            : Active.Location is { Scheme: Schemes.Recovery }
            ? RecoveryPanelFooter()
            : Active.Location is { Scheme: Schemes.Mtp }
            ? MtpPanelFooter()
            : Active.Location is { Scheme: Schemes.Registry }
            ? RegistryHkcuWritable(Active.Location)
                ? focusedRegistryValue
                    ? RegistryHkcuWritable(Target.Location)
                        ? FitKeys(_width, "F1 Help F2 Rename F4 Edit F5 Copy F8 Delete C Menu F12 Ops F10 Quit",
                            "HKCU F2 Rename F4 Edit F5 Copy F8 Delete F10")
                        : FitKeys(_width, "F1 Help F2 Rename F4 Edit F8 Delete C Menu F12 Ops F10 Quit",
                            "HKCU F2 Rename F4 Edit F8 Delete F10")
                    : focusedRegistryKey
                    ? RegistryHkcuWritable(Target.Location)
                        ? FitKeys(_width, "F1 Help Enter Open F2 Rename F5 Copy F8 Delete C Menu F10 Quit",
                            "HKCU Enter Open F2 Rename F5 Copy F8 Delete F10")
                        : FitKeys(_width, "F1 Help Enter Open F2 Rename F8 Delete F7 New key C Menu F10 Quit",
                            "HKCU Enter Open F2 Rename F8 Delete F10")
                    : FitKeys(_width, "F1 Help Enter Preview F7 New HKCU key T New value C Menu F12 Ops F10 Quit",
                        "Registry HKCU F7 New key T Value F10")
                : (focusedRegistryValue || focusedRegistryKey) && RegistryHkcuWritable(Target.Location)
                ? FitKeys(_width, "F1 Help F5 Copy to HKCU TARGET C Menu F12 Ops F10 Quit",
                    "Registry F5 Copy to HKCU TARGET F10")
                : FitKeys(_width, "F1 Help Enter Key/Value  Ctrl+L Registry path  C Menu  F12 Ops  F10 Quit",
                    "Registry READ ONLY  Enter Key/Value  Ctrl+L Path  F10")
            : Active.Location is { } activeArchive && _archives?.IsStandaloneTarget(activeArchive) == true
            ? FitKeys(_width,
                "F1 Help F3 View F4 Edit F5 Extract E Edits F12 Ops F10 Quit",
                "F1 Help F3 View F5 Extract F12 Ops F10 Quit")
            : InArchive(Active)
            ? FitKeys(_width,
                "F1 Help F2 Name F3 View F4 Edit F5 Extract F7 Dir F8 Remove E Edits F12 Ops F10 Quit",
                "F1 Help F2 Name F3 View F5 Extract F7 Dir F8 Remove F12 Ops F10 Quit",
                "F1 Help F2 Name F5 Extract F8 Remove F10 Quit")
            : Target.Location is { Scheme: Schemes.Registry }
            ? FitKeys(_width, "F1 Help C Menu F3 View F4 Edit  TARGET Registry rejects files  Tab Switch  F10 Quit",
                "F1 Help  TARGET Registry rejects files  Tab Switch  F10 Quit")
            : Target.Location is { } targetArchive && _archives?.IsStandaloneTarget(targetArchive) == true
            ? FitKeys(_width,
                "F1 Help F3 View F4 Edit F5 Replace F8 " + TerminalText.BinKey + " F12 Ops F10 Quit",
                "F1 Help F5 Replace F12 Ops F10 Quit")
            : ResultSetProvider.IsResultSet(Active.Location) ? FitKeys(_width,
                "F1 Help F3 View F5 Copy F6 Move F8 Remove refs W Sets F12 Ops F10 Quit",
                "F1 Help F5 Copy F6 Move F8 Remove refs F12 Ops F10 Quit")
            : InArchive(Target) ? FitKeys(_width,
                "F1 Help F3 View F4 Edit F5 Add F6 Move F7 Dir F8 " + TerminalText.BinKey + " F12 Ops F10 Quit",
                "F1 Help F5 Add F6 Move F8 " + TerminalText.BinKey + " F12 Ops F10 Quit",
                "F1 Help F5 Add F8 " + TerminalText.BinKey + " F10 Quit")
            : FitKeys(_width,
                "F1 Help C Menu F3 View X Hex F4 Edit F5 Copy F6 Move F7 Dir F8 " + TerminalText.BinKey + " W Sets F12 Ops F10 Quit",
                "F1 Help F3 View C Menu F4 Edit F5 Copy F6 Move F8 " + TerminalText.BinKey + " F12 Ops F10 Quit",
                "F1 Help Tab Switch F5 Copy F6 Move F8 " + TerminalText.BinKey + " E Edits F10 Quit",
                "F1 Help Tab Switch F5 Copy F6 Move F8 " + TerminalText.BinKey + " F10 Quit"), tone: FrameTone.Accent);
    }

    private void DrawCreateItem(TerminalFrame frame)
    {
        string kind = _createKind == JobKind.CreateDirectory ? "FOLDER" : "EMPTY FILE";
        frame.Put(0, 0, "=^.^=  CREATE / EXACT " + kind, true, tone: FrameTone.Accent);
        frame.Put(2, 0, "Parent " + TerminalText.PathEvidence(_createParent?.Path ?? ""), tone: FrameTone.Target);
        frame.Put(3, 0, FitKeys(_width, "Name is one literal Unix path component. Spaces and backslashes are kept.",
                "One literal Unix name; spaces and backslashes are kept."), tone: FrameTone.Muted);
        PutField(frame, 5, "> ");
        string? validation = PathUtil.ValidateNewName(FieldText) ?? TerminalText.ControlNameProblem(FieldText);
        if (validation is null && System.Text.Encoding.UTF8.GetByteCount(FieldText) > 255)
            validation = "This reviewed name is limited to 255 UTF-8 bytes.";
        if (FieldText.Length > 0 && _createParent is { } parent && validation is null)
        {
            frame.Put(7, 0, "Create " + TerminalText.PathEvidence(Path.Join(parent.Path, FieldText)), tone: FrameTone.Success);
            if (TerminalText.NeedsScalarEvidence(FieldText))
                frame.Put(8, 0, "Name scalars " + TerminalText.ScalarEvidence(FieldText), tone: FrameTone.Muted);
        }
        string message = _createProblem ?? validation ?? (_createEvidence is null
            ? "Checking the parent directory's identity and mount…"
            : FitKeys(_width, "Ready. The job rechecks this parent and creates without replacing an item.",
                "Ready. The job rechecks the parent; nothing is replaced."));
        frame.Put(_height - 3, 0, TerminalText.Evidence(message), tone: _createProblem is not null || validation is not null
            ? FrameTone.Warning : FrameTone.Muted);
        frame.Put(_height - 2, 0, FitKeys(_width, "An interrupted create is evidence for review; no automatic cleanup runs.",
                "Interrupted creates stay as evidence; no automatic cleanup."), tone: FrameTone.Warning);
        frame.Put(_height - 1, 0, _createEvidence is not null && validation is null && CanAccept
            ? FitKeys(_width,
                "Enter Create " + kind.ToLowerInvariant() + "   Ctrl+U Clear   Esc Cancel",
                "Enter Create " + kind.ToLowerInvariant() + "  Esc Cancel")
            : "Create unavailable   Ctrl+U Clear   Esc Cancel", tone: FrameTone.Accent);
    }

    private void DrawSort(TerminalFrame frame)
    {
        string side = _active == 0 ? "Left" : "Right";
        string field = Active.Sort.Field switch
        {
            SortField.Name => "Name", SortField.Extension => "Extension", SortField.Modified => "Time",
            SortField.Size => "Size", _ => "Provider order",
        };
        string direction = Active.Sort.Field == SortField.None ? "" :
            Active.Sort.Descending ? " / descending" : " / ascending";
        frame.Put(0, 0, "=^.^=  ORDER / ACTIVE PANEL", true, tone: FrameTone.Accent);
        frame.Put(2, 0, $"{side} panel: {field}{direction}", tone: FrameTone.Target);
        frame.Put(4, 0, "N  Name              E  Extension", tone: FrameTone.Default);
        frame.Put(5, 0, "T  Modified time     S  Size", tone: FrameTone.Default);
        frame.Put(6, 0, "U  Provider order    R  Reverse current order", tone: FrameTone.Default);
        const string again = "Repeated field reverses its direction.", start = "Time and size start newest/largest first.";
        if (TerminalText.Width(again + " " + start) <= _width) frame.Put(8, 0, again + " " + start, tone: FrameTone.Muted);
        else
        {
            frame.Put(8, 0, again, tone: FrameTone.Muted);
            frame.Put(9, 0, start, tone: FrameTone.Muted);
        }
        frame.Put(10, 0, FitKeys(_width, "Order changes this panel only. Marks and files stay where they are.",
                "Order changes this panel only; marks and files stay."),
            tone: FrameTone.Mark);
        frame.Put(_height - 1, 0, "N/E/T/S/U Select   R Reverse   Esc Keep", tone: FrameTone.Accent);
    }

    /// <summary>
    /// What Replace does to the previous file, as the platform does it (H-10): on Windows the reviewed replace deletes it
    /// once the incoming file is in place; elsewhere it is kept in the Trash or beside the target.
    /// </summary>
    internal static string ReplaceHelpText(bool windows) => windows
        ? "On Windows, Replace deletes the previous file once the incoming one is in place: nothing goes to the Recycle Bin, " +
          "and Undo cannot restore its bytes. The Sync review, a server download's review and the Decision page say so, " +
          "and ask for replace typed where every later conflict would be replaced too."
        : "Replace keeps the previous file in the Trash, or beside it as a hidden .filecat-replaced-….bak where none can take it.";

    private void DrawHelp(TerminalFrame frame)
    {
        frame.Put(0, 0, "=^.^=  FILECAT / KEY ATLAS", true, tone: FrameTone.Accent);
        if (_elevatedReadOnly)
        {
            frame.Put(1, 0, "Elevated: read only; no profile or recovery state.", tone: FrameTone.Warning);
            frame.Put(2, 0, "Browse folders; F3 views files. No changes or programs.", tone: FrameTone.Warning);
            frame.Put(3, 0, "F10 exits. The topics below describe ordinary sessions.", tone: FrameTone.Muted);
        }
        else if (HelpReadabilityEnabled)
        {
            frame.Put(1, 0, "1 Panels   2 Copy and move   3 Viewer", tone: FrameTone.Target);
            frame.Put(2, 0, "4 Inspect files   5 Operations and recovery", tone: FrameTone.Target);
            frame.Put(3, 0, "Left/Right More topics   / Search all Help", tone: FrameTone.Muted);
        }
        else
        {
            frame.Put(1, 0, "  /\\_/\\    Two panels. One reviewed action at a time.", tone: FrameTone.Target);
            frame.Put(2, 0, " ( o.o )   ACTIVE reads here; TARGET receives the copy.", tone: FrameTone.Muted);
            frame.Put(3, 0, "  > ^ <    Text labels still work without color.", tone: FrameTone.Mark);
        }

        var (lines, sections, paragraphOffsets) = ComposeHelp(_width);
        int bodyHeight = Math.Max(1, _height - 6);
        int lastTop = Math.Max(0, lines.Count - bodyHeight);
        _helpSections = sections.Select(section => (Offset: Math.Min(section.Offset, lastTop), section.Heading))
            .GroupBy(section => section.Offset).Select(group => group.Last()).ToArray();
        _helpParagraphs = [.. paragraphOffsets];
        // Help opens at the section about the page it covers (M-49).
        if (_helpOpenAt is { } openAt)
        {
            _helpOpenAt = null;
            if (sections.FirstOrDefault(section => section.Heading == openAt) is { Heading: not null } section) _helpOffset = section.Offset;
        }
        _helpOffset = Math.Clamp(_helpOffset, 0, lastTop);
        frame.Focus = (0, 4); // The reading position, where screen readers follow it (M-65).
        for (int i = 0; i < bodyHeight && i + _helpOffset < lines.Count; i++)
        {
            var (line, tone) = lines[i + _helpOffset];
            frame.Put(4 + i, 0, line, i + _helpOffset == _helpFoundLine, tone: tone);
        }
        string sectionName = _helpSections.LastOrDefault(section => section.Offset <= _helpOffset).Heading ?? "PANELS";
        // Help's message is evidence already: the pattern in it is escaped where it is made (H-17).
        frame.Put(_height - 2, 0, _helpMessage is { } message ? message :
            $"Key atlas {UiCount(Math.Min(lines.Count, _helpOffset + 1))}-{UiCount(Math.Min(lines.Count, _helpOffset + bodyHeight))} / {UiCount(lines.Count)}  [{sectionName}]",
            limit: _width, tone: FrameTone.Muted);
        // ? finds backward, as / finds forward (M-47).
        if (_helpSearching)
            PutField(frame, _height - 1, _helpPromptBackward ? "Find backward in Help > " : "Find in Help > ", field: _helpField);
        else frame.Put(_height - 1, 0, FitKeys(_width,
            "Left/Right Sections  Up/Down Rows  PgUp/Dn Pages  / Find  ? Backward  n/N Matches  K Keys  T Theme  Esc Back",
            "Left/Right Sections  PgUp/Dn Pages  /? Find  n/N  K Keys  T Theme  Esc Back",
            "Left/Right Sections  /? Find  K Keys  T Theme  Esc Back",
            "Left/Right Sections  /? Find  K Keys  Esc Back"), tone: FrameTone.Accent);
    }

    /// <summary>
    /// A Help section's key table (M-49): one row a key, the keys in one column, so a section starts with what to press.
    /// The key and its action are parted by <see cref="HelpKeyMark"/>, which <see cref="ComposeHelp"/> lays out at its width.
    /// </summary>
    private static IEnumerable<(string Text, FrameTone Tone)> HelpTable(params (string Key, string Action)[] rows) =>
        rows.Select(row => ("  " + row.Key + HelpKeyMark + row.Action, FrameTone.Target));

    /// <summary>The cells of a Help key table's key column.</summary>
    private const int HelpKeyColumn = 15;

    /// <summary>Where a key table's row parts its key from its action; never in Help's own words.</summary>
    private const char HelpKeyMark = '\t';

    /// <summary>
    /// A key table's row at a width: the key in a column of 15 cells (a longer key, a remapped gesture or
    /// "Enter/Backspace", keeps a space before its action), and the action wrapped under itself, never at column 0.
    /// </summary>
    private static List<string> HelpKeyRow(string row, int width)
    {
        int mark = row.IndexOf(HelpKeyMark);
        string key = row[..mark], action = row[(mark + 1)..];
        int indent = Math.Max(2 + HelpKeyColumn, TerminalText.Width(key) + 1);
        var wrapped = TerminalText.WordWrap(action, Math.Max(10, width - indent)).ToList();
        var lines = new List<string> { key + new string(' ', indent - TerminalText.Width(key)) + (wrapped.Count > 0 ? wrapped[0] : "") };
        lines.AddRange(wrapped.Skip(1).Select(line => new string(' ', indent) + line));
        return lines;
    }

    /// <summary>The key atlas at a width: its lines, where each section starts, and where each paragraph starts with its text.</summary>
    private (List<(string Text, FrameTone Tone)> Lines, List<(int Offset, string Heading)> Sections,
        List<(int Offset, string Text)> Paragraphs) ComposeHelp(int width)
    {
        string copy = _keymap.GetGestureText(CommandIds.Copy) ?? "F5";
        string move = _keymap.GetGestureText(CommandIds.Move) ?? "F6";
        string view = _keymap.GetGestureText(CommandIds.View) ?? "F3";
        string help = _keymap.GetGestureText(CommandIds.Help) ?? "F1";
        string find = _keymap.GetGestureText(CommandIds.FindFiles) ?? "Alt+F7";
        string compare = _keymap.GetGestureText(CommandIds.CompareDirectories) ?? "Ctrl+F10";
        string delete = _keymap.GetGestureText(CommandIds.Delete) ?? "F8";
        string deletePermanent = _keymap.GetGestureText(CommandIds.DeletePermanent) ?? "Shift+F8";
        string copyPath = _keymap.GetGestureText(CommandIds.CopyPaths) ?? "C, Copy the path";
        string copyName = _keymap.GetGestureText(CommandIds.CopyNames) ?? "C, Copy the name";
        (string Text, FrameTone Tone)[] paragraphs =
        [
            ("PANELS", FrameTone.Accent),
            .. HelpTable(("Tab", HelpReadabilityEnabled ? "switch which panel you use" : "swaps ACTIVE and TARGET"),
                ("Enter", "opens a folder or follows a link"),
                ("Backspace", "goes to the parent folder"), ("Space/Insert", "marks a row; U unmarks both panels"),
                // In vi mode / is the name search and the filter is in the palette (M-47).
                _viKeys ? ("/ or S", "jumps to a name as you type it") : ("S", "jumps to a name as you type it"),
                _viKeys ? ("C or :", "Actions: the filter, Checksums and more") : ("/", "filters the panel"),
                ("?", "opens this Help, as F1 does"), ("Ctrl+L", "opens a location"),
                ("Alt+T", "switches full, long and brief listings"), ("Ctrl+Space", "counts folder sizes"),
                ("Ctrl+T/Ctrl+W", "opens or closes a tab"), ("'", "opens the hotlist of bookmarked folders"),
                ("~", "goes to your home folder"), ("Alt+.", "shows or hides hidden files")),
            ("Tab swaps ACTIVE and TARGET. Enter opens a directory, follows a link to its real folder, and the parent row goes back.", FrameTone.Default),
            ("Ctrl+T opens this folder in a new tab; Ctrl+Up opens the focused folder. Ctrl+W closes a tab, keeping one per panel.", FrameTone.Default),
            ("Ctrl+Tab and Ctrl+Shift+Tab cycle this panel's tabs. Each tab keeps its own location, marks, sort and history.", FrameTone.Default),
            ("Plain . and , switch to the next and previous tab when SSH or tmux does not relay modified Tab keys.", FrameTone.Default),
            ("' opens the hotlist of bookmarked local folders (" + (_viKeys ? "with vi keys Ctrl+D is half a page" :
                "the Bookmarks command, Ctrl+D, too where it arrives") + "): Enter or 1-9 goes there in the ACTIVE panel, A adds the ACTIVE folder, D removes one. It is kept in terminal-bookmarks.json in the settings folder. Alt+. hides or shows hidden files and folders (dot names on Unix, Hidden and System items on Windows) in every panel and tab.", FrameTone.Default),
            ("Backspace or Ctrl+PgUp opens Parent. Alt+Left/Right goes Back/Forward in this panel; [ and ] are plain-key alternatives.", FrameTone.Default),
            ("Arrows, PgUp/PgDn, Home/End move focus. Space or Insert marks a row. Ctrl+A marks visible rows; U unmarks both panels.", FrameTone.Default),
            ("Names end with ls -F marks: / folder, @ link, | FIFO, = socket, * executable. Wide panels add size and time; the focused line shows mode, owner and a link's target.", FrameTone.Default),
            ("Mouse: click a file row to focus and select its panel, right-click (or Shift+click) toggles its mark, a double click opens it, and the wheel scrolls three rows (three lines in the viewer). The mouse's Back and Forward buttons do what Alt+Left and Alt+Right do, where the terminal reports them (Windows Terminal does not). In Operations and a job's details, Find results, disk usage, the hotlist, the Actions menu and retained edits a click chooses a row and a double click opens it; the wheel also moves through Help and file diff. Reviews and approvals take keys only.", FrameTone.Default),
            ("/ filters the active panel (txt means *txt*); the header shows the mask and how many names it shows. S jumps to the first name that starts with (or else contains) what you type; Enter keeps that row, Esc returns, and N/P repeat forward/back. Ctrl+L opens a local path or typed provider address.", FrameTone.Default),
            ("Size and Modified show at every width from 60 columns, compact in narrow panels: the time for today, month and day within half a year, else the year. Alt+T switches the active panel between the full listing, the long one (with mode and owner) and the brief one (names only).", FrameTone.Default),
            ("Ctrl+Space counts the marked folders' sizes, or the focused folder's, in the background (links are not followed; Esc stops). The marks row adds up the marked files and the counted folders, and says how many marked folders are not counted yet.", FrameTone.Default),
            ("Ctrl+F3/F4/F5/F6/F7 sort by name/extension/time/size/provider order. Press the same sort key to reverse it.", FrameTone.Default),
            ("O opens a plain-key sort menu for SSH transports without modified F keys.", FrameTone.Default),
            ("VI KEYS", FrameTone.Accent),
            .. HelpTable(ViHelpRows()),
            .. ViHelpParagraphs(),
            ("PROMPTS", FrameTone.Accent),
            .. HelpTable(("Ctrl+U", "clears the line"), ("Ctrl+W", "deletes the word before"), ("Up/Down", "recall what was given before"),
                ("Tab", "completes a local path")),
            ("Every prompt edits like a shell line: Left/Right, Home/End or Ctrl+A/E, Ctrl+Left/Right or Alt+B/F by word, Backspace/Delete, Ctrl+W the word before, Ctrl+K to the end, Ctrl+U clears. Typing replaces a selected part. Pasted text is literal.", FrameTone.Default),
            ("Up and Down recall what Location, the copy and move destination, the filter and the mark masks were given before; Find's fields recall with Ctrl+P and Ctrl+N. Tab and Shift+Tab complete local paths and open provider locations in Location and the destination, and list the candidates when there are several. The history is kept in terminal-history.json in the settings folder; nothing with a password is kept.", FrameTone.Default),
            ("INSPECT & ACT", FrameTone.Accent),
            .. HelpTable((view + "/Alt+F3", "views as text or hex"), ("A", "shows properties"),
                (_viKeys ? "C or :" : "C", "opens the Actions menu; typing filters it"),
                ("Ctrl+C/Ctrl+X", "copies or cuts to the file buffer"), ("B", "pastes the file buffer"),
                (copyPath, "copies the path to the system clipboard"), (copyName, "copies the name to the system clipboard"),
                ("X", "edits bytes in hex"), ("Y", "lists interrupted hex saves")),
            ($"{view} opens a read-only text viewer; Alt+F3 opens hex. Ctrl+R refreshes the active panel.", FrameTone.Target),
            (OperatingSystem.IsWindows()
                ? "A shows the focused local item's Windows properties (or one marked item), including size, attributes, identity and timestamps. M reads the bound NTFS owner and access rules. G grants one explicit allow rule; U removes one numbered explicit allow rule on a file or qualified folder. These folder rules do not inherit to children. R reads again; Esc returns."
                : OperatingSystem.IsMacOS()
                    ? "A shows one local item's Unix properties. M reviews one mode change when a Darwin writer is qualified; L reads its ordered extended ACL without changing it. R reads again; Esc returns."
                    : "A shows the focused local item's Unix properties (or one marked item), including mode, owner, identity and timestamps. M reviews one Linux mode change. L reads access and directory default ACLs on ext4: N adds an access rule, U removes one named access rule, D adds a default rule, X reviews removal of directory defaults. Alt+Enter also works when sent; R reads again; Esc returns.", FrameTone.Default),
            ("Inside Properties, H lists extra-data names and sizes without reading values. I explains the inspected scope; Enter shows the exact focused name. Esc returns to Properties.", FrameTone.Default),
            ("On Windows, Ctrl+L then reg: opens Registry roots. Enter opens a key or a bounded value preview. HKCU changes require their own review; other roots are read-only.", FrameTone.Default),
            ("On Windows, Ctrl+L then mtp: lists phones and cameras. Enter browses; F3 views a file read-only; F5 copies device items into a local TARGET. With a writable device TARGET, F5 reviews local files or bounded folder trees: existing files skip, folders merge, F6 move is unavailable. Inside writable storage F7 reviews one new device folder; F2 reviews one item rename. F8 permanently deletes one file: type delete, then Enter. The reviews bind current object and parent IDs. Device mutation release qualification still needs a live device.", FrameTone.Default),
            ("C opens FileCat Actions for the active location; Up/Down chooses and Enter invokes the usual reviewed command. Shift+F10 also opens it when your terminal sends that modified key.", FrameTone.Default),
            ("Ctrl+C copies or Ctrl+X cuts a frozen local selection into FileCat's session-only buffer. Open a local target folder and press B (or Ctrl+V, where the terminal sends it as a key) for a fresh F5/F6 review. A copied buffer can be pasted again; once a move of cut items completes, the buffer is empty. The buffer is not the OS clipboard; pasted terminal text cannot act as files. Where a scan, a search or a comparison runs, Ctrl+C stops it instead, as its key row says.", FrameTone.Default),
            ($"{copyPath} copies the focused item's full path and {copyName} its name to the system clipboard (the folder's own on ..); the Actions menu (C) lists both, for terminals that keep those chords. On Checksums, Up/Down picks a hash and F5 copies it. FileCat writes the clipboard and never reads it: the Windows clipboard, pbcopy on macOS, wl-copy, xclip or xsel on Linux. A name with a line break, a control or a bidi character is copied in its escaped form, and the message says so.", FrameTone.Default),
            ("X opens a fixed-length local hex patch editor. E reviews new byte values before staging them; U/Y undo/redo. S reviews a journaled in-place save; A creates an edited copy under a new name. Esc asks before discarding staged edits.", FrameTone.Default),
            ("Y lists interrupted hex-save journals, even when their original files are missing. Enter inspects the target and current range states. F or B chooses to finish or to roll back; type finish or rollback, then Enter applies it, only while the reviewed journal and file still match.", FrameTone.Default),
            ("FIND FILES", FrameTone.Accent),
            .. HelpTable((find + " or F", "finds files under this folder"), ("S/C", "skips the folder being read / stops"),
                ("Enter", "opens a result's folder"), ("P", "opens the results in a panel")),
            ($"{_keymap.GetGestureText(CommandIds.FindFiles) ?? "Alt+F7"} or F searches under the active folder by name masks and optional text. Results stream in; S skips the folder being read and C stops.", FrameTone.Default),
            ("Inside archives searches member names (not contents). Find also starts from the folder open in an archive. Enter opens a result's folder with its exact member focused, even for duplicate names; F3 reads it. F5 reviews one unchanged original. P opens completed results as panel references: mark local items, then F5 or F6 reviews flat target names. In F5 review, F5 keeps relative folders on Linux. F6 follows only successfully moved references; F8 removes references and never originals.", FrameTone.Default),
            ("ARCHIVES", FrameTone.Accent),
            .. HelpTable(("Enter", "opens an archive as a folder"), ("F3", "reads a member"), ("F5", "extracts the marked members"),
                ("Backspace", "leaves the archive at its root")),
            ("Enter opens a ZIP, TAR (also .tar.gz/.tgz/.tar.xz/.tar.zst…), 7z, RAR, ISO/UDF image or compressed file as a read-only folder; Backspace at its root returns. F3 reads a member; F5 extracts the marked members to the TARGET folder, asking or skipping when a name exists.", FrameTone.Default),
            ("Passworded RAR and 7z archives ask in a masked prompt. A wrong password can be retried; Esc leaves the archive. The read key stays in this tab while you browse and is forgotten when you leave it. Ctrl+U clears the password field.", FrameTone.Muted),
            ("DISK-IMAGE RECOVERY", FrameTone.Accent),
            .. HelpTable(("R", "scans a disk image for deleted items"), ("R in /dev", "scans a live disk, held exclusively (Linux)"),
                ("Enter", "opens a volume, a folder or evidence"), ("F5", "reviews recovery to TARGET")),
            ("Focus a raw .img/.dd/.bin/.raw/.ima/.001 or fixed .vhd file and press R. A new tab lists its volumes and deleted items from NTFS, FAT or exFAT. Enter a volume or folder; the image is read-only. R within that tab rescans it.", FrameTone.Default),
            ("The focused row names recoverability. Enter on a file and F3 on a folder show its full surviving evidence. Name-only and overwritten files have no readable content. F3 reads an available file; F5 reviews exact selected items and a local TARGET folder, including full paths and source evidence. Ask or Skip handles existing names; Operations records the outcome.", FrameTone.Warning),
            ("On Linux, R on a whole disk in /dev (such as sdb) reviews a scan of the live disk. It must be unmounted, with no other FileCat running (an older one included); while it is read FileCat holds it exclusively, so nothing can mount it. Recover to another disk.", FrameTone.Default),
            ("F4 on one ordinary member of a qualified outer archive makes a retained private edit. The editor changes only its copy. Enter then reviews the complete archive; a changed archive with the same member asks for rebase, typed before Enter. F5 saves a separate local copy, F8 discards the private copy, and E resumes a retained edit. An unavailable confined writer refuses the direct edit.", FrameTone.Target),
            ("REMOTE FOLDERS", FrameTone.Accent),
            .. HelpTable(("Ctrl+L", "opens sftp://, ftpes:// and other addresses"), ("F5/F6", "reviews a copy / a move"),
                ("F4", "edits a server file privately"), ("Alt+F5", "reviews a new archive"), ("W", "lists working sets")),
            ("Ctrl+L opens a location. Enter sftp://user@host/path for a masked password, or sftp+agent://user@host/path for keys already in SSH_AUTH_SOCK. FTP uses ftpes://, ftps:// or ftp://. Leave passwords out of addresses. The first connection asks for fingerprint or certificate trust: type trust, then O trusts it until FileCat exits and R remembers a verified identity; Esc rejects. A question that arrives while you work elsewhere waits: the status line counts it and F12 (Operations) opens it.", FrameTone.Default),
            ("A changed SSH key or certificate requires typing CHANGE before O or R. Plain FTP requires typing PLAIN because it sends passwords and files unencrypted. F3 reads a remote file through its verified connection; Ctrl+R refreshes a remote folder.", FrameTone.Warning),
            ("F5 reviews copies between local and server folders, or between two server folders. F2 chooses the conflict rule; F6 chooses server size or read-back verification; F3 opens complete source and proposed destination paths for each root, with arrows to select and scroll. Enter starts and F9 queues. F6 moves within one connected server by rename and refuses an occupied target name.", FrameTone.Default),
            ("F4 on an ordinary server file makes or resumes a retained private edit. The editor changes only that copy. Enter then reviews current server bytes before Commit; a changed file asks for overwrite and a missing name for create, typed before Enter. F5 saves a separate new local copy; F8 reviews Discard. E lists retained edits after navigation or restart.", FrameTone.Target),
            ("Alt+F5 reviews a new archive from the marked local roots (or focused item) into the TARGET folder. F2 chooses ZIP, TAR, compressed TAR, 7z, RAR5 or a single-file gzip/bzip2/Zstandard stream. The review shows why a format's confined writer is unavailable here; an existing name is never replaced by this action.", FrameTone.Default),
            ("W lists persistent working sets. Alt+W or Ctrl+Shift+W collects visible marked items (or one focused Find result) as references. F7 creates a set, F2 renames one, F8 removes a set or reference without deleting an original. Enter on a reference opens its real folder; F5 reviews a copy of that original. P opens the set in a panel: mark local references for flat F5/F6 mappings, same-server references from several folders for one server F5/F6 review, or local files and archive members for one Linux F5 review into an existing local folder. F3 in extraction review shows complete source and target paths. F5 in the local copy review can keep relative folders on Linux. F6 follows only completed moves and needs writable set state.", FrameTone.Default),
            ("BULK RENAME", FrameTone.Accent),
            .. HelpTable(("M", "renames the marked items by rules"), ("Enter", "submits the reviewed renames"),
                ("Ctrl+Z", "reviews an Undo")),
            ("M renames the marked items (or the focused one) by rules: name and extension masks with [N] [E] [C] [P] [YMD] [hms] [N2-5], search and replace (text or regex), case and counter. The preview shows every old and new name and stops on collisions.", FrameTone.Default),
            ("Enter submits one Rename job bound to the reviewed items: an item replaced meanwhile keeps its name. Ctrl+Z reviews an Undo.", FrameTone.Default),
            ("QUICK VIEW AND LINKS", FrameTone.Accent),
            .. HelpTable(("Q", "shows the focused item in TARGET's place"), ("Alt+F6", "reviews links in the TARGET folder")),
            ("Q shows the ACTIVE panel's focused item where the TARGET panel was, and follows the focus: a text file's first lines, a binary file's first bytes in hex, a folder's counts and first names, a link's target, never followed. It reads local items only, at most 32 KiB of a file. F5 and F6 still go to the TARGET folder; Q or Esc gives the panel back.", FrameTone.Default),
            ("Alt+F6 reviews a symbolic link in the TARGET folder to each marked or focused local file or folder; F2 makes hard links instead (junctions too, on Windows), and F3 stores a symbolic link's target relative to it. One link takes the name typed. Each row names what its link points to and why it cannot be made; Enter creates them as one job only when every one can, and Ctrl+Z reviews removing them while they are unchanged.", FrameTone.Default),
            ("COMPARE DIRECTORIES", FrameTone.Accent),
            .. HelpTable(("= or " + compare, "compares the two panels"), ("D/M", "picks the direction / Update or Mirror"),
                ("Space", "includes a step"), ("Enter", "runs the chosen steps")),
            ($"{_keymap.GetGestureText(CommandIds.CompareDirectories) ?? "Ctrl+F10"} or = compares the two panels by name, size and time (optionally content) and marks what differs or exists on one side only in both panels, ready for F5. Nothing is written.", FrameTone.Default),
            ($"With Include subfolders it reviews every difference below instead: D picks the direction, M Update or Mirror, Space includes a step, P removes permanently instead of to {TerminalText.TheBin}, Enter runs the chosen steps as one synchronization in Operations.", FrameTone.Default),
            ("COMPARE FILES", FrameTone.Accent),
            .. HelpTable(("I", "compares two files"), ("n/N", "goes to the next / previous hunk"),
                ("Tab", "switches text and byte differences"), ("C", "marks tabs in the text"), ("P", "shows both complete paths")),
            ("I compares two marked ordinary local or connected server files, one marked file in each panel, or the focused file against its namesake in the other panel. Ctrl+I also works where the terminal distinguishes it from Tab. Text hunks show lines and line endings; Up/Down, j/k and n go to the next or previous hunk (n forward, N back, as in the viewer). Tab switches to exact byte differences, and C marks tabs in the text, as in the viewer. P shows both complete paths. Esc cancels or closes the read-only view.", FrameTone.Default),
            ("CHECKSUMS", FrameTone.Accent),
            .. HelpTable(("H", "hashes the marked files with SHA-256"), ("Tab/Alt+A", "adds every kind, or back to SHA-256"),
                ("Up/Down", "picks a hash"), ("F5", "copies the picked hash to the clipboard"), ("V", "verifies a checksum file")),
            ("H hashes the marked files (or the focused one) with SHA-256 from a held handle; Tab or Alt+A adds CRC-32, MD5, SHA-1, SHA-384 and SHA-512. Type or paste an expected value to see which row MATCHES.", FrameTone.Default),
            ("V on a checksum file (SHA256SUMS, *.sha256, *.md5, *.sfv…) verifies the files it lists as a read-only job; Operations shows the counts and D lists mismatched or missing files.", FrameTone.Default),
            ("DISK USAGE", FrameTone.Accent),
            .. HelpTable(("D", "analyzes this folder"), ("Enter/Backspace", "opens a folder / goes up"), ("M", "switches the measure"),
                ("C", "stops the scan, keeping what it read"), ("I", "lists unread and boundary items"),
                ("[ and ]", "step through the kept analyses"), ("N/S/F/T", "order by name, size, files or time; again reverses"),
                ("P", "groups the files by extension, type or age"), ("D in the table", "reviews moving the focused item to the bin"),
                ("R", "reads the folder shown again"),
                // G is the end in vi mode; Go to is in its palette (M-47).
                (_viKeys ? ": Go to" : "G", "goes to the item in the panel"), ("E", "exports a report"), ("X", "discards the analysis"),
                ("Esc", "returns to the panels and keeps it")),
            ("D reads the active folder's metadata (never following a link or entering another mount) and lists what is inside by size, with each item's share and a bar. On-disk size counts file blocks but not folders' own blocks. Enter opens a folder, Backspace goes up, M switches between on-disk size, file size, unique size (hard links once) and file counts, C stops the scan and keeps what it read. I lists unread and boundary items; Enter there shows each complete path and reason.", FrameTone.Default),
            ("G opens the focused item's folder in the active panel with the item focused, where F8 or Shift+F8 review removing it. E reviews an export of the captured folder view to a new Markdown, HTML or CSV report. Disk usage never changes an analyzed item.", FrameTone.Default),
            ("Esc returns to the panels and keeps the analysis, as G does: D comes back to it, and X discards it after asking. N, S, F and T order the table by name, size, file count or modification time, and the same key reverses the order; P groups the folder's files by extension, type or age, as the desktop does, and back. From 100 columns each row shows its file count and time, and the bar widens with the terminal; the line below the table gives the focused row's whole name. D in the table reviews moving the focused item to the bin in its panel, as F8 does there, and returns to the analysis; R then reads it again for new totals. R reads the folder shown again: at the top the whole analysis; below it, once the scan has finished, that folder as its own analysis, with the whole one kept for [ to return to. Analyzing another folder keeps a finished analysis too, up to four, as the desktop keeps tabs: [ and ] step through them, and D in a folder one covers returns to it. A kept analysis lets its scan go to free memory for the next; it still opens folders and switches the measure, and R reads it again to export it. The line above the table leads with the folder's total and its own unread and boundary items, with the rest of the analysis's counted as elsewhere. Hard links whose bytes a shared row counts once are marked H, with the size they share.", FrameTone.Default),
            ("REVIEWED TRANSFERS", FrameTone.Accent),
            .. HelpReadabilityEnabled ? new[]
            {
                ("Copy to the other panel. Open the destination there, mark items here and press " + copy +
                    ". Check the listed paths, then press F8 to start or Esc to go back.", FrameTone.Default),
            } : Array.Empty<(string, FrameTone)>(),
            .. HelpTable((copy + "/" + move, "reviews a copy / a move"), ("F2", "renames the focused item"),
                ("Shift+F5", "duplicates it"), ("Enter or F8", "starts; F9 queues"), ("Esc", "cancels the review")),
            ($"{copy} freezes the effective source selection and suggests the TARGET directory. No write starts on this key.", FrameTone.Default),
            ($"{move} reviews a move of ordinary files and folders. On one mount it renames each by identity; to another mount it copies, compares every byte, then deletes each source by identity. Folder merges are refused.", FrameTone.Default),
            ("F2 renames one focused ordinary file or folder in its folder through the guarded Move review. In a qualified archive it reviews the complete native catalog and exact member scope; occupied names are refused.", FrameTone.Default),
            ("Shift+F5 duplicates one focused ordinary item after a same-folder exact-name review. Clear marks first; Escape creates nothing.", FrameTone.Default),
            ("F2 means Into folder; F3 means Use exact name. F4 includes or hides marked roots outside the filter.", FrameTone.Default),
            ("Inside Copy, F6 switches native/read-back verification and F7 toggles a 1 MiB/s limit.", FrameTone.Default),
            ("Enter or F8 starts, F9 queues, Esc cancels the review; Alt+Left/Right steps through the other roots' mappings. Start stays unavailable until source and destination checks finish.", FrameTone.Warning),
            ("Asks first: a review that Help, Quit or Operations closed onto, that a compare or a commit read started with its own key, or that got its key while it was still preparing, asks before acting. Its key (Enter, F8, F9, Y, D, F or B) opens a question on the bottom row that names the action; Y answers it, or Enter where a letter asked. A held or repeating key never approves, and for 250 ms after such a switch only Esc acts.", FrameTone.Warning),
            ("Rename proposes the current name with its name part selected, on a server, in an archive, on a device and in the Registry too (an empty Registry name is refused); Shift+F5 proposes name (2).ext. " + ReplaceHelpText(OperatingSystem.IsWindows()),
                OperatingSystem.IsWindows() ? FrameTone.Warning : FrameTone.Default),
            (OperatingSystem.IsWindows() ? "RECYCLE BIN / DELETE" : "TRASH / DELETE", FrameTone.Accent),
            .. HelpTable((delete, "reviews a move to " + TerminalText.TheBin), (deletePermanent, "reviews a permanent deletion"),
                ("F4", "includes hidden marks")),
            ($"{_keymap.GetGestureText(CommandIds.Delete) ?? "F8"} or Delete reviews moving marked local items to {TerminalText.TheBin}. Inside a qualified archive it reviews permanent removal of exact members: type delete, then Enter.", FrameTone.Default),
            ($"{_keymap.GetGestureText(CommandIds.DeletePermanent) ?? "Shift+F8"} or Shift+Delete reviews a permanent deletion with counted contents. Type delete, then Enter.", FrameTone.Warning),
            ("Inside a qualified outer archive, F8 or Shift+F8 permanently removes only the reviewed visible marked members (or the focused one). F4 includes hidden marks; type delete, in any case, then Enter. Folder scope includes all descendants. There is no archive Trash. The removal and addition reviews list their roots on every row they have; Up/Down and PgUp/PgDn scroll a longer list.", FrameTone.Warning),
            ("Hidden marks stay out unless F4 includes them. Links are removed as links, never followed; mounted file systems inside a folder are kept.", FrameTone.Default),
            ("Each reviewed item is bound to its identity: anything replaced or changed after the review stays where it is.", FrameTone.Muted),
            ("CREATE FOLDER / EMPTY FILE", FrameTone.Accent),
            .. HelpTable(("F7", "reviews a new folder"), ("T", "creates an empty file")),
            ("F7 reviews a new folder. In a qualified outer archive, it checks the complete native catalog before creating one entry. T creates an empty file in an ordinary local folder. Enter submits; Esc leaves the target unchanged.", FrameTone.Default),
            ("With local source and an outer archive target, F5 adds frozen local roots to a complete native review. F4 includes hidden marks; F2 cycles Ask, Skip and Replace: Ask leaves each name that collides to a decision in Operations, Skip keeps the existing member, and Replace asks for replace typed on the review, then replaces existing members without asking again. Enter starts; F9 queues. Local roots stay.", FrameTone.Default),
            ("For one local file into an existing .gz, .bz2 or .zst stream, F5 reviews replacement of its entire payload. Type replace, then Enter or F9; the local input stays. Several files need a TAR archive. F6 cannot move into a standalone stream.", FrameTone.Warning),
            ("F6 to a qualified outer archive uses that same review and asks for move typed (move and replace with the Replace rule). After a verified archive save, only successfully archived, unchanged local roots are removed. Skipped and failed roots stay; archive moves do not use Trash.", FrameTone.Warning),
            ("UNDO", FrameTone.Accent),
            .. HelpTable(("Ctrl+Z", "reviews the latest Undo"), ("U", "reviews the selected job's Undo in Operations")),
            ($"Ctrl+Z on panels reviews the most recent undoable operation; U in Operations reviews the selected job. Enter applies the recorded inverse: {RecycleText.BareDestination} restores, moves and renames back. Each step runs only while the item is unchanged.", FrameTone.Default),
            ("OPERATIONS & RECOVERY", FrameTone.Accent),
            .. HelpTable(("F12", "lists the jobs"), ("D", "shows a job's details"), ("Enter", "opens a pending decision"),
                ("P/C", "pauses or resumes / cancels"), ("I", "lists interrupted copies"), ("E", "lists retained edits")),
            ("F12 lists jobs, starting at one that waits for a decision; PgUp/PgDn page through a long list, whose position shows on the title row. D inspects paged root outcomes and issues (G opens an issue's item in the panel); Enter opens a pending decision. P pauses/resumes; C cancels. E lists retained edits.", FrameTone.Default),
            ("I opens interrupted-copy evidence. C opens a cleanup review, which deletes only the exact approved incomplete artifact: type delete, then Enter.", FrameTone.Warning),
            ("EDITOR & SHELL", FrameTone.Accent),
            .. HelpTable(("F4", "edits in your editor"), ("Ctrl+O", "opens a shell in this folder"), ("E", "lists retained edits")),
            .. HelpTable((";", "focuses the inline command line"), ("!", "reviews one shell command"), ("F2", "opens command Actions")),
            (OperatingSystem.IsWindows()
                ? "Typed commands use System32 cmd.exe /d /v:off /s /c in the displayed local folder."
                : "Typed commands use /bin/sh -c in the displayed local folder.", FrameTone.Default),
            ("%f passes the focused name, %s passes each visible marked name, and %% passes a literal percent. In the command field use F2, then Insert focused name, to add a literal name at the caret. Esc returns to the panels.", FrameTone.Default),
            ("The ! review shows the folder and visible marked count. R runs it and a key returns to FileCat. In terminal-commands.json set waitAfterCommand to false to return immediately. Set enterToOpen to true and configure an opener to review a file with Enter.", FrameTone.Default),
            (OperatingSystem.IsWindows()
                ? "F4 opens a focused local file in VISUAL or EDITOR (else nvim, vim or nano). For a server or qualified archive member, F4 prepares a private copy and Enter opens the editor. Choose one that stays running until save; FileCat rechecks when it exits."
                : "F4 opens a focused local file in $VISUAL or $EDITOR (else sensible-editor, editor, nano or vi). For a server or qualified archive member, F4 prepares a private copy and Enter deliberately opens the editor. The panels are rechecked afterwards.", FrameTone.Default),
            (OperatingSystem.IsWindows()
                ? "Ctrl+O opens ComSpec (normally cmd.exe) in the active folder; type exit to return. Jobs keep running and their decisions wait in Operations. FileCat does not review changes made in the shell."
                : "Ctrl+O opens your $SHELL in the active folder; type exit to return. Jobs keep running and their decisions wait in Operations. FileCat does not review changes made in the shell.", FrameTone.Default),
            (OperatingSystem.IsWindows()
                ? "Programs must be ordinary .exe files on local drives without junctions in the path. VISUAL or EDITOR may quote a program path or argument containing spaces."
                : "Programs must be absolute paths or found on an absolute PATH entry, owned by root or you and not writable by others. Quotes and other shell syntax in VISUAL or EDITOR are refused.", FrameTone.Muted),
            ("VIEWER", FrameTone.Accent),
            .. HelpReadabilityEnabled ? HelpTable(("Shift+H", "open this Help and return with Esc")) : Array.Empty<(string, FrameTone)>(),
            .. HelpTable(("PgUp/PgDn", "pages; Up/Down a line"), ("/ and ?", "search forward and backward"),
                ("n/N", "go to the next match / the other way"),
                // In vi mode : is the viewer's command palette, which takes a line number too (M-47, M-35).
                (":", _viKeys ? "lists its commands; :120 goes to line 120" : "goes to a line or byte"), ("F", "follows a growing file"),
                ("S", "toggles syntax colors for supported text files"), ("q or Esc", "closes the viewer")),
            ("PgUp/PgDn, Space and b move through bounded pages; Up/Down, j/k and e/y move a line, d/u half a page; Home or g goes to the top and End or G to the end. Left/Right pan long lines; -S wraps them instead, -N hides or shows the line numbers, and -x sets tab stops of 8, 4 or 2 cells (file diff uses them too). -M switches to the minimal view, as less shows a file: the content on every row and one status row at the bottom, for this session. The header names the encoding (UTF-8, ASCII, UTF-16 LE BOM) and the last key's message. Tab changes text/hex mode; C marks tabs. S turns on syntax colors for C#, JSON, XML, Markdown, shell, Python and PowerShell; it starts off, and hex, monochrome and uncertain lines stay plain.", FrameTone.Default),
            ("/ searches forward and ? backward, in text or hex bytes, and shows a hit from the start of its line in reverse video; n repeats the search, N repeats it the other way, p finds the previous one. : goes to a line or byte; F follows the end of a growing file until a key is pressed; R rechecks the held file. F8 changes the text encoding. q or Esc closes the viewer.", FrameTone.Default),
            ("TERMINAL NOTES", FrameTone.Accent),
            .. HelpTable((help, "opens or closes this atlas"), ("/ and ?", "find text here forward / backward; n/N again"),
                // Under vi keys k moves up, so Key capture takes the capital (M-47).
                (_viKeys ? "K (capital)" : "K", "opens Key capture"), ("F10", "opens Quit"), ("Ctrl+R", "repaints the screen")),
            ("K here opens key capture: it shows what each key delivers and what it would run. Shared commands can be remapped in terminal-keys.json in the settings folder, e.g. { \"file.copy\": [\"F5\", \"Alt+C\"] }.", FrameTone.Target),
            ("Over SSH the server's clipboard is not yours: with FILECAT_OSC52=1 copies reach your terminal's clipboard as OSC 52, where the terminal implements it (VTE terminals and the Windows console host do not). In tmux also set -g set-clipboard on; never allow-passthrough, which lets any program in any pane bypass tmux's escape filtering. Without FILECAT_OSC52 nothing is sent to the terminal.", FrameTone.Default),
            ("Below 60 x 18, down to 40 x 12 (a tmux split, a phone), one panel browses: the arrows, Enter, Backspace, Tab and F3 to view a file act, F1 or ? opens Help, and the viewer reads. Reviews and approvals wait until the terminal is larger.", FrameTone.Default),
            ("filecat-tui --choosedir FILE writes the active panel's folder to FILE when FileCat exits, so a shell function can change to it: f=$(mktemp); filecat-tui --choosedir \"$f\"; cd -- \"$(cat \"$f\")\"; rm -f \"$f\". After Ctrl+O the panel follows the folder the shell was last in (Linux and macOS). FILECAT_TITLE=1 shows the active local folder in the terminal's title and restores the title at exit.", FrameTone.Default),
            ("For SSH allocate a PTY with ssh -tt. NO_COLOR=1 keeps terminal defaults and reverse-video focus; a non-UTF-8 locale (LANG=C) gets ASCII symbols and escaped names; FILECAT_CHARSET=utf-8 or --charset utf-8 says the terminal shows UTF-8 all the same, and ascii the other way. Ctrl+R repaints the whole screen.", FrameTone.Muted),
            ("The cursor rests at the start of the focused row as a steady underline, where screen readers, braille displays and magnifiers follow it. FILECAT_CURSOR=visible shows the terminal's own cursor shape there; FILECAT_CURSOR=hidden hides it in the corner.", FrameTone.Muted),
            ("T here opens the theme picker: ANSI (your terminal's own colors, the default), the desktop's eight themes and System, previewed live and saved to terminal-theme.json; --theme NAME or FILECAT_THEME choose one for a session, and --colors none, 16, 256 or truecolor (or FILECAT_COLORS) overrides the color depth Key capture reports. Painted themes need truecolor; at 16 colors every theme uses the ANSI table of your terminal's background.", FrameTone.Default),
            ("Your own themes, defined under \"themes\" in terminal-theme.json (Solarized, Gruvbox or Nord, say: a base theme and the colors that differ), are listed in the picker before System and checked as they show; ANSI follows a terminal palette set to them. FILECAT_ICONS=nerd puts a Nerd Font icon before each name in the panels; other fonts show boxes, so they are off by default.", FrameTone.Default),
            (OperatingSystem.IsWindows() ? "" :
                "Z on Panels or Operations suspends this Unix session. Run fg in the parent shell to return.", FrameTone.Default),
            ("Names and errors escape control or invisible characters. Review shows exact path evidence before transfer.", FrameTone.Muted),
            ("Permanent deletions, overwrites and copies have no automatic Undo.", FrameTone.Warning),
            ($"{help} opens or closes this key atlas. F10 opens Quit (Ctrl+Q too, pressed twice); active jobs can drain or be canceled there. After W (exit when idle) every page says [quits when idle: F10], nothing new starts, and F10 then Enter keeps FileCat open.", FrameTone.Success),
        ];
        var lines = new List<(string Text, FrameTone Tone)>();
        var sections = new List<(int Offset, string Heading)>();
        var starts = new List<(int Offset, string Text)>();
        // Every paragraph as the host should show its chords, then this host's own section (H-14).
        foreach (var paragraph in paragraphs.Concat(HostHelpParagraphs()).Select(item => (Text: HostText(item.Text), item.Tone))
            .Where(paragraph => paragraph.Text.Length > 0))
        {
            if (paragraph.Tone == FrameTone.Accent)
                sections.Add((lines.Count, paragraph.Text));
            if (paragraph.Text.Contains(HelpKeyMark))
            {
                // A key table's row: its action wraps under the action (it continued at column 0 where it was long).
                var row = HelpKeyRow(paragraph.Text, width);
                starts.Add((lines.Count, row[0] + string.Concat(row.Skip(1).Select(line => " " + line.TrimStart()))));
                lines.AddRange(row.Select(line => (Text: line, paragraph.Tone)));
                continue;
            }
            starts.Add((lines.Count, paragraph.Text));
            lines.AddRange(TerminalText.WordWrap(paragraph.Text, width)
                .Select(line => (Text: line, paragraph.Tone)));
        }
        return (lines, sections, starts);
    }

    /// <summary>The key atlas's lines at a width, for tests that check every section starts with its key table (M-49).</summary>
    internal IReadOnlyList<(string Text, FrameTone Tone)> HelpLinesForTests(int width) => ComposeHelp(width).Lines;

    private void DrawViewer(TerminalFrame frame)
    {
        if (_viewerInspectMode) { DrawViewerInspect(frame); return; }
        var viewer = _viewer;
        // less's minimal view (-M) has no title row (L-33).
        if (viewer is null || !_viewerMinimal)
            frame.Put(0, 0, "=^.^=  READ-ONLY VIEW" + (viewer is null ? "" : viewer.Hex ? "  [HEX]" : "  [TEXT]"),
                true, tone: FrameTone.Accent);
        if (viewer is null)
        {
            int messageRow = 2;
            // The viewer's messages are escaped where they are set, as below (H-17: never twice).
            foreach (string line in TerminalText.WordWrap(_viewerMessage, Math.Max(1, _width - 1)))
            {
                if (messageRow >= _height - 2) break;
                frame.Put(messageRow++, 0, line, tone: FrameTone.Muted);
            }
            frame.Put(_height - 1, 0, "Esc Back", tone: FrameTone.Accent);
            return;
        }
        // "at", not a dot: in ASCII a dot became "-", which read as a minus or a range (the fourth review).
        string place = (viewer.Hex ? "" : viewer.TopLine is { } top ? $"line {UiCount(top)} at " : "line … at ") +
            $"0x{viewer.Offset:X} / {UiCount(viewer.Length)} B   " +
            (viewer.Hex ? "" : viewer.Wrap ? "wrapped   " : viewer.HorizontalGraphemes > 0 ? $"pan +{viewer.HorizontalGraphemes}   " : "") +
            (!viewer.Hex && viewer.SyntaxEnabled ? "syntax   " : "") +
            // The encoding's name, as "UTF-8", not the detection's evidence (L-33).
            viewer.EncodingLabel;
        var (lines, next, loading) = viewer.Screen(_width, ViewerRows);
        _viewerNextOffset = next;
        // The message: a read error, a page still loading, or what the last key said; the opening words ("Read-only held
        // file") are no news once the content shows (L-33). Messages are FileCat's own words, any outside text escaped where
        // it was set: escaping them here showed FileCat's own ellipsis as an escape in ASCII.
        bool failed = viewer.ReadError is { Length: > 0 };
        string state = failed ? "Read error: " + TerminalText.Evidence(viewer.ReadError!) :
            loading ? "Loading the next content page…" : _viewerMessage == _viewerOpened ? "" : _viewerMessage;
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
            string name = TerminalText.NameEvidence(Path.GetFileName(viewer.Path.TrimEnd('/', '\\')) is { Length: > 0 } leaf ? leaf : viewer.Path);
            string status = state.Length > 0 ? state : name + "   " + place + "   -M full view";
            frame.Put(_height - 1, 0, TerminalText.PadCell(TerminalText.Cell(status, _width), _width), true, limit: _width,
                tone: failed ? FrameTone.Warning : FrameTone.Accent);
            return;
        }
        frame.Put(1, 0, TerminalText.TailCell(TerminalText.BarePathEvidence(viewer.Path), _width), limit: _width, role: TerminalRole.Path);
        frame.Put(2, 0, place, limit: _width, tone: FrameTone.Muted);
        // The message takes the header's rule row while it is news, so no row is spent on a status of its own (L-33); a
        // caution about the content (zero-filled ranges, a guessed start) takes that row for as long as the viewer is open.
        if (state.Length > 0) frame.Put(3, 0, state, limit: _width, tone: failed ? FrameTone.Warning : FrameTone.Muted);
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
        string pan = viewer.Wrap ? "-S Pan" : "Left/Right Pan";
        // Down to 40 columns (M-46) each row keeps whole pairs: the last of a list was cut mid-pair there.
        string keys = viewer.Hex
            ? FitKeys(_width, "Up/Down PgUp/PgDn Scroll  Home/End  / Find  n/N Hits  : Go to",
                "Up/Down PgUp/PgDn Home/End  / Find  n/N Hits  : Go to", "Up/Down PgUp/PgDn Home/End  / Find  n/N Hits  : Go",
                "Up/Down PgUp/PgDn  / Find  n/N Hits", "Up/Down PgUp/PgDn  / Find")
            : FitKeys(_width, $"Up/Down PgUp/PgDn Scroll  {pan}  Home/End  / Find  n/N Hits  : Go to",
                $"Up/Down PgUp/PgDn Home/End  {pan}  / Find  n/N Hits",
                $"Up/Down PgUp/PgDn  {pan}  / Find  n/N Hits  : Go",
                // A narrow terminal cuts more lines, so Pan stays where Find gives way.
                $"Up/Down PgUp/PgDn  {pan}  / Find", $"Up/Down PgUp/PgDn  {pan}", "Up/Down PgUp/PgDn  / Find");
        // Where the first row names Home/End and has no room left for :, : moves to the second (the eleventh review).
        string go = keys.Contains("  : Go", StringComparison.Ordinal) ? "" : "  : Go to";
        string tab = viewer.Hex ? "Tab Text" : "Tab Hex";
        // Both views name I alike: "I Facts" wherever the text view's second row needs the room for :.
        string facts = _width >= TerminalText.Width("Tab Text  I Static facts  F8 Encoding  R Reload  : Go to  Esc Back")
            ? "I Static facts" : "I Facts";
        // C marks tabs in the text (H-08); where the row is short it gives way first, as Help names it.
        string marks = viewer.Hex ? "" : "  C Tabs";
        string syntax = viewer.Hex || !viewer.SyntaxAvailable ? "" : "  S Syntax";
        frame.Put(_height - 2, 0, keys, limit: _width, tone: FrameTone.Accent);
        if (HelpReadabilityEnabled)
        {
            string actions = Host.IsTaken("Ctrl+G") ? "" : "  Ctrl+G Actions";
            frame.Put(_height - 1, 0, FitKeys(_width, tab + "  I Facts  Shift+H Help" + actions + go + "  Esc Back",
                tab + "  Shift+H Help" + go + "  Esc Back"), tone: FrameTone.Accent);
            return;
        }
        frame.Put(_height - 1, 0, FitKeys(_width, tab + marks + syntax + "  " + facts + "  F8 Encoding  R Reload" + go + "  Esc Back",
            tab + marks + "  I Facts  F8 Encoding  R Reload" + go + "  Esc Back",
            tab + "  " + facts + "  F8 Encoding  R Reload" + go + "  Esc Back",
            tab + "  I Facts  F8 Encoding  R Reload" + go + "  Esc Back",
            tab + "  I Facts  F8 Encoding" + go + "  Esc Back", tab + "  I Facts" + go + "  Esc Back", tab + go + "  Esc Back"),
            limit: _width, tone: FrameTone.Accent);
    }

    /// <summary>One line of viewed content: its text, FileCat's own escapes in it, and a search hit in the opposite video.</summary>
    private void PutViewerLine(TerminalFrame frame, int row, TerminalContentViewer.ScreenLine line)
    {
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
        frame.Put(0, x, TerminalText.PadCell(TerminalText.Cell(TabHeader(panel, width), width), width),
            active, width, active ? FrameTone.Accent : FrameTone.Target);
        // The end of a long path (the folder or archive you are in) matters more than its start.
        frame.Put(1, x, TerminalText.TailCell(ShownPath(listing), width), limit: width, role: TerminalRole.Path);
        string order = listing.Sort.Field switch
        {
            SortField.Name => "name", SortField.Extension => "ext", SortField.Modified => "time",
            SortField.Size => "size", _ => "native",
        };
        // The columns beside the names (M-33): Size and Modified at every width from 60 columns, compact where the panel is
        // narrow; Alt+T switches the panel to the long (mode and owner) or brief listing.
        var columns = ColumnsFor(width, _listingMode[panel]);
        int tail = columns.Total;
        int nameWidth = Math.Max(4, width - 3 - tail);
        string arrow = listing.Sort.Field == SortField.None ? "" : TerminalGlyphs.SortArrow(listing.Sort.Descending);
        string heading;
        if (listing.Filter is { } filter)
        {
            int shown = Math.Max(0, listing.VisibleCount - (listing.HasParentRow ? 1 : 0));
            heading = FilteredPanelHeading(order + arrow + (listing.IsRefreshing ? TerminalGlyphs.Refreshing : ""),
                TerminalText.Evidence(filter.Text), shown, listing.TotalCount, nameWidth);
        }
        else
        {
            // Where the list is longer than its rows, the count says which item the focus is on: "12/1,006 items" (I-13).
            int position = listing.FocusedIndex - (listing.HasParentRow ? 1 : 0) + 1;
            string where = listing.State == ListingState.Complete && !listing.IsRefreshing &&
                listing.VisibleCount > EntryRows(listing) && position >= 1 ? UiCount(position) + "/" : "";
            string Count(string at) => listing.IsRefreshing ? "  refreshing…"
                : listing.State == ListingState.Loading ? $"  loading {UiCount(listing.TotalCount)}…"
                : listing.State == ListingState.Complete ? "  " + at + Many(listing.TotalCount, "item") : "";
            string state = Count(where);
            heading = $"Name  [{order}{arrow}]" + state;
            // Where the columns leave the names little room (M-33), the word "Name" gives way before the count does, and the
            // position before the count.
            if (TerminalText.Width(heading) > nameWidth)
            {
                if (TerminalText.Width($"[{order}{arrow}]" + state) <= nameWidth) heading = $"[{order}{arrow}]" + state;
                else if (where.Length > 0) heading = $"[{order}{arrow}]" + Count("");
            }
        }
        string header = "   " + TerminalText.PadCell(TerminalText.Cell(heading, nameWidth), nameWidth) + ColumnsHeader(columns);
        // The column header says its state in words (the filter, refreshing); only its column labels are underlined (M-37).
        frame.Put(2, x, header, limit: width, tone: FrameTone.Muted);
        if (heading.StartsWith("Name", StringComparison.Ordinal)) frame.Put(2, x + 3, "Name", limit: width - 3, role: TerminalRole.ColumnHeader);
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
            string tag = RecoveryRowTag(entry) is { Length: > 0 } recoveryTag ? recoveryTag
                : entry.Flags.HasFlag(EntryFlags.Unavailable) ? " [gone]" : stale ? " [changed]" : "";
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
                Math.Max(1, nameWidth - iconWidth - TerminalText.Width(tag)));
            string name = icon + label + tag;
            string rowText = prefix + " " + (tail == 0 ? TerminalText.Cell(name, nameWidth)
                : TerminalText.PadCell(TerminalText.Cell(name, nameWidth), nameWidth));
            rowText += ColumnsText(listing, entry, columns);
            rowText = TerminalText.Cell(rowText, width);
            bool warns = entry.Flags.HasFlag(EntryFlags.Unavailable) || stale || RecoveryStateWarns(entry.Tag);
            if (focused) frame.Focus = (x, 3 + row - top); // Where screen readers follow the focus (M-65).
            frame.Put(3 + row - top, x, focused ? TerminalText.PadCell(rowText, width) : rowText, focused, width,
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
            frame.Put(3 + visibleEnd - top, x, "! Cannot list this folder: " + TerminalText.Evidence(ShortListingError(listing.Error)),
                limit: width, tone: FrameTone.Warning, role: TerminalRole.Error);
        // A listing that left something out (names that are not valid UTF-8), or a scan's notes, say so below its entries:
        // up to two, the second counting any more.
        else if (listing.Issues.Count > 0)
            for (int i = 0; i < NoticeRows(listing); i++)
            {
                string issue = listing.Issues[i];
                // A finished search's notice is not a warning (the fifth review): muted, "-"; a search G offers is an
                // offer (the eighth review): accent, "+"; anything else stays a warning, "!".
                bool done = SearchDoneNotices.ContainsKey(issue), offer = SearchOfferNotices.ContainsKey(issue);
                string more = i == 1 && listing.Issues.Count > 2 ? $" (+{UiCount(listing.Issues.Count - 2)} more)" : "";
                // A marker on every kind, so with NO_COLOR a notice never reads as an entry the cursor cannot reach.
                frame.Put(3 + visibleEnd - top + i, x, (done ? "- " : offer ? "+ " : "! ") +
                    TerminalText.Cell(TerminalText.Evidence(issue), Math.Max(4, width - 2 - TerminalText.Width(more))) + more,
                    limit: width, tone: done ? FrameTone.Muted : offer ? FrameTone.Accent : FrameTone.Warning);
            }
        else if (listing.State == ListingState.Loading && visibleEnd == top)
            frame.Put(3, x, "Loading...", limit: width, tone: FrameTone.Muted);
    }

    /// <summary>Keeps the exact visible/total count at the right edge of a narrow filtered panel.</summary>
    internal static string FilteredPanelHeading(string order, string mask, int shown, int total, int width)
    {
        string counts = $"{UiCount(shown)}/{UiCount(total)}";
        if (TerminalText.Width(counts) >= width) return TerminalText.TailCell(counts, width);
        int maskWidth = width - TerminalText.Width(order) - TerminalText.Width(counts) - 2;
        return maskWidth > 0
            ? $"{order} {TerminalText.Cell(mask, maskWidth)} {counts}"
            : TerminalText.TailCell($"{order} {counts}", width);
    }

    private static bool ResultReferenceChanged(EntryData entry, ResultTag result) =>
        result.ReferenceSize is { } size && size != entry.Size ||
        result.ReferenceModified is { } modified && modified != entry.Modified;

    /// <summary>A listing error without the path the panel already shows: .NET's "Access to the path '…' is denied." is a denial.</summary>
    private static string ShortListingError(string? error) => error switch
    {
        null or "" => "unknown error",
        _ when error.StartsWith("Access to the path", StringComparison.Ordinal) && error.EndsWith("is denied.", StringComparison.Ordinal)
            => "permission denied",
        _ => error,
    };

    private string TabHeader(int side, int width)
    {
        bool active = side == _active;
        string header = active ? $"=^.^= ACTIVE {(side == 0 ? "L" : "R")}" :
            $"TARGET {(side == 0 ? "L" : "R")}";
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
            string all = header + string.Concat(Enumerable.Range(0, tabs.Count).Select(i => Chip(i, cells)));
            if (TerminalText.Width(all) <= width) return all;
        }
        int start = Math.Max(0, selected - 1);
        if (start > 0) header += " ‹";
        for (int i = start; i < tabs.Count; i++)
        {
            string chip = Chip(i, 7);
            if (TerminalText.Width(header + chip) > width)
            {
                if (TerminalText.Width(header + " ›") <= width) header += " ›";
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
        frame.Put(0, 0, _renameReview ? "=^.^=  Rename one item" :
            _duplicateReview ? "=^.^=  Duplicate one item" :
            $"=^.^=  {(_transferKind == JobKind.Move ? "Move" : "Copy")} {UiCount(count)} {(count == 1 ? "item" : "items")}",
            true, tone: FrameTone.Accent);
        string sourceLabel = ResultSetProvider.IsWorkingSet(draft.SourceLocation) &&
            _workingSetStore?.Get(draft.SourceLocation) is { } set
            ? "working set: " + TerminalText.Evidence(set.Title)
            : ResultSetProvider.IsResultSet(draft.SourceLocation)
            ? TerminalText.Evidence(_providers.For(draft.SourceLocation).GetDisplayPath(draft.SourceLocation))
            : ShownLocationPath(draft.SourceLocation, null);
        // The source keeps its end, cut in the middle where it is long (H-12).
        frame.Put(1, 0, "Source " + TerminalText.ReviewCell(sourceLabel, Math.Max(10, _width - 7)), limit: _width);
        frame.Put(1, 7, TerminalText.ReviewCell(sourceLabel, Math.Max(10, _width - 7)), limit: _width - 7, role: TerminalRole.Path);
        frame.PutRule(2, 0, _width - 1);
        frame.Put(3, 0, _renameReview || _duplicateReview ? "Destination (literal path, Ctrl+U clears)" : FitKeys(_width,
            "Destination (literal path; Tab completes, Up/Down recalls, Ctrl+U clears)",
            "Destination (literal path; Tab completes, Up/Down recalls)", "Destination (literal path, Ctrl+U clears)"));
        PutField(frame, 4, "> ");
        string mode = _mode switch
        {
            LocalCopyDestinationMode.IntoFolder => "Into folder",
            LocalCopyDestinationMode.ExactName => "Use exact name",
            _ => "Choose when ambiguous",
        };
        string modeHint = _renameReview ? "Mode same-folder exact name    Edit the proposed path before starting" :
            _duplicateReview ? "Mode Use exact name    Edit the proposed path before starting" :
            $"Mode {mode}    F2 Into folder    F3 Use exact name";
        string compactMode = _mode switch
        {
            LocalCopyDestinationMode.IntoFolder => "Into folder",
            LocalCopyDestinationMode.ExactName => "Exact name",
            _ => "Ask if ambiguous",
        };
        if (modeHint.Length >= _width)
            modeHint = _renameReview ? "Mode Same-folder exact name  Edit path before start" :
                _duplicateReview ? "Mode Exact name  Edit proposed sibling before start" :
                $"Mode {compactMode}  F2 Into folder  F3 Exact name";
        frame.Put(6, 0, modeHint);
        string scopeHint = _renameReview ? "One focused file or folder; its directory stays the destination parent." :
            _duplicateReview ? "One focused item; the proposed sibling name may be edited." :
            $"F4 Include hidden marks {(_hidden ? "yes" : "no")} ({UiCount(draft.HiddenRootCount)} hidden)" +
            (ResultSetProvider.IsResultSet(draft.SourceLocation)
                ? _transferKind == JobKind.Move ? "   Flat target names" :
                    $"   F5 Folders {(_flatten ? "Flat target names" : "Keep relative paths")}" : "");
        if (scopeHint.Length >= _width)
            scopeHint = _renameReview ? "Focused item stays in its folder; edit its exact name." :
                _duplicateReview ? "Focused item; edit the proposed sibling name." :
                ResultSetProvider.IsResultSet(draft.SourceLocation)
                    ? $"F4 Hidden marks {(_hidden ? "yes" : "no")} ({UiCount(draft.HiddenRootCount)})  " +
                      (_transferKind == JobKind.Move ? "Flat names" : $"F5 {(_flatten ? "Flat names" : "Relative folders")}")
                    : scopeHint;
        frame.Put(7, 0, scopeHint);
        string conflictHint = _renameReview ? "Conflicts Ask    Existing names are reviewed in Operations" :
            _transferKind == JobKind.Move ? "Conflicts Ask    Same mount: rename   Other mount: copy, compare, delete" :
            $"Conflicts Ask    F6 Verification {(_verify == VerifyMode.Native ? "native" : "read back")}";
        bool compactMoveConflict = !_renameReview && _transferKind == JobKind.Move && conflictHint.Length >= _width;
        if (compactMoveConflict)
            conflictHint = "Conflicts Ask  Same mount: rename  Other: copy";
        frame.Put(8, 0, conflictHint);
        string renameJobHint = "Rename uses the guarded same-mount Move job and a completed journal.";
        if (renameJobHint.Length >= _width)
            renameJobHint = "Rename uses guarded Move and a completed journal.";
        string jobHint = _renameReview ? renameJobHint :
            _transferKind == JobKind.Move ? (compactMoveConflict
                ? "Other mount: compare bytes; delete unchanged source."
                : "Move checks the source again before changing its name.") :
            $"F7 Rate {(_rate == 0 ? "unlimited" : "1 MiB/s")}";
        frame.Put(9, 0, jobHint);

        var review = _review;
        string? nameProblem = NewNameProblem();
        bool ready = review is { IsPrepared: true } && draft.IsCurrent(review) && nameProblem is null;
        if (ready)
        {
            // The destination keeps its end (H-12).
            string planLead = review!.CreatesFolder ? "Create folder " : review.NewName is not null ? "Use exact name in " : "Into folder ";
            string plan = planLead + TerminalText.ReviewCell(TerminalText.BarePathEvidence(review.Destination!.Path),
                Math.Max(10, _width - planLead.Length));
            frame.Put(10, 0, plan, tone: review.CreatesFolder ? FrameTone.Warning : FrameTone.Success);
            string mappingHint = HostText($"Mapping {UiCount(_rootIndex + 1)} of {UiCount(count)}    Alt+Left/Right other roots    PgUp/PgDn details");
            if (mappingHint.Length >= _width)
            {
                mappingHint = HostText($"Mapping {UiCount(_rootIndex + 1)}/{UiCount(count)}  Alt+Left/Right roots  PgUp/PgDn details");
                if (mappingHint.Length >= _width)
                    mappingHint = $"Map {UiCount(_rootIndex + 1)}/{UiCount(count)}  Alt+arrows roots  PgUp/Dn details";
            }
            frame.Put(11, 0, mappingHint);
            var mapping = draft.MappingAt(review, _rootIndex);
            var detail = new List<(string, FrameTone)>
            {
                ("From " + TerminalText.PathEvidence(mapping.Source), FrameTone.Default),
                ("To   " + TerminalText.PathEvidence(mapping.Destination), FrameTone.Target),
            };
            string sourceName = Path.GetFileName(mapping.Source);
            string targetName = Path.GetFileName(mapping.Destination);
            if (TerminalText.NeedsScalarEvidence(sourceName))
                detail.Add(("Source name scalars " + TerminalText.ScalarEvidence(sourceName), FrameTone.Muted));
            if (targetName != sourceName && TerminalText.NeedsScalarEvidence(targetName))
                detail.Add(("Target name scalars " + TerminalText.ScalarEvidence(targetName), FrameTone.Muted));
            if (review.CreatesFolder) detail.Add(("Existing ancestor " + TerminalText.PathEvidence(review.ExistingAncestor!), FrameTone.Default));
            if (review.NewRelativeFolderCount > 0)
                detail.Insert(0, ($"Create {UiCount(review.NewRelativeFolderCount)} destination " +
                    (review.NewRelativeFolderCount == 1 ? "folder" : "folders") + ".", FrameTone.Warning));
            if (review.ExistingRelativeFolderCount > 0)
                detail.Insert(0, ($"Use {UiCount(review.ExistingRelativeFolderCount)} reviewed existing " +
                    (review.ExistingRelativeFolderCount == 1 ? "folder" : "folders") + ".", FrameTone.Success));
            if (mapping.MergesDirectory)
                detail.Add(("Merge into the reviewed folder; unrelated files stay.", FrameTone.Success));
            else if (mapping.DestinationExists)
                detail.Add(("Target exists: folders merge; file conflicts follow the selected rule.", FrameTone.Warning));
            if (review.SkippedLinkCount > 0)
                detail.Insert(0, ($"{Many(review.SkippedLinkCount, "link")} {(review.SkippedLinkCount == 1 ? "stays at its" : "stay at their")} " +
                    "source: a reviewed Linux copy cannot yet " +
                    "create a link it can prove it made. The other items are copied.", FrameTone.Warning));
            if (review.UnreadableCount > 0)
                detail.Insert(0, ($"{Many(review.UnreadableCount, "source")} cannot be read by this account (permission denied), so " +
                    (review.UnreadableCount == 1 ? "it would fail: " : "they would fail: first ") + TerminalText.PathEvidence(review.FirstUnreadable!) + ".", FrameTone.Warning));
            if (count > 1 && review.ExistingTargetCount > 0)
                detail.Insert(0, ($"{UiCount(review.ExistingTargetCount)} of {UiCount(count)} targets already exist; review the mapping and conflict rule " +
                    $"(first: {UiCount(review.FirstExistingTarget + 1)}).", FrameTone.Warning));
            DrawDetails(frame, detail, 12, _height - 2);
        }
        else
        {
            string status = nameProblem ?? (review is null ? $"Preparing reviewed paths and identities... {UiCount(draft.PreparedRootCount)}/{UiCount(count)}" :
                review.Problem ?? "The panels or selection changed. Cancel and open a new transfer review.");
            DrawDetails(frame, [TerminalText.Evidence(status)], 10, _height - 2);
        }
        // Tab's candidates over the hints below the field while it completes (M-36).
        DrawCompletion(frame, 5, Math.Min(_height - 3, 14));
        frame.Put(_height - 1, 0, ready && CanAccept
            ? "Enter/F8 Start   F9 Queue   Esc Cancel"
            : "Start and Queue unavailable   Esc Cancel", true,
            tone: ready && CanAccept ? FrameTone.Success : FrameTone.Warning);
    }

    /// <summary>
    /// Operations' rows: where the job list starts (below the waiting questions), how many jobs it shows at once, which PgUp
    /// and PgDn step by (L-56), and its key rows: one where every key fits, else two (the job's keys, then the pages').
    /// </summary>
    private (int Top, int Page, string[] Keys) OperationsLayout(IReadOnlyList<Job> jobs)
    {
        int questions = _waitingQuestions.Count;
        int top = 2 + Math.Min(questions, 3) + (questions > 3 ? 1 : 0);
        var pairs = OperationsKeys(jobs, paging: false);
        string[] keys = OperationsKeyRows(pairs);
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
    private string[] OperationsKeyRows((string Pair, int Rank)[] pairs)
    {
        string one = string.Join("  ", pairs.Select(pair => pair.Pair));
        if (TerminalText.Width(HostText(one)) <= _width) return [one];
        var pages = pairs.Where(pair => pair.Rank >= 7).ToArray();
        var row = pairs.Where(pair => pair.Rank < 7).ToArray();
        return [KeyPairs(_width, row), KeyPairs(_width, pages)];
    }

    private void DrawOperations(TerminalFrame frame)
    {
        // After Quit's W the title says FileCat waits to quit, and how to keep it open (L-61): a message would be replaced.
        frame.Put(0, 0, "=^.^=  Operations" + (_exitWhenIdle ? "  " + ExitPendingNotice : ""), true, tone: FrameTone.Accent);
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
                frame.Put(questionTop + i, 0, $"{(index == _questionRow ? ">" : " ")} ? Server question  " +
                    TerminalText.Evidence(question.Profile.Display) + "  " + QuestionKindText(question) + "   Enter opens it",
                    index == _questionRow, limit: _width, tone: FrameTone.Warning);
            }
            if (questions > shown) frame.Put(questionTop + shown, 0, $"  and {Many(questions - shown, "more question")}", tone: FrameTone.Muted);
        }
        if (jobs.Count == 0) frame.Put(top, 0, "No jobs yet.");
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
                frame.Put(top + i - first, 0,
                    $"{(selected ? ">" : " ")} {job.ShortId} {job.State.Describe()}  {TerminalText.Evidence(job.Title)}",
                    selected, tone: job.State == JobState.AwaitingDecision ? FrameTone.Warning :
                    job.State == JobState.Completed ? FrameTone.Success : FrameTone.Default);
            }
            // Where the list goes on beyond the page, its position (L-56).
            if (jobs.Count > page)
            {
                string position = $" {UiCount(_jobIndex + 1)}/{UiCount(jobs.Count)}";
                frame.Put(0, Math.Max(0, _width - TerminalText.Width(position)), position, tone: FrameTone.Muted);
            }
            var current = jobs[_jobIndex];
            frame.Put(bottom - 6, 0, TerminalText.Evidence(current.Summary));
            // A verification's summary above already counts what matched, differed and was missing (the third review: a
            // "Checked" counter here counted only the matches).
            if (current.Kind != JobKind.VerifyChecksums)
                // Bytes as a reader takes them in at a glance (I-16); the job's details keep the exact count.
                frame.Put(bottom - 5, 0, $"Committed roots {UiCount(current.CompletedRootCount)}  Skipped {UiCount(current.ItemsSkipped)}  " +
                    $"Failed {UiCount(current.ItemsFailed)}  Bytes {TerminalText.Bytes(current.BytesDone)}", limit: _width);
            var issue = current.ReadIssues(0, 1).FirstOrDefault();
            if (issue is not null)
                frame.Put(bottom - 4, 0, TerminalText.Width(TerminalText.Evidence(issue.Message)) > _width - 1
                    ? FitNote(issue.Message) : TerminalText.Evidence(issue.Message), limit: _width, tone: FrameTone.Warning);
            DrawOperationProgress(frame, current, bottom);
            if (current.Decision is not null)
                frame.Put(bottom - 2, 0, "Decision pending. Enter opens the review.", tone: FrameTone.Warning);
        }
        // Row 1, under the title, is free: the job's own rows below hold its progress and current item.
        if (_status.Length > 0) frame.Put(1, 0, StatusShown, limit: _width, tone: FrameTone.Target);
        // Only the keys that apply to the selected row, two spaces apart (L-30), on two rows where one cannot hold them (L-56).
        // The frame routes only its last row through the host's table (H-14); the row above is routed here.
        for (int i = 0; i < keys.Length; i++)
            frame.Put(bottom + i, 0, i < keys.Length - 1 ? HostText(keys[i]) : keys[i], tone: FrameTone.Accent);
    }

    /// <summary>
    /// A list's position, "12/345", at the right end of <paramref name="row"/> where the list is longer than its rows (I-13),
    /// when that end is free.
    /// </summary>
    private void PutListPosition(TerminalFrame frame, int row, int index, int count, int shown)
    {
        if (count <= shown || count == 0) return;
        string position = $" {UiCount(Math.Clamp(index, 0, count - 1) + 1)}/{UiCount(count)}";
        int width = TerminalText.Width(position);
        int used = frame.Runs.Where(run => run.Y == row).Select(run => run.X + TerminalText.Width(run.Text.TrimEnd()))
            .DefaultIfEmpty(0).Max();
        if (used + 1 + width > _width) return;
        frame.Put(row, _width - width, position, tone: FrameTone.Muted);
    }

    /// <summary>After Quit's W: FileCat waits to quit, and F10 (then Enter) keeps it open (L-61).</summary>
    private const string ExitPendingNotice = "[quits when idle: F10]";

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
        string notice = $"[{Many(_waitingQuestions.Count, "server question")} waiting: F12]";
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
    private void PutMessage(TerminalFrame frame, int row, int rows, string message, FrameTone tone)
    {
        if (rows < 1) return;
        int width = Math.Max(1, _width - 1);
        var lines = TerminalText.WordWrap(message, width).ToList();
        if (lines.Count > rows)
        {
            // Each wrapped line keeps the separator it broke at, so the lines past the shown ones join back into the rest.
            string more = TerminalText.CutMark + " F3 shows all";
            string rest = string.Concat(lines.Skip(rows - 1));
            lines = [.. lines.Take(rows - 1),
                TerminalText.WordWrap(rest, Math.Max(1, width - TerminalText.Width(more))).First().TrimEnd() + more];
        }
        for (int i = 0; i < lines.Count; i++) frame.Put(row + i, 0, lines[i], limit: _width, tone: tone);
    }

    /// <summary>
    /// A review's key line while its F3 details are open (M-56): Esc returns to the review's list there, as F3 does, so
    /// the line says so instead of offering to cancel.
    /// </summary>
    private static string DetailsKeys(bool details, string keys) =>
        details ? keys.Replace("Esc Cancel", "Esc List", StringComparison.Ordinal) : keys;

    /// <summary>
    /// A key line from key and label pairs, two spaces apart (L-30). Where the width is short the least important pairs (the
    /// highest ranks) give way first; the rest keep their order and their labels, at every width.
    /// </summary>
    private static string KeyPairs(int width, params (string Pair, int Rank)[] pairs)
    {
        var shown = pairs.ToList();
        string Line() => string.Join("  ", shown.Select(pair => pair.Pair));
        while (shown.Count > 1 && TerminalText.Width(Line()) > width)
            shown.Remove(shown.MaxBy(pair => pair.Rank));
        return Line();
    }

    /// <summary>
    /// Operations' keys that apply to the selected row (L-30): a question's, or the selected job's, and the pages (ranks 7 and
    /// up, which take the second key row where one is short, L-56); PgUp/PgDn where the list is longer than its page.
    /// </summary>
    private (string Pair, int Rank)[] OperationsKeys(IReadOnlyList<Job> jobs, bool paging)
    {
        var pairs = new List<(string, int)>();
        if (jobs.Count + _waitingQuestions.Count > 1) pairs.Add(("Up/Down Choose", 5));
        if (paging) pairs.Add(("PgUp/PgDn Page", 6));
        if (_questionRow >= 0 && _waitingQuestions.Count > 0) pairs.Add(("Enter Answer", 1));
        else if (jobs.Count > 0)
        {
            var job = jobs[Math.Clamp(_jobIndex, 0, jobs.Count - 1)];
            pairs.Add(("D Details", 2));
            if (job.Decision is { } pending && !pending.Task.IsCompleted) pairs.Add(("Enter Decide", 1));
            if (job.State == JobState.Running) pairs.Add(("P Pause", 4));
            else if (job.State is JobState.Pausing or JobState.Paused) pairs.Add(("P Resume", 4));
            if (!job.State.IsFinished()) pairs.Add(("C Cancel", 3));
            else if (job.CanUndo) pairs.Add(("U Undo", 6));
        }
        pairs.Add(("I Interrupted", 7));
        pairs.Add(("E Edits", 8));
        pairs.Add(("Y Hex recovery", 9));
        pairs.Add(("Esc Back", 0));
        return [.. pairs];
    }

    /// <summary>
    /// The first key line that fits the width (the third review: a fixed line dropped its last keys at 80 columns), measured
    /// as this host shows it: GNOME's route for F10, "Ctrl+Q twice", is 9 cells longer, and a line that fit before its
    /// routes was cut after them (review round 3, L7).
    /// </summary>
    private string FitKeys(int width, params string[] variants)
    {
        foreach (string variant in variants)
            if (TerminalText.Width(HostText(variant)) <= width) return variant;
        return variants[^1];
    }

    /// <summary>The first line that fits, measured as written: for static key rows that name no chord a host takes.</summary>
    private static string FitKeysAsWritten(int width, params string[] variants)
    {
        foreach (string variant in variants)
            if (TerminalText.Width(variant) <= width) return variant;
        return variants[^1];
    }

    /// <summary>
    /// A long note on one row: its first sentence, which says what happened, with "(D shows all)" when more follows, so
    /// the row never ends mid-word.
    /// </summary>
    private string FitNote(string message)
    {
        string text = TerminalText.Evidence(message);
        int end = text.IndexOf(". ", StringComparison.Ordinal);
        string first = end > 0 ? text[..(end + 1)] : text;
        const string More = " (D shows all)";
        if (TerminalText.Width(first + More) <= _width - 1) return first + More;
        return TerminalText.TailCell(first, Math.Max(10, _width - 1 - More.Length)) + More;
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
                ? "Failed · D details; check committed roots above"
                : "Interrupted · D details; inspect recovery before retrying",
                tone: FrameTone.Warning);
        }
        else if (!job.TotalsFinal && !job.State.IsFinished())
        {
            frame.Put(row, 0, $"Counting scope  {UiCount(workDone)} / {UiCount(workTotal)}+ work bytes known",
                tone: FrameTone.Muted);
        }
        else
        {
            bool completed = job.State is JobState.Completed or JobState.CompletedWithIssues;
            int percent = completed ? 100 : (int)Math.Floor(100 * estimate.Fraction);
            int cells = _width >= 80 ? 16 : 10;
            int filled = (int)Math.Floor(cells * percent / 100.0);
            string label = job.State == JobState.Canceled
                ? $"Stopped   {percent,3}% [" : $"Accounted {percent,3}% [";
            int x = TerminalText.Width(label);
            frame.Put(row, 0, label, tone: FrameTone.Muted);
            frame.Put(row, x, new string('█', filled), tone: job.State == JobState.CompletedWithIssues
                ? FrameTone.Warning : FrameTone.Success);
            frame.Put(row, x + filled, new string('░', cells - filled), tone: FrameTone.Muted);
            frame.Put(row, x + cells, "]", tone: FrameTone.Muted);
            if (job.State == JobState.Running && !job.IsPaused)
            {
                string pace = job.BytesPerSecond is > 1024 and var speed ? "  " + TransferRate(speed) : "";
                string remaining = estimate switch
                {
                    { Likely: { } likely, Pessimistic: { } pessimistic } =>
                        "  ETA " + Duration(likely) + (pessimistic > likely + TimeSpan.FromSeconds(1)
                            ? "–" + Duration(pessimistic) : ""),
                    { Note: ProgressNote.Measuring } => "  measuring…",
                    { Note: ProgressNote.Stalled } => "  waiting for progress",
                    { Note: ProgressNote.Finishing } => "  finishing…",
                    _ => "",
                };
                // The estimate in words (I-16) is longer than "180m": where the row cannot hold its range, the likely end alone.
                if (estimate is { Likely: { } only } && x + cells + 1 + TerminalText.Width(pace + remaining) > _width)
                    remaining = "  ETA " + Duration(only);
                frame.Put(row, x + cells + 1, pace + remaining, tone: FrameTone.Muted);
            }
        }
        if (!job.State.IsFinished() && job.CurrentItem is { Length: > 0 } current)
        {
            string path = current.TrimEnd('/', '\\');
            string name = Path.GetFileName(path);
            frame.Put(bottom - 1, 0, "Current  " + TerminalText.Evidence(name.Length == 0 ? path : name),
                tone: FrameTone.Target);
        }
    }

    private static string TransferRate(double bytesPerSecond) => bytesPerSecond >= 1_048_576
        ? (bytesPerSecond / 1_048_576).ToString("0.0", CultureInfo.InvariantCulture) + " MiB/s"
        : (bytesPerSecond / 1024).ToString("0.0", CultureInfo.InvariantCulture) + " KiB/s";

    /// <summary>
    /// An estimate in words a person reads at a glance (I-16): "45 s", "12 min", "3 h 00 min", "2 d 04 h", never "180m";
    /// each rounded up at its own unit.
    /// </summary>
    internal static string Duration(TimeSpan time)
    {
        if (time.TotalSeconds < 60) return $"{(int)Math.Ceiling(Math.Max(0, time.TotalSeconds))} s";
        long minutes = (long)Math.Ceiling(time.TotalMinutes);
        if (minutes < 60) return $"{minutes} min";
        if (minutes < 48 * 60) return $"{minutes / 60} h {minutes % 60:00} min";
        long hours = (long)Math.Ceiling(time.TotalHours);
        return $"{hours / 24} d {hours % 24:00} h";
    }

    /// <summary>
    /// A job's counts, failures and skips first, on as many rows as they need (M-64): one long row lost the failed and skipped
    /// counts off its end at 80 columns, and the verify totals at 60.
    /// </summary>
    private List<string> OperationDetailCountRows(Job job)
    {
        string[] counts =
        [
            $"Items {UiCount(job.ItemsFailed)} failed, {UiCount(job.ItemsSkipped)} skipped, {UiCount(job.ItemsDone)} done",
            $"Roots {UiCount(job.FailedRootCount)} failed/skipped, {UiCount(job.CompletedRootCount)} committed of {UiCount(job.Request.Sources.Count)}",
            $"Bytes {UiCount(job.BytesDone)} / {UiCount(job.BytesTotal)}" + ReadableBytes(job.BytesDone, job.BytesTotal),
            $"Verified {UiCount(job.VerifyBytesDone)} / {UiCount(job.VerifyBytesTotal)}" +
                ReadableBytes(job.VerifyBytesDone, job.VerifyBytesTotal),
        ];
        var countRows = new List<string>();
        foreach (string part in counts)
            if (countRows.Count > 0 && TerminalText.Width(countRows[^1] + "   " + part) <= _width - 1) countRows[^1] += "   " + part;
            else countRows.Add(part);
        return countRows;
    }

    /// <summary>Exact byte counts' readable form beside them (I-16), from a kibibyte on: " (1.2 MiB / 3.3 MiB)".</summary>
    private static string ReadableBytes(long done, long total) =>
        Math.Max(done, total) < 1024 ? "" : $" ({TerminalText.Bytes(done)} / {TerminalText.Bytes(total)})";

    /// <summary>The roots or issues a job's details list at once: PgUp and PgDn step by exactly these rows (L-55).</summary>
    private int OperationDetailListRows(Job job) =>
        Math.Max(1, _height - 13 - Math.Max(0, OperationDetailCountRows(job).Count - 2));

    private void DrawOperationDetail(TerminalFrame frame)
    {
        if (_operationDetailJob is not { } job) return;
        var totals = job.IssueTotals;
        frame.Put(0, 0, $"=^.^=  {job.ShortId}  {TerminalText.Evidence(job.Title)}", true, tone: FrameTone.Accent);
        var stateTone = job.State is JobState.CompletedWithIssues or JobState.Failed or JobState.Interrupted
            ? FrameTone.Warning : job.State == JobState.Completed ? FrameTone.Success : FrameTone.Default;
        frame.Put(1, 0, $"{KindText(job.Kind)} / {job.State.Describe()}", tone: stateTone);
        // The summary has its own row, so its counts are not cut off.
        frame.Put(2, 0, TerminalText.Evidence(job.Summary), limit: _width, tone: stateTone);
        var countRows = OperationDetailCountRows(job);
        for (int i = 0; i < countRows.Count; i++) frame.Put(3 + i, 0, countRows[i], limit: _width);
        int extra = Math.Max(0, countRows.Count - 2);
        frame.Put(5 + extra, 0, job.Request.Destination is { } destination
            ? "Destination base " + TerminalText.PathEvidence(destination.Path)
            : "No destination path in this request", limit: _width, tone: FrameTone.Target);
        frame.Put(6 + extra, 0, $"{(_operationIssues ? "  Roots" : "> Roots")} {UiCount(job.Request.Sources.Count)}    " +
            $"{(_operationIssues ? "> Issues" : "  Issues")} {UiCount(totals.Total)}" +
            (totals.Omitted > 0 ? $" ({UiCount(totals.Omitted)} older details omitted)" : ""),
            true, tone: totals.Error > 0 || totals.Warning > 0 ? FrameTone.Warning : FrameTone.Mark);

        int rows = OperationDetailListRows(job);
        int count = _operationIssues ? totals.Retained : job.Request.Sources.Count;
        int selected = Math.Clamp(_operationIssues ? _operationIssueIndex : _operationRootIndex, 0, Math.Max(0, count - 1));
        int first = Math.Min(selected, Math.Max(0, count - rows));
        if (count == 0)
            frame.Put(7 + extra, 0, _operationIssues ? "No retained issue details." : "This job has no source roots.", tone: FrameTone.Muted);
        else if (_operationIssues)
        {
            var issues = job.ReadIssues(first, rows);
            for (int i = 0; i < issues.Count; i++)
            {
                var issue = issues[i];
                // The item's name leads its row (a verification lists many files); the full path is in the detail below.
                string name = string.IsNullOrEmpty(issue.Path) ? "" :
                    Path.GetFileName(Path.TrimEndingDirectorySeparator(issue.Path)) is { Length: > 0 } leaf ? leaf + ": " : "";
                int clicked = first + i;
                ClickRow(7 + extra + i, () => { _operationIssueIndex = clicked; _detailOffset = 0; }); // L-66.
                if (first + i == selected) frame.Focus = (0, 7 + extra + i); // M-65.
                frame.Put(7 + extra + i, 0, $"{(first + i == selected ? ">" : " ")} {UiCount(first + i + 1)}. {issue.Severity}: {OutcomeText(issue.Outcome)}  " +
                    TerminalText.Evidence(name + issue.Message), first + i == selected,
                    tone: issue.Severity >= IssueSeverity.Warning ? FrameTone.Warning : FrameTone.Muted);
            }
            var selectedIssue = job.ReadIssues(selected, 1).FirstOrDefault();
            if (selectedIssue is not null)
            {
                var detail = new List<(string, FrameTone)>
                {
                    ("Path " + TerminalText.PathEvidence(selectedIssue.Path), FrameTone.Target),
                    ("Message " + TerminalText.Evidence(selectedIssue.Message), FrameTone.Default),
                    ("Recorded as " + OutcomeText(selectedIssue.Outcome) +
                        (selectedIssue.Certainty is { } certainty ? "; certainty " + TerminalText.Evidence(certainty) : ""),
                        selectedIssue.Severity >= IssueSeverity.Warning ? FrameTone.Warning : FrameTone.Muted),
                };
                if (selectedIssue.SourcePath is { } source) detail.Add(("Source " + TerminalText.PathEvidence(source), FrameTone.Default));
                if (selectedIssue.TargetPath is { } target) detail.Add(("Target " + TerminalText.PathEvidence(target), FrameTone.Target));
                if (selectedIssue.CommittedEffect is { } effect) detail.Add(("Effect " + TerminalText.Evidence(effect), FrameTone.Success));
                DrawDetails(frame, detail, _height - 6, _height - 1);
            }
        }
        else
        {
            for (int i = first; i < Math.Min(count, first + rows); i++)
            {
                var outcome = job.RootOutcomeAt(i);
                string status = RootOutcomeText(outcome, job.State, job.Kind);
                int clicked = i;
                ClickRow(7 + extra + i - first, () => { _operationRootIndex = clicked; _detailOffset = 0; }); // L-66.
                if (i == selected) frame.Focus = (0, 7 + extra + i - first); // M-65.
                frame.Put(7 + extra + i - first, 0, $"{(i == selected ? ">" : " ")} {UiCount(i + 1)}. {status}  " +
                    SourceEvidence(job, i), i == selected,
                    tone: outcome == JobRootOutcome.Failed || outcome == JobRootOutcome.CompletedAndFailed
                        ? FrameTone.Warning : outcome == JobRootOutcome.Completed ? FrameTone.Success : FrameTone.Muted);
            }
            var detail = new List<(string, FrameTone)>
            {
                ("Source " + SourceEvidence(job, selected), FrameTone.Default),
                ("Outcome " + RootOutcomeText(job.RootOutcomeAt(selected), job.State, job.Kind), FrameTone.Target),
            };
            if (job.Kind == JobKind.Permissions && job.PermissionResults.ElementAtOrDefault(selected) is { } permission)
            {
                string kind = permission.Components.Any(component => component.Section == PermissionSections.Defaults)
                    ? "Default ACL" : permission.Components.Any(component => component.Section == PermissionSections.Access)
                    ? "Access ACL" : permission.Components.Any(component => component.Section == PermissionSections.Mode)
                        ? "Mode change" : "Permission change";
                // Outcomes in words, as the desktop's report says them (L-03): "Failed before change", never "FailedBeforeChange".
                detail.Add((kind + " · " + PermissionWords.Verdict(permission.Verdict), permission.Verdict is PermissionVerdict.Verified or
                    PermissionVerdict.AlreadyMatching ? FrameTone.Success : FrameTone.Warning));
                foreach (var component in permission.Components)
                    detail.Add(("Native " + (component.NativeCall ?? "No call") + " · " + PermissionWords.Verdict(component.Verdict) +
                        " · " + PermissionWords.Verification(component.Verification), component.Verdict == PermissionVerdict.Verified
                        ? FrameTone.Success : FrameTone.Warning));
            }
            if (job.Request.Destination is { } destinationPath)
            {
                if (job.Request.Sources.Count == 1 && destinationPath.IsFileSystem &&
                    job.Kind is JobKind.Copy or JobKind.Move && job.SourceEvidenceAt(0) is { } sourcePath)
                {
                    string name = job.Request.NewName ?? Path.GetFileName(sourcePath);
                    detail.Add(("Requested target " + TerminalText.PathEvidence(Path.Join(destinationPath.Path, name)), FrameTone.Target));
                }
                else detail.Add(("Destination base " + TerminalText.PathEvidence(destinationPath.Path), FrameTone.Target));
            }
            DrawDetails(frame, detail, _height - 6, _height - 1);
        }
        // G's pending check, or why it did nothing, on the page's own row: it draws no status (review round 5, #6).
        if (_operationDetailMessage is { } said)
            frame.Put(_height - 2, 0, TerminalText.PadCell(TerminalText.Cell(TerminalText.Evidence(said), _width), _width),
                tone: FrameTone.Warning);
        // In vi mode G is the end: Go to is in the palette, on : (M-47).
        string go = _viKeys ? ":" : "G";
        frame.Put(_height - 1, 0, FitKeys(_width,
            (_operationIssues ? go + " Go to item  " : "") + "R Roots  I Issues  Up/Down  PgUp/PgDn  Left/Right Text  Esc Jobs",
            _operationIssues
                ? go + " Item R Roots I Issues Up/Dn PgUp/Dn L/R Text Esc Jobs"
                : "R Roots I Issues Up/Down PgUp/PgDn L/R Text Esc Jobs"),
            tone: FrameTone.Accent);
    }

    private static string RootOutcomeText(JobRootOutcome outcome, JobState state, JobKind kind) => outcome switch
    {
        JobRootOutcome.Completed => "Committed",
        JobRootOutcome.Failed => "Failed / skipped",
        JobRootOutcome.CompletedAndFailed => "Committed + failed receipts",
        // A verification only reads: it has nothing to commit, and its summary is its outcome.
        _ when kind == JobKind.VerifyChecksums && state.IsFinished() => "Read only: " + state.Describe(),
        _ => state.IsFinished() ? "No completion recorded" : "Pending",
    };

    /// <summary>A step outcome in words: PartiallyApplied reads "partially applied".</summary>
    private static string OutcomeText(StepOutcome outcome) => outcome switch
    {
        StepOutcome.Committed => "done",
        StepOutcome.CanceledBeforeChange => "canceled before any change",
        _ => KindText(outcome.ToString()).ToLowerInvariant(),
    };

    /// <summary>A job kind in words: VerifyChecksums reads "Verify checksums".</summary>
    private static string KindText(JobKind kind) => KindText(kind.ToString());

    /// <summary>An identifier in words: VerifyChecksums reads "Verify checksums".</summary>
    private static string KindText(string name)
    {
        var text = new System.Text.StringBuilder(name.Length + 4);
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i])) text.Append(' ').Append(char.ToLowerInvariant(name[i]));
            else text.Append(name[i]);
        }
        return text.ToString();
    }

    private string SourceEvidence(Job job, int index)
    {
        if (index < JobJournal.HeaderSampleSize && job.SourceEvidenceAt(index) is { } headerPath)
            return TerminalText.PathEvidence(headerPath);
        if (_rootEvidence.TryGetValue(job, out var retained))
        {
            if (retained.TryGet(index, out var path) && path is not null) return TerminalText.PathEvidence(path);
            if (retained.IsPending) return "(indexing source paths…)";
            if (retained.Problem is { } problem) return "(source name unavailable: " + TerminalText.Evidence(problem) + ")";
        }
        return job.SourceEvidenceAt(index) is { } live ? TerminalText.PathEvidence(live)
            : "(source name no longer retained for this root)";
    }

    /// <summary>A time as people here read it: local, to the second.</summary>
    private static string LocalTime(DateTime? utc) =>
        utc is { } value ? value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) : "unknown time";

    /// <summary>
    /// A decision message's lines (M-61): its own line breaks start new lines, each escaped alone; escaped whole, they showed
    /// as \u{A}. A name in a message may hold a line break on Unix: where the request's own path does, the message stays
    /// escaped whole, so such a name cannot start a line that reads as FileCat's.
    /// </summary>
    private static IEnumerable<string> DecisionMessageLines(DecisionRequest request)
    {
        string[] paths = request switch
        {
            ConfirmRequest confirm => [confirm.Path],
            ErrorRequest error => [error.Path],
            ConflictRequest conflict => [conflict.SourcePath, conflict.DestinationPath],
            _ => [],
        };
        if (paths.Any(path => path.Contains('\n') || path.Contains('\r'))) return [TerminalText.Evidence(request.Message)];
        var lines = request.Message.Split(["\r\n", "\n", "\r"], StringSplitOptions.None).ToList();
        while (lines.Count > 1 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines.Select(TerminalText.Evidence);
    }

    private void DrawDecision(TerminalFrame frame)
    {
        if (_decision is not { } pending) return;
        // The title's own rule replaces the one that was drawn under it (M-37: one rule per title).
        frame.Put(0, 0, $"{pending.Job.ShortId}  {TerminalText.Evidence(pending.Request.Title)}", true, tone: FrameTone.Warning);
        var details = DecisionMessageLines(pending.Request).Select(line => (line, FrameTone.Default)).ToList();
        if (pending.Request is ConflictRequest conflict)
        {
            details.Add(("", FrameTone.Default));
            details.Add(("Incoming " + TerminalText.PathEvidence(conflict.SourcePath), FrameTone.Target));
            details.Add(($"  {Many(conflict.Incoming.Size, "byte")}  {LocalTime(conflict.Incoming.ModifiedUtc)}", FrameTone.Muted));
            details.Add(("Existing " + TerminalText.PathEvidence(conflict.DestinationPath), FrameTone.Mark));
            details.Add(($"  {Many(conflict.Existing.Size, "byte")}  {LocalTime(conflict.Existing.ModifiedUtc)}", FrameTone.Muted));
            if (conflict.SuggestedIncomingName is { } renamed)
                details.Add(("Keep both uses " + TerminalText.Evidence(renamed), FrameTone.Default));
            if (CanRenameReviewedExisting(pending, conflict))
            {
                details.Add(("E moves the old file to " + TerminalText.Evidence(conflict.SuggestedExistingName!) +
                    "; incoming takes its name.", FrameTone.Mark));
                details.Add(("If the incoming move fails, the old file stays at that sibling name.", FrameTone.Muted));
            }
            if (conflict.CanReplace && !conflict.TypeMismatch && !conflict.SameItem)
            {
                if (ReplaceDeletesOld(conflict))
                {
                    details.Add(("Replace deletes the old file after the incoming file is published; no copy is kept.", FrameTone.Warning));
                    details.Add(("Undo cannot restore the old bytes. Operations shows any recovery file.", FrameTone.Warning));
                    // Apply-to-all replaces every later conflict of this kind the same way (H-10).
                    if (_applyToAll)
                        details.Add(("With A on, every later conflict of this kind in this job is replaced the same way, each old " +
                            "file deleted. R then asks for replace typed.", FrameTone.Warning));
                }
                else
                    details.Add(($"Replace keeps the existing file: it moves to {RecycleText.Destination} (restorable), or stays beside " +
                        "it as a hidden .filecat-replaced-….bak where none can take it. Operations says where.", FrameTone.Muted));
            }
            frame.Put(_height - 4, 0, "Default: Skip", true, tone: FrameTone.Target);
            // Every key stays named at 60 columns: shorter labels before any key is lost (L-57).
            var keys = new List<(string Long, string Short)> { ("Enter Skip", "Enter Skip") };
            if (conflict.CanReplace && !conflict.TypeMismatch && !conflict.SameItem) keys.Add(("R Replace", "R Replace"));
            if (conflict.SuggestedIncomingName is not null) keys.Add(("K Keep both", "K Both"));
            if (CanRenameReviewedExisting(pending, conflict)) keys.Add(("E Move old aside", "E Aside"));
            keys.Add(("C Cancel job", "C Cancel job"));
            frame.Put(_height - 3, 0, FitKeys(_width, string.Join("   ", keys.Select(key => key.Long)),
                string.Join("  ", keys.Select(key => key.Long)), string.Join("  ", keys.Select(key => key.Short))));
            frame.Put(_height - 2, 0, $"A Apply to this conflict type in this job {(_applyToAll ? "yes" : "no")}");
            if (_decisionAsking)
            {
                frame.Put(_height - 4, 0, TerminalText.PadCell(TerminalText.Cell(_decisionProblem ?? TypeWordRule("replace"), _width), _width),
                    tone: FrameTone.Warning);
                PutField(frame, _height - 3, TypeWordLabel("replace"), FrameTone.Warning);
                frame.Put(_height - 2, 0, TerminalText.PadCell("Type replace, then Enter   Esc Back to the choices", _width),
                    tone: FrameTone.Warning);
            }
        }
        else if (pending.Request is ErrorRequest error)
        {
            frame.Put(_height - 4, 0, "Default: Skip", true, tone: FrameTone.Target);
            frame.Put(_height - 3, 0, "Enter Skip" + (error.CanRetry ? "   R Retry" : "") + "   C Cancel job");
            frame.Put(_height - 2, 0, $"A Skip later {TerminalText.Evidence(error.ErrorClass)} errors in this job {(_applyToAll ? "yes" : "no")}");
        }
        else if (pending.Request is ConfirmRequest confirm)
        {
            var choices = new (DecisionAction Action, string Label)[]
            {
                (DecisionAction.Retry, "R Retry"), (DecisionAction.Skip, "S Skip"), (DecisionAction.Proceed, "P " + (confirm.ProceedLabel ?? "Proceed")),
                (DecisionAction.FollowLink, "F Follow link"), (DecisionAction.KeepSource, "K Keep source"),
                (DecisionAction.CreateJunction, "J Create junction"), (DecisionAction.CancelJob, "C Cancel job"),
            };
            // The default in words, as its key names it, never the enum's name ("CancelJob"); Retry has its own key (L-57).
            string defaultLabel = confirm.Actions.Contains(confirm.InitialAction) &&
                choices.FirstOrDefault(choice => choice.Action == confirm.InitialAction).Label is { Length: > 2 } label ? label[2..] : "Cancel job";
            frame.Put(_height - 4, 0, "Enter " + defaultLabel, true, tone: FrameTone.Target);
            frame.Put(_height - 3, 0, TerminalText.Cell(string.Join("   ", choices.Where(c => confirm.Actions.Contains(c.Action)).Select(c => c.Label)), _width));
            if (confirm.OffersApplyToAll)
                frame.Put(_height - 2, 0, $"A Apply to this question type in this job {(_applyToAll ? "yes" : "no")}");
        }
        else frame.Put(_height - 3, 0, "C Cancel job");
        DrawDetails(frame, details, 2, _height - 5);
        // A vi motion pressed here answers nothing, and says so until the next key (M-47).
        frame.Put(_height - 1, 0, _decisionViNote ?? "PgUp/PgDn Details   Esc Back to Operations", limit: _width,
            tone: _decisionViNote is null ? FrameTone.Default : FrameTone.Warning);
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
        string title = _interrupted.ElementAtOrDefault(_interruptedIndex)?.IsPermissions == true
            ? "=^.^=  INTERRUPTED JOBS / READ ONLY"
            : "=^.^=  INTERRUPTED JOBS / RECOVERY";
        frame.Put(0, 0, title, true, tone: FrameTone.Accent);
        string caution = "Unproven artifacts are retained for review.";
        // "None found" only once the scan finished: while it runs, and after it was refused, the page says so (H-11).
        if (_interrupted.Count == 0 && _interruptedScan == InterruptedScan.Scanning)
            frame.Put(2, 0, "Scanning the journals for interrupted jobs…", tone: FrameTone.Muted);
        else if (_interrupted.Count == 0 && _interruptedScan == InterruptedScan.Failed)
            foreach (var (line, row) in TerminalText.WordWrap("Scan failed: " + TerminalText.Evidence(_interruptedScanProblem),
                Math.Max(20, _width - 1)).Take(3).Select((line, row) => (line, row)))
                frame.Put(2 + row, 0, line, tone: FrameTone.Warning);
        else if (_interrupted.Count == 0)
        {
            frame.Put(2, 0, "No interrupted jobs found.");
            if (_recentlyEnded.Count > 0)
            {
                frame.Put(4, 0, FitKeys(_width, "Jobs that ended in the last day (a lost terminal or a signal cancels running jobs cleanly):",
                "Ended in the last day (a hangup or signal cancels cleanly):"),
                    limit: _width, tone: FrameTone.Muted);
                for (int i = 0; i < _recentlyEnded.Count && 5 + i < _height - 3; i++)
                    frame.Put(5 + i, 2, TerminalText.Evidence(_recentlyEnded[i]), limit: _width - 2);
            }
        }
        else
        {
            var item = _interrupted[_interruptedIndex];
            if (item.PermissionReview is { } permissions)
            {
                caution = "Inspect the current object before a new permission review; no call is replayed here.";
                var facts = new List<string>
                {
                    $"{UiCount(_interruptedIndex + 1)}/{UiCount(_interrupted.Count)}  Permissions and ownership",
                    "Private journal " + TerminalText.PathEvidence(item.JournalPath),
                    $"{Many(item.SourceCount, "original object")}; {Many(permissions.Calls.Count, "native intent")}",
                    permissions.Damaged ? "Journal is damaged or incomplete; outcomes are uncertain." :
                        "Retained call outcomes are historical evidence, not current permissions.",
                };
                int firstSource = Math.Max(0, _artifactIndex - 2);
                facts.AddRange(item.Sources.Skip(firstSource).Take(6).Select((path, offset) =>
                    (firstSource + offset == _artifactIndex ? "> " : "  ") +
                    $"Original {UiCount(firstSource + offset + 1)} " + TerminalText.PathEvidence(path)));
                if (_permissionCurrentBusy) facts.Add("Reading the current path and native identity…");
                else if (_permissionCurrent is { } current)
                {
                    if (OperatingSystem.IsWindows())
                    {
                        facts.Add("Current owner SID  " + TerminalText.Evidence(current.OwnerId ?? "unavailable"));
                        facts.Add("Current DACL  " + (current.WindowsAclForm switch
                        {
                            WindowsDaclForm.Null => "NULL · unrestricted discretionary access",
                            WindowsDaclForm.Absent => "absent",
                            WindowsDaclForm.Entries => $"{UiCount(current.WindowsAccessEntries.Length)} access rules",
                            _ => current.AccessStatus?.ToString() ?? "unavailable",
                        }));
                        facts.AddRange(current.WindowsAccessEntries.Take(8).Select(entry =>
                            $"  {entry.Kind}  " + TerminalText.Evidence(entry.Principal?.Id ?? "uninterpreted") +
                            (entry.Mask is { } mask ? $"  mask 0x{mask:X8}" : "  mask unavailable") +
                            $"  flags 0x{entry.Flags:X2}"));
                        if (current.WindowsAccessEntries.Length > 8)
                            facts.Add($"{UiCount(current.WindowsAccessEntries.Length - 8)} additional DACL rules are not shown here.");
                    }
                    else if (OperatingSystem.IsMacOS())
                    {
                        facts.Add("Current mode " + (current.Mode is { } bits ? ModeOctal(bits) + " " + ModeRights(bits) : "unavailable"));
                        facts.Add("Current owner UID  " + TerminalText.Evidence(current.OwnerId ?? "unavailable"));
                        facts.Add("Current extended ACL  " + (current.AccessStatus switch
                        {
                            PermissionReadStatus.Absent => "absent; mode bits govern access",
                            PermissionReadStatus.Present => $"{UiCount(current.DarwinAccessEntries.Length)} access rules",
                            _ => current.AccessStatus?.ToString() ?? "unavailable",
                        }));
                        facts.AddRange(current.DarwinAccessEntries.Take(8).Select(entry =>
                            $"  {entry.Kind}  " + TerminalText.Evidence(entry.Principal.Id) +
                            $"  rights 0x{entry.Rights:X8}  flags 0x{entry.Flags:X8}"));
                        if (current.DarwinAccessEntries.Length > 8)
                            facts.Add($"{UiCount(current.DarwinAccessEntries.Length - 8)} additional ACL rules are not shown here.");
                    }
                    else
                    {
                        facts.Add("Current mode " + (current.Mode is { } bits ? ModeOctal(bits) + " " + ModeRights(bits) : "unavailable"));
                        if (current.AccessStatus == PermissionReadStatus.Absent)
                            facts.Add("Current access ACL  no extended entries; mode bits govern access");
                        else if (current.AccessStatus == PermissionReadStatus.Present && current.AccessEntries.IsEmpty)
                            facts.Add("Current access ACL  present, but its entries use an unsupported format");
                        else if (current.AccessStatus == PermissionReadStatus.Present)
                        {
                            var mask = current.AccessEntries.FirstOrDefault(row => row.Tag == PosixAclTag.Mask);
                            facts.Add($"Current access ACL  {UiCount(current.AccessEntries.Length)} entries" +
                                (mask.Tag == PosixAclTag.Mask ? " · mask " + AclRights(mask.Rights) : ""));
                            var named = current.AccessEntries.Where(row => row.Tag is PosixAclTag.NamedUser or PosixAclTag.NamedGroup).ToArray();
                            facts.AddRange(named
                                .Take(8).Select(row => "  " + AclLabel(row) + "  " + AclRights(row.Rights) +
                                    (mask.Tag == PosixAclTag.Mask && PosixEffective(row, mask.Rights) != row.Rights
                                        ? "  effective " + AclRights(PosixEffective(row, mask.Rights)) : "")));
                            if (named.Length > 8) facts.Add($"{UiCount(named.Length - 8)} additional named ACL entries are not shown here.");
                        }
                        else facts.Add("Current access ACL  " + (current.AccessStatus?.ToString() ?? "unavailable"));
                        if (current.Identity?.Kind == PermissionObjectKind.Directory)
                        {
                            if (current.DefaultStatus == PermissionReadStatus.Absent)
                                facts.Add("Current default ACL  absent; new children use mode and umask");
                            else if (current.DefaultStatus == PermissionReadStatus.Present && current.DefaultEntries.IsEmpty)
                                facts.Add("Current default ACL  present in an unsupported format");
                            else if (current.DefaultStatus == PermissionReadStatus.Present)
                            {
                                var mask = current.DefaultEntries.FirstOrDefault(row => row.Tag == PosixAclTag.Mask,
                                    new(PosixAclTag.Mask, 7, null));
                                facts.Add($"Current default ACL  {UiCount(current.DefaultEntries.Length)} entries · future children only");
                                var named = current.DefaultEntries.Where(row => row.Tag is PosixAclTag.NamedUser or PosixAclTag.NamedGroup).ToArray();
                                facts.AddRange(named.Take(8).Select(row => "  default:" + AclLabel(row) + "  " + AclRights(row.Rights) +
                                    (PosixEffective(row, mask.Rights) != row.Rights
                                        ? "  effective " + AclRights(PosixEffective(row, mask.Rights)) : "")));
                                if (named.Length > 8) facts.Add($"{UiCount(named.Length - 8)} additional named default ACL entries are not shown here.");
                            }
                            else facts.Add("Current default ACL  " + (current.DefaultStatus?.ToString() ?? "unavailable"));
                        }
                    }
                    facts.Add("Current object " + (current.SameReviewedObject switch
                    {
                        true => "matches the recorded native identity",
                        false => "DIFFERS from the recorded native identity",
                        _ => "cannot be matched to a recorded native identity"
                    }));
                    if (current.Identity is { } identity) facts.Add("Observed identity " + TerminalText.Evidence(identity.Object.ToString()));
                    if (current.SecurityRevisionRelation is { } relation) facts.Add("Security revision  " + relation);
                    if (current.Problem is { } problem) facts.Add("Read note " + TerminalText.Evidence(problem));
                }
                else if (_permissionCurrentProblem is { } problem) facts.Add("Current read refused " + TerminalText.Evidence(problem));
                else facts.Add("R reads the current path and compares its identity with the retained intent.");
                // The retained calls and verdicts in words, and how many more the journal holds (L-58).
                facts.AddRange(permissions.Calls.Take(12).Select(call =>
                    $"Call {UiCount(call.Step)} target {UiCount(call.Target + 1)} {PermissionWords.Sections(call.Section)}: " +
                    (call.Outcome is { } recorded ? PermissionWords.Verdict(recorded) : "no outcome recorded") +
                    (call.NativeError is { } code ? $" (native error {code})" : "")));
                if (permissions.Calls.Count > 12)
                    facts.Add($"Not shown here: {Many(permissions.Calls.Count - 12, "more retained call")}.");
                facts.AddRange(permissions.ObjectVerdicts.Take(12).Select(pair =>
                    $"Object {UiCount(pair.Key + 1)}: {PermissionWords.Verdict(pair.Value)}"));
                if (permissions.ObjectVerdicts.Count > 12)
                    facts.Add($"Not shown here: {Many(permissions.ObjectVerdicts.Count - 12, "more object verdict")}.");
                DrawDetails(frame, facts, 2, _height - 3);
            }
            else if (item.ArchiveTransactions.HasRecords)
            {
                caution = DrawInterruptedArchive(frame, item);
            }
            else
            {
            if (OperatingSystem.IsWindows() && item.CopyArtifacts.Count > 0)
                caution = "Incomplete NTFS artifacts can be reviewed for exact native cleanup.";
            else if (!OperatingSystem.IsLinux() && item.CopyArtifacts.Count > 0)
                caution = "Copy artifacts are inspectable here; native cleanup is unavailable.";
            if (item.AnonymousCopies.Count > 0 && item.CopyArtifacts.Count == 0 &&
                item.StagingDirectories.Count == 0 && item.CopyDirectories.Count == 0)
                caution = "Unnamed copies closed on exit. Check the target before retrying.";
            var details = new List<string>
            {
                $"{UiCount(_interruptedIndex + 1)}/{UiCount(_interrupted.Count)}  {TerminalText.Evidence(item.Title)}",
                "Journal " + TerminalText.PathEvidence(item.JournalPath),
                $"{Many(item.SourceCount, "source root")}; {Many(item.CompletedSteps, "completed step")}",
                TerminalText.Evidence(item.TransferIntentProblem ?? "Open a fresh copy review to continue."),
            };
            // Paths quoted as path evidence, so a name's own spaces and quotes read as part of it (L-58).
            details.AddRange(item.Sources.Take(6).Select(path => "Source " + TerminalText.PathEvidence(path)));
            if (item.Sources.Count > 6) details.Add($"Not shown here: {Many(item.Sources.Count - 6, "more source root")}.");
            if (RecoverableTransferIntent.LocalDestination(item.Destination) is { } destination)
                details.Add("Destination " + TerminalText.PathEvidence(destination.Path));
            details.AddRange(item.FillDirectories.Take(6).Select(fill =>
                "Candidate direct-copy folder " + TerminalText.PathEvidence(fill.Source) + " -> " + TerminalText.PathEvidence(fill.Destination)));
            if (item.FillDirectoriesCut) details.Add("More direct-copy folders are recorded; candidates were not all inspected.");
            details.AddRange(item.StagingDirectories.Take(6).Select(path => "Stage directory " + TerminalText.PathEvidence(path)));
            if (item.CopyArtifacts.Count > 0)
                details.Add($"Named artifacts {UiCount(item.CopyArtifacts.Count)}; selected {UiCount(_artifactIndex + 1)}");
            int firstArtifact = Math.Max(0, _artifactIndex - 2);
            details.AddRange(item.CopyArtifacts.Skip(firstArtifact).Take(6).SelectMany((artifact, index) => new[]
            {
                (index + firstArtifact == _artifactIndex ? "> " : "  ") + "Created " + TerminalText.PathEvidence(artifact.Artifact),
                "Identity " + TerminalText.Evidence(artifact.Identity),
                artifact.ExpectedLength is { } length
                    ? $"Expected {UiCount(length)} B; {(OperatingSystem.IsWindows() ? "creation time" : "birth")} {artifact.BirthStamp}"
                    : "Legacy receipt: cleanup unavailable",
                "At inspection " + (_artifactPresence.Length > _interruptedIndex &&
                    _artifactPresence[_interruptedIndex].Length > index + firstArtifact
                    ? _artifactPresence[_interruptedIndex][index + firstArtifact] switch
                    {
                        CopyArtifactPresence.Matching => OperatingSystem.IsWindows()
                            ? "file ID and creation match; bytes unverified"
                            : "recorded object observed (read-only)",
                        CopyArtifactPresence.Different => "a different object occupies that path",
                        _ => "path missing or identity unavailable",
                    }
                    : "inspection pending"),
            }));
            if (item.CopyArtifactsCut) details.Add("More named copy artifacts are recorded in the journal.");
            details.AddRange(item.AnonymousCopies.Take(6).SelectMany(copy => new[]
            {
                "Unnamed copy for " + TerminalText.PathEvidence(copy.Destination),
                "Identity " + TerminalText.Evidence(copy.Identity),
            }));
            if (item.AnonymousCopiesCut) details.Add("More unnamed copies are recorded in the journal.");
            details.AddRange(item.CopyDirectories.Take(6).SelectMany((directory, index) => new[]
            {
                "Created folder " + TerminalText.PathEvidence(directory.Path),
                "Identity " + TerminalText.Evidence(directory.Identity),
                "At inspection " + (_directoryPresence.Length > _interruptedIndex &&
                    _directoryPresence[_interruptedIndex].Length > index
                    ? _directoryPresence[_interruptedIndex][index] switch
                    {
                        CopyDirectoryPresence.Matching => "recorded folder observed (read-only)",
                        CopyDirectoryPresence.Different => "a different folder occupies that path",
                        _ => "path missing, linked, or identity unavailable",
                    }
                    : "inspection pending"),
            }));
            if (item.CopyDirectoriesCut) details.Add("More created folders are recorded in the journal.");
            if (item.CopyReceiptsInvalid) details.Add("A journal record is damaged or has an unsupported copy receipt. Inspect the journal before any cleanup.");
            details.AddRange(item.CopyCleanupPending.Take(6).Select(pending =>
                "Cleanup interrupted; inspect retained path " + TerminalText.PathEvidence(pending.Quarantine)));
            if (item.CopyCleanupPendingCut) details.Add("More cleanup retention paths are recorded in the journal.");
            details.AddRange(item.OpenIntents.Take(6).SelectMany(step => step.RecoveryPath is { } recovery
                ? new[] { TerminalText.Evidence(step.Operation) + " " + TerminalText.PathEvidence(step.Path),
                    "Retained destination (inspect) " + TerminalText.PathEvidence(recovery) }
                : new[] { TerminalText.Evidence(step.Operation) + " " + TerminalText.PathEvidence(step.Path) }));
            DrawDetails(frame, details, 2, _height - 3);
            }
        }
        if (_cleanupOutcome is { } outcome)
        {
            // The outcome whole, wrapped above the key row, over whatever the details drew there (M-42).
            string text = TerminalText.Evidence(outcome) + (_cleanupRetained is { } kept ? " Retained: " + TerminalText.PathEvidence(kept) : "") +
                " F3 shows it in full.";
            var outcomeLines = TerminalText.Wrap(text, Math.Max(1, _width - 1)).ToList();
            int rows = Math.Min(outcomeLines.Count, Math.Max(1, _height - 6));
            // The cut mark of every review: ".." where '…' draws wide or the screen is ASCII (M-67).
            if (outcomeLines.Count > rows) outcomeLines = [.. outcomeLines.Take(rows - 1), TerminalText.CutMark + " F3 shows it in full."];
            for (int i = 0; i < outcomeLines.Count; i++)
                frame.Put(_height - 1 - outcomeLines.Count + i, 0, TerminalText.PadCell(outcomeLines[i], _width), limit: _width,
                    tone: FrameTone.Warning);
        }
        else
            frame.Put(_height - 2, 0, _interruptedMessage.Length != 0 ? TerminalText.Evidence(_interruptedMessage) : caution,
                limit: _width, tone: FrameTone.Warning);
        string keys = _interrupted.ElementAtOrDefault(_interruptedIndex) is { ArchiveTransactions.HasRecords: true } archiveJob &&
            ArchiveCleanupQualifies(archiveJob)
            ? FitKeys(_width, "Left/Right Job  C Review exact archive cleanup  PgUp/PgDn Evidence  Esc Back",
                "Left/Right Job  C Cleanup review  PgUp/PgDn Evidence  Esc Back",
                "Left/Right Job  C Cleanup  PgUp/PgDn Evidence  Esc Back")
            : _interrupted.ElementAtOrDefault(_interruptedIndex)?.ArchiveTransactions.HasRecords == true
            ? FitKeys(_width, "Left/Right Job  PgUp/PgDn Evidence  Esc Back", "Left/Right Job  PgUp/PgDn  Esc Back")
            // R reads the current object wherever ReadPermissionCurrent can: macOS too (L-58).
            : _interrupted.ElementAtOrDefault(_interruptedIndex)?.IsPermissions == true &&
            (OperatingSystem.IsLinux() || OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            ? FitKeys(_width, "Left/Right Job  Up/Down Source  R Inspect current  PgUp/PgDn Details  Esc Back",
                "Left/Right Job  Up/Down Source  R Inspect  PgUp/PgDn Details  Esc Back",
                "Left/Right Job  Up/Down Source  R Inspect  Esc Back")
            : _interrupted.ElementAtOrDefault(_interruptedIndex)?.IsPermissions == true
            ? FitKeys(_width, "Left/Right Job  Up/Down Source  PgUp/PgDn Details  Esc Back",
                "Left/Right Job  Up/Down Source  Esc Back")
            : OperatingSystem.IsLinux() || OperatingSystem.IsWindows()
            ? FitKeys(_width, "Left/Right Job  Up/Down Artifact  C Cleanup review  PgUp/PgDn Details  Esc Back",
                "Left/Right Job  Up/Down Artifact  C Cleanup  PgUp/PgDn  Esc Back",
                "Left/Right Job  Up/Down Artifact  C Cleanup  Esc Back")
            : FitKeys(_width, "Left/Right Job  Up/Down Artifact  PgUp/PgDn Details  Esc Back",
                "Left/Right Job  Up/Down Artifact  PgUp/PgDn  Esc Back");
        frame.Put(_height - 1, 0, keys, tone: FrameTone.Accent);
    }

    private string DrawInterruptedArchive(TerminalFrame frame, InterruptedJob item)
    {
        var recovery = item.ArchiveTransactions;
        var details = new List<(string Text, FrameTone Tone)>
        {
            ($"{UiCount(_interruptedIndex + 1)}/{UiCount(_interrupted.Count)}  " + TerminalText.Evidence(item.Title), FrameTone.Accent),
            ("Journal  " + TerminalText.PathEvidence(item.JournalPath), FrameTone.Muted),
        };
        if (recovery.Problem is { Length: > 0 } problem)
            details.Add(("Record problem  " + TerminalText.Evidence(problem), FrameTone.Warning));
        details.Add(($"{Many(recovery.Transactions.Count, "recorded archive transaction")}; " +
            (recovery.RequiresReview ? "recovery review required" : "transaction resolved"), FrameTone.Warning));
        foreach (var transaction in recovery.Transactions.Take(2))
        {
            details.Add(("RECORDED PHASE  " + transaction.Phase, FrameTone.Mark));
            details.Add(("ARCHIVE · public name  " + TerminalText.PathEvidence(transaction.ArchivePath), FrameTone.Target));
            details.Add(("STAGE · private name  " + TerminalText.PathEvidence(transaction.StagePath), FrameTone.Warning));
            if (transaction.RetainedPath is { } retained)
                details.Add(("RETAINED · previous version  " + TerminalText.PathEvidence(retained), FrameTone.Warning));
            if (transaction.Original is { } original)
                details.Add(("Recorded original SHA-256  " + original.Sha256, FrameTone.Muted));
            if (transaction.Published is { } published)
                details.Add(("Recorded published SHA-256  " + published.Sha256, FrameTone.Muted));
            foreach (var sidecar in transaction.Sidecars.Take(6))
                details.Add(("PRIVATE SIDECAR  " + TerminalText.PathEvidence(sidecar.Path), FrameTone.Muted));
            if (transaction.Sidecars.Count > 6)
                details.Add(($"{Many(transaction.Sidecars.Count - 6, "more private sidecar")} recorded.", FrameTone.Muted));
            foreach (var unresolved in transaction.UnresolvedArtifacts.Take(6))
                details.Add(("UNRESOLVED  " + TerminalText.PathEvidence(unresolved), FrameTone.Warning));
        }
        if (recovery.Transactions.Count > 2)
            details.Add(($"{Many(recovery.Transactions.Count - 2, "more transaction")}; inspect the journal.", FrameTone.Warning));
        // C is promised only where it acts: on Linux and macOS, for a journal that qualifies (L-58).
        bool cleanable = ArchiveCleanupQualifies(item);
        details.Add((cleanable ? "Recorded names are evidence only. C opens the native cleanup review."
            : OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()
                ? "Recorded names are evidence only. This journal does not qualify for native cleanup; keep the records."
                : "Recorded names are evidence only. Native archive cleanup is not available on this system; keep the records.",
            FrameTone.Warning));
        DrawDetails(frame, details, 2, _height - 3);
        return cleanable ? "Archive evidence is read only. Exact cleanup requires a fresh native review and your approval."
            : "Archive evidence is read only. Nothing is removed from here.";
    }

    /// <summary>Whether C can open a native cleanup review for an interrupted archive job: Linux and macOS only, and only
    /// for a journal whose records qualify. The key row, the note and the key itself ask the same question.</summary>
    private static bool ArchiveCleanupQualifies(InterruptedJob job) =>
        (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && ArchiveRetainedRecoveryPolicy.Classify(job) is
            ArchiveRetainedRecoveryKind.CreationCleanup or ArchiveRetainedRecoveryKind.ExchangeCleanup or
            ArchiveRetainedRecoveryKind.DiscardUnpublished;

    private void DrawCleanupConfirm(TerminalFrame frame)
    {
        frame.Put(0, 0, _pendingCleanupReview is null ? "Delete incomplete copy artifact?" :
            "Finish interrupted copy cleanup?", true, tone: FrameTone.Warning);
        if (_cleanupJob is not { } job || _cleanupReview is null && _pendingCleanupReview is null) return;
        var receipt = _cleanupReview?.Receipt ?? _pendingCleanupReview!.Receipt;
        long observedLength = _cleanupReview?.ObservedLength ?? _pendingCleanupReview!.ObservedLength;
        string ownedPath = _pendingCleanupReview?.Pending.Quarantine ?? receipt.Artifact;
        var details = new[]
        {
            "Interrupted job " + TerminalText.Evidence(job.Title),
            // Paths as path evidence (M-59): quoted, separators as themselves and a name's trailing spaces as code points.
            "Recorded source " + TerminalText.PathEvidence(receipt.Source),
            "Reviewed destination " + TerminalText.PathEvidence(receipt.Destination),
            "Owned artifact " + TerminalText.PathEvidence(ownedPath),
            $"Observed {UiCount(observedLength)} of {UiCount(receipt.ExpectedLength)} expected bytes",
            OperatingSystem.IsWindows()
                ? "Output, source bytes, parent and journal are rechecked before removal."
                : "The artifact, parent and journal will be checked again before removal.",
            "The original source and other destination files are kept.",
            _cleanupBusy ? OperatingSystem.IsWindows() ? "Removing by held native handle…" :
                "Removing through a private held directory…" : TypeWordRule("delete"),
        };
        DrawDetails(frame, details, 2, _height - 4);
        if (!_cleanupBusy) PutField(frame, _height - 3, TypeWordLabel("delete"), FrameTone.Warning);
        if (_cleanupProblem is { } problem) frame.Put(_height - 2, 0, TerminalText.Evidence(problem), limit: _width, tone: FrameTone.Warning);
        frame.Put(_height - 1, 0, _cleanupBusy ? "Cleanup in progress" : FitKeys(_width,
            "Type delete, then Enter   PgUp/PgDn Scroll   Esc Keep it", "Type delete, then Enter   Esc Keep it"),
            tone: FrameTone.Warning);
    }

    private void DrawDetails(TerminalFrame frame, IEnumerable<string> paragraphs, int start, int end) =>
        DrawDetails(frame, paragraphs.Select(text => (text, FrameTone.Default)), start, end);

    /// <summary>The rows the last DrawDetails drew: a page whose detail area moves with its notes pages by them.</summary>
    private int _detailRows = 1;

    /// <summary>A scroll mark is emphasized only where nothing else sets it apart: ASCII without colour.</summary>
    private static bool MarkEmphasis => TerminalText.AsciiOnly && TerminalText.NoColor;

    private void DrawDetails(TerminalFrame frame, IEnumerable<(string Text, FrameTone Tone)> paragraphs, int start, int end)
    {
        _detailRows = Math.Max(1, end - start);
        int available = Math.Max(1, _width - 1);
        var lines = paragraphs.SelectMany(paragraph =>
            TerminalText.WordWrap(paragraph.Text, available).Select(line => (Text: line, paragraph.Tone))).ToArray();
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
