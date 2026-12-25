using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Search;

namespace FileCat.Terminal;

/// <summary>Persistent reference collections. Removing a reference never mutates its original.</summary>
internal sealed partial class LocalTerminalSession
{
    private enum WorkingSetMode { List, Items, Name, Delete }

    private WorkingSets? _workingSetStore;
    private WorkingSetMode _workingSetMode;
    private ResultSet? _workingSetCurrent, _workingSetRenameTarget, _workingSetDeleteTarget;
    private ItemRef[]? _workingSetPending;
    private int _workingSetListIndex, _workingSetItemIndex;
    private LocalizedText? _workingSetProblem;
    private Page _workingSetReturn = Page.Panels;

    private void OpenWorkingSets(bool addSelection = false, ItemRef[]? explicitItems = null)
    {
        if (_workingSetStore is not { } store)
        { _status = ListsMsg.WorkingSetsNeedAccountOwnedStateText; return; }
        if (explicitItems is not null) _workingSetPending = explicitItems;
        else if (addSelection)
        {
            if (Active.Location is not { } location ||
                (!location.IsFileSystem && !InArchiveLocation(location) && _remote?.Owns(location) != true) ||
                Active.State != FileCat.Core.Listing.ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
            { _status = ListsMsg.WaitCompleteLocalArchiveConnectedServerText; return; }
            var selection = Active.GetSelection(includeHiddenMarks: false);
            try { _workingSetPending = selection.ToArray(); }
            finally { (selection as IDisposable)?.Dispose(); }
            if (_workingSetPending.Length is 0 or > 4096)
            {
                _workingSetPending = null;
                _status = ListsMsg.FocusMark1LimitVisibleItemsText(4_096);
                return;
            }
            if (_workingSetPending.Any(item => item.Kind == EntryKind.Parent ||
                item.Parent.Scheme is Schemes.ResultSet or Schemes.AnalysisFolder))
            { _workingSetPending = null; _status = ListsMsg.CollectOriginalsFromLocalFolderArchiveText; return; }
        }
        else _workingSetPending = null;
        _workingSetMode = WorkingSetMode.List;
        _workingSetCurrent = null;
        _workingSetProblem = store.IsReadOnly ? ListsMsg.WorkingSetStateReadOnlyHereText : null;
        _workingSetListIndex = 0;
        _workingSetReturn = _page;
        _page = Page.WorkingSets;
    }

    /// <summary>Where Esc from the list of sets goes, as the key row names it.</summary>
    private SetsReturnTo SetsBackTo => _workingSetReturn == Page.SearchResults ? SetsReturnTo.Results : SetsReturnTo.Panels;

    private void WorkingSetsKey(KeyChord key, string? text)
    {
        if (_workingSetStore is not { } store) { _page = Page.Panels; return; }
        if (_workingSetMode is WorkingSetMode.Name or WorkingSetMode.Delete)
        {
            if (key == new KeyChord("Escape", KeyMods.None))
            { _workingSetMode = _workingSetCurrent is null ? WorkingSetMode.List : WorkingSetMode.Items;
                _workingSetProblem = null; _field.Set(""); return; }
            if (key == new KeyChord("Enter", KeyMods.None))
            {
                if (_workingSetMode == WorkingSetMode.Name) SaveWorkingSetName(store);
                else DeleteWorkingSet(store);
                return;
            }
            if (_field.Edit(key, text) == TerminalTextField.Result.Changed) _workingSetProblem = null;
            return;
        }
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            if (_workingSetMode == WorkingSetMode.Items)
            { _workingSetCurrent = null; _workingSetMode = WorkingSetMode.List; _workingSetProblem = null; }
            else { _workingSetPending = null; _page = _workingSetReturn; }
            return;
        }
        if (key == new KeyChord("F7", KeyMods.None))
        {
            if (store.IsReadOnly) { _workingSetProblem = ListsMsg.ThisWorkingSetStateReadOnlyText; return; }
            _workingSetRenameTarget = null;
            _field.Set(store.SuggestName(), WorkingSets.MaxNameLength);
            _workingSetMode = WorkingSetMode.Name; _workingSetProblem = null; return;
        }
        if (_workingSetMode == WorkingSetMode.List)
        {
            var all = store.All;
            _workingSetListIndex = StepWorkingIndex(key, _workingSetListIndex, all.Count);
            if (all.Count == 0) return;
            var selected = all[_workingSetListIndex];
            if (key == new KeyChord("F2", KeyMods.None))
            { StartWorkingSetRename(store, selected); return; }
            if (key == new KeyChord("F8", KeyMods.None))
            {
                if (store.IsReadOnly) { _workingSetProblem = ListsMsg.ThisWorkingSetStateReadOnlyText; return; }
                _workingSetDeleteTarget = selected; _workingSetMode = WorkingSetMode.Delete;
                _field.Set("", WorkingSets.MaxNameLength); _workingSetProblem = null; return;
            }
            if (key == new KeyChord("Enter", KeyMods.None))
            {
                if (_workingSetPending is { } pending)
                {
                    if (store.IsReadOnly) { _workingSetProblem = ListsMsg.ThisWorkingSetStateReadOnlyText; return; }
                    int added = store.Add(selected, pending);
                    _workingSetProblem = ListsMsg.AddedReferencesText(added, ListsMsg.ReferencesNotAddedText(pending.Length - added));
                    _workingSetPending = null;
                }
                else _workingSetProblem = null;
                _workingSetCurrent = selected; _workingSetItemIndex = 0; _workingSetMode = WorkingSetMode.Items;
            }
            return;
        }
        if (_workingSetCurrent is not { } current) { _workingSetMode = WorkingSetMode.List; return; }
        var rows = current.Snapshot();
        _workingSetItemIndex = StepWorkingIndex(key, _workingSetItemIndex, rows.Count);
        if (key == new KeyChord("P", KeyMods.None))
        {
            _workingSetPending = null;
            _page = Page.Panels;
            NavigateActive(ResultSetProvider.LocationOf(current), rows.Count > 0 ? rows[_workingSetItemIndex].Item.Name : null);
            _status = ListsMsg.WorkingSetOpenedMarkLocalArchiveText();
            return;
        }
        if (key == new KeyChord("F2", KeyMods.None)) { StartWorkingSetRename(store, current); return; }
        if (rows.Count == 0) return;
        var item = rows[_workingSetItemIndex].Item;
        if (key == new KeyChord("F8", KeyMods.None))
        {
            if (store.IsReadOnly) { _workingSetProblem = ListsMsg.ThisWorkingSetStateReadOnlyText; return; }
            int removed = current.Remove([item]);
            _workingSetItemIndex = Math.Clamp(_workingSetItemIndex, 0, Math.Max(0, current.Count - 1));
            _workingSetProblem = ListsMsg.RemovedReferencesText(removed);
        }
        else if (key == new KeyChord("F5", KeyMods.None))
            OpenReferencedTransfer(item, JobKind.Copy, ResultSetProvider.LocationOf(current), message => _workingSetProblem = message);
        else if (key == new KeyChord("F6", KeyMods.None))
            OpenReferencedTransfer(item, JobKind.Move, ResultSetProvider.LocationOf(current), message => _workingSetProblem = message);
        else if (key == new KeyChord("Enter", KeyMods.None))
            GoToResultChecked(item, PageAsNow(), new(() => _workingSetProblem, value => _workingSetProblem = value));
    }

    /// <summary>Route one frozen result selection to its provider-specific reviewed transfer.</summary>
    private bool TryOpenResultBatch(JobKind kind)
    {
        if (kind is not (JobKind.Copy or JobKind.Move) || Active.Location is not { } resultOrigin ||
            Active.Provider is not ResultSetProvider || Active.MarkedCount <= 1) return false;
        // Dense result marks are captured by LocalCopyDraft on a worker. That route accepts local originals and
        // reports a provider-batch limit for nonlocal originals without scanning a large result on the UI loop.
        if (Active.MarkedCount > 64) return false;
        var captured = Active.CaptureTransferRoots();
        if (captured is null) return false;
        ItemRef[] references;
        try { references = captured.Value.Roots.ToArray(); }
        finally { captured.Value.Roots.Release(); }
        if (references.Length <= 1) return false;
        if (references.All(item => item.Parent.IsFileSystem)) return false;
        if (references.Any(item => InArchiveLocation(item.Parent)))
        {
            if (kind != JobKind.Copy)
            { _status = ListsMsg.ArchiveMembersStayTheirArchivesUseText(); return true; }
            bool mixedLocal = references.Any(item => item.Parent.IsFileSystem);
            if (references.Any(item => !InArchiveLocation(item.Parent) && !item.Parent.IsFileSystem))
            { _status = ListsMsg.ArchiveBatchF5AcceptsArchiveLocalText(); return true; }
            if (mixedLocal && (Target.Location is not { IsFileSystem: true } target ||
                !OperatingSystem.IsLinux() || !Directory.Exists(target.Path) ||
                references.Any(item => item.Kind != EntryKind.File || item.Flags.HasFlag(EntryFlags.Link))))
            { _status = ListsMsg.MixedLocalArchiveF5NeedsOrdinaryText(); return true; }
            if (references.Length > 64)
            { _status = ListsMsg.ReviewAtMost64CollectedArchiveText; return true; }
            if (references.Select(item => item.Name).Distinct(FileCat.Core.FileSystem.PathUtil.SafetyComparer).Count() != references.Length)
            { _status = ListsMsg.TwoArchiveMembersWouldUseSameText; return true; }
            OpenExtractReview(references, resultOrigin);
            return true;
        }
        if (references.Any(item => _remote?.Owns(item.Parent) != true))
        { _status = ListsMsg.BatchF5F6NeedsReferencesFromText(); return true; }
        if (references.Length > 64)
        { _status = ListsMsg.ReviewAtMost64CollectedServerText; return true; }
        Location parent = references[0].Parent;
        if (references.Any(item => item.Parent.Session != parent.Session))
        { _status = ListsMsg.BatchF5F6NeedsReferencesFromOneText(); return true; }
        bool differentFolders = references.Any(item => item.Parent != parent);
        var targetNames = Target.Location is { IsFileSystem: true } ? FileCat.Core.FileSystem.PathUtil.SafetyComparer
            : StringComparer.OrdinalIgnoreCase;
        if (references.Select(item => item.Name).Distinct(targetNames).Count() != references.Length)
        { _status = ListsMsg.TwoServerReferencesWouldUseSameText; return true; }
        if (kind == JobKind.Move && ResultSetProvider.IsWorkingSet(resultOrigin) && _workingSetStore?.IsReadOnly != false)
        { _status = ListsMsg.ThisWorkingSetReadOnlyF6Text(); return true; }
        int visible = captured.Value.VisibleRoots;
        GoToResult(references[0], freshExactFocus: true);
        if (_page != Page.Panels || Active.Location != parent) return true;
        void Continue()
        {
            if (Active.Location != parent || Active.State != FileCat.Core.Listing.ListingState.Complete ||
                Active.IsRefreshing || Active.Issues.Count != 0 || Active.MarkedCount != 0)
            { _status = ListsMsg.OriginalServerFolderIncompleteHasMarksText; return; }
            if (!differentFolders)
            {
                var wanted = references.ToDictionary(item => item.Name, StringComparer.Ordinal);
                var found = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < Active.Store.Count && found.Count < references.Length; i++)
                {
                    var row = Active.Store[i];
                    if (!wanted.TryGetValue(row.Name, out var reference)) continue;
                    var current = Active.Provider!.GetItemRef(parent, row);
                    if (!current.Equals(reference) || reference.Size >= 0 && current.Size != reference.Size ||
                        reference.Modified != 0 && current.Modified != reference.Modified ||
                        (current.Flags & FileCat.Core.Resources.EntryFlags.Link) != 0)
                    { _status = ListsMsg.CollectedOriginalChangedServerReviewSetText; return; }
                    found.Add(reference.Name);
                }
                if (found.Count != references.Length)
                { _status = ListsMsg.CollectedOriginalDisappearedFromServerReviewText; return; }
            }
            OpenRemoteTransfer(kind, resultOrigin, references, visible);
        }
        if (!WaitForListing(Continue)) Continue();
        return true;
    }

    private void OpenReferencedTransfer(ItemRef reference, JobKind kind, Location? resultOrigin, Action<LocalizedText> refuse)
    {
        bool server = _remote?.Owns(reference.Parent) == true;
        bool localCopy = kind == JobKind.Copy && Target.Location is { IsFileSystem: true } &&
            (reference.Parent.IsFileSystem || InArchiveLocation(reference.Parent) || server);
        bool serverTransfer = server && Target.Location is { } target && _remote?.Owns(target) == true &&
            (kind == JobKind.Copy || kind == JobKind.Move && reference.Parent.Scheme == target.Scheme &&
                reference.Parent.Session == target.Session);
        if (!localCopy && !serverTransfer)
        { refuse(kind == JobKind.Move ? ListsMsg.F6MovesOneCollectedOriginalWithinText() :
            ListsMsg.F5CopiesOneLocalArchiveConnectedText()); return; }
        if (kind == JobKind.Move && ResultSetProvider.IsWorkingSet(resultOrigin) && _workingSetStore?.IsReadOnly != false)
        { refuse(ListsMsg.ThisWorkingSetReadOnlyF6CannotText()); return; }
        if (Active.Location == reference.Parent && Active.MarkedCount != 0)
        { refuse(ListsMsg.SourcePanelHasMarksUnmarkThemText); return; }
        GoToResult(reference, freshExactFocus: true);
        if (_page != Page.Panels) { if (_status is { } why) refuse(why); return; }
        void Continue()
        {
            if (Active.Location != reference.Parent || Active.State != FileCat.Core.Listing.ListingState.Complete ||
                Active.IsRefreshing || !Active.TryGetFocused(out var focused))
            { _status = ListsMsg.ReferencedOriginalNotCompleteListingReviewText; return; }
            var current = Active.Provider?.GetItemRef(reference.Parent, focused);
            if (current is null || !current.Equals(reference))
            { _status = ListsMsg.ReferencedItemMissingChangedTypeReviewText; return; }
            if (reference.Size >= 0 && current.Size != reference.Size ||
                reference.Modified != 0 && current.Modified != reference.Modified)
            { _status = ListsMsg.OriginalChangedSinceItCollectedReviewText; return; }
            if (Active.MarkedCount != 0)
            { _status = ListsMsg.SourcePanelHasMarksUnmarkThemText; return; }
            if (server) OpenRemoteTransfer(kind, kind == JobKind.Move ? resultOrigin : null);
            else OpenReview(kind: kind);
        }
        if (!WaitForListing(Continue)) Continue();
    }

    private void RemoveResultPanelReferences()
    {
        if (Active.Location is not { } location || Active.Provider is not ResultSetProvider provider ||
            provider.Get(location) is not { } set || ResultSetProvider.IsWorkingSet(location) &&
            _workingSetStore?.IsReadOnly != false)
        {
            _status = CommandLineOn ? ListsMsg.ResultSetUnavailablePressText(PanelKeyText(new KeyChord("W", KeyMods.None)))
                : ListsMsg.ResultSetUnavailableOpenText();
            return;
        }
        var selection = Active.GetSelection(includeHiddenMarks: false);
        ItemRef[] references;
        try { references = selection.Where(item => item.Kind != EntryKind.Parent).ToArray(); }
        finally { (selection as IDisposable)?.Dispose(); }
        if (references.Length == 0)
        { _status = ListsMsg.FocusMarkReferencesToRemoveFromText; return; }
        int removed = set.Remove(references);
        Active.UnmarkEverything();
        Active.Refresh();
        _status = ListsMsg.RemovedFromResultSetText(removed);
    }

    /// <summary>Advance only roots the shared job actually moved; every skipped or failed original keeps its reference.</summary>
    private void FollowMovedResultReferences(FileCat.Core.Jobs.Job job, Location origin)
    {
        if (job.Kind != FileCat.Core.Jobs.JobKind.Move || job.Request.Destination is not { } destination ||
            !destination.IsFileSystem && job.Request.Sources.Any(source =>
                source.Parent.Scheme != destination.Scheme || source.Parent.Session != destination.Session) ||
            _providers.For(origin) is not ResultSetProvider provider || provider.Get(origin) is not { } set) return;
        var sources = job.Request.Sources;
        var changes = new Dictionary<ItemRef, (ItemRef Replacement, string? RelativeFolder)>();
        foreach (int i in job.CompletedRootIndices)
        {
            if (i < 0 || i >= sources.Count) continue;
            var old = sources[i];
            string name = sources.Count == 1 && job.Request.NewName is { } renamed ? renamed : old.Name;
            var updated = new ItemRef(destination, name, old.Kind, old.Size, old.Modified)
            { Flags = old.Flags, NativeAttributes = old.NativeAttributes, NativeReparseTag = old.NativeReparseTag };
            changes[old] = (updated, string.Empty);
        }
        set.ReplaceRange(changes);
    }

    private int StepWorkingIndex(KeyChord key, int index, int count)
    {
        int page = Math.Max(1, _height - 7);
        index = key.Key switch
        {
            "Down" => index + 1, "Up" => index - 1,
            "PageDown" => index + page, "PageUp" => index - page,
            "Home" => 0, "End" => count - 1, _ => index,
        };
        return Math.Clamp(index, 0, Math.Max(0, count - 1));
    }

    private void StartWorkingSetRename(WorkingSets store, ResultSet selected)
    {
        if (store.IsReadOnly) { _workingSetProblem = ListsMsg.ThisWorkingSetStateReadOnlyText; return; }
        _workingSetRenameTarget = selected;
        _field.Set(selected.Title, WorkingSets.MaxNameLength);
        _workingSetMode = WorkingSetMode.Name; _workingSetProblem = null;
    }

    private void SaveWorkingSetName(WorkingSets store)
    {
        if (store.IsReadOnly) { _workingSetProblem = ListsMsg.ThisWorkingSetStateReadOnlyText; return; }
        if (store.ValidateName(FieldText, _workingSetRenameTarget) is { } problem)
        { _workingSetProblem = problem; return; }
        try
        {
            if (_workingSetRenameTarget is { } existing)
            {
                store.Rename(existing, FieldText);
                if (_workingSetCurrent is null) _workingSetListIndex = Math.Max(0, store.All.ToList().IndexOf(existing));
            }
            else
            {
                var created = store.Create(FieldText);
                if (_workingSetPending is { } pending)
                {
                    int added = store.Add(created, pending);
                    _workingSetProblem = ListsMsg.CreatedSetWithReferencesText(added);
                    _workingSetPending = null;
                }
                _workingSetCurrent = created;
            }
            _workingSetMode = _workingSetCurrent is null ? WorkingSetMode.List : WorkingSetMode.Items;
            _workingSetRenameTarget = null;
            _field.Set("");
        }
        catch (ArgumentException error) { _workingSetProblem = ErrorText.ForPeople(error); }
    }

    private void DeleteWorkingSet(WorkingSets store)
    {
        if (_workingSetDeleteTarget is not { } selected) { _workingSetMode = WorkingSetMode.List; return; }
        if (FieldText != selected.Title)
        { _workingSetProblem = ListsMsg.TypeExactSetNameToRemoveText; return; }
        if (store.IsReadOnly) { _workingSetProblem = ListsMsg.ThisWorkingSetStateReadOnlyText; return; }
        store.Delete([selected]);
        _workingSetDeleteTarget = null;
        _workingSetMode = WorkingSetMode.List;
        _workingSetListIndex = Math.Clamp(_workingSetListIndex, 0, Math.Max(0, store.All.Count - 1));
        _workingSetProblem = ListsMsg.SetRemovedItsOriginalFilesFoldersText;
        _field.Set("");
    }

    private void WorkingSetsPaste(string value)
    {
        if (_workingSetMode is WorkingSetMode.Name or WorkingSetMode.Delete)
            _workingSetProblem = _field.PasteLine(value);
    }

    private void DrawWorkingSets(TerminalFrame frame)
    {
        if (_workingSetStore is not { } store) return;
        frame.PutTitle(_workingSetMode == WorkingSetMode.Items ? ListsMsg.WorkingSetReferencesTitleText : ListsMsg.WorkingSetsTitleText);
        frame.Put(1, 0, ListsMsg.ReferencesOnlyRemovingOneNeverDeletesText, tone: FrameTone.Muted);
        int page = Math.Max(1, _height - 7);
        if (_workingSetCurrent is { } current && _workingSetMode is WorkingSetMode.Items or WorkingSetMode.Name)
        {
            // A set's title is the person's text: escaped, as in the list of sets (L-46).
            frame.Put(2, 0, (TerminalText.Evidence(current.Title) + SetCountGap + (TerminalLine)DisplayMsg.ItemCountText(current.Count)).Tail(_width),
                tone: FrameTone.Target);
            var items = current.Snapshot();
            int top = Math.Clamp(_workingSetItemIndex - page + 1, 0, Math.Max(0, items.Count - page));
            for (int i = 0; i < page && top + i < items.Count; i++)
            {
                var item = items[top + i].Item;
                string path = item.Parent.IsFileSystem ? item.Parent.Path : item.Parent.Container?.Path ?? item.Parent.Path;
                int nameWidth = Math.Min(40, Math.Max(20, _width / 2));
                string name = (top + i == _workingSetItemIndex ? "> " : "  ") +
                    TerminalText.Evidence(item.Name) + (item.IsContainer ? "/" : "");
                FrameTone tone = top + i == _workingSetItemIndex ? FrameTone.Mark : FrameTone.Default;
                if (top + i == _workingSetItemIndex) frame.Focus = (0, 3 + i); // M-65.
                frame.Put(3 + i, 0, TerminalText.PadCell(TerminalText.Cell(name, nameWidth), nameWidth), tone: tone);
                frame.Put(3 + i, nameWidth, TerminalText.TailCell(" · " + TerminalText.PathEvidence(path),
                    _width - nameWidth), tone: FrameTone.Muted);
            }
        }
        else
        {
            var all = store.All;
            frame.Put(2, 0, _workingSetPending is { } pending ? ListsMsg.ChooseSetForReferencesText(pending.Length)
                : Fmt.Parts(ListsMsg.SetCountText(all.Count), all.Count == 0 ? ListsMsg.KeyCreatesSetText() : ListsMsg.KeysCreateAndOpenSetText()),
                limit: _width, tone: FrameTone.Target);
            int top = Math.Clamp(_workingSetListIndex - page + 1, 0, Math.Max(0, all.Count - page));
            for (int i = 0; i < page && top + i < all.Count; i++)
            {
                var set = all[top + i];
                bool chosen = top + i == _workingSetListIndex;
                if (chosen) frame.Focus = (0, 3 + i); // M-65.
                // The marker is drawn apart and only the title is cut, at its middle: cut from the left, a long title took
                // the marker with it, and under NO_COLOR nothing showed which set Enter acts on (M-55).
                var count = SetCountGap + (TerminalLine)ListsMsg.ReferenceCountText(set.Count);
                string title = TerminalText.ReviewCell(TerminalText.Evidence(set.Title), Math.Max(4, _width - 2 - count.Width));
                frame.Put(3 + i, 0, (chosen ? "> " : "  ") + title + count, limit: _width,
                    tone: chosen ? FrameTone.Mark : FrameTone.Default);
            }
        }
        if (_workingSetMode is WorkingSetMode.Name or WorkingSetMode.Delete)
        {
            PutField(frame, _height - 3, _workingSetMode == WorkingSetMode.Delete ? ListsMsg.TypeSetNamePromptText
                : _workingSetRenameTarget is null ? ListsMsg.NewSetPromptText : ListsMsg.RenameSetPromptText);
        }
        if (_workingSetProblem is { } problem)
            frame.Put(_height - 2, 0, problem, limit: _width,
                tone: _workingSetMode == WorkingSetMode.Delete || store.IsReadOnly ? FrameTone.Warning : FrameTone.Muted);
        frame.Put(_height - 1, 0, _workingSetMode switch
        {
            WorkingSetMode.Name => ListsMsg.EnterSaveNameCtrlUClearEscText(),
            WorkingSetMode.Delete => ListsMsg.EnterRemoveSetAfterExactNameText(),
            WorkingSetMode.Items => FitKeys(_width,
                ListsMsg.PPanelEnterOriginalF5Copy()),
            // Esc goes back where the sets were opened from: the panels or Find results (L-46).
            _ when store.All.Count == 0 => ListsMsg.NoSetsKeysText(SetsBackTo),
            _ => FitKeys(_width,
                ListsMsg.SetListKeys(SetsBackTo)),
        }, limit: _width, tone: FrameTone.Accent);
    }

    /// <summary>What stands between a set's name and its count, where the name may take the row.</summary>
    [Technical]
    private const string SetCountGap = "  ·  ";
}
