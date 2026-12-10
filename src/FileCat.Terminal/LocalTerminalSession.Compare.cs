using FileCat.Core.Commands;
using FileCat.Core.Compare;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Resources;

namespace FileCat.Terminal;

/// <summary>
/// Compare directories (Ctrl+F10, or = where SSH or tmux loses it): the two panels' folders compared by name and the
/// chosen criteria, then what differs or exists on one side only is marked in both panels, ready for F5. Times compare at
/// the coarser file system's precision; content is read from held no-follow handles. A pair that cannot be decided is
/// marked and counted, never taken as the same. Nothing is written.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private sealed class CompareRun(CancellationTokenSource stop, int leftGeneration, int rightGeneration)
    {
        internal CancellationTokenSource Stop { get; } = stop;
        internal int LeftGeneration { get; } = leftGeneration;
        internal int RightGeneration { get; } = rightGeneration;
        internal int Pairs;
    }

    private bool _compareSize = true, _compareTime = true, _compareContent;
    private long _compareWaitUntil;
    private int _compareField;
    private CompareRun? _compare;

    private void OpenCompareForm() => OpenCompareForm(pathsChecked: false);

    private void OpenCompareForm(bool pathsChecked)
    {
        if (_panels.Any(InArchive)) { _status = "Compare works on two local folders; leave the archive first."; return; }
        const string Refused = "Open two ordinary local folders to compare them.";
        if (ExitPending()) return;
        if (_panels.Any(panel => panel.Location is not { IsFileSystem: true })) { _status = Refused; return; }
        // Both folders' refusals stat their paths: read off the loop, one after the other, and the form opens when they pass
        // (review round 3, past pages #3's list).
        if (!pathsChecked)
        {
            string left = _panels[0].Location!.Path, right = _panels[1].Location!.Path;
            WhenPanelPathAllowed(left, () => WhenPanelPathAllowed(right, () => OpenCompareForm(pathsChecked: true), Refused), Refused);
            return;
        }
        _page = Page.CompareForm;
    }

    private void CompareFormKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseCompareForm(); return; }
        if (key == new KeyChord("Enter", KeyMods.None)) { StartCompare(); return; }
        if (key == new KeyChord("Down", KeyMods.None) || key == new KeyChord("Tab", KeyMods.None)) { _compareField = (_compareField + 1) % 4; return; }
        if (key == new KeyChord("Up", KeyMods.None) || key == new KeyChord("Tab", KeyMods.Shift)) { _compareField = (_compareField + 3) % 4; return; }
        if (key == new KeyChord("Space", KeyMods.None) || text == " ")
            switch (_compareField)
            {
                case 0: _compareSize = !_compareSize; break;
                case 1: _compareTime = !_compareTime; break;
                case 2: _compareContent = !_compareContent; break;
                case 3: _compareSubfolders = !_compareSubfolders; break;
            }
    }

    private void StartCompare()
    {
        var left = _panels[0];
        var right = _panels[1];
        if (left.Location is not { IsFileSystem: true } leftLocation || right.Location is not { IsFileSystem: true } rightLocation)
        { _status = "Open two ordinary local folders to compare them."; CloseCompareForm(); return; }
        if (_panels.Any(panel => panel.State == ListingState.Failed || panel.Issues.Count != 0))
        { _status = "Compare needs two complete listings without read errors. Refresh both panels (Ctrl+R) first."; CloseCompareForm(); return; }
        // Switching panels refreshes the one that becomes active: wait a moment for both listings instead of refusing.
        if (_panels.Any(panel => panel.State != ListingState.Complete || panel.IsRefreshing))
        {
            if (_compareWaitUntil == 0) _compareWaitUntil = Environment.TickCount64 + 5000;
            if (Environment.TickCount64 > _compareWaitUntil)
            {
                _compareWaitUntil = 0;
                _status = "The panels are still listing; compare again when both are complete.";
                CloseCompareForm();
                return;
            }
            ShowComparing();
            _ = Task.Delay(100).ContinueWith(_ => _owner.Post(() => { if (!_disposed && IsLive(Page.Comparing) && _compare is null && _treeCompareStop is null) StartCompare(); }));
            return;
        }
        _compareWaitUntil = 0;
        var criteria = (_compareSize ? CompareCriteria.Size : 0) | (_compareTime ? CompareCriteria.Time : 0) |
            (_compareContent ? CompareCriteria.Content : 0);
        if (_compareSubfolders)
        {
            var files0 = _jobs.FileOperations;
            var precision = new[] { files0.GetVolumeInfo(leftLocation.Path).TimestampPrecision,
                files0.GetVolumeInfo(rightLocation.Path).TimestampPrecision }.Max();
            StartTreeCompare(criteria, precision > TimeSpan.FromSeconds(1) ? precision : TimeSpan.FromSeconds(1));
            return;
        }
        var leftEntries = Entries(left);
        var rightEntries = Entries(right);
        var stop = new CancellationTokenSource();
        var run = _compare = new CompareRun(stop, left.Generation, right.Generation);
        _nameChecks = null;
        ShowComparing();
        var files = _jobs.FileOperations;
        _ = Task.Factory.StartNew(async () =>
        {
            DirectoryCompareResult? result = null;
            TimeSpan tolerance = TimeSpan.FromSeconds(1);
            string? error = null;
            try
            {
                var precision = new[] { files.GetVolumeInfo(leftLocation.Path).TimestampPrecision,
                    files.GetVolumeInfo(rightLocation.Path).TimestampPrecision }.Max();
                if (precision > tolerance) tolerance = precision;
                result = await DirectoryCompare.CompareAsync(leftEntries, rightEntries, criteria, tolerance, (l, r) =>
                {
                    Interlocked.Increment(ref run.Pairs);
                    return Task.FromResult(ContentEqual(Path.Join(leftLocation.Path, l), Path.Join(rightLocation.Path, r), stop.Token));
                }, stop.Token, new ComparedFolders(leftLocation, rightLocation, NameEquivalence.For(_providers, ShowNameChecks))).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = ex.Message; }
            _owner.Post(() => FinishCompare(run, result, criteria, tolerance, error));
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>The Comparing page in the form's place, or where it already is (a wait for the listings to settle).</summary>
    private void ShowComparing()
    {
        if (!IsLive(Page.Comparing) && !Become(Page.CompareForm, Page.Comparing)) _page = Page.Comparing;
    }

    /// <summary>The form or its Comparing page closes, wherever it is on the stack.</summary>
    private void CloseCompareForm() => ClosePage(page => page is Page.CompareForm or Page.Comparing);

    private static List<EntryData> Entries(ListingModel listing)
    {
        var list = new List<EntryData>(listing.TotalCount);
        for (int i = 0; i < listing.Store.Count; i++)
            if (listing.Store[i] is { Kind: not EntryKind.Parent } entry) list.Add(entry);
        return list;
    }

    private bool? ContentEqual(string leftPath, string rightPath, CancellationToken ct)
    {
        if (_paths.Refusal(leftPath) is not null || _paths.Refusal(rightPath) is not null) return null;
        try
        {
            using var a = HeldContentSource.Open(leftPath);
            using var b = HeldContentSource.Open(rightPath);
            return DirectoryCompare.ContentEqual(a, b, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private void FinishCompare(CompareRun run, DirectoryCompareResult? result, CompareCriteria criteria, TimeSpan tolerance, string? error)
    {
        if (_disposed || _compare != run) return;
        _compare = null;
        CloseCompareForm();
        if (error is not null) { _status = "Compare failed: " + error; return; }
        if (result is null) { _status = "Compare stopped; marks unchanged."; return; }
        if (_panels[0].Generation != run.LeftGeneration || _panels[1].Generation != run.RightGeneration)
        { _status = "A panel changed while comparing; marks unchanged. Compare again."; return; }
        _panels[0].UnmarkEverything();
        _panels[1].UnmarkEverything();
        _panels[0].MarkNames(result.LeftMarks, true);
        _panels[1].MarkNames(result.RightMarks, true);
        var how = new List<string>();
        if ((criteria & CompareCriteria.Size) != 0) how.Add("size");
        if ((criteria & CompareCriteria.Time) != 0) how.Add("time within " + tolerance.TotalSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s");
        if ((criteria & CompareCriteria.Content) != 0) how.Add("content");
        string by = how.Count == 0 ? "names" : string.Join(", ", how);
        // Short enough for an 80-column status line; undecided pairs are marked and said so.
        // Said as what happened, so a compare that finished under Help never reads as canceled (M-38). Names the other side
        // may take for another file (C-02) are marked too, whatever else they are, and said so.
        _status = result.LeftMarks.Count + result.RightMarks.Count == 0 ? $"Compare finished: the folders match ({by})."
            : $"Compare finished: {Many(result.Different + result.LeftOnly + result.RightOnly + result.Unknown, "difference")} marked: " +
              $"{UiCount(result.Different)} differ, {UiCount(result.LeftOnly)} left only, {UiCount(result.RightOnly)} right only; {UiCount(result.Same)} same ({by})" +
              (result.Unknown > 0 ? $"; {UiCount(result.Unknown)} undecided" : "") +
              (result.NameIssues > 0 ? $"; {UiCount(result.NameIssues)} with a name that may match another there, also marked" : "") + ".";
        Changed?.Invoke();
    }

    private void ComparingKey(KeyChord key)
    {
        if (key == new KeyChord("Escape", KeyMods.None) || key == new KeyChord("C", KeyMods.Ctrl))
        {
            _compare?.Stop.Cancel();
            CancelWork(_treeCompareStop);
            if (_compare is null && _treeCompareStop is null) { _compareWaitUntil = 0; CloseCompareForm(); _status = "Compare canceled."; }
        }
    }

    private void DrawCompareForm(TerminalFrame frame)
    {
        frame.Put(0, 0, "=^.^=  COMPARE DIRECTORIES", true, tone: FrameTone.Accent);
        frame.Put(2, 0, "Left   " + TerminalText.TailCell(TerminalText.PathEvidence(_panels[0].Location?.Path ?? ""), Math.Max(10, _width - 8)),
            tone: FrameTone.Target);
        frame.Put(3, 0, "Right  " + TerminalText.TailCell(TerminalText.PathEvidence(_panels[1].Location?.Path ?? ""), Math.Max(10, _width - 8)),
            tone: FrameTone.Target);
        // Each label whole beside its "> [x] ": two were cut at 60 columns.
        string[] labels = ["Size",
            FitKeys(_width - 6, "Modification time (at the coarser file system's precision)", "Modification time (coarser file system's precision)"),
            "Content (reads both files; slower)",
            FitKeys(_width - 6, "Include subfolders: review every difference below and synchronize",
                "Include subfolders: review all differences, then sync")];
        bool[] values = [_compareSize, _compareTime, _compareContent, _compareSubfolders];
        for (int i = 0; i < labels.Length; i++)
        {
            bool focused = _compareField == i;
            frame.Put(5 + i, 0, $"{(focused ? ">" : " ")} [{(values[i] ? "x" : " ")}] {labels[i]}", focused,
                tone: focused ? FrameTone.Target : FrameTone.Default);
        }
        // Wrapped to the width (the third review: this note was cut at 80 columns).
        string note = _compareSubfolders
            ? "Subfolders: a review of every difference opens; synchronizing it is a separate, explicit step. Links are not " +
              "followed. Nothing is written by comparing."
            : "Names always pair; folders compare by presence. What differs, or exists on one side only, is marked in both panels " +
              "and the previous marks are cleared. Nothing is written.";
        var noteLines = TerminalText.WordWrap(note, Math.Max(20, _width - 1)).Take(Math.Max(1, _height - 12)).ToArray();
        for (int line = 0; line < noteLines.Length; line++) frame.Put(10 + line, 0, noteLines[line], tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Enter Compare  Up/Down Field  Space Toggle  Esc Back", tone: FrameTone.Accent);
    }

    private void DrawComparing(TerminalFrame frame)
    {
        frame.Put(0, 0, "=^.^=  COMPARING", true, tone: FrameTone.Accent);
        int pairs = _compare is { } run ? Volatile.Read(ref run.Pairs) : 0;
        if (_treeCompareStop is not null)
        {
            // The folder below the compared ones, as the sync review's rows show its paths (H-17).
            string read = $"Comparing folders ({UiCount(Volatile.Read(ref _treeCompareFolders))} read): ";
            frame.Put(2, 0, read + TerminalText.TailCell(Volatile.Read(ref _treeCompareFolder) is { Length: > 0 } folder
                ? TerminalText.BarePathEvidence(folder, TerminalText.LocalPathStyle) : ".", Math.Max(10, _width - read.Length - 1)),
                tone: FrameTone.Muted);
        }
        else if (_compare is null) frame.Put(2, 0, "Waiting for both panels to finish listing…", tone: FrameTone.Muted);
        else frame.Put(2, 0, _compareContent ? $"Reading contents: {Many(pairs, "pair")} so far." : "Comparing the listings.", tone: FrameTone.Muted);
        if (Volatile.Read(ref _nameChecks) is { } names) frame.Put(3, 0, names, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, "Esc/Ctrl+C Stop (marks stay unchanged)", tone: FrameTone.Accent);
    }

    private string? _nameChecks;

    /// <summary>How far the lookups of name equivalence (C-02) have come, for the Comparing page, a few times a second.</summary>
    private void ShowNameChecks(NameCheckProgress checks)
    {
        Volatile.Write(ref _nameChecks, checks.Total > checks.Done ? checks.Text : null);
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _treeCompareShownAt) < 250) return;
        Interlocked.Exchange(ref _treeCompareShownAt, now);
        _owner.TryPost(() => { if (!_disposed && IsLive(Page.Comparing)) Changed?.Invoke(); });
    }

    private void DisposeCompare()
    {
        _compare?.Stop.Cancel();
        _compare = null;
    }
}
