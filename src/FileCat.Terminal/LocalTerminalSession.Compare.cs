using FileCat.Core.Commands;
using FileCat.Core.Compare;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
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
        if (_panels.Any(InArchive)) { _status = ViewersMsg.CompareWorksTwoLocalFoldersLeaveText; return; }
        var refused = ViewersMsg.OpenTwoLocalFoldersText;
        if (ExitPending()) return;
        if (_panels.Any(panel => panel.Location is not { IsFileSystem: true })) { _status = refused; return; }
        // Both folders' refusals stat their paths: read off the loop, one after the other, and the form opens when they pass
        // (review round 3, past pages #3's list).
        if (!pathsChecked)
        {
            string left = _panels[0].Location!.Path, right = _panels[1].Location!.Path;
            WhenPanelPathAllowed(left, () => WhenPanelPathAllowed(right, () => OpenCompareForm(pathsChecked: true), refused), refused);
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
        { _status = ViewersMsg.OpenTwoOrdinaryLocalFoldersToText; CloseCompareForm(); return; }
        if (_panels.Any(panel => panel.State == ListingState.Failed || panel.Issues.Count != 0))
        { _status = ViewersMsg.CompareNeedsTwoCompleteListingsWithoutText(); CloseCompareForm(); return; }
        // Switching panels refreshes the one that becomes active: wait a moment for both listings instead of refusing.
        if (_panels.Any(panel => panel.State != ListingState.Complete || panel.IsRefreshing))
        {
            if (_compareWaitUntil == 0) _compareWaitUntil = Environment.TickCount64 + 5000;
            if (Environment.TickCount64 > _compareWaitUntil)
            {
                _compareWaitUntil = 0;
                _status = ViewersMsg.PanelsStillListingCompareAgainWhenText;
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
            LocalizedText? error = null;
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = ErrorText.ForPeople(ex); }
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

    private void FinishCompare(CompareRun run, DirectoryCompareResult? result, CompareCriteria criteria, TimeSpan tolerance, LocalizedText? error)
    {
        if (_disposed || _compare != run) return;
        _compare = null;
        CloseCompareForm();
        if (error is not null) { _status = ViewersMsg.CompareFailedDetailText(error); return; }
        if (result is null) { _status = ViewersMsg.CompareStoppedMarksUnchangedText; return; }
        if (_panels[0].Generation != run.LeftGeneration || _panels[1].Generation != run.RightGeneration)
        { _status = ViewersMsg.PanelChangedWhileComparingMarksUnchangedText; return; }
        _panels[0].UnmarkEverything();
        _panels[1].UnmarkEverything();
        _panels[0].MarkNames(result.LeftMarks, true);
        _panels[1].MarkNames(result.RightMarks, true);
        var by = (criteria & (CompareCriteria.Size | CompareCriteria.Time | CompareCriteria.Content)) == 0 ? ViewersMsg.ByNamesText
            : PlainList((criteria & CompareCriteria.Size) != 0 ? ViewersMsg.BySizeText : null,
                (criteria & CompareCriteria.Time) != 0 ? ViewersMsg.ByTimeWithinText(tolerance.TotalSeconds) : null,
                (criteria & CompareCriteria.Content) != 0 ? ViewersMsg.ByContentText : null);
        // Short enough for an 80-column status line; undecided pairs are marked and said so.
        // Said as what happened, so a compare that finished under Help never reads as canceled (M-38). Names the other side
        // may take for another file (C-02) are marked too, whatever else they are, and said so.
        _status = result.LeftMarks.Count + result.RightMarks.Count == 0 ? ViewersMsg.CompareFoldersMatchText(by)
            : ViewersMsg.CompareMarkedDifferencesText(result.Different + result.LeftOnly + result.RightOnly + result.Unknown, Fmt.Clauses(
                PlainList(ViewersMsg.CountDifferText(result.Different), ViewersMsg.CountLeftOnlyText(result.LeftOnly),
                    ViewersMsg.CountRightOnlyText(result.RightOnly)),
                ViewersMsg.CountSameByText(result.Same, by),
                result.Unknown > 0 ? ViewersMsg.CountUndecidedText(result.Unknown) : null,
                result.NameIssues > 0 ? ViewersMsg.CountWithAmbiguousNameText(result.NameIssues) : null));
        Changed?.Invoke();
    }

    private void ComparingKey(KeyChord key)
    {
        if (key == new KeyChord("Escape", KeyMods.None) || key == new KeyChord("C", KeyMods.Ctrl))
        {
            _compare?.Stop.Cancel();
            CancelWork(_treeCompareStop);
            if (_compare is null && _treeCompareStop is null) { _compareWaitUntil = 0; CloseCompareForm(); _status = ViewersMsg.CompareCanceledText; }
        }
    }

    private void DrawCompareForm(TerminalFrame frame)
    {
        frame.PutTitle(ViewersMsg.CompareDirectoriesTitleText);
        LocalizedText leftLabel = ViewersMsg.LeftFolderLabelText, rightLabel = ViewersMsg.RightFolderLabelText;
        int column = ValueColumn(leftLabel, rightLabel);
        PutPathEnd(frame, 2, leftLabel, column, TerminalText.PathEvidence(_panels[0].Location?.Path ?? ""), FrameTone.Target);
        PutPathEnd(frame, 3, rightLabel, column, TerminalText.PathEvidence(_panels[1].Location?.Path ?? ""), FrameTone.Target);
        // Each label whole beside its "> [x] ": two were cut at 60 columns.
        LocalizedText[] labels = [ViewersMsg.CompareSizeChoiceText, FitKeys(_width - 6, ViewersMsg.CompareTimeChoice()),
            ViewersMsg.CompareContentChoiceText, FitKeys(_width - 6, ViewersMsg.CompareSubfoldersChoice())];
        bool[] values = [_compareSize, _compareTime, _compareContent, _compareSubfolders];
        for (int i = 0; i < labels.Length; i++)
        {
            bool focused = _compareField == i;
            frame.Put(5 + i, 0, CheckBox(focused, values[i], labels[i]), focused,
                tone: focused ? FrameTone.Target : FrameTone.Default);
        }
        // Wrapped to the width (the third review: this note was cut at 80 columns).
        var note = _compareSubfolders
            ? ViewersMsg.SubfoldersReviewEveryDifferenceOpensText
            : ViewersMsg.NamesAlwaysPairFoldersCompareByText;
        var noteLines = TerminalText.WordWrap(note, Math.Max(20, _width - 1), _height - 12);
        for (int line = 0; line < noteLines.Length; line++) frame.Put(10 + line, 0, noteLines[line], tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, ViewersMsg.EnterCompareUpDownFieldSpaceText(), tone: FrameTone.Accent);
    }

    private void DrawComparing(TerminalFrame frame)
    {
        frame.PutTitle(ViewersMsg.ComparingTitleText);
        int pairs = _compare is { } run ? Volatile.Read(ref run.Pairs) : 0;
        if (_treeCompareStop is not null)
        {
            // The folder below the compared ones, as the sync review's rows show its paths (H-17).
            int folders = Volatile.Read(ref _treeCompareFolders);
            int room = Math.Max(10, _width - 1 - TerminalText.Width(ViewersMsg.ComparingFoldersText(folders, TerminalEvidence.Escaped(""))));
            frame.Put(2, 0, ViewersMsg.ComparingFoldersText(folders, TerminalEvidence.Escaped(TerminalText.TailCell(
                Volatile.Read(ref _treeCompareFolder) is { Length: > 0 } folder ? TerminalText.BarePathEvidence(folder, TerminalText.LocalPathStyle) : ".",
                room))), tone: FrameTone.Muted);
        }
        else if (_compare is null) frame.Put(2, 0, ViewersMsg.WaitingBothPanelsToFinishListingText, tone: FrameTone.Muted);
        else frame.Put(2, 0, _compareContent ? ViewersMsg.ReadingPairsText(pairs) : ViewersMsg.ComparingListingsText, tone: FrameTone.Muted);
        if (Volatile.Read(ref _nameChecks) is { } names) frame.Put(3, 0, names, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, ViewersMsg.EscCtrlCStopMarksStayUnchangedText(), tone: FrameTone.Accent);
    }

    private LocalizedText? _nameChecks;

    /// <summary>How far the lookups of name equivalence (C-02) have come, for the Comparing page, a few times a second.</summary>
    private void ShowNameChecks(NameCheckProgress checks)
    {
        Volatile.Write(ref _nameChecks, checks.Total > checks.Done ? LocalizedText.Rendered(checks.Text) : null);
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
