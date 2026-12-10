using FileCat.Core.Commands;
using FileCat.Core.Jobs;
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
    private string? _workingSetProblem;
    private Page _workingSetReturn = Page.Panels;

    private void OpenWorkingSets(bool addSelection = false, ItemRef[]? explicitItems = null)
    {
        if (_workingSetStore is not { } store)
        { _status = "Working sets need an account-owned state folder in this terminal package."; return; }
        if (explicitItems is not null) _workingSetPending = explicitItems;
        else if (addSelection)
        {
            if (Active.Location is not { } location ||
                (!location.IsFileSystem && !InArchiveLocation(location) && _remote?.Owns(location) != true) ||
                Active.State != FileCat.Core.Listing.ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
            { _status = "Wait for a complete local, archive or connected server listing before collecting references."; return; }
            var selection = Active.GetSelection(includeHiddenMarks: false);
            try { _workingSetPending = selection.ToArray(); }
            finally { (selection as IDisposable)?.Dispose(); }
            if (_workingSetPending.Length is 0 or > 4096)
            {
                _workingSetPending = null;
                _status = "Focus or mark 1–4,096 visible items to add as references.";
                return;
            }
            if (_workingSetPending.Any(item => item.Kind == EntryKind.Parent ||
                item.Parent.Scheme is Schemes.ResultSet or Schemes.AnalysisFolder))
            { _workingSetPending = null; _status = "Collect originals from a local folder, archive or server, not references to references."; return; }
        }
        else _workingSetPending = null;
        _workingSetMode = WorkingSetMode.List;
        _workingSetCurrent = null;
        _workingSetProblem = store.IsReadOnly ? "Working set state is read-only here; existing references can still be inspected." : null;
        _workingSetListIndex = 0;
        _workingSetReturn = _page;
        _page = Page.WorkingSets;
    }

    /// <summary>Where Esc from the list of sets goes, as the key row names it.</summary>
    private string WorkingSetReturnName => _workingSetReturn == Page.SearchResults ? "Results" : "Panels";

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
            if (store.IsReadOnly) { _workingSetProblem = "This working set state is read-only."; return; }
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
                if (store.IsReadOnly) { _workingSetProblem = "This working set state is read-only."; return; }
                _workingSetDeleteTarget = selected; _workingSetMode = WorkingSetMode.Delete;
                _field.Set("", WorkingSets.MaxNameLength); _workingSetProblem = null; return;
            }
            if (key == new KeyChord("Enter", KeyMods.None))
            {
                if (_workingSetPending is { } pending)
                {
                    if (store.IsReadOnly) { _workingSetProblem = "This working set state is read-only."; return; }
                    int added = store.Add(selected, pending);
                    _workingSetProblem = $"Added {UiCount(added)} {(added == 1 ? "reference" : "references")}; " +
                        $"{UiCount(pending.Length - added)} already present or beyond the set limit. Originals stay.";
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
            _status = "Working set opened. Mark local, archive or same-server references for batch F5; Enter opens one original.";
            return;
        }
        if (key == new KeyChord("F2", KeyMods.None)) { StartWorkingSetRename(store, current); return; }
        if (rows.Count == 0) return;
        var item = rows[_workingSetItemIndex].Item;
        if (key == new KeyChord("F8", KeyMods.None))
        {
            if (store.IsReadOnly) { _workingSetProblem = "This working set state is read-only."; return; }
            int removed = current.Remove([item]);
            _workingSetItemIndex = Math.Clamp(_workingSetItemIndex, 0, Math.Max(0, current.Count - 1));
            _workingSetProblem = $"Removed {Many(removed, "reference")}. The original item was not changed.";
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
            { _status = "Archive members stay in their archives. Use F5 to extract copies into a local TARGET."; return true; }
            bool mixedLocal = references.Any(item => item.Parent.IsFileSystem);
            if (references.Any(item => !InArchiveLocation(item.Parent) && !item.Parent.IsFileSystem))
            { _status = "Archive batch F5 accepts archive and local originals; review server originals separately."; return true; }
            if (mixedLocal && (Target.Location is not { IsFileSystem: true } target ||
                !OperatingSystem.IsLinux() || !Directory.Exists(target.Path) ||
                references.Any(item => item.Kind != EntryKind.File || item.Flags.HasFlag(EntryFlags.Link))))
            { _status = "Mixed local + archive F5 needs ordinary files, Linux and an existing local TARGET folder."; return true; }
            if (references.Length > 64)
            { _status = "Review at most 64 collected archive references in one extraction."; return true; }
            if (references.Select(item => item.Name).Distinct(FileCat.Core.FileSystem.PathUtil.SafetyComparer).Count() != references.Length)
            { _status = "Two archive members would use the same target name. Narrow the marks or choose separate folders."; return true; }
            OpenExtractReview(references, resultOrigin);
            return true;
        }
        if (references.Any(item => _remote?.Owns(item.Parent) != true))
        { _status = "Batch F5/F6 needs references from one connected server; review mixed originals separately."; return true; }
        if (references.Length > 64)
        { _status = "Review at most 64 collected server references in one transfer."; return true; }
        Location parent = references[0].Parent;
        if (references.Any(item => item.Parent.Session != parent.Session))
        { _status = "Batch F5/F6 needs references from one server connection. Review other servers separately."; return true; }
        bool differentFolders = references.Any(item => item.Parent != parent);
        var targetNames = Target.Location is { IsFileSystem: true } ? FileCat.Core.FileSystem.PathUtil.SafetyComparer
            : StringComparer.OrdinalIgnoreCase;
        if (references.Select(item => item.Name).Distinct(targetNames).Count() != references.Length)
        { _status = "Two server references would use the same target name. Narrow the marks or rename one original."; return true; }
        if (kind == JobKind.Move && ResultSetProvider.IsWorkingSet(resultOrigin) && _workingSetStore?.IsReadOnly != false)
        { _status = "This working set is read-only. F6 cannot save moved server references."; return true; }
        int visible = captured.Value.VisibleRoots;
        GoToResult(references[0], freshExactFocus: true);
        if (_page != Page.Panels || Active.Location != parent) return true;
        void Continue()
        {
            if (Active.Location != parent || Active.State != FileCat.Core.Listing.ListingState.Complete ||
                Active.IsRefreshing || Active.Issues.Count != 0 || Active.MarkedCount != 0)
            { _status = "The original server folder is incomplete or has marks. Refresh or unmark it, then review the set again."; return; }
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
                    { _status = "A collected original changed on the server. Review the set again."; return; }
                    found.Add(reference.Name);
                }
                if (found.Count != references.Length)
                { _status = "A collected original disappeared from the server. Review the set again."; return; }
            }
            OpenRemoteTransfer(kind, resultOrigin, references, visible);
        }
        if (!WaitForListing(Continue)) Continue();
        return true;
    }

    private void OpenReferencedTransfer(ItemRef reference, JobKind kind, Location? resultOrigin, Action<string> refuse)
    {
        bool server = _remote?.Owns(reference.Parent) == true;
        bool localCopy = kind == JobKind.Copy && Target.Location is { IsFileSystem: true } &&
            (reference.Parent.IsFileSystem || InArchiveLocation(reference.Parent) || server);
        bool serverTransfer = server && Target.Location is { } target && _remote?.Owns(target) == true &&
            (kind == JobKind.Copy || kind == JobKind.Move && reference.Parent.Scheme == target.Scheme &&
                reference.Parent.Session == target.Session);
        if (!localCopy && !serverTransfer)
        { refuse(kind == JobKind.Move ? "F6 moves one collected original within its connected server; choose a server TARGET." :
            "F5 copies one local, archive or connected server reference into a local or connected server TARGET."); return; }
        if (kind == JobKind.Move && ResultSetProvider.IsWorkingSet(resultOrigin) && _workingSetStore?.IsReadOnly != false)
        { refuse("This working set is read-only. F6 cannot save a moved server reference."); return; }
        if (Active.Location == reference.Parent && Active.MarkedCount != 0)
        { refuse("The source panel has marks. Unmark them before reviewing this one reference."); return; }
        GoToResult(reference, freshExactFocus: true);
        if (_page != Page.Panels) { refuse(_status); return; }
        void Continue()
        {
            if (Active.Location != reference.Parent || Active.State != FileCat.Core.Listing.ListingState.Complete ||
                Active.IsRefreshing || !Active.TryGetFocused(out var focused))
            { _status = "The referenced original is not in a complete listing. Review it in the panel again."; return; }
            var current = Active.Provider?.GetItemRef(reference.Parent, focused);
            if (current is null || !current.Equals(reference))
            { _status = "The referenced item is missing or changed type. Review the current panel again."; return; }
            if (reference.Size >= 0 && current.Size != reference.Size ||
                reference.Modified != 0 && current.Modified != reference.Modified)
            { _status = "The original changed since it was collected. Review its fresh panel row again."; return; }
            if (Active.MarkedCount != 0)
            { _status = "The source panel has marks. Unmark them before reviewing this one reference."; return; }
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
        { _status = "This result set is unavailable or read-only. Open W to inspect persistent sets."; return; }
        var selection = Active.GetSelection(includeHiddenMarks: false);
        ItemRef[] references;
        try { references = selection.Where(item => item.Kind != EntryKind.Parent).ToArray(); }
        finally { (selection as IDisposable)?.Dispose(); }
        if (references.Length == 0)
        { _status = "Focus or mark references to remove from this set. Originals stay untouched."; return; }
        int removed = set.Remove(references);
        Active.UnmarkEverything();
        Active.Refresh();
        _status = $"Removed {Many(removed, "reference")} from the result set. Original items stay untouched.";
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
        if (store.IsReadOnly) { _workingSetProblem = "This working set state is read-only."; return; }
        _workingSetRenameTarget = selected;
        _field.Set(selected.Title, WorkingSets.MaxNameLength);
        _workingSetMode = WorkingSetMode.Name; _workingSetProblem = null;
    }

    private void SaveWorkingSetName(WorkingSets store)
    {
        if (store.IsReadOnly) { _workingSetProblem = "This working set state is read-only."; return; }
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
                    _workingSetProblem = $"Created the set and added {UiCount(added)} " +
                        (added == 1 ? "reference" : "references") + ". Originals stay.";
                    _workingSetPending = null;
                }
                _workingSetCurrent = created;
            }
            _workingSetMode = _workingSetCurrent is null ? WorkingSetMode.List : WorkingSetMode.Items;
            _workingSetRenameTarget = null;
            _field.Set("");
        }
        catch (ArgumentException error) { _workingSetProblem = error.Message; }
    }

    private void DeleteWorkingSet(WorkingSets store)
    {
        if (_workingSetDeleteTarget is not { } selected) { _workingSetMode = WorkingSetMode.List; return; }
        if (FieldText != selected.Title)
        { _workingSetProblem = "Type the exact set name to remove its references. Original files stay."; return; }
        if (store.IsReadOnly) { _workingSetProblem = "This working set state is read-only."; return; }
        store.Delete([selected]);
        _workingSetDeleteTarget = null;
        _workingSetMode = WorkingSetMode.List;
        _workingSetListIndex = Math.Clamp(_workingSetListIndex, 0, Math.Max(0, store.All.Count - 1));
        _workingSetProblem = "Set removed. Its original files and folders were not changed.";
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
        frame.Put(0, 0, _workingSetMode == WorkingSetMode.Items ? "=^.^=  WORKING SET / REFERENCES" :
            "=^.^=  WORKING SETS", true, tone: FrameTone.Accent);
        frame.Put(1, 0, "References only; removing one never deletes an original.", tone: FrameTone.Muted);
        int page = Math.Max(1, _height - 7);
        if (_workingSetCurrent is { } current && _workingSetMode is WorkingSetMode.Items or WorkingSetMode.Name)
        {
            // A set's title is the person's text: escaped, as in the list of sets (L-46).
            frame.Put(2, 0, TerminalText.TailCell(TerminalText.Evidence(current.Title) + "  ·  " + Many(current.Count, "item"), _width),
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
            frame.Put(2, 0, _workingSetPending is { } pending ?
                $"Choose a set for {Many(pending.Length, "visible reference")}, or F7 to create one." :
                all.Count == 0 ? "0 sets · F7 creates one" : $"{Many(all.Count, "set")} · F7 creates · Enter opens", limit: _width,
                tone: FrameTone.Target);
            int top = Math.Clamp(_workingSetListIndex - page + 1, 0, Math.Max(0, all.Count - page));
            for (int i = 0; i < page && top + i < all.Count; i++)
            {
                var set = all[top + i];
                bool chosen = top + i == _workingSetListIndex;
                if (chosen) frame.Focus = (0, 3 + i); // M-65.
                // The marker is drawn apart and only the title is cut, at its middle: cut from the left, a long title took
                // the marker with it, and under NO_COLOR nothing showed which set Enter acts on (M-55).
                string count = $"  ·  {Many(set.Count, "reference")}";
                string title = TerminalText.ReviewCell(TerminalText.Evidence(set.Title), Math.Max(4, _width - 2 - TerminalText.Width(count)));
                frame.Put(3 + i, 0, (chosen ? "> " : "  ") + title + count, limit: _width,
                    tone: chosen ? FrameTone.Mark : FrameTone.Default);
            }
        }
        if (_workingSetMode is WorkingSetMode.Name or WorkingSetMode.Delete)
        {
            string label = _workingSetMode == WorkingSetMode.Delete ? "Type set name > " :
                _workingSetRenameTarget is null ? "New set > " : "Rename set > ";
            PutField(frame, _height - 3, label);
        }
        if (_workingSetProblem is { Length: > 0 } problem)
            frame.Put(_height - 2, 0, TerminalText.Cell(TerminalText.Evidence(problem), _width),
                tone: _workingSetMode == WorkingSetMode.Delete || store.IsReadOnly ? FrameTone.Warning : FrameTone.Muted);
        frame.Put(_height - 1, 0, _workingSetMode switch
        {
            WorkingSetMode.Name => "Enter Save name   Ctrl+U Clear   Esc Back",
            WorkingSetMode.Delete => "Enter Remove set after exact name   Esc Keep references",
            WorkingSetMode.Items => FitKeys(_width,
                "P Panel   Enter Original   F5 Copy one   F6 Move server   F8 Remove ref   Esc Sets",
                "P Panel Enter Original F5 Copy F6 Move F8 Remove Esc Sets"),
            // Esc goes back where the sets were opened from: the panels or Find results (L-46).
            _ when store.All.Count == 0 => "F7 New set   Esc " + WorkingSetReturnName,
            _ => FitKeys(_width,
                "Enter Open / Add references   F7 New   F2 Name   F8 Remove set   Esc " + WorkingSetReturnName,
                "Enter Open/Add F7 New F2 Name F8 Remove Esc " + WorkingSetReturnName),
        }, limit: _width, tone: FrameTone.Accent);
    }
}
