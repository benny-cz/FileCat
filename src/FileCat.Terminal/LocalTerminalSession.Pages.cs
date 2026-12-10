namespace FileCat.Terminal;

/// <summary>
/// The page stack (H-07). The last entry is the page shown. Overlays (Help, Quit, Key capture, the Actions menu, a server
/// question and Operations) sit above the page they were opened from, so they nest (Help, then K for Key capture), and the
/// pages Operations opens (job details, a decision, Interrupted, hex recovery, undo, retained edits) sit above Operations,
/// so Esc unwinds one level at a time.
/// <para>
/// <c>_page</c> is the working page: the topmost entry that is not an overlay. A page's own code (its keys, its loaders, its
/// close logic) reads and sets it as before. A page-scoped background result applies while its page is anywhere on the
/// stack (<see cref="IsLive(Page)"/>), and a completion never changes what is shown: it moves its own page's entry
/// (<see cref="Become"/>), and the person finds the new page when the overlays above it close. Each entry keeps its own
/// one-line field and scroll offset, so an overlay or a page above another never takes the text typed for it (M-43).
/// </para>
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private sealed class PageEntry(Page page)
    {
        internal Page Page { get; set; } = page;

        /// <summary>This entry's one-line prompt; pages that replace each other in one entry share it, as before.</summary>
        internal TerminalTextField Field { get; } = new();

        internal int DetailOffset { get; set; }

        /// <summary>Its submitting key asks first (C-01).</summary>
        internal bool AskFirst { get; set; }

        /// <summary>A submitting key arrived while this entry's page waited (a capture, a preparation, its checks).</summary>
        internal bool SubmitDuringWait { get; set; }

        /// <summary>The key that arrived during the wait was a sub-view's own Enter: the page asks first, without the 250 ms
        /// swallow (review round 3, M2).</summary>
        internal bool SubViewEnter { get; set; }

        /// <summary>Until this clock value only Esc acts on the page (the 250 ms after it became current).</summary>
        internal long GuardUntil { get; set; }

        /// <summary>The page last checked for readiness, and whether it was ready then.</summary>
        internal Page ReadyPage { get; set; } = page;
        internal bool WasReady { get; set; } = true;

        /// <summary>An Actions overlay's own palette (I-08).</summary>
        internal Palette? Palette { get; set; }
    }

    private readonly List<PageEntry> _entries = [new(Page.Panels)];

    /// <summary>The field drawn while a test renders the working page under an overlay.</summary>
    private TerminalTextField? _fieldOverride;

    private static bool IsOverlay(Page page) =>
        page is Page.Help or Page.Quit or Page.KeyCapture or Page.Actions or Page.RemotePrompt or Page.Operations or
            Page.FullNames or Page.ThemePicker or Page.Hotlist;

    /// <summary>The page on screen.</summary>
    private Page VisiblePage => _entries[^1].Page;

    /// <summary>Whether an overlay, or a page Operations opened, covers the working page.</summary>
    private bool Covered => WorkingIndex != _entries.Count - 1;

    private int WorkingIndex
    {
        get
        {
            for (int i = _entries.Count - 1; i > 0; i--)
                if (!IsOverlay(_entries[i].Page)) return i;
            return 0;
        }
    }

    /// <summary>
    /// The working page: the topmost entry that is not an overlay. Setting it replaces that entry, as a page's own keys
    /// and close logic always did; an overlay is opened and closed only through <see cref="PushOverlay"/> and
    /// <see cref="PopEntry"/>.
    /// </summary>
#pragma warning disable IDE1006 // Kept under the field's old name: every page's own code reads and sets the working page.
    private Page _page
#pragma warning restore IDE1006
    {
        get => _entries[WorkingIndex].Page;
        set
        {
            System.Diagnostics.Debug.Assert(!IsOverlay(value), "Overlays open through PushOverlay.");
            var entry = _entries[WorkingIndex];
            // Another page in this entry's place starts afresh: whether the page before it asked first, saw a submitting
            // key during a wait, or guarded its first 250 ms does not carry over (C-01). A completion that moves its own
            // page keeps them (Become): a capture's Enter belongs to the review it becomes.
            if (entry.Page != value)
            {
                entry.AskFirst = false;
                entry.SubmitDuringWait = false;
                entry.GuardUntil = 0;
            }
            entry.Page = value;
        }
    }

    /// <summary>The one-line prompt of the page shown (a server question has its own, M-43).</summary>
#pragma warning disable IDE1006
    private TerminalTextField _field => _fieldOverride ?? _entries[^1].Field;

    /// <summary>The scroll offset of the working page.</summary>
    private int _detailOffset
#pragma warning restore IDE1006
    {
        get => _entries[WorkingIndex].DetailOffset;
        set => _entries[WorkingIndex].DetailOffset = value;
    }

    /// <summary>Whether <paramref name="page"/> is shown or anywhere on the stack under what is shown.</summary>
    private bool IsLive(Page page)
    {
        foreach (var entry in _entries)
            if (entry.Page == page) return true;
        return false;
    }

    private bool IsLive(Func<Page, bool> pages)
    {
        foreach (var entry in _entries)
            if (pages(entry.Page)) return true;
        return false;
    }

    private PageEntry? EntryOf(Page page)
    {
        for (int i = _entries.Count - 1; i >= 0; i--)
            if (_entries[i].Page == page) return _entries[i];
        return null;
    }

    /// <summary>The field of <paramref name="page"/>'s entry, wherever it is on the stack.</summary>
    private TerminalTextField? FieldOf(Page page) => EntryOf(page)?.Field;

    /// <summary>
    /// A completion moves its own page to the next one wherever that page is on the stack. Nothing shown changes while an
    /// overlay or another page covers it; the person finds the new page when they return to it.
    /// </summary>
    private bool Become(Page from, Page to)
    {
        System.Diagnostics.Debug.Assert(!IsOverlay(to) && !IsOverlay(from));
        for (int i = _entries.Count - 1; i >= 0; i--)
            if (_entries[i].Page == from) { _entries[i].Page = to; return true; }
        return false;
    }

    /// <summary>
    /// Close <paramref name="page"/> wherever it is: a page opened above an overlay (from Operations) returns to it; a page
    /// at the bottom gives way to <paramref name="next"/> (the panels). Its own close logic has already released what it held.
    /// </summary>
    private void ClosePage(Page page, Page next = Page.Panels)
    {
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            if (_entries[i].Page != page) continue;
            // The page that takes its place starts with an empty field and offset of its own.
            if (i == 0) _entries[0] = new PageEntry(next);
            else
            {
                bool shown = i == _entries.Count - 1;
                _entries.RemoveAt(i);
                if (shown) ReturnedTo();
            }
            return;
        }
    }

    /// <summary>Close whichever of <paramref name="pages"/> is the working page (a page family that shares one entry).</summary>
    private void ClosePage(Func<Page, bool> pages, Page next = Page.Panels)
    {
        for (int i = _entries.Count - 1; i >= 0; i--)
            if (pages(_entries[i].Page)) { ClosePage(_entries[i].Page, next); return; }
    }

    private void PushOverlay(Page overlay)
    {
        System.Diagnostics.Debug.Assert(IsOverlay(overlay));
        _entries.Add(new PageEntry(overlay));
    }

    /// <summary>A page that an overlay opens above itself (the pages Operations opens).</summary>
    private void PushPage(Page page)
    {
        System.Diagnostics.Debug.Assert(!IsOverlay(page) && IsOverlay(VisiblePage));
        _entries.Add(new PageEntry(page));
    }

    /// <summary>
    /// Open a page from wherever the person is: above Operations (or another overlay) it is pushed, so Esc returns there;
    /// from a page it takes that page's place, as before.
    /// </summary>
    private void ShowPage(Page page)
    {
        if (IsOverlay(VisiblePage)) PushPage(page);
        else _page = page;
    }

    /// <summary>A completion moves whichever page of a family (pages that share one entry) is on the stack.</summary>
    private bool Become(Func<Page, bool> family, Page to)
    {
        for (int i = _entries.Count - 1; i >= 0; i--)
            if (family(_entries[i].Page)) { _entries[i].Page = to; return true; }
        return false;
    }

    /// <summary>
    /// Close the page shown and return to the one below it. <paramref name="chosen"/>: the page-actions menu (Ctrl+G, or a
    /// page's palette) closes onto the page whose keys it lists, which takes it as it was (C-01).
    /// </summary>
    private void PopEntry(bool chosen = false)
    {
        if (_entries.Count == 1) { _entries[0] = new PageEntry(Page.Panels); return; }
        _entries.RemoveAt(_entries.Count - 1);
        ReturnedTo(chosen);
    }

    /// <summary>
    /// The page below a closed overlay or page is shown again. A page whose model is gone (a remote edit discarded while
    /// Help was open) falls back to the panels or its opener with a status (H-09), instead of drawing nothing.
    /// </summary>
    private void ReturnedTo(bool chosen = false)
    {
        bool fellBack = false;
        for (int guard = 0; guard < 64 && !IsOverlay(VisiblePage) && ModelGone(VisiblePage) is { } gone; guard++)
        {
            fellBack = true;
            Page page = VisiblePage;
            if (gone.Length > 0) _status = gone;
            if (_entries.Count == 1) { _entries[0] = new PageEntry(Page.Panels); break; }
            _entries.RemoveAt(_entries.Count - 1);
            if (VisiblePage == page) break;
        }
        HotlistShownAgain();
        // The page-actions menu sends the person's own choice to its page: the page keeps what it asks, its guard and its
        // typed word as they were (C-01), and only an open question closes.
        if (chosen && !fellBack) { _question = null; return; }
        // No key of the user's chose the page shown now: its submitting key asks first (C-01).
        OverlayClosedOnto(_entries[^1]);
    }

    /// <summary>Why <paramref name="page"/> can no longer be shown (its model is gone), or null when it can.</summary>
    private string? ModelGone(Page page) => page switch
    {
        Page.RemoteEdit when _remoteEdit is null => "",
        Page.ArchiveEdit when _archiveEdit is null => "",
        Page.Review when _draft is null => "",
        Page.SyncReview when _sync is null => "",
        Page.Decision when _decision is null || _decision.Task.IsCompleted => "That decision was already answered.",
        Page.OperationDetail when _operationDetailJob is null => "",
        Page.RetainedEdits when _retainedEditList is null => "",
        _ => null,
    };

    /// <summary>
    /// Leave for the panels from wherever the person is (G on an issue): every page on the stack closes through its own
    /// close logic, so each releases what it holds. Refused, with the review named, while a review holds an admission or
    /// a typed word.
    /// </summary>
    private bool LeaveForPanels()
    {
        for (int i = _entries.Count - 1; i >= 0; i--)
            if (HoldsWork(_entries[i]) is { } holding)
            {
                _status = holding + " is still open. Finish it or press Esc there before leaving for the panels.";
                return false;
            }
        while (_entries.Count > 1)
        {
            var top = _entries[^1];
            _entries.RemoveAt(_entries.Count - 1);
            if (!IsOverlay(top.Page)) CloseOwnPage(top.Page);
        }
        if (_entries[0].Page != Page.Panels) CloseOwnPage(_entries[0].Page);
        // The panels in an entry of their own: nothing the closed pages asked, waited on or typed carries over (C-01).
        _entries[0] = new PageEntry(Page.Panels);
        return true;
    }

    /// <summary>
    /// What an entry holds that leaving it unseen would drop (H-07): a cleanup admission, a typed confirmation word, a write
    /// in progress, unsaved hex edits, or a review bound to an admission, a server or a captured object that only its own
    /// keys close (an archive, server, permission, Registry or device review). Null when its close logic below releases
    /// everything it holds.
    /// </summary>
    private string? HoldsWork(PageEntry entry)
    {
        if (entry.Field.Text.Length > 0 && HoldsWord(entry.Page))
            return entry.Page == Page.Decision ? "A decision with a typed confirmation" : "A review with a typed confirmation";
        return entry.Page switch
        {
            Page.CleanupConfirm when _cleanupAdmission is not null || _cleanupBusy => "The cleanup confirmation",
            Page.HexRecoveryApplying => "Hex recovery",
            // Staged bytes, an interrupted save or a save under way: only the editor's own exit review closes it.
            _ when IsHexPage(entry.Page) && _hex is { } hex && (hex.Busy || hex.Editor.DirtyBytes > 0 ||
                hex.Interrupted is not null || hex.JournalPath is not null) => "The hex editor",
            // The exact name that removes a set, typed; a job being admitted; a report being written.
            Page.WorkingSets when _workingSetMode == WorkingSetMode.Delete && entry.Field.Text.Length > 0 => "Working sets",
            Page.BulkRename when _rename is { Submitting: true } => "Bulk rename",
            Page.DiskUsageExporting => "Disk usage",
            // Every check passed under the claim: the held disk is the scan's, which opens next (terminal gate 1).
            Page.DeviceScanReview when _deviceScanView is { Opening: true } => "The live-disk scan",
            _ when IsOverlay(entry.Page) || ClosesUnseen(entry.Page) => null,
            _ => PageName(entry.Page),
        };
    }

    /// <summary>Pages whose own close logic (<see cref="CloseOwnPage"/>) releases all they hold.</summary>
    private static bool ClosesUnseen(Page page) => page is Page.Panels or Page.Filter or Page.MarkMask or Page.PanelFind or
        Page.Location or Page.Sort or Page.OperationDetail or Page.Decision or Page.Interrupted or Page.CleanupConfirm or
        Page.HexRecoveryList or Page.HexRecoveryDetail or Page.UndoReview or Page.RetainedEdits or Page.Review or
        Page.Capturing or Page.DeleteReview or Page.Viewer or Page.ViewerSearch or Page.ViewerGoTo or Page.SyncReview or
        Page.Comparing or Page.CompareForm or Page.FileDiff or Page.PackReview or Page.Properties or Page.CreateItem or
        Page.SearchForm or Page.SearchResults or Page.Checksums or Page.WorkingSets or Page.BulkRename or Page.LinkReview or Page.DiskUsage or
        Page.DiskUsageExportPath or Page.DiskUsageExportReview or Page.ExtractReview or Page.HiddenData or
        Page.RecoveryEvidence or Page.RecoverySearch or Page.DeviceScanReview || IsHexPage(page);

    /// <summary>A page's name in a refusal: "‹name› is still open".</summary>
    private static string PageName(Page page) => page switch
    {
        Page.DiskUsage or Page.DiskUsageExportPath or Page.DiskUsageExportReview or Page.DiskUsageExporting => "Disk usage",
        Page.ArchiveEdit or Page.ArchiveFolder or Page.ArchiveDelete or Page.ArchiveAdd => "An archive review",
        Page.RemoteEdit => "A server file's edit",
        Page.RemoteMutationReview or Page.RemoteTransferReview => "A server review",
        Page.SearchForm or Page.SearchResults => "Find",
        Page.Checksums => "Checksums",
        Page.WorkingSets => "Working sets",
        Page.BulkRename => "Bulk rename",
        Page.LinkReview => "The link review",
        Page.ExtractReview => "The extract review",
        Page.ArchiveRecovery => "The archive recovery review",
        // Read-only inspection pages, named as what they are (core review round 2, #14).
        Page.PosixAclInspect or Page.DarwinAclInspect => "The ACL page",
        Page.PermissionInspect => "The permissions page",
        Page.RegistryEvidence => "The Registry evidence page",
        _ when IsHexPage(page) => "The hex editor",
        _ => "A review",
    };

    /// <summary>For tests: a page's name in G's refusal, by the page's name.</summary>
    internal static string PageNameForTests(string page) => PageName(Enum.Parse<Page>(page));

    /// <summary>The close logic of a page left without being shown again (an action that leaves for the panels).</summary>
    private void CloseOwnPage(Page page)
    {
        switch (page)
        {
            case Page.Review: CloseReview(); break;
            case Page.Capturing: CancelCapture(); break;
            case Page.DeleteReview: CloseDeleteReview(); break;
            case Page.Viewer or Page.ViewerSearch or Page.ViewerGoTo: CloseViewer(); break;
            case Page.SyncReview: _sync = null; break;
            case Page.FileDiff: CloseFileDiff(); break;
            case Page.PackReview: ClosePackReview(); break;
            case Page.Properties: _propertiesRevision++; break;
            case Page.CreateItem: CloseCreateItem(); break;
            case Page.OperationDetail: _operationDetailJob = null; _operationDetailMessage = null; break;
            case Page.Decision: _decision = null; break;
            case Page.Interrupted or Page.CleanupConfirm:
                CancelPermissionCurrent();
                _cleanupAdmission?.Dispose();
                _cleanupAdmission = null;
                _cleanupReview = null; _pendingCleanupReview = null; _cleanupJob = null;
                break;
            case Page.HexRecoveryList or Page.HexRecoveryDetail: CloseHexRecovery(); break;
            // As each page's own Esc: Find keeps its results for Alt+F7 then F2, disk usage keeps its analysis for D (M-27).
            case Page.SearchForm or Page.SearchResults: if (_search is { Done: false }) StopSearch(); break;
            case Page.Checksums: StopHashing(); break;
            case Page.WorkingSets:
                _workingSetPending = null;
                _workingSetMode = WorkingSetMode.List;
                _workingSetProblem = null;
                break;
            case Page.BulkRename: _rename = null; break;
            case Page.LinkReview: DropLinkReview(); break;
            case Page.DiskUsageExportPath or Page.DiskUsageExportReview: DropDiskUsageExport(); break;
            case Page.ExtractReview: _extract = null; _recoveryEvidence = null; break;
            case Page.HiddenData: CancelHiddenData(); break;
            case Page.RecoveryEvidence: _recoveryEvidence = null; break;
            case Page.RecoverySearch: _recoverySearchView = null; break;
            case Page.DeviceScanReview: CloseDeviceScanReview(); break;
            case var hex when IsHexPage(hex): CloseHexEditor(); break;
            case Page.UndoReview: CloseUndoModel(); break;
            case Page.Comparing or Page.CompareForm: _compare?.Stop.Cancel(); CancelWork(_treeCompareStop); break;
            case Page.RetainedEdits: CloseRetainedEditsModel(); break;
        }
    }
}
